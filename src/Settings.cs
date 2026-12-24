using System;using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using Microsoft.Win32;
using Forms=System.Windows.Forms;
namespace PcLink{
 internal sealed partial class Shell{
  Preferences Draft(){
    var p=api.Prefs;if(draft==null)draft=new Preferences{Access=p.Access,Mode=p.Mode,LocalPort=p.LocalPort,
     TcpOnly=p.TcpOnly,Proxy=p.Proxy,Direct=p.Direct,BypassLan=p.BypassLan,DefaultProxy=p.DefaultProxy};
    return draft;
  }
  void Rebuild(Grid panel,int n){
   panel.Children.Clear();if(n==1)AccessPage(panel);else RulePage(panel);
  }
  Button Option(string title,string caption,string symbol,bool selected,double w){
   var icon=Icon(symbol,18,selected?Blue:Gray);
   var tag=Icon(selected?"\uE73E":"\uECCA",15,selected?Teal:Dim);
   var header=Split(Row(icon,Sp(T(title,15,selected?Ink:Gray,true),10)),tag);header.Width=w;
   var v=Col(header,Sp(T(caption,12,Gray),0,9));v.Width=w;
   var b=Btn(v,88,selected?Select:Surface,Ink,14,title);
   b.IsEnabled=!api.Connected;
   return b;
  }
  Grid Choices(Grid parent,bool access){
   var p=Draft();var grid=new Grid();var choices=access?channels:modes;
   var notes=access?new[]{"使用 Windows 代理设置","仅为指定应用提供端口","接管更多 TCP / UDP 流量"}:new[]{"接入的外网流量都走代理","国内直连，其他走代理","自己指定直连和代理名单"};
   var glyphs=access?new[]{"\uE968","\uE774","\uE839"}:new[]{"\uE774","\uE945","\uE90F"};
   for(int i=0;i<3;i++){
    int j=i;grid.ColumnDefinitions.Add(new ColumnDefinition());
    var b=Option((access?channelnames:modenames)[i],notes[i],glyphs[i],choices[i]==(access?p.Access:p.Mode),180);
    b.Margin=M(i==0?0:5,0,i==2?0:5);Grid.SetColumn(b,i);grid.Children.Add(b);
    b.Click+=delegate{if(access)p.Access=choices[j];else p.Mode=choices[j];Rebuild(parent,access?1:2);};
   }
   return grid;
  }
  Button Switcher(bool current,Action<bool> set,string title){
   var k=Dot("#FFFFFF",16);k.HorizontalAlignment=current?HorizontalAlignment.Right:HorizontalAlignment.Left;
   var rail=Box(k,current?"#397BFA":"#394961",13,4,null);rail.Width=43;rail.Height=24;
   var sw=Btn(rail,32,"Transparent",Ink,11,title);sw.Padding=new Thickness(2);
   AutomationProperties.SetItemStatus(sw,current?"开启":"关闭");
   sw.Click+=delegate{
     try{set(!current);current=!current;k.HorizontalAlignment=current?HorizontalAlignment.Right:HorizontalAlignment.Left;
         rail.Background=B(current?"#397BFA":"#394961");AutomationProperties.SetItemStatus(sw,current?"开启":"关闭");}
     catch(Exception ex){Notify(ex.Message,true);}
   };
   return sw;
  }
  Grid Item(string name,string hint,FrameworkElement ctrl){
    var g=Split(Col(T(name,14,Ink,true),Sp(T(hint,12,Gray),0,5)),ctrl,false,12);g.VerticalAlignment=VerticalAlignment.Center;return g;
  }
  void SaveBar(Grid container,Action update){
   bool active=api.Connected;
   var save=Btn("保存设置",40,"#396FF6");save.Width=116;save.IsEnabled=!active;
   save.Click+=delegate{
    try{
     update();api.Apply(Draft());draft=null;api.NeedsRepair=false;Render();Notify("设置已保存，下次连接时生效。");
    }catch(Exception ex){Notify(ex.Message,true);}
   };
   var note=T(active?"连接期间仅可查看，断开后可修改。":"保存后将在下次连接时生效。",13,Gray);
   var g=Split(note,save);g.VerticalAlignment=VerticalAlignment.Bottom;container.Children.Add(g);
  }
  void AccessPage(Grid panel){
   var p=Draft();var col=Col(Choices(panel,true));panel.Children.Add(col);
   bool active=api.Connected;
   string detail=p.Access=="local"?"保留当前系统代理。连接后，在概览页复制 HTTP 或 SOCKS5 地址，填入指定应用。":
        p.Access=="system"?"仅接管遵循系统代理的应用。检测到其他系统代理或 PAC 时会保留现有配置。":
        "需要以管理员身份运行。开启前请确认没有其他代理或 VPN。TUN 通过虚拟网卡接管 TCP 和 UDP。";
   var d=T(detail,13,"#BFD9FF");d.LineHeight=23;
   var noticePanel=Box(d,"#142A4D",13,16,"#274571");noticePanel.MinHeight=72;col.Children.Add(Sp(noticePanel,0,16,0,16));
   var port=new TextBox{Text=p.LocalPort.ToString(),MaxLength=5,IsEnabled=!active};
   port.TextChanged+=delegate{int value;if(Int32.TryParse(port.Text.Trim(),out value))p.LocalPort=value;};
   var field=Input(port,"本地 HTTP 端口",38);field.Width=108;
   var lan=Switcher(p.BypassLan,v=>p.BypassLan=v,"局域网直连");lan.IsEnabled=!active;
   var tcp=Switcher(p.TcpOnly,v=>p.TcpOnly=v,"仅用 TCP 备用线路");tcp.IsEnabled=!active;
   var card=Box(Col(Item("仅用 TCP 备用线路","默认先试 UDP，失败后自动转 TCP。网络限制 UDP 时可直接开启。",tcp),Sp(Rule(),0,13,0,13),
     Item("HTTP 端口","填写 0 自动分配，或指定 1024 至 65535 之间的可用端口。",field),Sp(Rule(),0,13,0,13),
     Item("局域网直连","优先直连私有地址。系统中已有的代理例外将保留。",lan)),Surface,15,19);
   col.Children.Add(card);
   var sub=T("SOCKS5 端口自动分配。两个端口只监听本机回环地址。",13,Gray);col.Children.Add(Sp(sub,2,16));
   if(p.Access=="tun"&&!Tun.IsAdministrator)col.Children.Add(Sp(T("当前为普通权限。请先从托盘退出，再以管理员身份启动。",13,Warn),2,10));
   SaveBar(panel,delegate{int n;if(!Int32.TryParse(port.Text.Trim(),out n))throw new Exception("请输入有效端口。");p.LocalPort=n;});
  }
  void RulePage(Grid panel){
   var p=Draft();var col=Col(Choices(panel,false));panel.Children.Add(col);
   bool active=api.Connected;
   if(p.Mode=="custom"){
    var direct=ListInput(p.Direct,"直连名单");var proxy=ListInput(p.Proxy,"代理名单");
    direct.IsReadOnly=proxy.IsReadOnly=active;
    direct.TextChanged+=delegate{p.Direct=direct.Text;};proxy.TextChanged+=delegate{p.Proxy=proxy.Text;};
    var a=Col(Sp(T("直连名单",14,Teal,true),0,0,0,7),Input(direct,"直连名单",107));
    var b=Col(Sp(T("代理名单",14,Blue,true),0,0,0,7),Input(proxy,"代理名单",107));
    col.Children.Add(Sp(Split(a,b,true,14),0,15));
    col.Children.Add(Sp(T("每行一条，可填域名、IP 或 CIDR。域名包含子域名，例如 example.com、10.1.0.0/16。",12,Gray),0,7,0,12));
    var sw=Switcher(p.DefaultProxy,v=>p.DefaultProxy=v,"未命中时走代理");sw.IsEnabled=!active;
    col.Children.Add(Split(T("未命中名单的流量走代理，关闭后默认直连。",13,Gray),sw));
   }else{
    string title=p.Mode=="smart"?"智能分流的匹配顺序":"全局代理的适用范围";
    var items=p.Mode=="smart"?
     new[]{p.BypassLan?"局域网目标优先直连。":"局域网直连已关闭。","命中内置中国大陆域名或目标 IP 规则时直连。","其余目标使用代理线路，未收录域名按代理处理。"}:
     new[]{"仅处理已通过当前接入方式进入 sitsike 的流量。",p.BypassLan?"局域网例外优先，其他目标统一使用代理。":"所有接入目标统一交给代理。","系统代理不会自动接管忽略系统设置的应用。"};
    var a=Col(Sp(T(title,16,Ink,true),0,0,0,7));
    for(int i=0;i<items.Length;i++)a.Children.Add(Sp(Row(Box(T("  "+(i+1)+"  ",12,Blue,true),Select,9,3,null),Sp(T(items[i],13,Gray),12)),0,13));
    col.Children.Add(Sp(Box(a,Surface,14,21),0,20,0,7));
   }
   col.Children.Add(Sp(Rule(),0,18,0,16));
   var input=new TextBox{MaxLength=300};var test=Btn("检查匹配",40,"#223C65","#B9D7FF");test.Width=110;
   var result=T("仅检查规则，不会发起网络请求。",12,Dim);
   Action probe=delegate{
    try{result.Text=p.Explain(input.Text.Trim());result.Foreground=B(Teal);}
    catch(Exception ex){result.Text=ex.Message;result.Foreground=B(Warn);}
   };
   test.Click+=delegate{probe();};input.KeyDown+=delegate(object o,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;probe();}};
   col.Children.Add(Sp(T("规则预览   ·   输入域名或 IP",13,Gray),0,0,0,7));
   col.Children.Add(Split(Input(input,"检查域名或 IP",40),test,false,10));col.Children.Add(Sp(result,0,7));
   SaveBar(panel,delegate{});
  }
  static TextBox ListInput(string value,string title){
    var c=new TextBox{Text=value,AcceptsReturn=true,MaxLength=32768,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,TextWrapping=TextWrapping.Wrap};
    AutomationProperties.SetName(c,title);return c;
  }
  const string StartupKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
  string StartupCmd{get{return "\""+Forms.Application.ExecutablePath+"\" --tray";}}
  bool Startup{
    get{using(var k=Registry.CurrentUser.OpenSubKey(StartupKey,false)){return k!=null && Object.Equals(StartupCmd,k.GetValue("sitsike-oss"));}}
    set{
     using(var k=Registry.CurrentUser.CreateSubKey(StartupKey)){
      object other=k.GetValue("sitsike-oss");if(other!=null&&!Object.Equals(StartupCmd,other))throw new Exception("同名启动项已存在，未修改。");
      if(value)k.SetValue("sitsike-oss",StartupCmd);else k.DeleteValue("sitsike-oss",false);
     }
    }
  }
  void SettingsPage(Grid panel){
   var boot=Switcher(!preview&&Startup,v=>{if(!preview)Startup=v;},"登录 Windows 时启动");
   var close=Btn("退出程序",36,"#223554",Ink);close.Click+=delegate{Quit();};
   var logout=Btn("退出登录",36,"#422B3B","#FFB6B9");logout.Click+=async delegate{await Act("logout");};
   var instructions=Btn("打开说明",36,"#223554",Blue);
   instructions.Click+=delegate{try{Process.Start(new ProcessStartInfo(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"使用说明.txt")){UseShellExecute=true});}catch{Notify("无法打开安装目录中的说明文件。",true);}};
   var block=Col(Item("登录 Windows 时启动","登录后常驻托盘，默认不自动连接。",boot),Sp(Rule(),0,14,0,14),
     Item("后台常驻","关闭或最小化窗口会收进托盘。双击托盘图标重新打开。",close));
   var desc=Col(Item("当前账号",api.Me.username+"    ·    "+(api.Me.status=="active"?"已开通":Status(api.Me.status)),logout),
    Sp(Rule(),0,14,0,14),Item("sitsike   "+LocalVersion+"  ·  开源版","Windows x64    ·    Hysteria 2    ·    UDP / TCP",instructions),
    Sp(Rule(),0,14,0,14),UpdateRow());
   var c=Col(Sp(T("启动与后台",14,Gray,true),0,0,0,10),Box(block,Surface,15,20),
    Sp(T("账号与版本",14,Gray,true),0,19,0,10),Box(desc,Surface,15,20),
    Sp(T("退出程序会先断开连接。仅当代理设置仍属于本程序时，才会还原原有设置。",12,Dim),2,14));
   panel.Children.Add(c);
  }
 }
}
