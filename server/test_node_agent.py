"""No root permissions or live services. All sockets use loopback only."""
import asyncio
import hashlib
import json
from pathlib import Path
import secrets
import tempfile
import time
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from aiohttp import ClientSession, ClientTimeout, web, WSServerHandshakeError
from aiohttp.test_utils import TestClient, TestServer

import node_agent
import node_install


class Echo(asyncio.DatagramProtocol):
    def connection_made(self, transport):
        self.transport = transport

    def datagram_received(self, data, addr):
        self.transport.sendto(data, addr)


class InstallationTest(unittest.TestCase):
    origin = 'https://control.example.com:2087'

    def setUp(self):
        self.enrolled = dict(ok=True, token=secrets.token_urlsafe(32), node_id=3, port=56789,
                             host='node.example.com', address='192.0.2.1')

    def test_identity_and_enrollment(self):
        with patch.object(node_install.ipaddress.IPv4Address, 'is_global', True):
            agent, relay = node_install.settings(self.origin, self.enrolled)
        self.assertEqual(agent['host'], self.enrolled['host'])
        self.assertEqual(agent['https_port'], 2087)
        self.assertEqual(agent['port'], 56789)
        self.assertEqual(relay['listen'], ':56789')
        self.assertEqual(relay['auth']['http']['url'], 'http://127.0.0.1:18762/authenticate')
        self.assertEqual(relay['trafficStats']['listen'], '127.0.0.1:18763')
        self.assertEqual(relay['trafficStats']['secret'], agent['stats_secret'])
        self.assertNotIn(agent['token'], json.dumps(relay))
        self.assertIn('reject(192.0.2.1)', relay['acl']['inline'])
        self.assertIn('reject(127.0.0.0/8)', relay['acl']['inline'])
        self.assertIn('DynamicUser=yes', node_install.unit(False))
        self.assertNotIn('agent.json', node_install.unit(True))
        self.assertNotIn(agent['token'], node_install.unit(False))
        self.assertIn('BindsTo=sitsike-node.service', node_install.unit(True))

    def test_invalid_hosts_and_tokens(self):
        for origin in ('http://host.example.com:2087', 'https://localhost:2087',
                       'https://host.example.com:18762', 'https://test@example.com:2087',
                       'https://example.com:2087/path', 'https://example.com:2087/?redirect'):
            with self.subTest(origin=origin), self.assertRaises(SystemExit):
                node_install.parse_origin(origin)
        for field, value in [('host', '../../etc'), ('port', 1), ('address', '10.0.0.6'),
                             ('token', 'x'), ('ok', False), ('node_id', 1)]:
            with self.subTest(field=field), self.assertRaises(SystemExit):
                node_install.settings(self.origin, dict(self.enrolled, **{field: value}))
        with self.assertRaises(SystemExit):
            node_install.enroll(self.origin, 'bad')

    def test_installer_uses_only_explicit_sources(self):
        with tempfile.TemporaryDirectory() as tmp, patch('node_install.run') as run, \
             patch('node_install.os.fchmod', create=True):
            bundle = Path(tmp) / 'node.pyz'
            stage = Path(tmp) / 'app'
            stage.mkdir()
            with ZipFile(bundle, 'w') as archive:
                for source in node_install.FILES:
                    archive.writestr(source, source)
                archive.writestr('../stray', 'ignored')
            with patch('sys.argv', [str(bundle)]):
                node_install.prepare_app(stage)
            self.assertEqual(set(p.name for p in stage.iterdir()), set(node_install.FILES))
            self.assertFalse((stage.parent / 'stray').exists())
            self.assertNotIn(self.enrolled['token'], str(run.mock_calls))
            self.assertIn('--only-binary=:all:', str(run.mock_calls))
            with self.assertRaises(FileExistsError):
                node_install.write(stage / 'node_agent.py', b'changed')

    def test_stale_batch_fails_closed(self):
        with tempfile.TemporaryDirectory() as tmp:
            store = node_agent.Pending(Path(tmp))
            store.put({'1-' + 'a' * 64: dict(tx=10, rx=12)})
            with patch('node_agent.time.time', return_value=time.time() + 7 * 86400):
                with self.assertRaises(RuntimeError):
                    store.load()
            self.assertTrue(store.path.is_file())


