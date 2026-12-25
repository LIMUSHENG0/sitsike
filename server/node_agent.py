"""Unprivileged companion for one remote Hysteria 2 server.

Only the authenticated WebSocket endpoint is public. The authorization callback
and Hysteria statistics API stay on loopback. No SSH or remote command API.
"""
import asyncio
import hashlib
import json
import logging
import os
from pathlib import Path
import re
import secrets
import signal
import ssl
import sys
import time

from aiohttp import ClientSession, ClientTimeout, web

from stream import close_streams, is_local_stream, stream

CONF = Path(os.environ.get('CREDENTIALS_DIRECTORY', '/etc/sitsike-node'))
STATE = Path(os.environ.get('STATE_DIRECTORY', '/var/lib/sitsike-node'))
MAX_AGE = 6 * 86400  # The control plane retains deduplication records for 7 days.
LEASE = re.compile(r'[A-Za-z0-9_-]{43}')
IDENT = re.compile(r'([1-9][0-9]{0,11})-([0-9a-f]{64})')
PERIOD = 3
LOG = logging.getLogger('sitsike-node')


async def response_json(response):
    if response.status != 200:
        raise ValueError('request refused')
    raw = bytearray()
    async for chunk in response.content.iter_chunked(32768):
        raw.extend(chunk)
        if len(raw) > 2 * 1024 * 1024:
            raise ValueError('response too large')
    return json.loads(raw)


def checked_counters(value, traffic=False):
    if not isinstance(value, dict) or len(value) > 5000:
        raise ValueError('invalid statistics')
    result = {}
    for ident, item in value.items():
        if not IDENT.fullmatch(ident):
            raise ValueError('invalid connection identity')
        counts = (item['tx'], item['rx']) if traffic else (item,)
        if any(type(n) is not int or n < 0 or n > 2**53 - 1 for n in counts):
            raise ValueError('invalid count')
        if traffic:
            result[ident] = {'tx': counts[0], 'rx': counts[1]}
        elif item:
            result[ident] = item
    return result


class Pending:
    """Keep the same report ID until acknowledged, including across restarts."""
    def __init__(self, folder):
        self.path = folder / 'pending.json'

    def load(self):
        if not self.path.exists():
            return None
        report = json.loads(self.path.read_bytes())
        age = time.time() - report['created']
        if not 0 <= age < MAX_AGE:
            raise RuntimeError('stale report; reconcile with the controller')
        if not re.fullmatch('[a-f0-9]{32}', report['report_id']):
            raise ValueError('invalid report id')
        return {'report_id': report['report_id'],
                'traffic': checked_counters(report['traffic'], True)}

    def put(self, traffic):
        payload = {'report_id': secrets.token_hex(16), 'traffic': traffic}
        if traffic:
            temporary = self.path.with_suffix('.tmp')
            with temporary.open('wb') as file:
                file.write(json.dumps(dict(payload, created=time.time()), separators=(',', ':')).encode())
                file.flush()
                os.fsync(file.fileno())
            os.replace(temporary, self.path)
        return payload

    def acknowledge(self):
        self.path.unlink(missing_ok=True)


