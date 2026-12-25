"""Single-writer fleet registry and account-scoped audit log for sitsike."""
import hashlib
import io
import ipaddress
import re
import secrets
import shlex
import sqlite3
import time
import zipfile
from functools import lru_cache
from pathlib import Path
from urllib.parse import urlsplit
from aiohttp import web


def now(): return int(time.time())
def token(): return secrets.token_urlsafe(32)
def digest(k): return hashlib.sha256(k.encode('utf-8')).hexdigest()
def result(**data): return web.json_response(dict(ok=True, **data))


class Fail(Exception):
    def __init__(self, msg, code=400):
        self.msg, self.code = msg, code


def need(b, msg='请求内容无效', code=400):
    if not b:
        raise Fail(msg, code)


def status(u):
    if not u['enabled']:
        return 'disabled' if u['reviewed'] else 'pending'
    if u['expires_at'] and u['expires_at'] <= now():
        return 'expired'
    if u['quota_bytes'] and u['upload_bytes'] + u['download_bytes'] >= u['quota_bytes']:
        return 'exhausted'
    return 'active'


def valid_host(host):
    labels = host.split('.')
    return (1 < len(labels) and len(host) <= 253 and not labels[-1].isdigit()
            and labels[-1] not in ('local', 'invalid', 'localhost', 'internal')
            and all(re.fullmatch(r'[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?', part)
                    for part in labels))


def migrate(db):
    db.execute("BEGIN IMMEDIATE")
    try:
        for table, columns in {
            'members': {'server_id': 1, 'download_mbps': 0, 'upload_mbps': 0},
            'sessions': {'share_targets': 0},
            'events': {'server_id': 1}
        }.items():
            names = {r[1] for r in db.execute('pragma table_info(' + table + ')')}
            for col, default in columns.items():
                if col not in names:
                    db.execute(f'alter table {table} add column {col} integer not null default {default}')
        db.execute('''create table if not exists servers(
            id integer primary key autoincrement,name text unique not null,
            host text unique not null,address text unique not null,port integer not null,
            enabled integer not null default 1, last_seen integer not null default 0,
            ticket text unique, deadline integer, credential text unique)''')
        db.execute('''create table if not exists node_reports(
            node integer, nonce text, at integer, primary key(node,nonce))''')
        db.execute('''create table if not exists grants(
            lease text primary key, uid integer, node integer, at integer)''')
        db.execute('create index if not exists events_account on events(uid,at)')
        db.execute('create index if not exists events_retention on events(at)')
        db.execute('create index if not exists report_age on node_reports(at)')
        db.execute('create index if not exists grant_age on grants(at)')
        db.execute('create index if not exists user_assignment on members(server_id)')
        db.execute('commit')
    except Exception:
        db.execute('rollback')
        raise


@lru_cache(maxsize=1)
def installer_archive():
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, 'w', compression=zipfile.ZIP_DEFLATED) as archive:
        for name in ('node_agent.py', 'node_install.py', 'stream.py', 'requirements-rocky.txt'):
            archive.writestr(zipfile.ZipInfo(name), Path(__file__).with_name(name).read_bytes())
        archive.writestr(zipfile.ZipInfo('__main__.py'), (
            'import getpass,sys\nfrom node_install import install\n'
            'if len(sys.argv)!=2 or not sys.stdin.isatty(): raise SystemExit("Interactive terminal required")\n'
            'install(sys.argv[1], getpass.getpass("一次性接入码 / enrollment token: ").strip())\n').encode())
    return buf.getvalue()


def install_command(origin):
    uri = urlsplit(origin)
    need(uri.scheme == 'https' and valid_host(uri.hostname or '') and
         origin == 'https://' + uri.hostname + ':' + str(uri.port) and 1024 <= uri.port <= 65535,
         '请检查管理服务 HTTPS 域名及端口')
    fingerprint = hashlib.sha256(installer_archive()).hexdigest()
    url = origin + '/yunqiao/node/bootstrap.pyz'
    return ('( set -eu; umask 077; d=$(mktemp -d); cd "$d"; '
            'curl -fsS --proto "=https" -o setup.pyz ' + shlex.quote(url) + '; '
            "echo '" + fingerprint + "  setup.pyz' | sha256sum -c -; "
            'python3.11 -I -B setup.pyz ' + shlex.quote(origin) + ' )')


