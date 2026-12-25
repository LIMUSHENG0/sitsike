"""sitsike account service. One event loop, one SQLite writer, one dedicated Hysteria process."""
from stream import stream, close_streams, is_local_stream
from fleet import Fleet, Fail, need, now, token, digest, result, status, migrate, installer_archive
TERMS="2026-12-25.v1"
import asyncio,os,sys,json,sqlite3,hashlib,time,secrets,ssl,re,logging,collections,contextlib,signal
from pathlib import Path
from aiohttp import web,ClientSession,ClientTimeout
from argon2 import PasswordHasher
from argon2.exceptions import VerificationError
LOG=logging.getLogger('yunqiao')
PREFIX='/yunqiao'
API=PREFIX+'/api'
COOKIE='__Secure-yqadmin'
BASE=Path(__file__).resolve().parent.parent
def password(p):
 need(isinstance(p,str) and 10<=len(p)<=128 and p.strip() and '\x00' not in p,'密码长度应为 10 至 128 个字符')
 return p
def user_name(s):
 need(isinstance(s,str) and re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._-]{2,31}',s),'账号为 3 至 32 位，首位为字母或数字')
 return s.lower()
def connect(database):
 db=sqlite3.connect(database,timeout=6,isolation_level=None)
 db.row_factory=sqlite3.Row
 db.executescript("""
 PRAGMA foreign_keys=ON;
 PRAGMA journal_mode=WAL;
 PRAGMA synchronous=FULL;
 CREATE TABLE IF NOT EXISTS members(
 id INTEGER PRIMARY KEY AUTOINCREMENT,username TEXT UNIQUE NOT NULL,secret TEXT NOT NULL,
 enabled INTEGER DEFAULT 0,reviewed INTEGER DEFAULT 0,quota_bytes INTEGER DEFAULT 0,
 upload_bytes INTEGER DEFAULT 0,download_bytes INTEGER DEFAULT 0,expires_at INTEGER DEFAULT 0,
 created_at INTEGER NOT NULL,last_seen INTEGER DEFAULT 0);
 CREATE TABLE IF NOT EXISTS owner(username TEXT PRIMARY KEY,secret TEXT NOT NULL);
 CREATE TABLE IF NOT EXISTS sessions(key TEXT PRIMARY KEY,uid INTEGER REFERENCES members(id) ON DELETE CASCADE,
 expires INTEGER NOT NULL,csrf TEXT,lease TEXT,valid INTEGER DEFAULT 0);
 CREATE UNIQUE INDEX IF NOT EXISTS leases ON sessions(lease);
 CREATE TABLE IF NOT EXISTS events(at INTEGER NOT NULL,action TEXT NOT NULL,uid INTEGER,detail TEXT);
 """)
 migrate(db)
 return db
ph=PasswordHasher(time_cost=3,memory_cost=32768,parallelism=1)
def setup(db,user,pw):
 need(not db.execute('select 1 from owner').fetchone(),'管理账号已存在',409)
 db.execute('insert into owner values(?,?)',(user_name(user),ph.hash(password(pw))))
def verify(encoded,pw):
 try:return ph.verify(encoded,pw)
 except VerificationError:return False
@web.middleware
async def errors(req,handler):
 try:
  if req.method not in ('GET','POST','HEAD'):raise Fail('请求方法不支持',405)
  if req.method=='POST':
   need(req.content_type=='application/json','请使用 JSON 请求',415)
   if req.path!=API+'/node/report':
    need(req.content_length is None or req.content_length<=8192,'请求体过大',413)
   try:body=await asyncio.wait_for(req.json(),timeout=8)
   except (ValueError,UnicodeError,asyncio.TimeoutError):raise Fail('请求内容无效')
   need(isinstance(body,dict));req['body']=body
   if req.path!=API+'/node/report' and req.content_length is None:need(len(await req.read())<=8192,'请求体过大',413)
  resp=await handler(req)
 except Fail as e:resp=web.json_response({'ok':False,'error':e.msg},status=e.code)
 except web.HTTPException as e:raise
 except Exception as e:
  LOG.error('handler error %s',type(e).__name__)
  resp=web.json_response({'ok':False,'error':'服务暂时不可用'},status=503)
 if resp.prepared:return resp
 resp.headers.update({'Cache-Control':'no-store','X-Content-Type-Options':'nosniff','X-Frame-Options':'DENY',
  'Referrer-Policy':'no-referrer','Content-Security-Policy':"default-src 'self'; frame-ancestors 'none'; object-src 'none'; base-uri 'none'; form-action 'self'"})
 return resp