class Agent:
    def __init__(self, conf, http, folder):
        self.conf = conf
        self.http = http
        self.pending = Pending(folder)
        self.ready_marker = folder / 'ready'
        self.healthy = float('-inf')
        self.sessions = {}  # lease digest -> (uid, download_mbps, upload_mbps)
        self.limits = {}
        self.inflight = 0

    def ready(self):
        return time.monotonic() - self.healthy < 8

    def limit(self, key, count, period):
        now = time.monotonic()
        if len(self.limits) >= 10000:
            self.limits = {k: v for k, v in self.limits.items() if v[0] > now}
        if key not in self.limits and len(self.limits) >= 10000:
            raise web.HTTPTooManyRequests()
        expiry, used = self.limits.get(key, (0, 0))
        if now >= expiry:
            expiry, used = now + period, 0
        if used >= count:
            raise web.HTTPTooManyRequests()
        self.limits[key] = expiry, used + 1

    async def control(self, operation, body):
        url = self.conf['origin'] + '/yunqiao/api/node/' + operation
        headers = {'Authorization': 'Bearer ' + self.conf['token']}
        async with self.http.post(url, headers=headers, json=body, allow_redirects=False) as res:
            return await response_json(res)

    async def stats(self, path, body=None):
        url = 'http://127.0.0.1:' + str(self.conf['stats_port']) + '/' + path
        headers = {'Authorization': self.conf['stats_secret']}
        async with self.http.request('POST' if body is not None else 'GET', url,
                                     headers=headers, json=body, allow_redirects=False) as res:
            if body is None:
                return await response_json(res)
            if res.status not in (200, 204):
                raise ValueError('failed to disconnect local clients')
            await res.read()

    def stream_uid(self, lease):
        data = self.sessions.get(lease)
        if data and self.ready():
            return data[0]
        return None

    def stream_rates(self, uid):
        for session in self.sessions.values():
            if session[0] == uid:
                return session[1:]
        raise web.HTTPUnauthorized()

    async def authorize(self, auth, **mode):
        if not self.ready() or self.inflight >= 32:
            return None
        self.inflight += 1
        try:
            response = await self.control('authenticate', dict(auth=auth, **mode))
            if response.get('ok') is not True or not self.ready():
                return None
            identity = IDENT.fullmatch(response['id'])
            if not identity or identity[2] != hashlib.sha256(auth.encode()).hexdigest():
                return None
            return response
        except Exception:
            return None
        finally:
            self.inflight -= 1

    async def authenticate(self, request):
        rejected = web.json_response({'ok': False})
        if request.remote != '127.0.0.1' or not self.ready():
            return rejected
        self.limit(('callback',), 120, 1)
        try:
            body = await asyncio.wait_for(request.json(), timeout=3)
            auth = body['auth']
            if not isinstance(auth, str) or not LEASE.fullmatch(auth):
                return rejected
            lease = hashlib.sha256(auth.encode()).hexdigest()
            via = is_local_stream(self, lease, body.get('addr'))
            result = await self.authorize(auth, via_stream=via)
            if not result or (via and self.stream_uid(lease) is None):
                return rejected
            if not via and (result.get('download_mbps') or result.get('upload_mbps')):
                return rejected
            return web.json_response({'ok': True, 'id': result['id']})
        except (KeyError, ValueError, TypeError, asyncio.TimeoutError):
            return rejected

    async def websocket(self, request):
        self.limit(('request', request.remote), 40, 60)
        headers = request.headers.getall('Authorization', [])
        if len(headers) != 1 or not headers[0].startswith('Bearer '):
            raise web.HTTPUnauthorized()
        raw = headers[0][7:]
        if not LEASE.fullmatch(raw):
            raise web.HTTPUnauthorized()
        if not web.WebSocketResponse(protocols=('sitsike.batch.v1',)).can_prepare(request).ok:
            raise web.HTTPBadRequest()
        lease = hashlib.sha256(raw.encode()).hexdigest()
        if lease in self.sessions:
            raise web.HTTPTooManyRequests()
        reply = await self.authorize(raw, stream=True)
        if not reply:
            raise web.HTTPUnauthorized()
        uid = int(reply['id'].split('-', 1)[0])
        rates = (reply.get('download_mbps'), reply.get('upload_mbps'))
        if any(type(n) is not int or n < 0 for n in rates):
            raise web.HTTPUnauthorized()
        if lease in self.sessions or len(self.sessions) >= 128:
            raise web.HTTPTooManyRequests()
        # During a policy transition an old pacer must not share a new lease.
        if any(s[0] == uid and s[1:] != rates for s in self.sessions.values()):
            raise web.HTTPUnauthorized()
        self.sessions[lease] = (uid, *rates)
        try:
            return await stream(self, request)
        finally:
            self.sessions.pop(lease, None)

    def stop_links(self, targets):
        for lease, link in list(getattr(self, '_streams', {}).items()):
            session = self.sessions.get(lease)
            if session and (targets is None or str(session[0]) + '-' + lease in targets):
                self.sessions.pop(lease, None)
                link.stop.set()

    async def report(self):
        # A retry sends the old counters with current liveness. Never clear
        # additional counters until the pending batch is acknowledged.
        pending = self.pending.load()
        if pending is None:
            traffic = checked_counters(await self.stats('traffic?clear=1'), True)
            pending = self.pending.put(traffic)
        online = checked_counters(await self.stats('online'))
        for lease, data in self.sessions.items():
            online.setdefault(str(data[0]) + '-' + lease, 1)
        answer = await self.control('report', dict(pending, online=online))
        if answer.get('ok') is not True or not isinstance(answer.get('kick'), list):
            raise ValueError('report refused')
        targets = set(answer['kick'])
        if not targets.issubset(online):
            raise ValueError('invalid disconnect response')
        if targets:
            self.stop_links(targets)
            await self.stats('kick', sorted(targets))
        self.pending.acknowledge()
        if not self.ready():
            self.ready_marker.touch(mode=0o600)
        self.healthy = time.monotonic()

    async def isolate(self):
        self.healthy = float('-inf')
        self.ready_marker.unlink(missing_ok=True)
        self.stop_links(None)
        # Let systemd stop the bound relay if even the local kick API fails.
        clients = checked_counters(await self.stats('online'))
        if clients:
            await self.stats('kick', list(clients))

    async def monitor(self):
        while True:
            start = time.monotonic()
            try:
                await self.report()
            except Exception as exc:
                LOG.warning('Node isolated after failed report (%s)', type(exc).__name__)
                await self.isolate()
            await asyncio.sleep(max(.1, start + PERIOD - time.monotonic()))

    def apps(self):
        public = web.Application(client_max_size=4096)
        private = web.Application(client_max_size=4096)
        public.router.add_get('/yunqiao/api/stream', self.websocket, allow_head=False)
        private.router.add_post('/authenticate', self.authenticate)
        return public, private