class Fleet:
    def init_fleet(self):
        self.remote_online = {}
        self.exec('''insert into servers(id,name,host,address,port) values(1,?,?,?,?)
            on conflict(id) do update set host=excluded.host,address=excluded.address,port=excluded.port''',
            (self.conf.get('name', '主服务器'), self.conf['sni'], self.conf['address'], self.conf['port']))
        self.purge()

    def purge(self):
        self.exec('delete from events where at<?', (now() - 30*86400,))
        self.exec('delete from node_reports where at<?', (now() - 7*86400,))
        self.exec('delete from grants where at<? and lease not in (select lease from sessions where lease is not null)',
                  (now() - 7*86400,))
        self.exec('update servers set ticket=null,deadline=null where deadline<=?', (now(),))

    def event(self, action, uid=None, detail='', node=None):
        if node is None and uid:
            node = self.member(uid)['server_id']
        self.exec('insert into events(at,action,uid,detail,server_id) values(?,?,?,?,?)',
                  (now(), action, uid, detail, node or 1))

    def server(self, node):
        return self.one('select * from servers where id=?', (node,))

    def ready(self, node):
        return bool(node and node['enabled'] and
                    (time.monotonic() - self.healthy < 8 if node['id'] == 1
                     else node['credential'] and now() - node['last_seen'] < 12))

    def describe(self, node):
        out = {k: node[k] for k in ('id', 'name', 'host', 'address', 'port', 'last_seen')}
        out.update(enabled=bool(node['enabled']), online=self.ready(node),
                   assigned=self.one('select count(*) from members where server_id=?', (node['id'],))[0])
        if node['id'] == 1 and out['online']:
            out['last_seen'] = now()
        return out

    def describe_all(self):
        return [self.describe(n) for n in self.exec('select * from servers order by id')]

    def account(self, u, servers=None):
        n = self.server(u['server_id']) if servers is None else servers[u['server_id']]
        peers = self.online if n['id'] == 1 else self.remote_online.get(n['id'], set())
        ready = self.ready(n) if servers is None else n['online']
        data = {k: u[k] for k in ('id','username','server_id','quota_bytes','upload_bytes','download_bytes',
                                    'expires_at','created_at','last_seen','download_mbps','upload_mbps')}
        return dict(data, enabled=bool(u['enabled']), online=ready and u['id'] in peers,
                    status=status(u), used_bytes=u['upload_bytes'] + u['download_bytes'], server_name=n['name'])

    def policy(self, body, u):
        values = tuple(body.get(k,u[k]) for k in ('server_id','download_mbps','upload_mbps'))
        node, down, up = values
        need(all(type(v) is int for v in values) and 1 <= node <= 2147483647 and
             0 <= min(down, up) <= max(down, up) <= 10000, '服务器或限速无效')
        need(node == u['server_id'] or self.ready(self.server(node)), '请选择在线且启用的服务器', 409)
        return values

    async def manage(self, r):
        self.session(r, True)
        if r.method == 'GET':
            return self.logs(r)
        body = r['body']
        node = int(r.match_info.get('node',0))
        action = body.get('action') if node else 'add'
        need(action in ('add','enable','disable','enroll') and bool(node) == (action != 'add'))
        command = install_command(self.conf['origin']) if action in ('add','enroll') else None
        if not node:
            name, host, address, port = (body.get(k) for k in ('name','host','address','port'))
            need(all(isinstance(v,str) for v in (name,host,address)))
            name, host = name.strip(), host.strip().lower()
            need(1 <= len(name) <= 28 and name.isprintable() and valid_host(host), '请检查名称及完整域名')
            need(type(port) is int and 1024 <= port <= 65535, 'UDP 端口无效')
            try:
                ip = ipaddress.IPv4Address(address)
            except ValueError:
                raise Fail('请填写公网 IPv4 地址') from None
            need(ip.is_global and not ip.is_multicast and not ip.is_reserved, '请填写公网 IPv4 地址')
            need(self.one('select count(*) from servers')[0] < 256, '服务器数量已达上限')
            try:
                node = self.exec('insert into servers(name,host,address,port) values(?,?,?,?)',
                                 (name,host,str(ip),port)).lastrowid
            except sqlite3.IntegrityError:
                raise Fail('名称、域名或地址已被使用',409) from None
        row = self.server(node)
        need(row and node > 1, '不能修改主服务器', 409)
        extra = {}
        if action in ('add','enroll'):
            need(row['enabled'], '请先启用该服务器', 409)
            ticket = token()
            self.exec('update servers set ticket=?,deadline=? where id=?',(digest(ticket),now()+600,node))
            extra = dict(command=command, enrollment_token=ticket, expires_at=now()+600)
        else:
            self.exec('update servers set enabled=?, last_seen=0,ticket=null,deadline=null where id=?',
                      (int(action=='enable'),node))
            if action == 'disable':
                self.expire_node(node)
        self.event('server.ticket' if action=='enroll' else 'server.'+action, detail=row['name'], node=node)
        return result(server=self.describe(self.server(node)), **extra)

    def expire_node(self,node):
        self.remote_online.pop(node,None)
        self.exec('''update sessions set lease=null,valid=0,share_targets=0
                     where uid in (select id from members where server_id=?)''',(node,))

    def logs(self, r):
        conditions = ['e.at>=?']
        args = [now()-30*86400]
        for key, sql in (('uid','e.uid=?'),('server_id','e.server_id=?'),('before','e.rowid<?')):
            if r.query.get(key):
                need(re.fullmatch('[1-9][0-9]{0,17}',r.query[key]), '筛选参数无效')
                conditions.append(sql)
                args.append(int(r.query[key]))
        if r.query.get('action'):
            need(re.fullmatch('[a-z.]{1,32}',r.query['action']))
            conditions.append('e.action=?')
            args.append(r.query['action'])
        rows = self.exec('''select e.rowid as id,e.at,e.uid,m.username,e.server_id,s.name server_name,
                         e.action,e.detail from events e left join members m on m.id=e.uid
                         left join servers s on e.server_id=s.id where ''' +
                         ' and '.join(conditions) + ' order by e.rowid desc limit 51',args).fetchall()
        return result(logs=[dict(x) for x in rows[:50]],next_before=rows[49]['id'] if len(rows)>50 else None)

    async def targets(self,r):
        session = self.session(r)
        uid = session['uid']
        need(session['share_targets'] and session['valid'] > now() and session['lease']
             and status(self.member(uid))=='active', '没有诊断授权',403)
        self.limit(('targets',uid),8,60)
        targets = r['body'].get('targets')
        need(isinstance(targets,list) and 1 <= len(targets) <= 24)
        clean = set()
        for value in targets:
            need(isinstance(value,str) and len(value)<=259)
            host,_,port = value.lower().rpartition(':')
            need(valid_host(host) and re.fullmatch('[0-9]{1,5}',port) and 0<int(port)<=65535,
                 '仅接受域名和端口')
            clean.add(host+':'+str(int(port)))
        for item in sorted(clean):
            if not self.one("select 1 from events where uid=? and action='target' and at>? and detail=?",
                            (uid,now()-60,item)):
                self.event('target',uid,item)
        return result()

    def stream_rates(self,uid):
        u = self.member(uid)
        return u['download_mbps'],u['upload_mbps']

    def authenticate(self, raw, node, via=False):
        if not isinstance(raw,str) or not re.fullmatch('[A-Za-z0-9_-]{43}',raw) or not self.ready(node):
            return {'ok':False}
        lease = digest(raw)
        u = self.one('''select m.* from members m join sessions s on s.uid=m.id
                where s.lease=? and s.valid>? and s.expires>? and m.server_id=?''',
                (lease,now(),now(),node['id']))
        if not u or status(u)!='active' or (not via and (u['download_mbps'] or u['upload_mbps'])):
            return {'ok':False}
        return dict(ok=True,id=str(u['id'])+'-'+lease,
                    download_mbps=u['download_mbps'],upload_mbps=u['upload_mbps'])

    async def node_api(self,r):
        op = r.match_info['op']
        auth = r.headers.getall('Authorization',[])
        need(len(auth)==1 and re.fullmatch('Bearer [A-Za-z0-9_-]{43}',auth[0]),'未授权',401)
        key = digest(auth[0][7:])
        if op == 'enroll':
            self.limit(('enroll',r.remote),12,60)
            n = self.one('select * from servers where enabled=1 and ticket=? and deadline>?',(key,now()))
            need(n,'接入码无效或已过期',401)
            credential = token()
            self.exec('''update servers set credential=?,ticket=null,deadline=null,last_seen=0
                         where id=?''',(digest(credential),n['id']))
            self.expire_node(n['id'])
            self.event('server.enroll',detail=n['name'],node=n['id'])
            return result(token=credential,node_id=n['id'],name=n['name'],host=n['host'],
                          address=n['address'],port=n['port'])
        n = self.one('select * from servers where credential=? and enabled=1',(key,))
        need(n and n['id']>1,'未授权',401)
        body = r['body']
        if op=='authenticate':
            self.limit(('auth-node',n['id']),300,1)
            return web.json_response(self.authenticate(body.get('auth'), n,
                     body.get('stream') is True or body.get('via_stream') is True))
        self.limit(('report',n['id']),10,10)
        return self.report(n,body)

    def report(self,n,body):
        node = n['id']
        nonce, traffic, online = (body.get(k) for k in ('report_id','traffic','online'))
        need(isinstance(nonce,str) and re.fullmatch('[0-9a-f]{32}',nonce))
        for data in (traffic,online):
            need(isinstance(data,dict) and len(data)<=5000)
            for ident, counters in data.items():
                need(re.fullmatch(r'[1-9][0-9]{0,11}-[a-f0-9]{64}',ident))
                if data is traffic:
                    need(isinstance(counters,dict))
                    values = (counters.get('tx'),counters.get('rx'))
                else:
                    values = (counters,)
                need(all(type(v) is int and 0<=v<2**53 for v in values))
        self.exec('BEGIN IMMEDIATE')
        try:
            if traffic and self.exec('insert or ignore into node_reports values(?,?,?)',
                                     (node,nonce,now())).rowcount:
                for ident,count in traffic.items():
                    uid,lease = ident.split('-')
                    self.exec('''update members set upload_bytes=upload_bytes+?,download_bytes=download_bytes+?
                             where id=? and exists (select 1 from grants where uid=? and node=? and lease=?)''',
                             (count['tx'],count['rx'],int(uid),int(uid),node,lease))
            valid, kick = set(), []
            for ident in online:
                uid,lease = ident.split('-')
                u = self.one('''select m.* from sessions s join members m on m.id=s.uid
                                where s.lease=? and s.uid=? and m.server_id=? and s.valid>? and s.expires>?''',
                             (lease,int(uid),node,now(),now()))
                if u is None or status(u)!='active':
                    kick.append(ident)
                elif online[ident]:
                    valid.add(int(uid))
            if not self.ready(n):
                self.event('server.ready',detail=n['name'],node=node)
            self.exec('update servers set last_seen=? where id=?',(now(),node))
            self.exec('commit')
        except Exception:
            self.exec('rollback')
            raise
        self.remote_online[node] = valid
        return result(kick=kick)