class Service(Fleet):
 def __init__(self,db,conf):
  self.db=db;self.conf=conf
  self.one=lambda s,a=():self.db.execute(s,a).fetchone()
  self.exec=db.execute
  self.lock=asyncio.Lock();self.sem=asyncio.Semaphore(2);self.hits={};self.online=set();self.healthy=float("-inf")
  self.dummy=ph.hash(token())
  self.active={}
  self.init_fleet()
 def limit(self,key,n,period):
  t=time.monotonic()
  if len(self.hits)>10000: self.hits={k:v for k,v in self.hits.items() if v and t-v[-1]<3600}
  need(len(self.hits)<15000 or key in self.hits,'请稍后重试',429)
  q=self.hits.setdefault(key,collections.deque())
  while q and t-q[0]>period:q.popleft()
  need(len(q)<n,'操作过于频繁，请稍后重试',429)
  q.append(t)
 async def auth(self,r):
  op=r.path[len(API):];admin=op.startswith('/admin/')
  body=r['body']
  origin=r.headers.get('Origin')
  if admin and origin:need(origin==self.conf['origin'],'请求来源无效',403)
  ip=r.remote
  self.limit(('all',),120,60)
  self.limit(('source',ip),90,60)
  un=user_name(body.get('username',''));pw=password(body.get('password'))
  self.limit(('login',admin,un),10,120)
  if not admin:
   need(body.get('terms')==TERMS,'请更新至 2.3.0 或以上，并阅读同意服务与隐私条款',403)
  if op=='/register':
   need(un not in ('admin','administrator','root','yunqiao') and
        not self.one('select 1 from owner where username=?',(un,)),'账号不可用',409)
   self.limit(('signup',ip),15,3600);self.limit(('signup_count',),120,3600)
   need(self.one('select count(*) from members')[0]<5000,'注册人数达到上限，请联系管理员',403)
   async with self.sem:h=await asyncio.to_thread(ph.hash,pw)
   try:uid=self.exec('insert into members(username,secret,created_at) values(?,?,?)',(un,h,now())).lastrowid
   except sqlite3.IntegrityError:raise Fail('此账号已注册',409)
   self.event('register',uid)
  else:
   query='select * from '+('owner' if admin else 'members')+' where username=?'
   a=self.one(query,(un,))
   async with self.sem:valid=await asyncio.to_thread(verify,a['secret'] if a else self.dummy,pw)
   need(valid and a and self.one(query,(un,))['secret']==a['secret'],'账号或密码有误',401)
   uid=None if admin else a['id']
  raw=token();csrf=token() if admin else None
  self.exec('insert into sessions(key,uid,expires,csrf) values(?,?,?,?)',(digest(raw),uid,now()+(3600*8 if admin else 86400*14),csrf))
  if admin:
   self.event('admin.login');resp=result(username=un,csrf=csrf)
   resp.set_cookie(COOKIE,raw,secure=True,httponly=True,samesite='Strict',path=API+'/admin',max_age=28800)
   return resp
  self.exec('update members set last_seen=? where id=?',(now(),uid))
  if op=='/login':self.event('login',uid)
  if body.get('terms')==TERMS:self.event('terms',uid,TERMS)
  return result(token=raw,account=self.account(self.member(uid)))
 def member(self,uid):return self.one('select * from members where id=?',(uid,))
 def session(self,r,admin=False):
  if admin:raw=r.cookies.get(COOKIE,'')
  else:
   raw=r.headers.get('Authorization','')
   raw=raw[7:] if raw.startswith('Bearer ') else ''
  s=self.one('select * from sessions where key=? and expires>?',(digest(raw),now()))
  need(s and (s['uid'] is None)==admin,'登录已过期，请重新登录',401)
  if admin and r.method=='POST':
   need(secrets.compare_digest(r.headers.get('X-CSRF-Token',''),s['csrf']),'安全校验失败，请刷新页面',403)
   if r.headers.get('Origin'):need(r.headers['Origin']==self.conf['origin'],'请求来源无效',403)
  return s
 async def panel(self,r):
  s=self.session(r,True);a=self.one('select * from owner')
  op=r.path[len(API+'/admin/'):]
  if op=='users':
   nodes={n['id']:n for n in self.describe_all()}
   return result(csrf=s['csrf'],username=a['username'],server_time=now(),servers=list(nodes.values()),
    users=[self.account(u,nodes) for u in self.exec('select * from members order by id desc')])
  body=r['body']
  if op=='password':
   self.limit(('admin-change',),6,120)
   old=password(body.get('old_password'));new=password(body.get('new_password'))
   need(old!=new,'新密码需与旧密码不同')
   async with self.sem:
    need(await asyncio.to_thread(verify,a['secret'],old),'当前密码有误',403)
    new_hash=await asyncio.to_thread(ph.hash,new)
   self.session(r,True)
   self.exec('update owner set secret=?',(new_hash,));self.exec('delete from sessions where uid is null');self.event('admin.password')
   return result()
  if op=='logout':
   self.exec('delete from sessions where key=?',(s['key'],));resp=result();resp.del_cookie(COOKIE,path=API+'/admin');return resp
  uid=int(r.match_info['uid']);u=self.member(uid);need(u,'账号不存在',404)
  active=body.get('enabled');exp=body.get('expires_at');quota=body.get('quota_bytes');reset=body.get('reset_usage',False)
  need(type(active)==type(reset)==bool and type(exp)==type(quota)==int and 0<=quota<=9000000000000000 and 0<=exp<=253402300799,'流量或到期时间无效')
  async with self.lock:
   self.session(r,True)
   if reset:
    await self.poll()
    self.session(r,True)
   u=self.member(uid)
   node,down,up=self.policy(body,u)
   changed=(node,down,up)!=(u['server_id'],u['download_mbps'],u['upload_mbps'])
   self.exec('update members set server_id=?,download_mbps=?,upload_mbps=?,enabled=?,reviewed=1,quota_bytes=?,expires_at=?,upload_bytes=case when ? then 0 else upload_bytes end,download_bytes=case when ? then 0 else download_bytes end where id=?',(node,down,up,active,quota,exp,reset,reset,uid))
   self.event('member.update',uid,('开通' if active else '停用') + f' · ↓{down or "不限"} ↑{up or "不限"}' + (' · 已重置用量' if reset else ''))
   if reset:self.exec('delete from grants where uid=? and lease not in (select lease from sessions where lease is not null)',(uid,))
   if changed or status(self.member(uid))!='active':await self.revoke(uid)
  return result(account=self.account(self.member(uid)))
 async def client(self,r):
  s=self.session(r);uid=s['uid'];key=s['key'];u=self.member(uid);op=r.path[len(API+'/'):]
  self.exec('update members set last_seen=? where id=?',(now(),uid))
  if op=='logout' or op=='disconnect':
   self.event(op,uid)
   self.exec('update sessions set lease=null,valid=0,share_targets=0 where key=?',(key,))
   if op=='logout':self.exec('delete from sessions where key=?',(key,))
   if s['lease']:await self.kick([s['lease']])
   return result()
  ok=status(u)=='active'
  if op=='connect':
   self.limit(('connect',uid),30,60)
   n=self.server(u['server_id'])
   if not ok or not self.ready(n):self.event('denied',uid,'账号不可用' if not ok else '服务器离线')
   need(ok,'账号未开通或已到期，请联系管理员',403)
   need(self.ready(n),'分配的服务器暂不可用，请联系管理员',503)
   body=r['body']
   if 'client_version' in body:need(body.get('terms')==TERMS,'请先同意服务与隐私条款',403)
   if n['id']>1:need(body.get('terms')==TERMS,'请先升级到 2.3.0 或更高版本',409)
   share=body.get('share_targets') is True and body.get('terms')==TERMS
   raw=token()
   self.exec('update sessions set lease=?,valid=?,share_targets=? where key=?',(digest(raw),now()+120,share,key))
   if n['id']>1:self.exec('insert into grants values(?,?,?,?)',(digest(raw),uid,n['id'],now()))
   self.event('connect',uid,'已授权目标诊断' if share else '已签发连接授权')
   if s['lease']:await self.kick([s['lease']])
   return result(account=dict(self.account(u),share_targets=share),auth=raw,port=n['port'],address=n['address'],sni=n['host'])
  if ok and s['lease'] and s['valid']>now():
   self.exec('update sessions set valid=? where key=?',(now()+120,key))
  return result(account=self.account(u),lease_active=bool(ok and s['lease'] and s['valid']>now()))
 async def tunnel(self,r):
  b=r['body'];auth=b.get('auth')
  via=isinstance(auth,str) and is_local_stream(self,digest(auth),b.get('addr'))
  return web.json_response(self.authenticate(auth,self.server(1),via))
 async def stats(self,path,body=None):
  url='http://127.0.0.1:'+str(self.conf['stats_port'])+'/'+path
  async with self.http.request('GET' if body is None else 'POST',url,json=body,headers={'Authorization':self.conf['stats_secret']}) as x:
   x.raise_for_status()
   if body is None:return await x.json(content_type=None)
   await x.read()
 async def kick(self,keys):
  targets=[i for i in self.active if i.split('-',1)[-1] in keys]
  if targets:
   try:await self.stats('kick',targets)
   except Exception:LOG.warning('will retry cutoff')
 async def revoke(self,uid):
  self.exec('update sessions set valid=0,lease=null,share_targets=0 where uid=?',(uid,))
  await self.kick([i.split('-',1)[-1] for i in self.active if self.active[i]==uid])
 async def poll(self):
  traffic=await self.stats('traffic?clear=1')
  if traffic:
   self.exec('begin immediate')
   try:
    for ident,cnt in traffic.items():
     sid=ident.split('-',1)[0]
     if not sid.isdigit():continue
     self.exec('update members set upload_bytes=upload_bytes+?,download_bytes=download_bytes+? where id=?',(int(cnt['tx']),int(cnt['rx']),int(sid)))
    self.exec('commit')
   except Exception:self.exec('rollback');raise
  online=await self.stats('online')
  self.active={i:int(i.split('-',1)[0]) for i,c in online.items() if c and i.split('-',1)[0].isdigit()}
  self.online=set(self.active.values());self.healthy=time.monotonic()
  invalid=[]
  for ident,uid in self.active.items():
   s=self.one('select * from sessions where lease=? and uid=? and expires>? and valid>?',(ident.split('-',1)[-1],uid,now(),now()))
   if not s or self.member(uid)['server_id']!=1 or status(self.member(uid))!='active':invalid.append(ident)
  for x in self.exec('select distinct uid from sessions where lease is not null and (valid<=? or expires<=?)',(now(),now())).fetchall():
   self.event('expired',x['uid'],'会话超时')
  self.exec('''update sessions set valid=0,lease=null,share_targets=0 where lease is not null and
   (valid<=? or expires<=? or uid in (select id from members where enabled=0 or
     (expires_at>0 and expires_at<=?) or (quota_bytes>0 and upload_bytes+download_bytes>=quota_bytes)))''',(now(),now(),now()))
  if invalid:await self.stats('kick',invalid)
 async def monitor(self):
  i=0
  while True:
   try:
    async with self.lock:await self.poll()
    if i%60==0:
     self.exec('delete from sessions where expires<=?',(now(),));self.purge()
    i+=1
   except Exception as e:
    LOG.warning('accounting unavailable %s',type(e).__name__)
    if time.monotonic()-self.healthy>7:
     with contextlib.suppress(Exception):
      clients=await self.stats('online')
      if clients:await self.stats('kick',list(clients))
   await asyncio.sleep(1)
 def apps(self):
  publicapp=web.Application(client_max_size=2*1024*1024,middlewares=[errors]);local=web.Application(client_max_size=8192,middlewares=[errors])
  for op in ('login','register','admin/login'):publicapp.router.add_post(API+'/'+op,self.auth)
  publicapp.router.add_get(API+'/me',self.client)
  async def open_stream(r):return await stream(self,r)
  async def stop_streams(app):await close_streams(self)
  publicapp.router.add_get(API+'/stream',open_stream,allow_head=False)
  publicapp.on_shutdown.append(stop_streams)
  for op in ('connect','disconnect','logout'):publicapp.router.add_post(API+'/'+op,self.client)
  publicapp.router.add_get(API+'/admin/users',self.panel)
  for op in ('logout','password','users/{uid:[0-9]{1,12}}'):publicapp.router.add_post(API+'/admin/'+op,self.panel)
  publicapp.router.add_get(API+'/admin/logs',self.manage)
  publicapp.router.add_post(API+'/admin/servers',self.manage)
  publicapp.router.add_post(API+'/admin/servers/{node:[1-9][0-9]{0,9}}',self.manage)
  publicapp.router.add_post(API+'/node/{op:enroll|authenticate|report}',self.node_api)
  publicapp.router.add_post(API+'/targets',self.targets)
  local.router.add_post('/authenticate',self.tunnel)
  async def static(r):
   rel=r.path[len(PREFIX):]
   if rel=='/node/bootstrap.pyz':return web.Response(body=installer_archive(),content_type='application/octet-stream')
   if rel in ('/update/stable.json','/update/pilot-2.2.1.json'):
    meta=BASE/'dist'/('stable.json' if rel=='/update/stable.json' else 'pilot-2.2.1.json')
    if not meta.is_file():raise web.HTTPNotFound()
    return web.Response(body=meta.read_bytes(),content_type='application/json')
   if rel in ('','/','/admin'):raise web.HTTPFound(PREFIX+'/admin/')
   filename={'/admin/':'web/index.html','/admin/admin.css':'web/admin.css','/admin/admin.js':'web/admin.js','/download/Yunqiao-Setup.exe':'dist/Yunqiao-Setup.exe','/download/sitsike-Setup.exe':'dist/Yunqiao-Setup.exe'}.get(rel)
   if filename and filename.endswith('.exe') and 'v' in r.query:
    ver=r.query['v']
    if not re.fullmatch(r'[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}',ver):raise web.HTTPNotFound()
    versioned='dist/sitsike-'+ver+'.exe'
    if (BASE/versioned).is_file():filename=versioned
   if not filename or not (BASE/filename).is_file():raise web.HTTPNotFound()
   file=web.FileResponse(BASE/filename)
   if filename.endswith('.exe'):file.headers['Content-Disposition']='attachment; filename="sitsike-Setup.exe"'
   return file
  publicapp.router.add_get(PREFIX+'{path:.*}',static)
  return publicapp,local