async def serve():
    cfg = json.loads((CONF / 'agent.json').read_bytes())
    tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    tls.minimum_version = ssl.TLSVersion.TLSv1_2
    tls.load_cert_chain(CONF / 'fullchain.pem', CONF / 'privkey.pem')
    stop = asyncio.Event()
    loop = asyncio.get_running_loop()
    for sig in (signal.SIGTERM, signal.SIGINT):
        loop.add_signal_handler(sig, stop.set)
    async with ClientSession(timeout=ClientTimeout(total=3), trust_env=False) as client:
        agent = Agent(cfg, client, STATE)
        agent.ready_marker.unlink(missing_ok=True)
        public, private = agent.apps()
        runners = []
        tasks = []
        try:
            for app, host, port, context in ((private, '127.0.0.1', cfg['auth_port'], None),
                                             (public, '0.0.0.0', cfg['https_port'], tls)):
                runner = web.AppRunner(app, access_log=None, shutdown_timeout=3)
                runners.append(runner)
                await runner.setup()
                await web.TCPSite(runner, host, port, ssl_context=context).start()
            # The relay starts after this unit and first needs to bind its API.
            await asyncio.sleep(2)
            tasks = [asyncio.create_task(agent.monitor()), asyncio.create_task(stop.wait())]
            done, _ = await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
            for task in done:
                task.result()
        finally:
            agent.healthy = float('-inf')
            agent.ready_marker.unlink(missing_ok=True)
            for task in tasks:
                task.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)
            await close_streams(agent)
            for runner in runners:
                await runner.cleanup()


def launch_relay():
    """Build a private runtime config pointing to systemd's TLS credentials."""
    config = json.loads((CONF / 'relay.json').read_bytes())
    config['tls'].update(cert=str(CONF / 'fullchain.pem'), key=str(CONF / 'privkey.pem'))
    target = Path(os.environ['RUNTIME_DIRECTORY']) / 'relay.json'
    target.write_text(json.dumps(config), encoding='utf8')
    binary = '/usr/local/bin/hysteria'
    os.execv(binary, [binary, 'server', '-c', str(target), '--disable-update-check'])


if __name__ == '__main__':
    os.umask(0o077)
    logging.basicConfig(level=logging.WARNING)
    # aiohttp's parser logs can include invalid requests. Never log request data.
    logging.getLogger('aiohttp.server').disabled = True
    logging.getLogger('aiohttp.websocket').disabled = True
    try:
        if sys.argv[1:] == ['relay']:
            launch_relay()
        asyncio.run(serve())
    except Exception as error:
        LOG.error('Node agent stopped (%s)', type(error).__name__)
        raise SystemExit(1) from None
