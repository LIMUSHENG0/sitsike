"""One authenticated WebSocket carries one local Hysteria 2 connection.

No destinations are provided by the client. The existing relay authenticates
the inner QUIC session and enforces traffic accounting and destination ACLs.
"""
import asyncio
import contextlib
import hashlib
import ipaddress
import re
import socket
import time

from aiohttp import WSMsgType, WSCloseCode, web


_MAX_PACKET = 65507
_MAX_STREAMS = 128
_CHECK_SECONDS = 2.5


def is_local_stream(service, lease, addr):
    """A limited account may authenticate only from its own paced UDP socket."""
    link = getattr(service, '_streams', {}).get(lease)
    if not link or not getattr(link, 'local_port', 0) or not isinstance(addr, str):
        return False
    try:
        host, port = addr.rsplit(':', 1)
        ip = ipaddress.ip_address(host.strip('[]'))
        return (ip == ipaddress.ip_address('127.0.0.1') or
                getattr(ip, 'ipv4_mapped', None) == ipaddress.ip_address('127.0.0.1')) and int(port) == link.local_port
    except ValueError:
        return False


class _Pacer:
    """Reserve byte slots on one event loop. All sessions share the same clock."""
    def __init__(self, mbps):
        self.rate = mbps * 125000
        self.deadline = 0.0

    async def wait(self, size):
        if not self.rate:
            return
        now = time.monotonic()
        self.deadline = max(self.deadline, now - .008) + size / self.rate
        if self.deadline > now:
            await asyncio.sleep(self.deadline - now)


def _account(service, lease):
    if hasattr(service, 'stream_uid'):
        return service.stream_uid(lease)
    # Same eligibility as /authenticate. Neither opening a stream nor carrying
    # traffic renews the lease. Only the authenticated /me heartbeat does so.
    if time.monotonic() - service.healthy > 8:
        return None
    now = int(time.time())
    row = service.one(
        'select s.uid from sessions s join members m on m.id=s.uid '
        'where m.server_id=1 and s.lease=? and s.valid>? and s.expires>? and m.enabled=1 '
        'and (m.expires_at=0 or m.expires_at>?) '
        'and (m.quota_bytes=0 or m.upload_bytes+m.download_bytes<m.quota_bytes)',
        (lease, now, now, now))
    return row['uid'] if row else None


class _Local(asyncio.DatagramProtocol):
    def __init__(self, relay):
        self.relay = relay
        self.download = self.upload = _Pacer(0)
        self.local_port = None
        self.queue = asyncio.Queue(maxsize=512)
        self.queued_bytes = 0
        self.stop = asyncio.Event()
        self.closed = asyncio.Event()
        self.paused = False

    def datagram_received(self, data, addr):
        # Drop excess UDP just as a full kernel socket buffer would. Never
        # accumulate a backlog in memory behind a blocked TCP writer.
        size = len(data)
        if (addr == self.relay and 0 < size <= _MAX_PACKET and
                not self.queue.full() and self.queued_bytes + size <= 1048576):
            self.queue.put_nowait(data)
            self.queued_bytes += size

    def pause_writing(self):
        self.paused = True

    def resume_writing(self):
        self.paused = False

    def connection_lost(self, exc):
        self.stop.set()

    def error_received(self, exc):
        self.stop.set()

    async def send(self, ws, packed=False):
        while True:
            data = await self.queue.get()
            self.queued_bytes -= len(data)
            if not packed:
                await self.download.wait(len(data))
                await ws.send_bytes(data)
                continue
            # Let adjacent full-size data packets share one TLS write, but
            # never intentionally delay small acknowledgements or idle frames.
            if len(data)>=1000 and len(data)<16000 and self.queue.empty():
                await asyncio.sleep(.001)
            batch=bytearray()
            while True:
                batch.extend(len(data).to_bytes(2,'big'))
                batch.extend(data)
                if len(batch)>=16384 or self.queue.empty():break
                data=self.queue.get_nowait()
                self.queued_bytes-=len(data)
            await self.download.wait(len(batch))
            await ws.send_bytes(bytes(batch))

    async def receive(self, ws, transport):
        # Envelope limits above the relay's upload rate, including QUIC ACKs.
        # The normal relay bandwidth settings remain authoritative.
        packets, octets, last = 4096, 1048576, time.monotonic()
        async for msg in ws:
            now = time.monotonic()
            elapsed = now - last
            last = now
            packets = min(4096, packets + 16000 * elapsed) - 1
            if msg.type != WSMsgType.BINARY:
                return WSCloseCode.UNSUPPORTED_DATA
            size = len(msg.data)
            if not 0 < size <= _MAX_PACKET:
                return WSCloseCode.MESSAGE_TOO_BIG
            octets = min(1048576, octets + 4000000 * elapsed) - size
            if packets < 0 or octets < 0:
                return WSCloseCode.POLICY_VIOLATION
            if not self.paused:
                await self.upload.wait(size)
                transport.sendto(msg.data)
        return WSCloseCode.OK

    async def monitor(self, service, lease, uid):
        while _account(service, lease) == uid:
            try:
                await asyncio.wait_for(self.stop.wait(), _CHECK_SECONDS)
                return WSCloseCode.GOING_AWAY
            except asyncio.TimeoutError:
                pass
        return WSCloseCode.POLICY_VIOLATION


