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
   panel.Children.Clear();
   if(n==1)AccessPage(panel);else RulePage(panel);
   if(panel.Children.Count!=0)AnimatePage((FrameworkElement)panel.Children[0]);
  }
  Button Option(string title,string caption,string symbol,bool selected,string tone){
   var icon=IconTile(symbol,selected?White:tone,selected?tone:tone==Blue?Select:"#F1EDFF",34);
   var tag=Icon(selected?"\uE73E":"\uECCA",15,selected?tone:"#A2AFCA");
   var header=Split(Row(icon,Sp(T(title,15,selected?tone:Ink,true),10)),tag);
   var v=Col(header,Sp(T(caption,12,Gray),1,10));v.Width=185;
   var b=Btn(v,101,selected?(tone==Blue?"#E2ECFF":"#EDE8FF"):Surface,Ink,16,title);
   b.IsEnabled=!api.Connected;
   AutomationProperties.SetItemStatus(b,selected?"已选":"未选");
   return b;
  }
  Grid Choices(Grid parent,bool access){
   var p=Draft();var grid=new Grid();var choices=access?channels:modes;
   var notes=access?new[]{"遵循 Windows 设置的应用","手动配置代理端口的应用","通过网卡接管 TCP 和 UDP"}:new[]{"接入的外网流量都走代理","国内直连，其他走代理","自行设置代理和直连名单"};
   var glyphs=access?new[]{"\uE968","\uE774","\uE839"}:new[]{"\uE774","\uE8B1","\uE90F"};
   for(int i=0;i<3;i++){
    int j=i;grid.ColumnDefinitions.Add(new ColumnDefinition());
    var b=Option((access?channelnames:modenames)[i],notes[i],glyphs[i],choices[i]==(access?p.Access:p.Mode),access?Blue:Violet);
    b.Margin=M(i==0?0:6,0,i==2?0:6);Grid.SetColumn(b,i);grid.Children.Add(b);
    b.Click+=delegate{
      if(access)p.Access=choices[j];
      else{
       p.Mode=choices[j];
       chooseScope=p.Mode=="global" && p.Access=="local";
      }
      Rebuild(parent,access?1:2);
    };
   }
   return grid;
  }
  Button Switcher(bool current,Action<bool> set,string title){
   var move=new TranslateTransform(current?19:0,0);
   var k=Dot(White,16);k.HorizontalAlignment=HorizontalAlignment.Left;k.RenderTransform=move;
   var rail=Box(k,current?Blue:"#ACBBD1",13,4,null);rail.Width=43;rail.Height=24;
   var sw=Btn(rail,33,"Transparent",Ink,11,title);sw.Padding=new Thickness(2);
   AutomationProperties.SetItemStatus(sw,current?"开启":"关闭");
   sw.Click+=delegate{
    try{
     set(!current);current=!current;
     double pos=current?19:0;
     if(Motion&&!preview)move.BeginAnimation(TranslateTransform.XProperty,Ease(pos,190));
     else move.X=pos;
     rail.Background=B(current?Blue:"#ACBBD1");
     AutomationProperties.SetItemStatus(sw,current?"开启":"关闭");
    }catch(Exception ex){Notify(ex.Message,true);}
   };
   return sw;
  }
  static Grid Item(string name,string hint,FrameworkElement ctrl,string glyph=null){
   var text=Col(T(name,14,Ink,true),Sp(T(hint,12,Gray),0,4));
   var g=Split(text,ctrl,false,15);g.VerticalAlignment=VerticalAlignment.Center;
   if(glyph==null)return g;
   var withIcon=new Grid();
   var tile=IconTile(glyph,Blue,Pale,37);tile.HorizontalAlignment=HorizontalAlignment.Left;tile.VerticalAlignment=VerticalAlignment.Center;
   withIcon.Children.Add(tile);withIcon.Children.Add(Sp(g,51));return withIcon;
  }
  void SaveBar(Grid container,Action update){
   bool active=api.Connected;
   var save=Primary("保存设置",42);save.Width=126;save.IsEnabled=!active&&!chooseScope;
   save.Click+=delegate{
    try{
     if(chooseScope)throw new InvalidOperationException("请先选择全局代理的接入范围。");
     update();var choice=Draft();api.Apply(choice);
     draft=null;portDraft=null;api.NeedsRepair=false;Render();
     Notify(Channel(choice)+" · "+Mode(choice)+" 已保存，下次连接生效。");
    }catch(Exception ex){Notify(ex.Message,true);}
   };
   var note=T(active?"请断开后再修改":chooseScope?"请先选择接入范围":Channel(Draft())+"   /   "+Mode(Draft())+"   ·   下次连接生效",13,chooseScope?Warn:Gray);
   var g=Split(Row(Icon(active?"\uE72E":"\uE946",15,Dim),Sp(note,8)),save);
   g.VerticalAlignment=VerticalAlignment.Bottom;container.Children.Add(g);
  }
  void AccessPage(Grid panel){
   var p=Draft();var col=Col(Choices(panel,true));panel.Children.Add(col);
   bool active=api.Connected;
   bool needsAdmin=p.Access=="tun"&&!Tun.IsAdministrator;
   string detail=p.Access=="local"?"连接后在概览复制端口，填到指定应用。系统代理保持不变。":
        p.Access=="system"?"已有系统代理或 PAC 时会保留原设置。需要全机接管可选 TUN。":
        needsAdmin?"请从托盘退出，以管理员身份重新启动，再连接虚拟网卡。":
        "启用虚拟网卡会改变系统路由，连接前请关闭其他代理或 VPN。";
   var d=T(detail,13,needsAdmin?Warn:Gray);
   var noticePanel=Box(Row(Icon(needsAdmin?"\uE7BA":"\uE946",16,needsAdmin?Warn:Blue),Sp(d,11)),needsAdmin?"#FFF2E3":"#E9F0FF",13,16,null);
   col.Children.Add(Sp(noticePanel,0,16,0,16));
   var port=new TextBox{Text=portDraft??p.LocalPort.ToString(),MaxLength=5,IsEnabled=!active};
   port.TextChanged+=delegate{portDraft=port.Text;};
   var field=Input(port,"本地 HTTP 端口",38);field.Width=108;
   var lan=Switcher(p.BypassLan,v=>p.BypassLan=v,"局域网直连");lan.IsEnabled=!active;
   bool limited=Limited(api.Me);
   var tcp=Switcher(limited||p.TcpOnly,v=>p.TcpOnly=v,"仅用 TCP 线路");tcp.IsEnabled=!active&&!limited;
   var card=Box(Col(
    Item("仅用 TCP 线路",limited?"当前账号已限速，由服务器指定使用 TCP。":"默认优先使用 UDP，验证失败后自动切换。",tcp,"\uE968"),
    Sp(Rule(),51,16,0,16),
    Item("本地 HTTP 端口","填 0 自动分配，或指定 1024 至 65535 的可用端口。",field,"\uE774"),
    Sp(Rule(),51,16,0,16),
    Item("局域网直连","全局模式仅应用此选择，断开后恢复原代理例外。",lan,"\uE839")),Surface,17,21);
   col.Children.Add(card);
   col.Children.Add(Sp(T("HTTP 和 SOCKS5 仅监听本机。SOCKS5 端口自动分配。",12,Dim),2,16));
   SaveBar(panel,delegate{int n;if(!Int32.TryParse(port.Text.Trim(),out n))throw new Exception("请输入有效端口。");p.LocalPort=n;});
  }
  Button ScopeOption(Grid parent,string access,string label){
   var p=Draft();bool current=!chooseScope&&p.Access==access;
   var item=Btn(Row(Icon(current?"\uE73E":"\uECCA",14,current?White:Blue),Sp(T(label,13,current?White:Blue,true),8)),36,current?Blue:Select,Blue,10,label);
   item.IsEnabled=!api.Connected;
   item.Click+=delegate{p.Access=access;chooseScope=false;Rebuild(parent,2);};
   return item;
  }
  Grid FlowItem(string source,string dest,bool viaProxy){
   var color=viaProxy?Blue:Teal;
   var line=new Border{Height=1,Background=B(viaProxy?"#C4D9FF":"#B5E6DB")};
   var wire=new Grid();wire.Children.Add(line);
   var particle=Dot(color,5);particle.HorizontalAlignment=HorizontalAlignment.Left;
   wire.Children.Add(particle);
   var pos=new TranslateTransform(34,0);particle.RenderTransform=pos;
   Loop(particle,pos,TranslateTransform.XProperty,2,90,2.5);
   wire.Width=96;
   var head=Row(Dot(color,7),Sp(T(source,13,Ink),10));
   var tail=Row(wire,Icon("\uE76C",11,color),Sp(Chip(dest,color,viaProxy?Select:Mint),14));
   return Split(head,tail);
  }
  void RulePage(Grid panel){
   var p=Draft();var col=Col(Choices(panel,false));panel.Children.Add(col);
   bool active=api.Connected;
   if(p.Mode=="custom"){
    var direct=ListInput(p.Direct,"直连名单");var proxy=ListInput(p.Proxy,"代理名单");
    direct.IsReadOnly=proxy.IsReadOnly=active;
    direct.TextChanged+=delegate{p.Direct=direct.Text;};proxy.TextChanged+=delegate{p.Proxy=proxy.Text;};
    var a=Col(Sp(T("直连名单",14,Teal,true),0,0,0,7),Input(direct,"直连名单",104));
    var b=Col(Sp(T("代理名单",14,Blue,true),0,0,0,7),Input(proxy,"代理名单",104));
    col.Children.Add(Sp(Split(a,b,true,14),0,16));
    col.Children.Add(Sp(T("每行一个域名、IP 或 CIDR，包含子域名。示例   example.com   /   10.1.0.0/16",12,Gray),0,7,0,7));
    var sw=Switcher(p.DefaultProxy,v=>p.DefaultProxy=v,"未命中时走代理");sw.IsEnabled=!active;
    col.Children.Add(Split(T("未命中时走代理，关闭后默认直连",13,Gray),sw));
   }else if(p.Mode=="smart"){
    var routes=Col(Split(T("匹配顺序",15,Ink,true),Chip(Channel(p))),
     Sp(FlowItem("局域网地址",p.BypassLan?"直连":"继续匹配",false),0,11),
     Sp(FlowItem("命中中国大陆域名或 IP 规则","直连",false),0,10),
     Sp(FlowItem("其他目标","代理",true),0,10));
    var panelRoutes=Box(routes,Surface,17,20);panelRoutes.Height=196;
    col.Children.Add(Sp(panelRoutes,0,16));
   }else{
    var options=Row(ScopeOption(panel,"system","系统全局"),Sp(ScopeOption(panel,"local","仅本地端口"),8),
      Sp(ScopeOption(panel,"tun","TUN 全局"),8));
    string message=chooseScope?"当前仅提供本地端口。选择系统全局后，连接时会启用 Windows 代理。":
     p.Access=="system"?"连接时使用系统代理，仅覆盖遵循 Windows 设置的应用。已有代理不会被覆盖。":
     p.Access=="local"?"仅覆盖手动设置了本地端口的应用。Windows 系统代理保持不变。":
     "虚拟网卡接管 TCP 和 UDP，需以管理员身份启动。";
    var scope=Col(Split(T("接入范围",15,Ink,true),options),Sp(T(message,13,chooseScope?Warn:Gray),0,14),Sp(Rule(),0,15,0,13));
    if(p.BypassLan)scope.Children.Add(FlowItem("局域网地址","直连",false));
    scope.Children.Add(Sp(FlowItem(p.BypassLan?"其余接入流量":"全部接入流量","代理",true),0,9));
    var scopeBox=Box(scope,Surface,17,18);scopeBox.Height=204;
    col.Children.Add(Sp(scopeBox,0,16));
   }
   var input=new TextBox{MaxLength=300};var test=Btn("检查匹配",40,Select,Blue);test.Width=110;
   var result=Short("仅预览匹配结果，不会发起网络请求。",12,Dim,669,false);
   Action probe=delegate{
    try{result.Text=p.Explain(input.Text.Trim());result.Foreground=B(Teal);}
    catch(Exception ex){result.Text=ex.Message;result.Foreground=B(Warn);}
    result.ToolTip=result.Text;
   };
   test.Click+=delegate{probe();};input.KeyDown+=delegate(object o,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;probe();}};
   var previewBox=Col(T("规则预览   ·   输入域名或 IP",13,Gray,true),Sp(Split(Input(input,"检查域名或 IP",40),test,false,10),0,8),Sp(result,0,7));
   col.Children.Add(Sp(Box(previewBox,Surface,16,15),0,16));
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
   var close=Btn("退出程序",37,Select,Blue);close.Click+=delegate{Quit();};
   var logout=Btn("退出登录",37,"#FFF0EF","#BA3843");logout.Click+=async delegate{await Act("logout");};
   var instructions=Btn("使用说明",37,Select,Blue);
   instructions.Click+=delegate{try{Process.Start(new ProcessStartInfo(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"使用说明.txt")){UseShellExecute=true});}catch{Notify("无法打开安装目录中的说明文件。",true);}};
   var share=Switcher(api.ShareTargets,delegate(bool enabled){
    api.ShareTargets=enabled;
    Notify(enabled?"已启用目标日志，下次连接生效。":"已关闭目标日志，下次连接生效。");
   },"共享连接目标");
   share.IsEnabled=!api.Connected;
   var profile=Box(Split(
    Row(IconTile("\uE77B",Blue,Select,47),Sp(Col(Short(api.Me.username,17,Ink,300),Sp(T(api.Me.status=="active"?"已开通":Status(api.Me.status),12,api.Me.status=="active"?Teal:Warn),0,4)),15)),logout),Surface,17,18);
   var privateHint="目标域名和端口仅供最高管理员排障，保留 30 天，不含网址路径或正文。\n仅本次登录有效，退出后清除。"+(api.Connected?"请先断开再修改。":"下次连接生效。");
   var block=Col(
    Item("登录 Windows 时启动","自动常驻托盘，不自动连接。",boot,"\uE7E8"),Sp(Rule(),51,12,0,12),
    Item("后台常驻","关闭或最小化后可双击托盘图标恢复。",close,"\uE7F4"),Sp(Rule(),51,12,0,12),
    Item("共享连接目标",privateHint,share,"\uE72E"));
   var desc=Col(Item("sitsike   "+LocalVersion+"  ·  开源版","Windows x64    /    Hysteria 2",instructions,"\uE946"),
    Sp(Rule(),51,12,0,12),UpdateRow());
   var c=Col(profile,Sp(Box(block,Surface,17,20),0,14),Sp(Box(desc,Surface,17,20),0,14),
    Sp(T("退出时会先断开连接。如果系统代理已被其他应用接管，将保留其设置。",12,Dim),2,14));
   panel.Children.Add(c);
  }
 }
}