class AgentTest(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.folder = Path(self.tmp.name)
        self.raw = secrets.token_urlsafe(32)
        self.identity = '23-' + hashlib.sha256(self.raw.encode()).hexdigest()
        self.node_secret = secrets.token_urlsafe(32)
        self.local_secret = secrets.token_urlsafe(40)
        self.wanted = []
        self.requests = []
        self.attempts = []
        self.batches = {}
        self.auth_mode = 'allow'
        self.online = {}
        self.traffic = {}
        self.reject_report = False
        self.dropped = []
        self.limited = False
        self.report_kick = []
        transport, self.echo = await asyncio.get_running_loop().create_datagram_endpoint(
            Echo, local_addr=('127.0.0.1', 0))
        self.addCleanup(transport.close)

        async def controller(request):
            if request.headers.get('Authorization') != 'Bearer ' + self.node_secret:
                raise web.HTTPUnauthorized()
            body = await request.json()
            if request.path.endswith('/report'):
                self.attempts.append(body)
                self.batches.setdefault(body['report_id'], body['traffic'])
                if self.reject_report:
                    raise web.HTTPServiceUnavailable()
                return web.json_response(dict(ok=True, kick=self.report_kick))
            self.requests.append(body)
            if self.auth_mode == 'redirect':
                raise web.HTTPFound('/unexpected')
            if (self.auth_mode == 'allow' and body.get('auth') == self.raw and
                    (not self.limited or body.get('stream') or body.get('via_stream'))):
                return web.json_response(dict(ok=True, id=self.identity,
                                              download_mbps=3 if self.limited else 0, upload_mbps=0))
            return web.json_response(dict(ok=False))

        async def unexpected(request):
            self.wanted.append(request.path)
            return web.json_response(dict(ok=False))

        async def stats(request):
            if request.headers.get('Authorization') != self.local_secret:
                raise web.HTTPUnauthorized()
            if request.path == '/kick':
                self.dropped.append(await request.json())
                return web.Response(status=204)
            if request.path == '/traffic' and request.query.get('clear') == '1':
                data = self.traffic
                self.traffic = {}
                return web.json_response(data)
            if request.path == '/online':
                return web.json_response(self.online)
            raise web.HTTPBadRequest()

        control_app = web.Application()
        control_app.router.add_post('/yunqiao/api/node/{op}', controller)
        control_app.router.add_route('*', '/unexpected', unexpected)
        local_app = web.Application()
        local_app.router.add_route('*', '/{op}', stats)
        central, local = TestServer(control_app), TestServer(local_app)
        for server in [central, local]:
            await server.start_server()
            self.addAsyncCleanup(server.close)
        self.cfg = dict(origin=str(central.make_url('/')).rstrip('/'),
                        token=self.node_secret, stats_secret=self.local_secret,
                        stats_port=local.port, port=transport.get_extra_info('sockname')[1])
        self.http = ClientSession(timeout=ClientTimeout(total=3))
        self.addAsyncCleanup(self.http.close)
        self.agent = node_agent.Agent(self.cfg, self.http, self.folder)
        self.public, self.private = [TestClient(TestServer(app)) for app in self.agent.apps()]
        for client in [self.public, self.private]:
            await client.start_server()
            self.addAsyncCleanup(client.close)
        self.addAsyncCleanup(node_agent.close_streams, self.agent)

    async def authenticate(self, addr='127.0.0.1:1'):
        response = await self.private.post('/authenticate', json=dict(auth=self.raw, addr=addr))
        return await response.json()

    async def websocket(self):
        return await self.public.ws_connect('/yunqiao/api/stream', headers={
            'Authorization': 'Bearer ' + self.raw}, protocols=['sitsike.batch.v1'])

    async def test_separate_routes_and_fail_closed(self):
        self.assertEqual((await self.public.post('/authenticate', json={})).status, 404)
        self.assertEqual((await self.private.get('/yunqiao/api/stream')).status, 404)
        self.assertFalse((await self.authenticate())['ok'])
        self.assertFalse(self.requests)
        await self.agent.report()
        self.assertEqual(await self.authenticate(), {'ok': True, 'id': self.identity})
        self.auth_mode = 'redirect'
        self.assertFalse((await self.authenticate())['ok'])
        self.assertFalse(self.wanted)
        self.auth_mode = 'deny'
        with self.assertRaises(WSServerHandshakeError):
            await self.websocket()
        self.assertFalse(self.agent.sessions)

    async def test_report_retries_across_restarts(self):
        self.traffic = {self.identity: dict(tx=1024, rx=90)}
        self.online = {self.identity: 1}
        self.reject_report = True
        with self.assertRaises(ValueError):
            await self.agent.report()
        self.assertTrue(self.agent.pending.path.is_file())
        self.assertNotIn(self.raw, self.agent.pending.path.read_text())
        self.assertNotIn(self.node_secret, self.agent.pending.path.read_text())
        self.traffic = {self.identity: dict(tx=101, rx=5)}
        self.online = {}
        self.reject_report = False
        new = node_agent.Agent(self.cfg, self.http, self.folder)
        await new.report()
        self.assertEqual(len(self.attempts), 2)
        self.assertEqual(len(self.batches), 1)
        self.assertEqual(self.attempts[0]['report_id'], self.attempts[1]['report_id'])
        self.assertNotEqual(self.attempts[0]['online'], self.attempts[1]['online'])
        self.assertFalse(new.pending.path.exists())
        await new.report()
        self.assertEqual(len(self.batches), 2)
        self.assertEqual(sum(b[self.identity]['tx'] for b in self.batches.values()), 1125)

    async def test_stream_paced_and_revoked(self):
        self.limited = True
        await self.agent.report()
        self.assertFalse((await self.authenticate())['ok'])
        ws = await self.websocket()
        self.assertEqual(ws.protocol, 'sitsike.batch.v1')
        lease = self.identity.split('-', 1)[1]
        link = self.agent._streams[lease]
        self.assertEqual(link.download.rate, 375000)
        self.assertFalse((await self.authenticate('192.0.2.1:' + str(link.local_port)))['ok'])
        self.assertFalse((await self.authenticate('127.0.0.1:1'))['ok'])
        self.assertTrue((await self.authenticate('127.0.0.1:' + str(link.local_port)))['ok'])
        self.assertTrue((await self.authenticate('[::ffff:127.0.0.1]:' + str(link.local_port)))['ok'])
        await ws.send_bytes(b'data')
        self.assertEqual(await asyncio.wait_for(ws.receive_bytes(), 3), b'\x00\x04data')
        self.report_kick = [self.identity]
        await self.agent.report()
        self.assertEqual(self.attempts[-1]['online'], {self.identity: 1})
        self.assertEqual(self.dropped, [[self.identity]])
        await asyncio.wait_for(ws.receive(), 3)
        await ws.close()
        self.assertIsNone(self.agent.stream_uid(lease))

    async def test_isolation(self):
        await self.agent.report()
        self.assertTrue(self.agent.ready_marker.exists())
        self.online = {self.identity: 1}
        await self.agent.isolate()
        self.assertFalse(self.agent.ready_marker.exists())
        self.assertEqual(self.dropped, [[self.identity]])
        self.assertFalse((await self.authenticate())['ok'])
        with self.assertRaises(WSServerHandshakeError):
            await self.websocket()
        self.assertFalse(self.requests)

    async def test_live_control_plane_on_loopback(self):
        # Actual API, SQLite and WSS handler. The local Hysteria process is
        # represented by a UDP echo socket and the loopback statistics fixture.
        import main
        db = main.connect(':memory:')
        self.addCleanup(db.close)
        svc = main.Service(db, dict(sni='control.example.com', address='192.0.2.2',
                                    origin='https://control.example.com:2087', port=54321))
        central = TestServer(svc.apps()[0])
        await central.start_server()
        self.addAsyncCleanup(central.close)
        ticket = secrets.token_urlsafe(32)
        db.execute('''insert into servers(name,host,address,port,ticket,deadline)
                      values(?,?,?,?,?,?)''', ('Node', 'node.example.com', '192.0.2.1',
                      self.cfg['port'], main.digest(ticket), main.now()+300))
        self.cfg['origin'] = str(central.make_url('/')).rstrip('/')
        self.cfg['token'] = ticket
        result = await self.agent.control('enroll', {})
        self.assertEqual(result['node_id'], 2)
        self.assertEqual(result['port'], self.cfg['port'])
        with self.assertRaises(ValueError):
            await self.agent.control('enroll', {})
        self.cfg['token'] = result['token']
        self.assertEqual(svc.server(2)['credential'], main.digest(result['token']))
        self.assertFalse(svc.ready(svc.server(2)))
        await self.agent.report()
        self.assertTrue(svc.ready(svc.server(2)))
        db.execute('''insert into members(username,secret,created_at,enabled,server_id,download_mbps)
                      values(?,?,?,1,2,2)''', ('demo-node', main.token(), main.now()))
        bearer = main.token()
        db.execute('insert into sessions(key,uid,expires) values(?,1,?)',
                   (main.digest(bearer), main.now()+300))
        async with self.http.post(self.cfg['origin'] + '/yunqiao/api/connect',
                                  headers={'Authorization': 'Bearer ' + bearer},
                                  json={'client_version': '2.3.0', 'terms': main.TERMS}) as reply:
            self.assertEqual(reply.status, 200)
            self.raw = (await reply.json())['auth']
        lease = main.digest(self.raw)
        self.identity = '1-' + lease
        self.assertFalse((await self.authenticate())['ok'])
        ws = await self.websocket()
        link = self.agent._streams[lease]
        self.assertEqual(link.download.rate, 250000)
        self.assertTrue((await self.authenticate('127.0.0.1:' + str(link.local_port)))['ok'])
        self.traffic = {self.identity: dict(tx=314, rx=15)}
        self.online = {self.identity: 1}
        with patch.object(self.agent.pending, 'acknowledge', side_effect=OSError('lost ack')):
            with self.assertRaises(OSError):
                await self.agent.report()
        await self.agent.report()
        self.assertEqual(svc.member(1)['download_bytes'] + svc.member(1)['upload_bytes'], 329)
        self.assertTrue(svc.account(svc.member(1))['online'])
        db.execute('update members set server_id=1 where id=1')
        await self.agent.report()
        self.assertEqual(self.dropped, [[self.identity]])
        await asyncio.wait_for(ws.receive(), 3)
        await ws.close()
        self.assertFalse((await self.authenticate())['ok'])


if __name__ == '__main__':
    unittest.main()
