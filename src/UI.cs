using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.ComponentModel;
using System.Linq;
using System.Globalization;
using System.IO;
using Forms=System.Windows.Forms;
using Microsoft.Win32;
namespace PcLink{
 internal sealed partial class Shell : Window{
  readonly Session api;
  readonly bool preview;
  readonly Grid host=new Grid{Width=952,Height=660,Background=B(Back)};
  readonly Grid content=new Grid{Margin=M(0,40)};
  readonly DispatcherTimer clock=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
  readonly Stopwatch watch=new Stopwatch();
  readonly Border banner=Box(null,"#22375A",10,11,"#405C84");
  readonly TextBlock notice=T("",13);
  readonly TextBox username=new TextBox{MaxLength=32};
  readonly PasswordBox password=new PasswordBox{MaxLength=128},confirm=new PasswordBox{MaxLength=128};
  readonly CheckBox remember=new CheckBox{Content="记住登录状态",Foreground=B(Gray),FontSize=13,VerticalContentAlignment=VerticalAlignment.Center};
  readonly TextBlock duration=Latin("00:00:00",16,Ink,true);
  TextBlock usage,expires,percent,remaining,summary;
  Border usedBar;
  Button submit,connectControl;
  Forms.NotifyIcon tray;
  Forms.ToolStripMenuItem trayPower;
  System.Drawing.Icon trayIcon;
  int page;
  bool register,busy,exiting,done,drawnOnline,hasNotified,pulsing;
  DateTime next,toastUntil,healthDue;
  string nextStartupNote;
  Preferences draft;
  static readonly string[] modes={"global","smart","custom"},modenames={"全局代理","智能分流","自定义"};
  static readonly string[] channels={"system","local","tun"},channelnames={"系统代理","本地代理","TUN 虚拟网卡"};
  static string Mode(Preferences p){return modenames[Array.IndexOf(modes,p.Mode)];}
  static string Channel(Preferences p){return channelnames[Array.IndexOf(channels,p.Access)];}
  internal Shell(Session session,bool design=false){
   api=session;preview=design;
   api.ConnectionStage=delegate(string s){
    if(!exiting && page==0 && connectControl!=null)connectControl.Content=T(s,14,Ink,true);
   };
   Title="sitsike OSS";WindowStartupLocation=WindowStartupLocation.CenterScreen;
   var work=SystemParameters.WorkArea;double scale=Math.Min(1,Math.Min((work.Width-14)/952,(work.Height-14)/660));
   Width=952*scale;Height=660*scale;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.CanMinimize;
   Background=B(Back);FontFamily=new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");Foreground=B(Ink);
   TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
   UseLayoutRounding=true;SnapsToDevicePixels=true;
   var chrome=new WindowChrome{CaptionHeight=0,CornerRadius=new CornerRadius(9),GlassFrameThickness=new Thickness(0),ResizeBorderThickness=new Thickness(0),UseAeroCaptionButtons=false};
   WindowChrome.SetWindowChrome(this,chrome);
   var root=new Viewbox{Stretch=Stretch.Uniform,Child=host};Content=root;
   host.Children.Add(content);
   var drag=new Grid{Height=40,VerticalAlignment=VerticalAlignment.Top,Background=Brushes.Transparent};
   var close=GlyphBtn("\uE8BB","关闭到托盘");var minimize=GlyphBtn("\uE921","最小化到托盘");
   close.Click+=delegate{Park();};minimize.Click+=delegate{Park();};
   var ctrls=Row(minimize,close);ctrls.HorizontalAlignment=HorizontalAlignment.Right;ctrls.Margin=M(0,0,7);
   drag.MouseLeftButtonDown+=delegate(object o,MouseButtonEventArgs e){if(e.OriginalSource==drag && e.ButtonState==MouseButtonState.Pressed)DragMove();};
   drag.Children.Add(ctrls);host.Children.Add(drag);
   banner.MaxWidth=670;banner.HorizontalAlignment=HorizontalAlignment.Center;banner.VerticalAlignment=VerticalAlignment.Bottom;banner.Margin=M(0,0,0,16);
   banner.Visibility=Visibility.Collapsed;banner.Child=notice;banner.MouseLeftButtonUp+=delegate{banner.Visibility=Visibility.Collapsed;};host.Children.Add(banner);
   Render();
   if(design)return;
   clock.Tick+=Tick;
   StateChanged+=delegate{if(WindowState==WindowState.Minimized)Park();};
   Closing+=delegate(object o,CancelEventArgs e){if(!exiting){e.Cancel=true;Park();}};
   Loaded+=async delegate{
    if(tray!=null)return;
    MakeTray();clock.Start();
    if(Environment.GetCommandLineArgs().Contains("--tray"))Park();
    if(api.Remembered)await Act("resume");
    else if(IsVisible)username.Focus();
    if(api.NeedsRepair)Notify("本地分流配置无法读取，已临时切换为本地代理。请检查设置。",true);
   };
  }
  void MakeTray(){
   trayIcon=System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath);
   var ctx=new Forms.ContextMenuStrip();
   ctx.Items.Add("打开 sitsike OSS",null,delegate{Reveal();});
   trayPower=new Forms.ToolStripMenuItem("连接");trayPower.Click+=delegate{_Power();};ctx.Items.Add(trayPower);
   ctx.Items.Add("分流设置",null,delegate{Reveal();if(!busy && api.Me!=null)Go(2);});
   ctx.Items.Add("检查更新",null,delegate{Dispatcher.BeginInvoke(new Action(OpenUpdates));});
   ctx.Items.Add(new Forms.ToolStripSeparator());ctx.Items.Add("退出 sitsike OSS",null,delegate{Quit();});
   tray=new Forms.NotifyIcon{Icon=trayIcon,Text="sitsike OSS",ContextMenuStrip=ctx,Visible=true};
   tray.DoubleClick+=delegate{Reveal();};
   tray.BalloonTipClicked+=delegate{
    if(updateBalloon)Dispatcher.BeginInvoke(new Action(OpenUpdates));
   };
   TrayStatus();
  }
  async void _Power(){if(busy||exiting||updateInstalling)return;if(api.Me==null||api.Me.status!="active"){Reveal();return;}await Act(api.Connected?"disconnect":"connect");}
  void TrayStatus(){
   if(tray==null)return;
   tray.Text="sitsike OSS  ·  "+(api.Me==null?"未登录":api.Connected?"已连接  /  "+Mode(api.Prefs):Status(api.Me.status));
   trayPower.Text=api.Me==null?"登录":api.Connected?"断开连接":api.Me.status=="active"?"连接":"查看账号";
   trayPower.Enabled=!busy&&!updateInstalling&&!exiting;
  }
  internal void Reveal(){
   if(exiting)return;
   if(!IsVisible)Show();WindowState=WindowState.Normal;Activate();Focus();
   if(nextStartupNote!=null){Notify(nextStartupNote,true);nextStartupNote=null;}
  }
  internal bool Resides{get{return !IsVisible && tray!=null && tray.Visible && clock.IsEnabled;}}
  void Park(){
   if(preview || exiting)return;
   if(tray==null){WindowState=WindowState.Normal;return;}
   Hide();
   if(!hasNotified){updateBalloon=false;tray.ShowBalloonTip(2300,"sitsike OSS","已在托盘运行。双击图标恢复窗口，右键菜单可退出。",Forms.ToolTipIcon.Info);hasNotified=true;}
  }
  internal void Cleanup(){
   if(done)return;done=true;clock.Stop();
   StopUpdates();
   if(tray!=null){tray.Visible=false;tray.ContextMenuStrip.Dispose();tray.Dispose();tray=null;}
   if(trayIcon!=null)trayIcon.Dispose();
   try{api.Shutdown();}catch{MessageBox.Show("未能确认代理已恢复，请检查 Windows 代理设置。","sitsike OSS");}
  }
  internal async void Quit(){
   if(exiting)return;exiting=true;
   if(tray!=null){tray.Text="sitsike OSS · 正在退出";trayPower.Enabled=false;}
   content.IsEnabled=false;clock.Stop();
   StopUpdates();
   api.CancelRequest();
   for(int i=0;i<40 && (busy||pulsing||updateOperation!=null);i++)await Task.Delay(100);
   if(api.Connected)try{
     var stop=api.Disconnect();
     if(await Task.WhenAny(stop,Task.Delay(2300))!=stop)api.CancelRequest();
     await stop;
   }catch{}
   Cleanup();Application.Current.Shutdown();
  }
  void Notify(string s,bool warning=false){
   if(!IsVisible&&!preview&&tray!=null){updateBalloon=false;if(warning)nextStartupNote=s;tray.ShowBalloonTip(3500,"sitsike OSS",s,warning?Forms.ToolTipIcon.Warning:Forms.ToolTipIcon.Info);return;}
   notice.Text=s;notice.Foreground=B(warning?"#FFE0BF":Ink);
   banner.Background=B(warning?"#432D2C":"#22375A");banner.BorderBrush=B(warning?"#815242":"#405C84");
   banner.Visibility=Visibility.Visible;toastUntil=DateTime.UtcNow.AddSeconds(warning?8:3);AnimatePage(banner);
  }
  void Go(int tab){if(busy || exiting || updateInstalling)return;page=tab;draft=null;Render();}
  void Render(){
   content.Children.Clear();banner.Visibility=Visibility.Collapsed;
   drawnOnline=api.Connected;
   if(api.Me==null)LoginScreen();
   else{
    var side=new Grid{Background=B(Side),Width=202,HorizontalAlignment=HorizontalAlignment.Left,Margin=M(0,-40)};
    var nav=Col(Sp(Brand(),12,0,0,41));nav.Margin=M(14,30,14,0);
    var labels=new[]{"连接概览","代理方式","分流设置","偏好设置"};
    var glyphs=new[]{"\uE80F","\uE968","\uE8B1","\uE713"};
    for(int i=0;i<4;i++){
     int j=i;string c=page==i?"#99C7FF":Gray;
     var bt=Btn(Row(Sp(Icon(glyphs[i],18,c),4,0,14),T(labels[i],14,c,true)),46,page==i?Select:"Transparent",Ink,10,labels[i]);
     bt.HorizontalContentAlignment=HorizontalAlignment.Left;bt.Click+=delegate{Go(j);};
     nav.Children.Add(Sp(bt,0,0,0,7));
    }
    side.Children.Add(nav);
    var a=api.Me;var avatar=Box(Latin(a.username.Substring(0,1).ToUpperInvariant(),18,Blue,true),"#203960",20,0,null);
    avatar.Width=avatar.Height=40;avatar.Child.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
    var name=T(a.username,14,Ink,true);name.MaxWidth=100;name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;name.ToolTip=a.username;
    var profile=Row(avatar,Sp(Col(name,Sp(T(a.status=="active"?"已开通":Status(a.status),12,a.status=="active"?Teal:Warn),0,3)),10));
    var account=Btn(profile,58,"Transparent",Ink,10,"账号与偏好设置");account.HorizontalContentAlignment=HorizontalAlignment.Left;account.Padding=M(6,0,6);account.Click+=delegate{Go(3);};
    var foot=Col(Sp(Rule(),0,0,0,12),account);foot.VerticalAlignment=VerticalAlignment.Bottom;foot.Margin=M(16,0,16,19);
    side.Children.Add(foot);content.Children.Add(side);
    var pane=new Grid{Width=686,Height=590,Margin=M(230,0,0,0),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top};
    content.Children.Add(pane);
    var title=T(labels[page],25,Ink,true);
    var refresh=Btn(Row(Icon("\uE72C",14,Blue),Sp(T("刷新状态",13,Gray),7)),34,"Transparent",Ink,9,"刷新状态");refresh.Click+=async delegate{await Act("refresh");};
    var head=Split(title,refresh);head.Height=40;head.VerticalAlignment=VerticalAlignment.Top;pane.Children.Add(head);
    var body=new Grid{Margin=M(0,58,0,0)};pane.Children.Add(body);
    if(page==0)Overview(body);else if(page==1)AccessPage(body);else if(page==2)RulePage(body);else SettingsPage(body);
    AnimatePage(body);
   }
   TrayStatus();
   RefreshUpdateUI();
  }
  void LoginScreen(){
   var art=new Grid{Width=452,Height=660,ClipToBounds=true,HorizontalAlignment=HorizontalAlignment.Left,Margin=M(0,-40)};
   art.Background=Grad("#151E42","#0A1229",55);
   Pin(art,Orbit(452,660,651,-100,186,true),0,0);
   Pin(art,Brand(),38,32);
   Pin(art,T("从这里，连接世界。",32,Ink,true),39,137);
   Pin(art,T("一条线路，按你的方式连接。",15,"#B2C9E9"),40,193);
   updateSummary=null;
   updateButton=Btn("检查更新",34,"#203960","#DCF0FF",9);
   updateButton.FontSize=13;
   updateButton.Click+=delegate{OpenUpdates();};
   Pin(art,Row(T("v"+LocalVersion+"  ·  开源版",13,"#D9E6FC",true),Sp(updateButton,14)),38,583);
   content.Children.Add(art);
   var rights=new Grid{Margin=M(452,0,0,30)};content.Children.Add(rights);
   var form=new StackPanel{Width=344,VerticalAlignment=VerticalAlignment.Center};rights.Children.Add(form);
   form.Children.Add(T(register?"创建账号":"欢迎回来",29,Ink,true));
   form.Children.Add(Sp(T(register?"注册后，由管理员开通使用权限。":"登录你的 sitsike 账号",14,Gray),0,7,0,25));
   var tabs=new Grid{Height=41};var tab=Btn("登录",35,register?"Transparent":Select,register?Gray:Ink);
   var tab2=Btn("注册",35,!register?"Transparent":Select,!register?Gray:Ink);
   tab.Click+=delegate{Switch(false);};tab2.Click+=delegate{Switch(true);};
   tabs.Children.Add(Sp(Split(tab,tab2,true,3),3,0,3));form.Children.Add(Box(tabs,"#131E34",11,0,null));
   foreach(Control ctl in new Control[]{username,password,confirm}){
    var old=ctl.Parent as Border;if(old!=null)old.Child=null;
   }
   var rem=remember.Parent as Panel;if(rem!=null)rem.Children.Remove(remember);
   form.Children.Add(Sp(T("账号",13,Gray),0,19,0,7));form.Children.Add(Input(username,"账号"));
   form.Children.Add(Sp(T(register?"密码   ·   10 至 128 个字符":"密码",13,Gray),0,16,0,7));form.Children.Add(Input(password,"密码"));
   if(register){form.Children.Add(Sp(T("确认密码",13,Gray),0,15,0,7));form.Children.Add(Input(confirm,"确认密码"));}
   if(!register)form.Children.Add(Sp(remember,0,18));
   submit=Btn(register?"注册并登录":"登录",48,"#3877F6");submit.Background=Grad("#397FF6","#5A61F4");submit.IsDefault=true;
   submit.Click+=async delegate{await Act(register?"register":"login");};
   form.Children.Add(Sp(submit,0,23));
   if(api.Remembered&&!register){
    var resume=Btn("重试恢复登录",30,"Transparent",Blue);resume.Click+=async delegate{await Act("resume");};form.Children.Add(resume);
   }
   var hint=T(register?"账号首位用字母或数字，可含点、下划线和短横线。":"已有账号可直接登录，无需重新注册。",12,Dim);
   hint.TextAlignment=TextAlignment.Center;form.Children.Add(Sp(hint,0,15));
   AnimatePage(form);
  }
  void Switch(bool mode){if(busy || register==mode)return;register=mode;password.Clear();confirm.Clear();Render();username.Focus();}
  static string Status(string s){
   switch(s){case "active":return "未连接";case "disabled":return "已停用";case "pending":return "待审核";case "expired":return "已到期";case "exhausted":return "流量已用完";default:return "请刷新账号";}
  }
  static string Amount(long value){
   if(value<=0)return "0 MB";if(value<1000000)return "<1 MB";
   return value>=1000000000?(value/1000000000d).ToString("0.##")+" GB":(value/1000000d).ToString("0.##")+" MB";
  }
  void UpdateAccount(){
   var a=api.Me;if(a==null||page!=0||usage==null)return;
   usage.Text=Amount(a.used_bytes);
   double f=a.quota_bytes>0?Math.Min(1,(double)a.used_bytes/a.quota_bytes):0;
   percent.Text=a.quota_bytes>0?f.ToString("P0",CultureInfo.InvariantCulture):"不限";
   remaining.Text=a.status=="pending"?"等待管理员分配":a.quota_bytes<=0?"不限流量":"共 "+Amount(a.quota_bytes)+"    ·    剩余 "+Amount(a.quota_bytes-a.used_bytes);
   if(Motion && !preview)usedBar.BeginAnimation(WidthProperty,Ease(f*291,550));else usedBar.Width=f*291;
   usedBar.Background=f>.9?B(Warn):(Brush)Grad("#4482FF",Teal);
   if(a.status=="pending"){expires.Text="待开通";summary.Text="请将账号名发给管理员。";}
   else if(a.expires_at>0 && a.expires_at<253402271999L){
    var end=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(a.expires_at);
    expires.Text=end.AddHours(8).ToString("yyyy.MM.dd");
    double days=(end-DateTime.UtcNow).TotalDays;
    summary.Text=end.AddHours(8).ToString("HH:mm")+"  北京时间   ·   "+(days<=0?"已到期":days<1?"不足一天":"剩余 "+Math.Floor(days)+" 天");
   }else{expires.Text="长期有效";summary.Text="未设置到期时间";}
  }
  void UpdateTime(){var n=watch.Elapsed;duration.Text=String.Format("{0:00}:{1:00}:{2:00}",(int)n.TotalHours,n.Minutes,n.Seconds);}
  void Overview(Grid pane){
   var a=api.Me;var o=api.Connected;
   var box=new Grid{Height=234,Width=686,Background=Grad("#182A52","#111A37",25)};Radius(box,19);
   Pin(box,Orbit(686,234,446,269,-42,true),0,0);
   var fade=new Border{Width=421,Height=234,Background=new LinearGradientBrush(B("#14264B").Color,B("#0014264B").Color,0)};
   Pin(box,fade,0,0);
   var chip=Row(Dot(o?Teal:a.status=="active"?Blue:Warn,8),Sp(T(o?"已连接":Status(a.status),14,o?Teal:a.status=="active"?"#A3C9FF":Warn,true),8));
   Pin(box,chip,28,24);
   Pin(box,T(Deployment.LocationName,30,Ink,true),26,56);
   var clockParent=duration.Parent as Panel;if(clockParent!=null)clockParent.Children.Remove(duration);
   UpdateTime();
   var transport=o?(api.OnTcp?"TCP 备用线路":"Hysteria 2 · UDP"):(api.Prefs.TcpOnly?"仅用 TCP":"自动选择 · UDP / TCP");
   Pin(box,Row(T(transport,14,o&&api.OnTcp?Teal:"#B0C3E1"),Sp(Dot("#667FAD",4),12,0,12),duration),28,109);
   connectControl=Btn(Row(Icon("\uE7E8",18,o?Teal:Ink),Sp(T(o?"断开连接":a.status=="active"?"一键连接":Status(a.status),15,o?Teal:Ink,true),11)),48,"#396AFF",Ink,24,"连接或断开");
   connectControl.Width=158;connectControl.IsEnabled=o||a.status=="active";connectControl.Click+=delegate{_Power();};
   connectControl.Background=o?(Brush)B("#154A53"):Grad("#347DFD","#565CF4");Pin(box,connectControl,27,158);
   var body=Col(box);pane.Children.Add(body);
   var entry=Quick("\uE968","接入方式",Channel(api.Prefs),1);
   var rules=Quick("\uE8B1","分流模式",Mode(api.Prefs),2);
   body.Children.Add(Sp(Split(entry,rules,true,14),0,14));
   usage=Latin("",24,Ink,true);percent=Latin("",14,Blue,true);remaining=T("",12,Gray);expires=Latin("",24,Ink,true);summary=T("",12,Gray);
   usedBar=Box(null,"#4079FC",4,0,null);usedBar.Height=6;usedBar.HorizontalAlignment=HorizontalAlignment.Left;usedBar.Width=0;
   var meter=Box(usedBar,"#263655",5,0,null);meter.Height=6;
   var left=Box(Col(Split(T("已用流量",13,Gray),percent),Sp(usage,0,5),Sp(meter,0,10,0,9),remaining),Surface,15,20);
   var right=Box(Col(Split(T("到期时间",13,Gray),Icon("\uE787",17,Blue)),Sp(expires,0,5),Sp(summary,0,21)),Surface,15,20);
   left.Height=right.Height=140;body.Children.Add(Sp(Split(left,right,true,14),0,14));
   UpdateAccount();
   string note=a.status=="pending"?"请将账号名发给管理员，开通后刷新状态。":a.status!="active"?"请联系管理员更新账号权限或额度。":
       api.Prefs.Access=="local"?"本地代理不会修改 Windows 设置。连接后可复制应用端口。":
       api.Prefs.Access=="tun"?"TUN 需要管理员权限。连接前请确认未运行其他代理。":"连接时将使用 Windows 系统代理，断开后恢复之前的设置。";
   if(o){
    var addr=Row(Icon("\uE774",15,Teal),Sp(T("本机端口",13,Gray),7),Sp(CopyPort("HTTP",api.HttpPort),6),Sp(CopyPort("SOCKS5",api.SocksPort),2));
    body.Children.Add(Sp(addr,1,8));
   }else body.Children.Add(Sp(Row(Icon("\uE946",15,Dim),Sp(T(note,12,Gray),8)),2,18));
  }
  Button CopyPort(string protocol,int port){
   var bt=Btn(protocol+"   127.0.0.1:"+port+"   ⧉",32,"Transparent",Blue,8,"复制 "+protocol+" 地址");bt.FontSize=12;
   bt.Click+=delegate{try{Clipboard.SetText("127.0.0.1:"+port);Notify(protocol+" 地址已复制");}catch{Notify("剪贴板正在使用，请重试。",true);}};return bt;
  }
  Button Quick(string glyph,string caption,string value,int tab){
   var tile=Box(Icon(glyph,19,Blue),"#21395C",12,0,null);tile.Width=tile.Height=40;tile.Child.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
   var g=Split(Row(tile,Sp(Col(T(caption,12,Gray),Sp(T(value,16,Ink,true),0,4)),14)),Icon("\uE76C",14,Dim));g.Width=291;
   var b=Btn(g,82,Surface,Ink,15,caption);b.Click+=delegate{Go(tab);};return b;
  }
  async Task Act(string kind){
   if(busy||exiting||updateInstalling)return;
   busy=true;
   if(pulsing){api.CancelRequest();while(pulsing)await Task.Delay(40);}
   if(exiting){busy=false;return;}
   var old=api.Me;bool was=api.Connected;content.IsEnabled=false;TrayStatus();banner.Visibility=Visibility.Collapsed;
   string error=null;
   if(api.Me==null && submit!=null)submit.Content=kind=="resume"?"正在恢复登录…":"请稍候…";
   if(page==0 && connectControl!=null && (kind=="connect"||kind=="disconnect")){
     var spin=Icon("\uE895",17,Ink);spin.RenderTransformOrigin=new Point(.5,.5);var tr=new RotateTransform();spin.RenderTransform=tr;
     tr.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromSeconds(.95)){RepeatBehavior=RepeatBehavior.Forever});
     connectControl.Content=Row(spin,Sp(T(kind=="connect"?"连接中…":"断开中…",14,Ink,true),8));
   }
   try{
    if(kind=="login" || kind=="register"){
     string user=username.Text.Trim();
     if(!System.Text.RegularExpressions.Regex.IsMatch(user,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{2,31}\z"))throw new Exception("账号需为 3 至 32 位，首位为字母或数字。");
     if(password.Password.Length<10)throw new Exception("密码需为 10 至 128 个字符。");
     if(kind=="register"){
      if(password.Password!=confirm.Password)throw new Exception("两次密码输入不一致。");
      await api.Register(user,password.Password,false);
     }else await api.Login(user,password.Password,remember.IsChecked==true);
     password.Clear();confirm.Clear();register=false;page=0;
    }else if(kind=="logout"){await api.Logout();}
    else if(kind=="connect"){await api.Connect();watch.Restart();}
    else if(kind=="disconnect"){await api.Disconnect();}
    else await api.Refresh();
   }catch(Exception ex){error=ex.Message;}
   finally{
    busy=false;content.IsEnabled=!exiting&&updateOverlay==null;
    if(api.Me==null && old!=null){username.Clear();password.Clear();confirm.Clear();register=false;remember.IsChecked=false;page=0;}
    if(!api.Connected)watch.Reset();
    next=DateTime.UtcNow.AddSeconds(30);healthDue=DateTime.UtcNow.AddSeconds(3);
    bool redraw=kind!="pulse"&&kind!="refresh"||old==null||api.Me==null||was!=api.Connected||old.status!=api.Me.status;
    if(redraw)Render();else{UpdateAccount();TrayStatus();}
    if(error!=null)Notify(error,true);
    else if(was&&!api.Connected&&kind!="disconnect"&&kind!="logout")Notify("当前连接已断开，请确认账号状态和网络。",true);
    else if(kind=="refresh")Notify("已刷新账号状态");
    else if(kind=="connect"&&api.OnTcp)Notify("已通过 TCP 备用线路连接"+Deployment.LocationName+"。");
    else if(kind=="connect"&&!IsVisible)Notify("已连接"+Deployment.LocationName);
   }
  }
  async void Tick(object sender,EventArgs e){
   if(DateTime.UtcNow>=toastUntil)banner.Visibility=Visibility.Collapsed;
   if(busy||exiting||updateInstalling)return;
   UpdateTick();
   if(api.Me==null)return;
   if(api.Connected && IsVisible)UpdateTime();
   if(pulsing)return;
   if(drawnOnline && !api.Connected){
    await Act("disconnect");Notify(api.RestoreFailed?"连接已中断，请检查 Windows 代理是否已恢复。":"连接组件已中断，已停止本地代理。",true);return;
   }
   if(api.Connected && DateTime.UtcNow>=healthDue){
    healthDue=DateTime.UtcNow.AddSeconds(3);
    try{if(!api.Healthy()){await Act("disconnect");Notify("连接已中断，请检查代理设置。",true);}}catch(Exception ex){Notify(ex.Message,true);}
   }
   if(DateTime.UtcNow>=next){
    var old=api.Me;bool was=api.Connected;pulsing=true;
    string problem=null;
    try{await api.Refresh();}
    catch(Exception ex){problem=ex.Message;}
    finally{pulsing=false;next=DateTime.UtcNow.AddSeconds(30);}
    if(exiting)return;
    if(api.Me==null||old.status!=api.Me.status||was!=api.Connected){
      if(api.Me==null){page=0;username.Clear();password.Clear();confirm.Clear();}
      if(!api.Connected)watch.Reset();
      if(was&&!api.Connected && problem==null)problem="权限或代理状态发生变化，已断开连接。";
      Render();
    }else UpdateAccount();
    if(!busy && problem!=null)Notify(problem,true);
   }
  }
 }
}
