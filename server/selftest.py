import asyncio,json,sys,tempfile,time,unittest
from pathlib import Path
from aiohttp.test_utils import TestClient,TestServer
from main import *
class Lifecycle(unittest.IsolatedAsyncioTestCase):
 async def asyncSetUp(self):
  self.db=connect(':memory:');self.pw=token()
  self.owner='owner_'+secrets.token_hex(8)
  setup(self.db,self.owner,self.pw)
  self.service=Service(self.db,dict(origin='https://localhost',address='127.0.0.1',port=54501,sni='localhost'))
  self.service.healthy=time.monotonic()
  self.live={};self.data={};self.kicks=[]
  async def stats(path,body=None):
   if path=='kick':
    self.kicks.extend(body)
    for i in body:self.live.pop(i,None)
   elif path=='traffic?clear=1':
    x=self.data;self.data={};return x
   else:return self.live
  self.service.stats=stats
  self.c,self.h=[TestClient(TestServer(a)) for a in self.service.apps()]
  await self.c.start_server();await self.h.start_server()
 async def asyncTearDown(self):
  await self.c.close();await self.h.close();self.db.close()
 async def test_lifecycle(self):
  async def post(path,data,headers={},code=200):
   r=await self.c.post(API+path,json=data,headers=headers);self.assertEqual(r.status,code,path);return await r.json()
  async def auth(k):return await (await self.h.post('/authenticate',json={'auth':k})).json()
  r=await self.c.post(API+'/admin/login',json=dict(username=self.owner,password=self.pw));ad=await r.json()
  headers={'Cookie':COOKIE+'='+r.cookies[COOKIE].value,'X-CSRF-Token':ad['csrf']}
  await post('/register',dict(username=self.owner.upper(),password=token(),terms=TERMS),code=409)
  u=dict(username='Check1',password=token(),terms=TERMS);a=await post('/register',u);self.assertEqual(a['account']['status'],'pending')
  await post('/register',u,code=409)
  h={'Authorization':'Bearer '+a['token']}
  await post('/connect',{},h,403)
  await post('/admin/users/1',dict(enabled=True,expires_at=0,quota_bytes=1000),{'Cookie':headers['Cookie']},403)
  await post('/admin/users/1',dict(enabled=True,expires_at=0,quota_bytes=1000),headers)
  z=await post('/connect',{},h);q=await auth(z['auth']);self.assertTrue(q['ok'])
  self.assertFalse((await auth('bad'))['ok'])
  self.live[q['id']]=1;self.data[q['id']]={'tx':25,'rx':980}
  await self.service.poll();self.assertIn(q['id'],self.kicks)
  self.assertFalse((await auth(z['auth']))['ok'])
  me=await (await self.c.get(API+'/me',headers=h)).json()
  self.assertEqual(me['account']['used_bytes'],1005);self.assertEqual(me['account']['status'],'exhausted')
  await post('/admin/users/1',dict(enabled=True,expires_at=1,quota_bytes=0,reset_usage=True),headers)
  self.assertEqual(status(self.service.member(1)),'expired')
  await post('/connect',{},h,403)
  await post('/admin/users/1',dict(enabled=True,expires_at=now()+180,quota_bytes=0),headers)
  m=await post('/connect',{},h)
  self.assertTrue((await auth(m['auth']))['ok'])
  await post('/admin/users/1',dict(enabled=False,expires_at=0,quota_bytes=0),headers)
  self.assertFalse((await auth(m['auth']))['ok'])
  await post('/logout',{},h);await post('/connect',{},h,401)
  self.assertTrue((await post('/login',u))['ok'])
  await post('/admin/password',dict(old_password=self.pw,new_password=token()),headers)
  self.assertEqual((await self.c.get(API+'/admin/users',headers=headers)).status,401)
  self.assertEqual((await self.c.get('/authenticate')).status,404)
if __name__=='__main__':unittest.main()
