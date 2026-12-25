// .NET Framework 4.8. Compile with src/Routes.cs and -define:ROUTES_ONLY
// -r:System.Web.Extensions.dll, next to copies of xray.exe, geoip.dat, geosite.dat.
// All route tests use a fake in-memory account and only local TCP connections.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace PcLink
{
#if ROUTES_ONLY
    public sealed class Reply
    {
        public string auth { get; set; }
        public string address { get; set; }
        public int port { get; set; }
        public string sni { get; set; }
    }
#endif
    internal static class RouteTests
    {
        static int checks;
        static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        static readonly string Base=AppDomain.CurrentDomain.BaseDirectory;
        static readonly Reply Mock=new Reply { auth="test-local-no-account", address="127.0.0.1", port=44444, sni="example.invalid" };

        static void Check(bool condition,string detail)
        {
            if (!condition) { Console.WriteLine("FAIL "+detail); throw new InvalidOperationException(detail); }
            checks++;
        }
        static void Reject(Preferences p)
        {
            try { p.Validate(); }
            catch (ArgumentException) { checks++;return; }
            throw new InvalidOperationException("Validation should have rejected "+p.Proxy);
        }
        static Process Start(string cfg,bool check)
        {
            var start=new ProcessStartInfo(Path.Combine(Base,"xray.exe"),"run "+(check?"-test ":"")+"-format json -c stdin:") {
                WorkingDirectory=Base,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
            };
            start.EnvironmentVariables["XRAY_LOCATION_ASSET"]=Base;
            var p=Process.Start(start);
            var bytes=Encoding.UTF8.GetBytes(cfg);
            p.StandardInput.BaseStream.Write(bytes,0,bytes.Length);
            p.StandardInput.Close();
            return p;
        }
        static void CheckConfig(Preferences p)
        {
            string config=Json.Serialize(Routes.Config(Mock,p,45654,45655,45656));
            using(var x=Start(config,true))
            {
                if (!x.WaitForExit(4000)) {x.Kill();throw new TimeoutException("Xray check timed out");}
                Check(x.ExitCode==0,x.StandardOutput.ReadToEnd()+x.StandardError.ReadToEnd());
            }
        }

        static TcpListener Listener()
        {
            var l=new TcpListener(IPAddress.Loopback,0);l.Start();
            return l;
        }
        static int Port(TcpListener l){return ((IPEndPoint)l.LocalEndpoint).Port;}
        static object Redirect(string tag, TcpListener l)
        {
            return new { tag=tag, protocol="freedom", settings=new {redirect="127.0.0.1:"+Port(l)} };
        }
        static void Expect(int port,string target,TcpListener expected)
        {
            using(var t=new TcpClient())
            {
                t.Connect(IPAddress.Loopback,port);
                var msg=Encoding.ASCII.GetBytes("CONNECT "+target+":443 HTTP/1.1\r\nHost: "+target+":443\r\n\r\nrequest");
                t.GetStream().Write(msg,0,msg.Length);
                Check(SpinWait.SpinUntil(()=>expected.Pending(),2500),"No corresponding local redirect for "+target);
                using(var listener=expected.AcceptTcpClient()) { }
            }
        }
        static byte[] Receive(NetworkStream s,int count)
        {
            var data=new byte[count];
            for(int pos=0;pos<count;)
            {
                int n=s.Read(data,pos,count-pos);
                if(n==0) throw new EndOfStreamException("SOCKS handshake");
                pos+=n;
            }
            return data;
        }
        static void ExpectSocks(int port,string target,TcpListener listener)
        {
            using(var t=new TcpClient("127.0.0.1",port))
            {
                var s=t.GetStream();
                s.ReadTimeout=2500;
                s.Write(new byte[]{5,1,0},0,3);
                Check(Receive(s,2).SequenceEqual(new byte[]{5,0}),"SOCKS5 greeting");
                var bytes=Encoding.ASCII.GetBytes(target);
                var body=new byte[]{5,1,0,3,(byte)bytes.Length}.Concat(bytes).Concat(new byte[]{1,187}).ToArray();
                s.Write(body,0,body.Length);
                Check(Receive(s,2).SequenceEqual(new byte[]{5,0}),"SOCKS5 connect");
                var hello=Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: "+target+"\r\n\r\n");
                s.Write(hello,0,hello.Length);
                Check(SpinWait.SpinUntil(()=>listener.Pending(),2500),"SOCKS route for "+target);
                using(var stream=listener.AcceptTcpClient()){ }
            }
        }
        static void ExpectUdp(int port,byte[] ip,TcpListener listener)
        {
            using(var t=new TcpClient("127.0.0.1",port))
            using(var u=new UdpClient(new IPEndPoint(IPAddress.Loopback,Port(listener))))
            using(var c=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
            {
                var s=t.GetStream();
                s.ReadTimeout=2500;
                s.Write(new byte[]{5,1,0},0,3);
                Check(Receive(s,2).SequenceEqual(new byte[]{5,0}),"SOCKS5 UDP greeting");
                s.Write(new byte[]{5,3,0,1,0,0,0,0,0,0},0,10);
                var reply=Receive(s,10);
                Check(reply[0]==5 && reply[1]==0 && reply[3]==1,"SOCKS5 UDP association");
                var bytes=new byte[]{0,0,0,1}.Concat(ip).Concat(new byte[]{0x24,0x3c,1,2,3,4}).ToArray();
                c.Send(bytes,bytes.Length,new IPEndPoint(IPAddress.Loopback,(reply[8]<<8)|reply[9]));
                var source=new IPEndPoint(IPAddress.Any,0);
                u.Client.ReceiveTimeout=2500;
                Check(u.Receive(ref source).SequenceEqual(new byte[]{1,2,3,4}),"SOCKS5 UDP payload");
                Check(IPAddress.IsLoopback(source.Address),"mock remains local");
            }
        }
        static void RouteCase(Preferences p,string direct,string proxy)
        {
            var d=Listener();var r=Listener();
            Process x=null;
            try
            {
                var ports=new[]{Listener(),Listener(),Listener()};
                int http=Port(ports[0]),socks=Port(ports[1]),probe=Port(ports[2]);
                foreach(var l in ports) l.Stop();
                var cfg=Json.Deserialize<Dictionary<string,object>>(Json.Serialize(Routes.Config(Mock,p,http,socks,probe,0,true)));
                // Replace only outbounds, forwarding both routes to distinct loopback listeners.
                cfg["outbounds"]=new object[]{Redirect("proxy",r),Redirect("direct",d)};
                x=Start(Json.Serialize(cfg),false);
                var seen=new System.Collections.Concurrent.ConcurrentBag<string>();
                x.OutputDataReceived+=delegate(object sender,DataReceivedEventArgs a){ if(a.Data!=null)seen.Add(a.Data); };
                x.BeginOutputReadLine();
                Check(SpinWait.SpinUntil(delegate {
                    using(var t=new TcpClient())
                    {
                        try { t.Connect(IPAddress.Loopback,http);return true; }
                        catch(SocketException){return false;}
                    }
                },3000),"Xray loopback start");
                if (direct!=null) Expect(http,direct,d);
                Expect(http,proxy,r);
                Expect(probe,direct??proxy,r);
                if (proxy=="www.baidu.com" && p.Mode=="global")
                    Check(SpinWait.SpinUntil(()=>seen.Any(line=>line.Contains("accepted //www.baidu.com:443 [http -> proxy]")),2000),
                          "target telemetry proxy marker: "+String.Join(" | ",seen.Take(5)));
                if (p.Mode=="smart" && direct=="www.baidu.com")
                {
                    ExpectSocks(socks,direct,d);
                    ExpectSocks(socks,proxy,r);
                    ExpectUdp(socks,new byte[]{223,5,5,5},d);
                    ExpectUdp(socks,new byte[]{1,1,1,1},r);
                }
            }
            finally
            {
                if(x!=null) using(x){if(!x.HasExited){x.Kill();x.WaitForExit(2000);}}
                d.Stop();r.Stop();
            }
        }
        public static int Main(){try{RunChecks();return 0;}catch(Exception e){Console.WriteLine(e.GetType().Name+" "+e.Message);return 1;}}
        static void RunChecks()
        {
            var p=new Preferences();
            Check(p.Access=="system" && p.Mode=="smart" && p.DefaultProxy && p.BypassLan && p.LocalPort==0,"defaults");
            Check(p.Explain("https://www.baidu.com/path?q=a").StartsWith("直连"),"cn domain");
            Check(p.Explain("www.qq.com").StartsWith("直连"),"cn messaging");
            Check(p.Explain("223.5.5.5").StartsWith("直连"),"cn ip");
            Check(p.Explain("www.example.invalid").StartsWith("代理"),"foreign domain");
            Check(p.Explain("1.1.1.1").StartsWith("代理"),"foreign ip");
            Check(p.Explain("172.31.255.255").Contains("局域网"),"private ip");
            Check(p.Explain("fe80::123").Contains("局域网"),"link local");
            Check(p.Explain("hello.local").Contains("局域网"),"local domain");
            foreach(var s in new[]{"abc def","example.com:443","https://example.com","09.08.07.06","1.1","::ffff:8.8.8.8",
                "999.0.0.1","1.2.3.4/33","1.2.3.4/24","2001:db8::/129","ftp://x","1.2.3.4/-1","192.168.0.1","*.127.0.0.1",
                "domain:foo.com","foo..bar","*","..","*.*.com","*.aa*.com","x-y.12","hello.com/path","foo#bar.com","abc?def.com"})
                Reject(new Preferences{Mode="custom",Proxy=s});
            Reject(new Preferences{Mode="bad"});
            Reject(new Preferences{Access="bad"});
            Reject(new Preferences{LocalPort=65536});
            Reject(new Preferences{LocalPort=80});
            Reject(new Preferences{Direct="example.org",Proxy="sub.example.org"});
            Reject(new Preferences{Direct="*.example.org",Proxy=".EXAMPLE.org."});
            Reject(new Preferences{Direct="2001:db8::/48",Proxy="2001:db8::1"});
            Reject(new Preferences{Direct="1.1.1.0/24",Proxy="1.1.1.1"});
            var custom=new Preferences{Access="local",Mode="custom",DefaultProxy=false,LocalPort=30212,
                Direct="*.local.example.com\r\n192.168.0.0/16，中文.中国",Proxy="remote.example.org,1.1.1.0/24,2001:db8::/48"};
            Check(custom.Explain("test.remote.example.org").StartsWith("代理"),"domain suffix");
            Check(custom.Explain("xremote.example.org").StartsWith("直连"),"domain boundary");
            Check(custom.Explain("2001:db8:0:ff::1").StartsWith("代理"),"ipv6 prefix");
            Check(custom.Explain("1.1.1.255").StartsWith("代理"),"ipv4 prefix");
            Check(custom.Explain("中文.中国").Contains("xn--"),"idn");
            var dir=Path.Combine(Path.GetTempPath(),"sitsike-test-"+Guid.NewGuid().ToString("N"));
            try
            {
                custom.Save(dir);
                custom.Save(dir);
                Check(Json.Serialize(Preferences.Load(dir))==Json.Serialize(custom),"save and load");
            }
            finally {File.Delete(Path.Combine(dir,"routing.json"));if(Directory.Exists(dir))Directory.Delete(dir);}
            var global=new Preferences{Mode="global"};
            foreach (var access in new[]{"system","tun","local"})
                foreach(var pref in new[]{p,global,custom}) {pref.Access=access;CheckConfig(pref);}
            Console.WriteLine("Validation, persistence, preview and 9 real Xray config checks passed");
            p.Access="tun";
            RouteCase(p,"www.baidu.com","www.example.invalid");
            RouteCase(p,"223.5.5.5","1.1.1.1");
            foreach(string access in new[]{"system","tun","local"}){
                global.Access=access;
                RouteCase(global,"192.168.6.30","www.baidu.com");
                RouteCase(global,null,"223.5.5.5");
            }
            RouteCase(custom,"www.abc.invalid","remote.example.org");
            RouteCase(custom,"172.20.0.3","1.1.1.1");
            global.BypassLan=false;
            RouteCase(global,null,"127.0.0.1");
            Console.WriteLine("Local forced proxy probe, split and global tests passed, "+checks+" checks in total");
        }
    }
}