async def stream(service, r):
    """GET /yunqiao/api/stream. Bearer value is the per-connect lease."""
    if getattr(service, '_streams_stopping', False):
        raise web.HTTPServiceUnavailable()
    values = r.headers.getall('Authorization', [])
    if (len(values) != 1 or r.method != 'GET' or
            not re.fullmatch(r'Bearer [A-Za-z0-9_-]{43}', values[0])):
        raise web.HTTPUnauthorized()
    lease = hashlib.sha256(values[0][7:].encode('ascii')).hexdigest()
    uid = _account(service, lease)
    if uid is None:
        raise web.HTTPUnauthorized()
    service.limit(('stream', uid), 30, 60)
    packed = 'sitsike.batch.v1' in [p.strip() for p in r.headers.get('Sec-WebSocket-Protocol','').split(',')]
    ws = web.WebSocketResponse(timeout=1, heartbeat=20, compress=False,
                               protocols=('sitsike.batch.v1',) if packed else (),
                               max_msg_size=_MAX_PACKET + 1)
    if not ws.can_prepare(r).ok:
        raise web.HTTPBadRequest()
    if not hasattr(service, '_streams'):
        service._streams = {}
    active = service._streams
    if lease in active or len(active) >= _MAX_STREAMS:
        raise web.HTTPTooManyRequests()

    # Reserve before the first await so overlapping upgrades cannot share a lease.
    link = active[lease] = _Local(('127.0.0.1', service.conf['port']))
    rates = service.stream_rates(uid)
    if not hasattr(service, '_pacers'):
        service._pacers = {}
    rate_key = (uid, tuple(rates))
    group = service._pacers.setdefault(rate_key, [_Pacer(rates[0]), _Pacer(rates[1]), 0])
    link.download, link.upload = group[:2]
    group[2] += 1
    transport = None
    jobs = []
    code = WSCloseCode.INTERNAL_ERROR
    try:
        loop = asyncio.get_running_loop()
        transport, _ = await loop.create_datagram_endpoint(
            lambda: link, remote_addr=link.relay, family=socket.AF_INET)
        link.local_port = transport.get_extra_info('sockname')[1]
        sock=transport.get_extra_info('socket')
        if sock:
            sock.setsockopt(socket.SOL_SOCKET,socket.SO_RCVBUF,2*1024*1024)
        transport.set_write_buffer_limits(high=262144)
        if link.stop.is_set() or _account(service, lease) != uid:
            raise web.HTTPUnauthorized()
        await ws.prepare(r)
        jobs = [asyncio.create_task(link.monitor(service, lease, uid)),
                asyncio.create_task(link.send(ws,packed)),
                asyncio.create_task(link.receive(ws, transport))]
        done, _ = await asyncio.wait(jobs, return_when=asyncio.FIRST_COMPLETED)
        code = next(iter(done)).result()
    except Exception:
        if not ws.prepared:
            raise
        # Never send a second HTTP response or log packet/auth contents.
    finally:
        try:
            if transport is not None:
                transport.abort()
            for task in jobs:
                task.cancel()
            if jobs:
                await asyncio.gather(*jobs, return_exceptions=True)
            if ws.prepared and not ws.closed:
                with contextlib.suppress(Exception):
                    await asyncio.wait_for(ws.close(code=code, drain=False), 2)
        finally:
            group[2] -= 1
            if not group[2]:
                service._pacers.pop(rate_key, None)
            active.pop(lease, None)
            link.closed.set()
    return ws


async def close_streams(service):
    """App shutdown hook. Wake the monitor even on a completely idle stream."""
    service._streams_stopping = True
    links = list(getattr(service, '_streams', {}).values())
    for link in links:
        link.stop.set()
    if links:
        await asyncio.gather(*(link.closed.wait() for link in links))