async def serve():
 settings=json.loads(Path('/etc/yunqiao/app.json').read_text())
 db=connect('/var/lib/yunqiao/main.db')
 api=Service(db,settings)
 ctx=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER);ctx.minimum_version=ssl.TLSVersion.TLSv1_2
 ctx.load_cert_chain('/etc/yunqiao/fullchain.pem','/etc/yunqiao/privkey.pem')
 app,local=api.apps()
 runners=[]
 async with ClientSession(timeout=ClientTimeout(total=2)) as client:
  api.http=client
  for a,addr,p,tls in [(local,'127.0.0.1',settings['auth_port'],None),(app,'0.0.0.0',settings['https_port'],ctx)]:
   v=web.AppRunner(a,access_log=None,handler_cancellation=False,keepalive_timeout=12)
   await v.setup();await web.TCPSite(v,addr,p,ssl_context=tls).start();runners.append(v)
  stop=asyncio.Event()
  for sig in (signal.SIGINT,signal.SIGTERM):asyncio.get_running_loop().add_signal_handler(sig,stop.set)
  t=asyncio.create_task(api.monitor())
  await stop.wait()
  t.cancel()
  with contextlib.suppress(asyncio.CancelledError):await t
  with contextlib.suppress(Exception):await api.poll()
  for v in runners:await v.cleanup()
 db.close()
if __name__=='__main__':
 os.umask(0o077)
 logging.basicConfig(level=logging.WARNING)
 asyncio.run(serve())
