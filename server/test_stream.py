"""Local-only tests with an in-memory account, loopback WS and UDP echo."""
import asyncio
import time
import unittest
from unittest.mock import patch

from aiohttp import WSMsgType, WSServerHandshakeError
from aiohttp.test_utils import TestClient, TestServer

import main
import stream


class Echo(asyncio.DatagramProtocol):
    def connection_made(self, transport):
        self.transport = transport
        self.packets = []

    def datagram_received(self, data, addr):
        self.packets.append(data)
        self.transport.sendto(data, addr)


class StreamTest(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        loop = asyncio.get_running_loop()
        transport, self.echo = await loop.create_datagram_endpoint(
            Echo, local_addr=('127.0.0.1', 0))
        self.addCleanup(transport.close)
        self.relay = transport.get_extra_info('sockname')
        change = patch.object(stream, '_CHECK_SECONDS', .03)
        change.start()
        self.addCleanup(change.stop)
        db = main.connect(':memory:')
        self.addCleanup(db.close)
        self.service = main.Service(db, dict(port=self.relay[1], address='127.0.0.1', sni='localhost'))
        self.service.healthy = time.monotonic()
        db.execute('insert into members(username,secret,created_at,enabled) values(?,?,?,1)',
                   ('demo', main.token(), main.now()))
        self.create_lease()
        app, _ = self.service.apps()
        self.client = TestClient(TestServer(app))
        self.addAsyncCleanup(self.client.close)
        await self.client.start_server()

    def create_lease(self):
        self.session, self.lease = main.token(), main.token()
        self.service.exec('insert into sessions(key,uid,expires,lease,valid) values(?,1,?,?,?)',
                          (main.digest(self.session), main.now()+3600,
                           main.digest(self.lease), main.now()+120))

    async def open(self, lease=None):
        return await self.client.ws_connect(main.API+'/stream', headers={
            'Authorization': 'Bearer ' + (self.lease if lease is None else lease)})

    async def denied(self, status, auth=None):
        with self.assertRaises(WSServerHandshakeError) as error:
            await self.open(auth)
        self.assertEqual(error.exception.status, status)

    async def wait_closed(self, ws):
        msg = await asyncio.wait_for(ws.receive(), 2)
        self.assertIn(msg.type, (WSMsgType.CLOSE, WSMsgType.CLOSED))
        await ws.close()
        for _ in range(100):
            if not self.service._streams:
                return
            await asyncio.sleep(.01)
        self.fail('stream slot was not released')

    async def test_auth_and_limit(self):
        for auth in ('', 'bad', main.token(), self.session):
            await self.denied(401, auth)
        self.assertFalse(self.echo.packets)
        ws = await self.open()
        await self.denied(429)
        await ws.close()

    async def test_connect_and_disconnect(self):
        headers = {'Authorization': 'Bearer ' + self.session}
        reply = await self.client.post(main.API+'/connect', headers=headers, json={})
        self.assertEqual(reply.status, 200)
        lease = (await reply.json())['auth']
        await self.denied(401)  # original grant was replaced by /connect
        ws = await self.open(lease)
        await ws.send_bytes(b'udp')
        self.assertEqual(await asyncio.wait_for(ws.receive_bytes(), 2), b'udp')
        reply = await self.client.post(main.API+'/disconnect', headers=headers, json={})
        self.assertEqual(reply.status, 200)
        await self.wait_closed(ws)
        await self.denied(401, lease)

    async def test_framing_and_shutdown(self):
        ws = await self.open()
        data = [bytes([i]) * n for i, n in enumerate((1200, 1410, 40, 65507))]
        for packet in data:
            await ws.send_bytes(packet)
            self.assertEqual(await asyncio.wait_for(ws.receive_bytes(), 2), packet)
        self.assertEqual(self.echo.packets, data)
        shutdown = asyncio.create_task(stream.close_streams(self.service))
        await self.wait_closed(ws)
        await asyncio.wait_for(shutdown, 2)
        await self.denied(503)

    async def test_batched_downlink(self):
        ws=await self.client.ws_connect(main.API+'/stream',protocols=('sitsike.batch.v1',),
             headers={'Authorization':'Bearer '+self.lease})
        self.assertEqual(ws.protocol,'sitsike.batch.v1')
        packets=[bytes([i])*size for i,size in enumerate([1280]*24+[50,65507])]
        for packet in packets:await ws.send_bytes(packet)
        got=[]
        while len(got)<len(packets):
            b=await asyncio.wait_for(ws.receive_bytes(),3)
            self.assertLess(len(b),85000)
            while b:
                n=int.from_bytes(b[:2],'big')
                self.assertTrue(0<n<=65507 and len(b)>=2+n)
                got.append(b[2:2+n])
                b=b[2+n:]
        self.assertEqual(got,packets)
        await ws.close()

    async def test_update_path(self):
        from tempfile import TemporaryDirectory
        from pathlib import Path
        with TemporaryDirectory() as td, patch.object(main,'BASE',Path(td)):
            d=Path(td)/'dist'
            d.mkdir()
            self.assertEqual((await self.client.get('/yunqiao/update/stable.json')).status,404)
            (d/'stable.json').write_bytes(b'{}')
            (d/'pilot-2.2.1.json').write_bytes(b'{"pilot":true}')
            p=await self.client.get('/yunqiao/update/pilot-2.2.1.json')
            self.assertEqual(await p.json(),dict(pilot=True))
            self.assertEqual(p.headers.get('Cache-Control'),'no-store')
            self.assertEqual((await self.client.get('/yunqiao/update/pilot-2.2.2.json')).status,404)
            (d/'sitsike-2.2.0.exe').write_bytes(b'test release')
            r=await self.client.get('/yunqiao/update/stable.json')
            self.assertEqual(await r.json(),{})
            self.assertEqual(r.headers.get('Cache-Control'),'no-store')
            h=await self.client.get('/yunqiao/download/sitsike-Setup.exe?v=2.2.0')
            self.assertEqual(await h.read(),b'test release')
            self.assertEqual((await self.client.get('/yunqiao/download/sitsike-Setup.exe?v=../server')).status,404)

    async def test_invalid_frames(self):
        for data in ('text', b'', bytes(65508)):
            ws = await self.open()
            if isinstance(data, str):
                await ws.send_str(data)
            else:
                await ws.send_bytes(data)
            await self.wait_closed(ws)
        self.assertFalse(self.echo.packets)

    async def test_revocation(self):
        for stmt in ('update sessions set valid=0', 'update sessions set expires=0',
                     'update sessions set lease=null', 'update members set enabled=0',
                     'update members set expires_at=1',
                     'update members set quota_bytes=100, upload_bytes=100'):
            ws = await self.open()
            self.service.exec(stmt)
            await self.wait_closed(ws)
            await self.denied(401)
            self.service.exec('update members set enabled=1, expires_at=0, quota_bytes=0')
            self.create_lease()
        ws = await self.open()
        self.service.healthy = time.monotonic()-10
        await self.wait_closed(ws)
        await self.denied(401)

    async def test_bounded_queue(self):
        link = stream._Local(self.relay)
        link.datagram_received(b'n', ('127.0.0.1', 0))
        self.assertEqual(link.queue.qsize(), 0)
        for _ in range(520):
            link.datagram_received(bytes(65507), self.relay)
        self.assertLessEqual(link.queued_bytes, 1048576)
        self.assertLessEqual(link.queue.qsize(), 512)


if __name__ == '__main__':
    unittest.main()
