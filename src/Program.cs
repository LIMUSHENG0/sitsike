using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;

[assembly: System.Reflection.AssemblyTitle("sitsike OSS")]
[assembly: System.Reflection.AssemblyProduct("sitsike OSS")]
[assembly: System.Reflection.AssemblyVersion("2.3.0.0")]

namespace PcLink
{
    public sealed class Account
    {
        public string username {get;set;}
        public string status {get;set;}
        public bool share_targets {get;set;}
        public string server_name {get;set;}
        public int server_id {get;set;}
        public int download_mbps {get;set;}
        public int upload_mbps {get;set;}
        public bool enabled {get;set;}
        public long expires_at {get;set;}
        public long used_bytes {get;set;}
        public long quota_bytes {get;set;}
        public long upload_bytes {get;set;}
        public long download_bytes {get;set;}
        public int id {get;set;}
    }
    public sealed class Reply
    {
        public bool ok {get;set;}
        public string error {get;set;}
        public string token {get;set;}
        public Account account {get;set;}
        public bool lease_active {get;set;}
        public string auth {get;set;}
        public string address {get;set;}
        public string sni {get;set;}
        public int port {get;set;}
    }
    internal sealed partial class Session
    {
        static readonly string Origin=Deployment.BaseUrl+"api/";
        readonly HttpClient http;
        readonly string sessionFile;
        readonly SystemProxy proxy;
        string bearer;
        Process core;
        Microsoft.Win32.SafeHandles.SafeFileHandle coreJob;
        internal volatile bool RestoreFailed;
        TcpRelay relay;
        internal bool OnTcp {get{return relay!=null;}}
        internal Action<string> ConnectionStage;
        CancellationTokenSource connecting;
        internal void CancelRequest(){
            http.CancelPendingRequests();
            lock(gate)if(connecting!=null)connecting.Cancel();
        }
#if SITS_TEST
        internal int TestUdpSink;
#endif
        DateTime lastGood;
        readonly object gate=new object();
        readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=32768};
        static readonly byte[] entropy=Encoding.UTF8.GetBytes("sitsike.OSS.Auth.Session.v2");
        internal readonly string Folder;
        internal Preferences Prefs {get;private set;}
        internal int HttpPort {get;private set;}
        internal int SocksPort {get;private set;}
        int probe;
        string currentAddress;
        Tun tun;
        internal bool Existing {get{return proxy.HasExistingProxy();}}
        internal void Apply(Preferences p){
            if(Connected)throw new InvalidOperationException("断开连接后可以调整设置。");
            p.Validate();p.Save(Folder);Prefs=p;
        }
        internal bool NeedsRepair;
        internal Account Me {get;private set;}
        internal bool Remembered {get{return !String.IsNullOrEmpty(bearer);}}
        internal bool Connected {get{lock(gate)return core!=null && !core.HasExited;}}
        internal Session():this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"sitsike-oss","State")){}
        internal Session(string dir)
        {
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            ServicePointManager.Expect100Continue=false;
            Directory.CreateDirectory(dir);
            Folder=dir;
            proxy=new SystemProxy(dir);
            proxy.Restore();
            try{Prefs=Preferences.Load(dir);Prefs.Validate();}
            catch{NeedsRepair=true;Prefs=new Preferences{Access="local",Mode="global"};}
            if(!File.Exists(Path.Combine(dir,"routing.json")) && Existing) Prefs.Access="local";
            http=new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false});
            http.Timeout=TimeSpan.FromSeconds(25);
            http.MaxResponseContentBufferSize=32768;
            http.DefaultRequestHeaders.UserAgent.ParseAdd("sitsike/2.3");
            sessionFile=Path.Combine(dir,"session.bin");
            if(File.Exists(sessionFile))
            {
                try{ bearer=Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(sessionFile),entropy,DataProtectionScope.CurrentUser)); }
                catch(CryptographicException){File.Delete(sessionFile);}
            }
        }
        void Forget()
        {
            localConsent=null;
            bearer=null;
            Me=null;
            File.Delete(sessionFile);
        }
        async Task<Reply> Send(string path,object body,bool signed)
        {
            Deployment.RequireConfigured();
            using(var r=new HttpRequestMessage(body==null?HttpMethod.Get:HttpMethod.Post,Origin+path))
            {
                if(signed)r.Headers.Authorization=new AuthenticationHeaderValue("Bearer",bearer);
                if(body!=null)r.Content=new StringContent(json.Serialize(body),Encoding.UTF8,"application/json");
                try
                {
                    using(var response=await http.SendAsync(r))
                    {
                        if(signed && response.StatusCode==HttpStatusCode.Unauthorized)
                        {
                            try{Shutdown();}finally{Forget();}
                            throw new InvalidOperationException("登录已过期，请重新登录。");
                        }
                        if(response.Content.Headers.ContentType==null || response.Content.Headers.ContentType.MediaType!="application/json")
                            throw new InvalidOperationException("账号服务没有正常响应，请稍后重试。");
                        var a=json.Deserialize<Reply>(await response.Content.ReadAsStringAsync());
                        if(!response.IsSuccessStatusCode || !a.ok)throw new InvalidOperationException(a.error??"请求未完成，请稍后重试。");
                        return a;
                    }
                }
                catch(TaskCanceledException){throw new InvalidOperationException("连接账号服务超时，请检查网络后重试。");}
                catch(HttpRequestException){throw new InvalidOperationException("无法安全连接账号服务，请检查网络和系统时间。");}
            }
        }
        async Task Sign(string op,string user,string password,bool remember)
        {
            if(!TermsAccepted)throw new InvalidOperationException("请先阅读并同意服务与隐私条款。");
            var reply=await Send(op,new{username=user,password=password,terms=TermsVersion,client_version="2.3.0"},false);
            Forget();
            reply.account.share_targets=false;
            bearer=reply.token;
            Me=reply.account;
            if(remember)
            {
                try{File.WriteAllBytes(sessionFile,ProtectedData.Protect(Encoding.UTF8.GetBytes(bearer),entropy,DataProtectionScope.CurrentUser));}
                catch{throw new InvalidOperationException("已登录，本机无法保存登录状态。");}
            }
        }
        internal Task Register(string user,string password,bool remember){return Sign("register",user,password,remember);}
        internal Task Login(string user,string password,bool remember){return Sign("login",user,password,remember);}
        internal async Task Refresh()
        {
            try
            {
                var z=await Send("me",null,true);
                Me=z.account;
                Me.share_targets=localConsent==true;
                if(Connected && (!z.lease_active || Me.status!="active" || !Healthy()))await Disconnect();
                lastGood=DateTime.UtcNow;
                await FlushTargets();
            }
            catch
            {
                if(Connected && (DateTime.UtcNow-lastGood).TotalSeconds>95) Shutdown();
                throw;
            }
        }
        internal bool Healthy(){
            var link=relay;
            if(!Connected || (link!=null&&!link.Running))return false;
            if(Prefs.Access=="system")return proxy.IsOurs();
            if(Prefs.Access=="tun")return tun!=null && tun.Running;
            return true;
        }
        static int Pick(int wanted,params int[] except){
            for(int i=0;i<32;i++){
                var t=new TcpListener(IPAddress.Loopback,wanted);
                try{
                    t.ExclusiveAddressUse=true;t.Start();int port=((IPEndPoint)t.LocalEndpoint).Port;
                    if(Array.IndexOf(except,port)<0)return port;
                }catch(SocketException){if(wanted!=0)throw new InvalidOperationException("本地 HTTP 端口已被占用，请换一个端口或填写 0。");}
                finally{t.Stop();}
            }
            throw new InvalidOperationException("没有可用的本地端口。");
        }
        int Launch(Reply z, int relayPort, CancellationToken cancel)
        {

            int port=HttpPort=Pick(Prefs.LocalPort);
            SocksPort=Pick(0,port);
            probe=Pick(0,port,SocksPort);
            var config=Routes.Config(z,Prefs,port,SocksPort,probe,relayPort,ShareTargets,Me.upload_mbps,Me.download_mbps);
#if SITS_TEST
            if(relayPort==0 && TestUdpSink>0){
                var fake=new Reply{address="127.0.0.1",port=TestUdpSink,sni=z.sni,auth=z.auth};
                config=Routes.Config(fake,Prefs,port,SocksPort,probe);
            }
#endif
            var bin=AppDomain.CurrentDomain.BaseDirectory;
            var exe=Path.Combine(bin,"xray.exe");
            if(!File.Exists(exe))throw new InvalidOperationException("缺少连接组件，请重新安装 sitsike。");
            using(var sha=SHA256.Create())using(var f=File.OpenRead(exe))
                if(BitConverter.ToString(sha.ComputeHash(f)).Replace("-","").ToLowerInvariant()!="1ca7a2cf61ba2c5d20b21a80d405b57933939751081cb289f07bd8ddf7cc3185")
                  throw new InvalidOperationException("Xray 文件与安装包不匹配，请重新安装。");
            var p=new Process{StartInfo=new ProcessStartInfo(exe,"run -format json -c stdin:"){
                CreateNoWindow=true,UseShellExecute=false,WorkingDirectory=bin,
                RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true}};
            p.StartInfo.EnvironmentVariables["XRAY_LOCATION_ASSET"]=bin;
            lock(gate)
            {
                cancel.ThrowIfCancellationRequested();
                coreJob=Tun.Native.Create();
                p.Start();core=p;
                if(relay!=null)relay.BindCore(p.Id);
                if(!Tun.Native.AssignProcessToJobObject(coreJob,p.Handle))
                   throw new InvalidOperationException("Windows 无法启动连接组件的退出保护。");
                p.Exited+=delegate{
                    lock(gate)
                    {
                        if(core!=p)return;
                        if(relay!=null){relay.Dispose();relay=null;}
                        try{if(tun!=null)tun.Dispose();}catch{}
                        tun=null;
                        try{proxy.Restore();}catch{RestoreFailed=true;}
                        if(coreJob!=null)coreJob.Dispose();coreJob=null;
                        core=null;
                        p.Dispose();
                    }
                };
                p.EnableRaisingEvents=true;
                if(ShareTargets)p.OutputDataReceived+=OnTarget;
                p.BeginErrorReadLine();p.BeginOutputReadLine();
                var configBytes=Encoding.UTF8.GetBytes(new JavaScriptSerializer{MaxJsonLength=1024*1024}.Serialize(config));
                p.StandardInput.BaseStream.Write(configBytes,0,configBytes.Length);
                p.StandardInput.BaseStream.Flush();
                p.StandardInput.Close();
            }
            for(int i=0;i<80 && Connected;++i)
            {
                cancel.ThrowIfCancellationRequested();
                try{using(var t=new TcpClient("127.0.0.1",port))using(var v=new TcpClient("127.0.0.1",probe))return port;}
                catch(SocketException){Thread.Sleep(60);}
            }
            throw new InvalidOperationException("连接组件启动失败，请确认安装完整。");
        }
        static async Task<bool> Observe(int port,bool second,CancellationToken stop,string expected)
        {
            using(var h=new HttpClient(new HttpClientHandler{UseProxy=true,Proxy=new WebProxy("http://127.0.0.1:"+port),AllowAutoRedirect=false,UseCookies=false}))
            {
                h.MaxResponseContentBufferSize=16384;
                h.DefaultRequestHeaders.UserAgent.ParseAdd("sitsike/2.3");
                try
                {
                    if(second)await Task.Delay(1200,stop);
                    using(var r=await h.GetAsync(second?"https://api.ipify.org/":"https://www.cloudflare.com/cdn-cgi/trace",stop))
                    {
                        if(!r.IsSuccessStatusCode)return false;
                        string text=await r.Content.ReadAsStringAsync();
                        return second ? text.Trim()==expected :
                            ("\n"+text.Replace("\r","")+"\n").Contains("\nip="+expected+"\n");
                    }
                }
                catch(HttpRequestException){}
                catch(OperationCanceledException){}
                return false;
            }
        }
        internal static async Task<bool> VerifyExit(int port, int seconds=10, CancellationToken stop=default(CancellationToken),string expected=null){
            if(expected==null)expected=Deployment.ExitIPv4;
            using(var time=CancellationTokenSource.CreateLinkedTokenSource(stop)){
                time.CancelAfter(TimeSpan.FromSeconds(seconds));
                var a=Observe(port,false,time.Token,expected);
                var b=Observe(port,true,time.Token,expected);
                var first=await Task.WhenAny(a,b);
                bool ok=await first;
                if(ok)time.Cancel();
                bool other=await (first==a?b:a);
                stop.ThrowIfCancellationRequested();
                return ok||other;
            }
        }
        void Stage(string s){if(ConnectionStage!=null)ConnectionStage(s);}
        internal async Task<int> OpenTunnel()
        {
            if(Connected)throw new InvalidOperationException("当前已连接。");
            using(var attempt=new CancellationTokenSource()){
              lock(gate)connecting=attempt;
              try{return await Establish(attempt.Token);}
              finally{lock(gate)connecting=null;}
            }
        }
        async Task<int> Establish(CancellationToken cancel){
            if(!TermsAccepted)throw new InvalidOperationException("请先阅读并同意服务与隐私条款。");
            var z=await Send("connect",new{client_version="2.3.0",terms=TermsVersion,share_targets=localConsent??false},true);
            Exception failure;
            try
            {
                if(z.account==null || !Deployment.AcceptNode(z.account.server_id,z.sni,z.address,z.port)
                    || String.IsNullOrEmpty(z.auth) || !System.Text.RegularExpressions.Regex.IsMatch(z.auth,@"\A[A-Za-z0-9_-]{43}\z"))
                    throw new InvalidOperationException("分配的线路参数无效，请联系管理员。");
                Me=z.account;
                Me.share_targets=Me.share_targets && localConsent==true;
                currentAddress=z.address;
                var expected=Me.server_id>1 ? currentAddress : Deployment.ExitIPv4;
                bool limited=Me.download_mbps>0 || Me.upload_mbps>0;
                if(!Prefs.TcpOnly && !limited){
                    Stage("验证 UDP…");
                    int primary=await Task.Run(()=>Launch(z,0,cancel));
                    if(await VerifyExit(probe,7,cancel,expected) && Connected){
                        lastGood=DateTime.UtcNow;
                        return primary;
                    }
                    if(!Connected)throw new InvalidOperationException("连接内核已退出，请检查安装文件或安全软件。");
                    // No system proxy or TUN is active until the chosen transport passes verification.
                    Shutdown();
                }
                cancel.ThrowIfCancellationRequested();
                Stage(limited?"连接限速线路…":Prefs.TcpOnly?"连接 TCP…":"正在切换 TCP…");
                try{
                    var channel=await TcpRelay.Open(z.auth,cancel,z.sni);
                    lock(gate){
                        if(cancel.IsCancellationRequested){channel.Dispose();cancel.ThrowIfCancellationRequested();}
                        relay=channel;
                    }
                }catch(TimeoutException){
                    cancel.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("TCP 备用线路连接超时，请检查网络或稍后重试。");
                }catch(Exception){
                    cancel.ThrowIfCancellationRequested();
                    throw new InvalidOperationException((Prefs.TcpOnly||limited?"":"UDP 未通过验证。")+"TCP 握手失败，请检查网络是否允许 "+z.sni+" 的 HTTPS "+Deployment.HttpsPort+" 和 WebSocket。");
                }
                Stage("验证 TCP…");
                var link=relay;
                int port=await Task.Run(()=>Launch(z,link.Port,cancel));
                if(!await VerifyExit(probe,14,cancel,expected) || !Connected || !link.Running)
                    throw new InvalidOperationException("TCP 通道已建立，但未确认指定出口。请检查电脑时间、证书和网络后重试。");
                lastGood=DateTime.UtcNow;
                return port;
            }
            catch(Exception ex){failure=ex;}
            try{await Disconnect();}catch{if(RestoreFailed)throw;}
            throw failure;
        }
        internal async Task Connect()
        {
            const string conflict="已有系统代理，已保留原设置。可选择本地代理为指定应用连接。";
            Prefs.Validate();
            if(Prefs.Access!="local" && Existing)throw new InvalidOperationException(conflict);
            if(Prefs.Access=="tun" && !Tun.IsAdministrator)throw new InvalidOperationException("TUN 需要管理员权限。请从托盘退出，再以管理员身份运行 sitsike。");
            int port=await OpenTunnel();
            Exception failure;
            try
            {
                lock(gate)
                {
                    if(!Connected)throw new InvalidOperationException("线路已断开，请重试。");
                    if(Prefs.Access!="local" && Existing)throw new InvalidOperationException(conflict);
                    if(Prefs.Access=="system")proxy.Enable(port,Prefs.BypassLan,Prefs.Mode=="global");
                    if(Prefs.Access=="tun")tun=new Tun();
                }
                if(Prefs.Access=="tun")await tun.Start(SocksPort,currentAddress,Prefs.BypassLan,Prefs.Mode=="smart");
                if(!Healthy())throw new InvalidOperationException("连接已中断，请重试。");
                return;
            }
            catch(Exception ex){failure=ex;}
            try{await Disconnect();}catch{if(RestoreFailed)throw;}
            throw failure;
        }
        internal void Shutdown()
        {
            Process p;
            TcpRelay closed;
            lock(gate){p=core;core=null;closed=relay;relay=null;shared.Clear();}
            try{
                if(closed!=null)closed.Dispose();
                try{if(tun!=null)tun.Dispose();}
                finally{tun=null;HttpPort=SocksPort=probe=0;proxy.Restore();RestoreFailed=false;}
            }
            catch{RestoreFailed=true;throw;}
            finally
            {
                if(coreJob!=null)coreJob.Dispose();coreJob=null;
                if(p!=null)using(p)
                {
                    try{if(!p.HasExited){p.Kill();p.WaitForExit(2000);}}
                    catch(InvalidOperationException){}
                }
            }
        }
        internal async Task Disconnect()
        {
            if(Connected && ShareTargets)await FlushTargets();
            Shutdown();
            if(Remembered)try{await Send("disconnect",new{},true);}
            catch{throw new InvalidOperationException("本地连接已关闭，未收到服务器确认。");}
        }
        internal async Task Logout()
        {
            try{Shutdown();if(Remembered)await Send("logout",new{},true);}
            finally{Forget();}
        }
    }
    internal static class Program
    {
        [STAThread]
        public static void Main()
        {
            bool first;
            using(var m=new Mutex(true,@"Local\sitsikeOpenDesktopSingle_v2",out first))
            using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\sitsikeOpenRestore_v2"))
            {
                if(!first){wake.Set();return;}
                Session session=null;
                try
                {
                    var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                    session=new Session();
                    var win=new Shell(session);
                    var handle=ThreadPool.RegisterWaitForSingleObject(wake,delegate(object sender,bool timeout){
                        if(!app.Dispatcher.HasShutdownStarted)app.Dispatcher.BeginInvoke(new Action(win.Reveal));
                    },null,-1,false);
                    app.SessionEnding+=delegate{win.Cleanup();};
                    try{app.Run(win);}finally{handle.Unregister(null);win.Cleanup();}
                }
                catch{MessageBox.Show("sitsike 未能正常运行，请检查系统代理设置及安装文件。","sitsike");}
                finally{if(session!=null)try{session.Shutdown();}catch{} m.ReleaseMutex();}
            }
        }
    }
}
