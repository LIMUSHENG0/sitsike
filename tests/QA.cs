using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.IO;
using System.Reflection;
using System.Globalization;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Linq;
namespace PcLink{
 internal static class QATest{
  [STAThread] public static int Main(string[] args){
   var dir=Path.GetFullPath("tests/state-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
   var s=new Session(dir);
   try{
    if(args.Length>0 && args[0]=="tray"){
     var ui=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
     var shell=new Shell(s);int result=1;
     string who=Console.ReadLine(),password=Console.ReadLine();
     shell.Loaded+=async delegate{
      try{
       await s.Login(who,password,false);
       s.Apply(new Preferences{Mode="smart",Access="local",TcpOnly=args.Contains("tcp")});
       await s.Connect();
       if(args.Contains("tcp") && !s.OnTcp)throw new Exception("TCP not selected");
       Console.WriteLine("tray transport "+(s.OnTcp?"tcp":"udp"));
       var tShell=typeof(Shell);
       var hidden=BindingFlags.Instance|BindingFlags.NonPublic;
       tShell.GetMethod("Go",hidden).Invoke(shell,new object[]{0});
       await Task.Delay(300);
       shell.Close();
       Console.WriteLine("tray after close "+shell.Resides+" tunnel "+s.Healthy());
       if(!shell.Resides||!s.Healthy())throw new Exception("park");
       int p=s.HttpPort;
       var channel=(TcpRelay)typeof(Session).GetField("relay",hidden).GetValue(s);
       Action report=delegate{if(channel!=null)Console.WriteLine("relay "+channel.Running+" sent "+channel.sent+" received "+channel.received+" changed "+channel.changed);};
       report();
       for(int i=0;i<4;i++){await Task.Delay(8500);report();}
       bool ok=await Session.VerifyExit(p,15);
       report();
       Console.WriteLine("background verified after heartbeat "+ok+" tray "+shell.Resides);
       if(!ok||!s.Healthy()||!shell.Resides)throw new Exception("background");
       shell.Reveal();
       if(!shell.IsVisible)throw new Exception("reveal");
       shell.WindowState=WindowState.Minimized;
       await Task.Delay(500);
       Console.WriteLine("tray after minimize "+shell.Resides);
       if(!shell.Resides)throw new Exception("minimize");
       await s.Disconnect();
       await s.Logout();
       result=0;
      }catch(Exception problem){Console.WriteLine("ERROR "+problem.GetBaseException().Message);}
      finally{shell.Quit();}
     };
     ui.Run(shell);Console.WriteLine("exit "+(!s.Connected));return result;
    }
    if(args.Length>0 && args[0]=="fallback"){
       s.Login(Console.ReadLine(),Console.ReadLine(),false).GetAwaiter().GetResult();
       using(var sink=new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,0))){
         s.ConnectionStage=delegate(string text){Console.WriteLine("stage "+(text.Contains("UDP")?"udp":"tcp"));};
         try{
           foreach(string run in new[]{"auto","forced","primary"}){
             s.TestUdpSink=run=="auto"?((System.Net.IPEndPoint)sink.Client.LocalEndPoint).Port:0;
             s.Apply(new Preferences{Mode=run=="forced"?"global":"smart",Access="local",TcpOnly=run=="forced"});
             var timer=Stopwatch.StartNew();
             s.Connect().GetAwaiter().GetResult();
             if(run=="auto" && (sink.Available<=0 || !s.OnTcp))throw new Exception("no UDP failure observed");
             if(run=="forced" && !s.OnTcp)throw new Exception("not TCP");
             Console.WriteLine("ready "+run+" "+(s.OnTcp?"tcp":"udp")+" "+s.HttpPort+" "+s.SocksPort+" "+timer.ElapsedMilliseconds);
             if(Console.ReadLine()!="ok")return 3;
             s.Refresh().GetAwaiter().GetResult();if(!s.Healthy())return 8;
             s.Disconnect().GetAwaiter().GetResult();
             if(s.Connected||s.OnTcp)throw new Exception("disconnect");
             Console.WriteLine("closed "+run);
           }
         }finally{s.Logout().GetAwaiter().GetResult();}
       }
       return 0;
    }
    if(args.Length>0 && args[0]=="live"){
       string u=Console.ReadLine(),pw=Console.ReadLine();
       s.Login(u,pw,false).GetAwaiter().GetResult();
       if(s.Me.status!="active")return 4;
       Console.WriteLine("active");
       foreach(string mode in new[]{"smart","global","custom"}){
         s.Apply(new Preferences{Mode=mode,Access="local",Proxy="www.cloudflare.com",Direct="example.org",DefaultProxy=false});
         s.Connect().GetAwaiter().GetResult();
         Console.WriteLine(mode+" connected "+s.HttpPort+" "+s.SocksPort+" "+s.Healthy());
         if(Console.ReadLine()!="ok")return 3;
         s.Refresh().GetAwaiter().GetResult();if(!s.Healthy())return 8;
         s.Disconnect().GetAwaiter().GetResult();
         Console.WriteLine("disconnected "+!s.Connected);
       }
       s.Logout().GetAwaiter().GetResult();
       return 0;
    }
    var app=new Application();var win=new Shell(s,true);var flags=BindingFlags.NonPublic|BindingFlags.Instance;
    Action<string> frame=delegate(string n){
     var content=(FrameworkElement)win.Content;
     content.Measure(new Size(952,660));content.Arrange(new Rect(0,0,952,660));content.UpdateLayout();
     var rb=new RenderTargetBitmap(952,660,96,96,PixelFormats.Pbgra32);rb.Render(content);
     var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(rb));
     using(var f=File.Create("tests/"+n+".png"))png.Save(f);
     Console.WriteLine("render "+n);
    };
    frame("login");var t=typeof(Shell);
    t.GetMethod("Switch",flags).Invoke(win,new object[]{true});frame("register");
    var a=new Account{username="demo-user",enabled=true,status="active",quota_bytes=100000000000L,used_bytes=35620000000L,expires_at=(long)(DateTime.UtcNow.AddDays(28)-new DateTime(1970,1,1)).TotalSeconds};
    typeof(Session).GetProperty("Me",flags).SetValue(s,a,null);
    Action<int> nav=n=>t.GetMethod("Go",flags).Invoke(win,new object[]{n});
    nav(0);frame("overview");nav(1);frame("proxy");nav(2);frame("smart");
    s.Apply(new Preferences{Access="local",Mode="custom",Direct="example.cn\r\n192.168.0.0/16",Proxy="example.org\r\nexample.com"});
    nav(2);frame("rules");nav(3);frame("preferences");
    var overlay=new Grid{Background=new SolidColorBrush(Color.FromArgb(175,6,12,25))};
    var host=(Grid)t.GetField("host",flags).GetValue(win);
    t.GetField("updateOverlay",flags).SetValue(win,overlay);
    host.Children.Add(overlay);
    t.GetField("offered",flags).SetValue(win,new UpdateInfo("2.2.3","演示更新\n优化网络连接体验，改善后台下载提示。","",38333215L,new byte[]{0}));
    t.GetMethod("RefreshUpdateUI",flags).Invoke(win,null);frame("update-preview");
    t.GetField("downloading",flags).SetValue(win,true);t.GetField("downloadPercent",flags).SetValue(win,56);
    t.GetField("updateOperation",flags).SetValue(win,new System.Threading.CancellationTokenSource());
    t.GetMethod("RefreshUpdateUI",flags).Invoke(win,null);frame("update-progress");
    t.GetField("updateOperation",flags).SetValue(win,null);
    t.GetField("downloading",flags).SetValue(win,false);t.GetField("offered",flags).SetValue(win,null);
    host.Children.Remove(overlay);t.GetField("updateOverlay",flags).SetValue(win,null);
    nav(0);frame("return");
    a.status="pending";a.enabled=false;nav(0);frame("pending");
    typeof(Session).GetProperty("Me",flags).SetValue(s,null,null);nav(0);frame("logout");
    return 0;
   }catch(Exception ex){Console.WriteLine(ex.GetBaseException().GetType().Name+" "+ex.GetBaseException().Message+" "+ex.GetBaseException().StackTrace.Substring(0,Math.Min(550,ex.GetBaseException().StackTrace.Length)));return 2;}
   finally{s.Shutdown();string prefs=Path.Combine(dir,"routing.json");if(File.Exists(prefs))File.Delete(prefs);if(Directory.GetFiles(dir).Length==0)Directory.Delete(dir);}
  }
 }
}
