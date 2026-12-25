"""Integration checks for the 2.3 API. No production users or hosts."""
import asyncio
import io
import time
import unittest
import zipfile
from types import SimpleNamespace
from unittest.mock import patch
import main
import fleet
import selftest
import stream
from main import API, COOKIE, TERMS, now, token, digest


class FleetTests(selftest.Lifecycle):
    test_lifecycle = None

    async def asyncSetUp(self):
        await super().asyncSetUp()
        self.service.conf['origin']='https://primary.example.org:2087'
        auth=await self.c.post(API+'/admin/login',json=dict(username=self.owner,password=self.pw))
        self.admin={'Cookie':COOKIE+'='+auth.cookies[COOKIE].value,
                    'X-CSRF-Token':(await auth.json())['csrf']}
        self.user=dict(username='demo',password=token(),client_version='2.3.0',terms=TERMS)
        a=await self.post('/register',self.user)
        self.hdr={'Authorization':'Bearer '+a['token']}
        self.base=dict(enabled=True,expires_at=0,quota_bytes=1000000)
        await self.post('/admin/users/1',self.base,self.admin)

    async def post(self,op,data,h=None,status=200):
        res=await self.c.post(API+op,json=data,headers=h or {})
        self.assertEqual(res.status,status,op)
        return await res.json()

    async def test_terms_logs_and_retention(self):
        await self.post('/login',dict(self.user,terms=''),status=403)
        await self.post('/login',dict(username='demo',password=token()),status=403)
        await self.post('/connect',dict(client_version='2.3.0'),self.hdr,403)
        await self.post('/connect',{},self.hdr)  # Legacy clients cannot send targets
        t=dict(targets=['www.example.org:443'])
        await self.post('/targets',t,self.hdr,403)
        await self.post('/connect',dict(terms=TERMS,share_targets=True),self.hdr)
        for invalid in ['abc','http://example.com/secret:80','127.0.0.1:9','mail@example.com:80','foo.com:65536']:
            await self.post('/targets',dict(targets=[invalid]),self.hdr,400)
        await self.post('/targets',t,self.hdr)
        await self.post('/targets',t,self.hdr)
        res=await self.c.get(API+'/admin/logs',headers=self.hdr)
        self.assertEqual(res.status,401)
        endpoint=API+'/admin/logs?uid=1&action=target&server_id=1'
        res=await (await self.c.get(endpoint,headers=self.admin)).json()
        self.assertEqual([x['detail'] for x in res['logs']],t['targets'])
        await self.post('/disconnect',{},self.hdr)
        await self.post('/targets',t,self.hdr,403)
        self.db.execute("update events set at=? where action='target'",(now()-31*86400,))
        self.service.purge()
        self.assertFalse(self.db.execute("select 1 from events where action='target'").fetchone())
        for i in range(60):self.service.event('connect',1)
        page=await (await self.c.get(API+'/admin/logs',headers=self.admin)).json()
        older=await (await self.c.get(API+'/admin/logs?before='+str(page['next_before']),headers=self.admin)).json()
        self.assertEqual(len(page['logs']),50)
        self.assertLess(older['logs'][0]['id'],page['logs'][-1]['id'])

    async def test_limit_account(self):
        old=await self.post('/connect',{},self.hdr)
        for v in [-1,1.5,True,10001]:
            await self.post('/admin/users/1',dict(self.base,download_mbps=v),self.admin,400)
        updated=await self.post('/admin/users/1',dict(self.base,download_mbps=2,upload_mbps=1),self.admin)
        self.assertEqual(updated['account']['download_mbps'],2)
        self.assertFalse(self.service.authenticate(old['auth'],self.service.server(1),True)['ok'])
        z=await self.post('/connect',dict(terms=TERMS,client_version='2.3.0'),self.hdr)
        async def callback(addr):
            return (await (await self.h.post('/authenticate',json=dict(addr=addr,auth=z['auth']))).json())['ok']
        self.service._streams={digest(z['auth']):SimpleNamespace(local_port=18008)}
        try:
            self.assertFalse(await callback('192.0.2.1:18008'))
            self.assertFalse(await callback('127.0.0.1:18009'))
            self.assertTrue(await callback('127.0.0.1:18008'))
            self.assertTrue(await callback('[::ffff:127.0.0.1]:18008'))
        finally:
            self.service._streams.clear()

    async def test_servers_and_tickets(self):
        body=dict(name='Test',address='192.0.2.30',port=4433,host='node.example.org')
        await self.post('/admin/servers',body,self.hdr,401)
        await self.post('/admin/servers',body,{'Cookie':self.admin['Cookie']},403)
        await self.post('/admin/servers',body,self.admin,400)
        with patch.object(fleet.ipaddress.IPv4Address,'is_global',True):
            d=await self.post('/admin/servers',body,self.admin)
            await self.post('/admin/servers',body,self.admin,409)
        self.assertNotIn(d['enrollment_token'],d['command'])
        self.assertNotIn(d['enrollment_token'],str(dict(self.service.server(2))))
        self.assertNotIn('credential',d['server'])
        payload=await (await self.c.get('/yunqiao/node/bootstrap.pyz')).read()
        with zipfile.ZipFile(io.BytesIO(payload)) as z:
            self.assertEqual(set(z.namelist()),{'node_agent.py','node_install.py','requirements-rocky.txt','stream.py','__main__.py'})
        await self.post('/admin/users/1',dict(self.base,server_id=2),self.admin,409)
        await self.post('/admin/servers/1',{'action':'disable'},self.admin,409)
        self.db.execute('update servers set deadline=? where id=2',(now()-1,))
        old={'Authorization':'Bearer '+d['enrollment_token']}
        await self.post('/node/enroll',{},old,401)
        d=await self.post('/admin/servers/2',dict(action='enroll'),self.admin)
        h={'Authorization':'Bearer '+d['enrollment_token']}
        z=await self.post('/node/enroll',{},h)
        await self.post('/node/enroll',{},h,401)
        auth={'Authorization':'Bearer '+z['token']}
        report=dict(report_id='c'*32,traffic={},online={})
        await self.post('/node/report',report,auth)
        await self.post('/admin/users/1',dict(self.base,server_id=2),self.admin)
        reply=await self.post('/connect',dict(terms=TERMS),self.hdr)
        self.assertEqual(reply['sni'],body['host'])
        self.assertFalse(self.service.authenticate(reply['auth'],self.service.server(1))['ok'])
        await self.post('/admin/servers/2',dict(action='disable'),self.admin)
        await self.post('/node/report',report,auth,401)
        self.assertFalse(self.service.one('select lease from sessions where uid=1')[0])

    async def test_shared_rate(self):
        limiter=stream._Pacer(2)
        start=time.monotonic()
        async def worker():
            for _ in range(25):await limiter.wait(5000)
        await asyncio.gather(worker(),worker())
        elapsed=time.monotonic()-start
        self.assertGreater(elapsed,.94)
        self.assertLess(elapsed,1.7)
        print('Two clients, combined %.2f Mbps' % (2/elapsed))

    async def test_idempotent_migration(self):
        main.migrate(self.db)
        main.migrate(self.db)
        self.assertEqual(self.service.member(1)['server_id'],1)
        self.assertEqual(self.service.member(1)['quota_bytes'],1000000)

if __name__=='__main__':
    unittest.main()
