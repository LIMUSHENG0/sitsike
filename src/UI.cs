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
  readonly Border banner=Box(null,"#173266",12,12,"#365282");
  readonly TextBlock notice=T("",13);
  readonly TextBox username=new TextBox{MaxLength=32};
  readonly PasswordBox password=new PasswordBox{MaxLength=128},confirm=new PasswordBox{MaxLength=128};
  readonly CheckBox remember=new CheckBox{Content="记住登录状态",Foreground=B(Gray),FontSize=13,VerticalContentAlignment=VerticalAlignment.Center};
  readonly TextBlock duration=Latin("00:00:00",15,White,true);
  CheckBox agreement;
  Grid termsOverlay;
  TextBlock usage,expires,percent,remaining,summary;
  TextBlock locationLabel,speedDown,speedUp,statusLabel;
  string portDraft;
  bool chooseScope;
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
    if(!exiting && page==0 && statusLabel!=null)statusLabel.Text=s;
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
    bool termsNeeded=api.Remembered&&!api.TermsAccepted;
    if(!termsNeeded&&Environment.GetCommandLineArgs().Contains("--tray"))Park();
    if(termsNeeded){Reveal();OpenTerms();}
    else if(api.Remembered)await Act("autoResume");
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
   notice.Text=s;notice.Foreground=B(warning?"#FFE0BF":White);
   banner.Background=B(warning?"#432D2C":"#22375A");banner.BorderBrush=B(warning?"#815242":"#405C84");
   banner.Visibility=Visibility.Visible;toastUntil=DateTime.UtcNow.AddSeconds(warning?8:3);AnimatePage(banner);
  }
  void Go(int tab){if(busy || exiting || updateInstalling)return;page=tab;draft=null;portDraft=null;chooseScope=false;Render();}
  void Render(){
   content.Children.Clear();banner.Visibility=Visibility.Collapsed;
   drawnOnline=api.Connected;
   connectControl=null;statusLabel=usage=locationLabel=speedDown=speedUp=null;
   updateButton=null;updateSummary=null;
   if(api.Me==null)LoginScreen();
   else{
    var side=new Grid{Background=B(Side),Width=190,HorizontalAlignment=HorizontalAlignment.Left,Margin=M(0,-40)};
    var nav=Col(Sp(Brand(),12,0,0,49));nav.Margin=M(14,27,14,0);
    var labels=new[]{"连接概览","代理方式","分流设置","偏好设置"};
    var glyphs=new[]{"\uE80F","\uE968","\uE8B1","\uE713"};
    for(int i=0;i<4;i++){
     int j=i;bool on=page==i;string color=on?Blue:Gray;
     var icon=Icon(glyphs[i],18,color);
     var line=Row(Sp(icon,6,0,14),T(labels[i],14,color,on));
     var bt=Btn(line,48,on?Select:"Transparent",Ink,13,labels[i]);
     bt.HorizontalContentAlignment=HorizontalAlignment.Left;
     bt.Click+=delegate{if(page!=j)Go(j);};
     nav.Children.Add(Sp(bt,0,0,0,9));
    }
    side.Children.Add(nav);
    var a=api.Me;
    var avatar=Box(Latin(a.username.Substring(0,1).ToUpperInvariant(),17,White,true),Blue,14,0,null);
    avatar.Background=Grad("#3570EE","#7757EB",42);
    avatar.Width=avatar.Height=39;avatar.Child.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
    var name=Short(a.username,14,Ink,95);
    var badge=Row(Dot(a.status=="active"?Teal:Warn,6),Sp(T(a.status=="active"?"已开通":Status(a.status),12,a.status=="active"?Teal:Warn),6));
    var profile=Row(avatar,Sp(Col(name,Sp(badge,0,3)),10));
    var account=Btn(profile,56,"Transparent",Ink,10,"账号与偏好设置");
    account.HorizontalContentAlignment=HorizontalAlignment.Left;account.Padding=M(6,0,6);account.Click+=delegate{Go(3);};
    var foot=Col(Sp(Rule(),6,0,6,12),account);foot.VerticalAlignment=VerticalAlignment.Bottom;foot.Margin=M(15,0,15,17);
    side.Children.Add(foot);
    var rail=Box(null,Line,0,0,null);rail.Width=1;rail.HorizontalAlignment=HorizontalAlignment.Right;side.Children.Add(rail);
    content.Children.Add(side);
    var pane=new Grid{Width=704,Height=594,Margin=M(219,0,0,0),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top};
    content.Children.Add(pane);
    var title=T(labels[page],24,Ink,true);
    var refresh=Btn(Row(Icon("\uE72C",14,Blue),Sp(T("刷新状态",13,Blue,true),8)),36,White,Ink,11,"刷新状态");
    refresh.Click+=async delegate{await Act("refresh");};
    var head=Split(title,refresh);head.Height=40;head.VerticalAlignment=VerticalAlignment.Top;pane.Children.Add(head);
    var body=new Grid{Margin=M(0,57,0,0)};pane.Children.Add(body);
    if(page==0)Overview(body);else if(page==1)AccessPage(body);else if(page==2)RulePage(body);else SettingsPage(body);
    AnimatePage(body);
   }
   TrayStatus();
   RefreshUpdateUI();
  }
  void LoginScreen(){
   var art=new Grid{Width=444,Height=660,ClipToBounds=true,HorizontalAlignment=HorizontalAlignment.Left,Margin=M(0,-40)};
   art.Children.Add(Vista(true));
   Pin(art,Row(Img("mark",39),Sp(Latin("sitsike",27,White,true),11,-2)),38,36);
   Pin(art,T("随时出发。",38,White,true),36,146);
   Pin(art,T("一键接入，自动切换可用线路",15,"#DBEFFF"),39,208);
   updateButton=Btn("检查更新",35,"#29FFFFFF",White,11);
   updateButton.FontSize=13;updateButton.Click+=delegate{OpenUpdates();};
   Pin(art,Row(T("v"+LocalVersion+"  ·  开源版",13,"#E0EAFE",true),Sp(updateButton,16)),38,593);
   content.Children.Add(art);
   var rights=new Grid{Margin=M(444,0,0,33)};content.Children.Add(rights);
   var form=new StackPanel{Width=330,VerticalAlignment=VerticalAlignment.Center};rights.Children.Add(form);
   form.Children.Add(T(register?"创建账号":"欢迎回来",28,Ink,true));
   var subtitle=register?"完成注册后，等待管理员开通":api.Remembered?"同意条款后可恢复上次登录，或使用其他账号":"登录你的 sitsike 账号";
   form.Children.Add(Sp(T(subtitle,14,Gray),0,7,0,22));
   var tab=Btn("登录",37,register?"Transparent":White,register?Gray:Blue,10);
   var tab2=Btn("注册",37,!register?"Transparent":White,!register?Gray:Blue,10);
   tab.Click+=delegate{Switch(false);};tab2.Click+=delegate{Switch(true);};
   form.Children.Add(Box(Split(tab,tab2,true,3),"#E6EDF9",14,4,null));
   foreach(Control ctl in new Control[]{username,password,confirm}){
    var old=ctl.Parent as Border;if(old!=null)old.Child=null;
   }
   var rem=remember.Parent as Panel;if(rem!=null)rem.Children.Remove(remember);
   form.Children.Add(Sp(T("账号",13,Gray,true),0,22,0,7));form.Children.Add(Input(username,"账号",46));
   form.Children.Add(Sp(T(register?"密码   ·   10 至 128 个字符":"密码",13,Gray,true),0,17,0,7));form.Children.Add(Input(password,"密码",46));
   if(register){form.Children.Add(Sp(T("确认密码",13,Gray,true),0,17,0,7));form.Children.Add(Input(confirm,"确认密码",46));}
   if(!register)form.Children.Add(Sp(remember,0,15));
   agreement=new CheckBox{Content="已阅读并同意",Foreground=B(Gray),FontSize=13,IsChecked=false,
    Cursor=Cursors.Hand,VerticalContentAlignment=VerticalAlignment.Center};
   System.Windows.Automation.AutomationProperties.SetName(agreement,"已阅读并同意《服务与隐私条款》");
   var terms=Btn("《服务与隐私条款》",29,"Transparent",Blue,7);
   terms.Padding=M(0);terms.FontSize=13;
   terms.Click+=delegate{OpenTerms();};
   form.Children.Add(Sp(Row(agreement,terms),0,register?12:6));
   submit=Primary(Row(T(register?"注册并登录":"登录",15,White,true),Sp(Icon("\uE72A",15,White),12)),49,register?"注册并登录":"登录");submit.IsDefault=true;
   submit.Click+=async delegate{await Act(register?"register":"login");};
   submit.IsEnabled=false;form.Children.Add(Sp(submit,0,13));
   Button resume=null;
   if(api.Remembered&&!register){
    resume=Btn("恢复上次登录",34,"Transparent",Blue);resume.Click+=async delegate{await Act("resume");};
    resume.IsEnabled=false;form.Children.Add(Sp(resume,0,4));
   }
   RoutedEventHandler sync=delegate{
    submit.IsEnabled=agreement.IsChecked==true;
    if(resume!=null)resume.IsEnabled=submit.IsEnabled;
   };
   agreement.Checked+=sync;agreement.Unchecked+=sync;
   var hint=T((register?"账号为 3 至 32 位，以字母或数字开头\n":"")+"服务会记录登录与连接事件。共享目标日志需另行开启。",12,Dim);
   hint.TextAlignment=TextAlignment.Center;form.Children.Add(Sp(hint,0,12));
   AnimatePage(form);
  }
  void OpenTerms(){
   if(termsOverlay!=null||updateOverlay!=null||busy||exiting)return;
   content.IsEnabled=false;banner.Visibility=Visibility.Collapsed;
   termsOverlay=new Grid{Background=B("#9C0C1C3A"),Focusable=true};
   var close=GlyphBtn("\uE8BB","关闭条款");close.Click+=delegate{DismissTerms();};
   var header=Split(Row(IconTile("\uE72E",Blue,Select,42),Sp(T("服务与隐私条款",21,Ink,true),14)),close);
   var items=Col(header,Sp(Rule(),0,18,0,16));
   Action<string,string,string> section=delegate(string symbol,string title,string detail){
     var copy=T(detail,13,Gray);copy.LineHeight=21;
     var group=Col(T(title,14,Ink,true),Sp(copy,0,4));group.Width=385;
     var tile=Icon(symbol,17,Blue);tile.VerticalAlignment=VerticalAlignment.Top;
     items.Children.Add(Sp(Row(Sp(tile,0,2,15),group),1,0,0,15));
   };
   section("\uE77B","账号与服务","仅使用本人获准的账号。管理员设置可用线路、限速、流量和有效期。请遵守适用法律及服务规则。");
   section("\uE8FD","服务记录","自动记录登录与连接事件、时间和所用服务器，保留 30 天，用于权限管理、统计与排障。");
   section("\uE7B8","可选的目标日志","默认关闭。在偏好设置中主动开启后，代理连接的目标域名和端口会提供给最高管理员排障，仅其可查。保留 30 天，不记录完整网址、网页内容或密码。");
   section("\uE946","你的选择","断开后可随时关闭共享。该选择仅在本次登录期间对当前账号生效，退出后清除。关闭窗口后程序仍在托盘运行。");
   var ok=Primary("返回",41);ok.Width=106;ok.HorizontalAlignment=HorizontalAlignment.Right;
   ok.Click+=delegate{DismissTerms();};
   items.Children.Add(Sp(ok,0,2));
   var card=Box(items,White,22,26,Line);card.Width=486;card.VerticalAlignment=VerticalAlignment.Center;
   termsOverlay.Children.Add(card);
   termsOverlay.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape){DismissTerms();e.Handled=true;}};
   host.Children.Add(termsOverlay);AnimatePage(card);ok.Focus();
  }
  void DismissTerms(){
   if(termsOverlay==null)return;
   host.Children.Remove(termsOverlay);termsOverlay=null;
   content.IsEnabled=!busy&&!exiting&&updateOverlay==null;
   if(agreement!=null&&IsVisible&&content.IsEnabled)agreement.Focus();
  }
  void Switch(bool mode){if(busy || register==mode)return;register=mode;password.Clear();confirm.Clear();Render();username.Focus();}
  static string Status(string s){
   switch(s){case "active":return "未连接";case "disabled":return "已停用";case "pending":return "待审核";case "expired":return "已到期";case "exhausted":return "流量已用完";default:return "请刷新账号";}
  }
  static string Amount(long value){
   if(value<=0)return "0 MB";if(value<1000000)return "<1 MB";
   return value>=1000000000?(value/1000000000d).ToString("0.##")+" GB":(value/1000000d).ToString("0.##")+" MB";
  }
  static string Location(Account user){
   return user!=null&&!String.IsNullOrWhiteSpace(user.server_name)?user.server_name:Deployment.LocationName;
  }
  static bool Limited(Account a){return a!=null&&(a.download_mbps>0||a.upload_mbps>0);}
  static string Rate(int value){return value==0?"不限":value+" Mbps";}
  static bool PolicyChanged(Account before,Account after){
   return before==null||after==null||before.status!=after.status||before.server_id!=after.server_id||
    before.server_name!=after.server_name||before.download_mbps!=after.download_mbps||before.upload_mbps!=after.upload_mbps;
  }
  void UpdateAccount(){
   var a=api.Me;if(a==null||page!=0||usage==null)return;
   usage.Text=a.status=="pending"?"—":Amount(a.used_bytes);usage.ToolTip=usage.Text;
   locationLabel.Text=a.status=="pending"?"等待分配":Location(a);locationLabel.ToolTip=locationLabel.Text;
   speedDown.Text=a.status=="pending"?"—":Rate(a.download_mbps);
   speedUp.Text=a.status=="pending"?"—":Rate(a.upload_mbps);
   double f=a.status!="pending"&&a.quota_bytes>0?Math.Min(1,(double)a.used_bytes/a.quota_bytes):0;
   percent.Text=a.status=="pending"?"—":a.quota_bytes>0?Math.Round(f*100)+"%":"∞";
   remaining.Text=a.status=="pending"?"等待分配":a.quota_bytes<=0?"不限流量":"共 "+Amount(a.quota_bytes);
   remaining.ToolTip=a.status=="pending"||a.quota_bytes<=0?remaining.Text:"剩余 "+Amount(a.quota_bytes-a.used_bytes);
   FillMeter(f);
   summary.ToolTip=null;
   if(a.status=="pending"){expires.Text="待开通";summary.Text="请联系管理员";}
   else if(a.expires_at>0 && a.expires_at<253402271999L){
    var end=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(a.expires_at);
    expires.Text=end.AddHours(8).ToString("yyyy.MM.dd");
    double days=(end-DateTime.UtcNow).TotalDays;
    summary.Text=days<=0?"已到期":days<1?"不足一天":"剩余 "+Math.Floor(days)+" 天";
    summary.ToolTip=end.AddHours(8).ToString("yyyy.MM.dd HH:mm")+"  北京时间";
   }else{expires.Text="长期有效";summary.Text="未设置到期时间";}
  }
  void UpdateTime(){var n=watch.Elapsed;duration.Text=String.Format("{0:00}:{1:00}:{2:00}",(int)n.TotalHours,n.Minutes,n.Seconds);}
  void Overview(Grid pane){
   var a=api.Me;var o=api.Connected;bool active=a.status=="active";
   var box=new Grid{Height=216,Width=704};
   box.Children.Add(Vista(false,o));
   var light=o?"#75FFDC":active?"#BCDAFF":"#FFD7B2";
   statusLabel=T(o?"已连接":Status(a.status),13,White,true);
   var status=Box(Row(Dot(light,7),Sp(statusLabel,8)),"#37102158",14,0,"#36FFFFFF");status.Padding=M(12,5,12,5);
   var clockParent=duration.Parent as Panel;if(clockParent!=null)clockParent.Children.Remove(duration);
   UpdateTime();
   Pin(box,Row(status,Sp(duration,14)),25,26);
   locationLabel=Short(Location(a),29,White,322);
   Pin(box,locationLabel,25,75);
   var transport=a.status=="pending"?"待开通":Limited(a)?"限速 TCP":o?(api.OnTcp?"TCP 备用":"UDP"):(api.Prefs.TcpOnly?"仅用 TCP":"自动切换");
   Pin(box,Row(Icon("\uE968",15,"#C7E1FF"),Sp(T("Hysteria 2   /   "+transport,14,"#EDF6FF"),9)),27,133);
   var waves=new Canvas{Width=170,Height=170};
   for(int i=0;i<3;i++){
    var border=Disc(waves,85,85,80-i*11,i==2?"#25D7F5FF":"#10FFFFFF","#67FCFFFF",1);
    if(i==0){
     border.RenderTransformOrigin=new Point(.5,.5);
     var scale=new ScaleTransform(1,1);border.RenderTransform=scale;
     Loop(border,scale,ScaleTransform.ScaleXProperty,.92,1.05,2.1,true);
     Loop(border,scale,ScaleTransform.ScaleYProperty,.92,1.05,2.1,true);
    }
   }
   Pin(box,waves,455,23);
   string command=o?"断开连接":active?"一键连接":Status(a.status);
   var symbol=Icon(active||o?"\uE7E8":"\uE72E",30,o?Teal:Blue);symbol.HorizontalAlignment=HorizontalAlignment.Center;
   var label=T(command,13,o?Teal:Blue,true);label.HorizontalAlignment=HorizontalAlignment.Center;
   connectControl=Btn(Col(symbol,Sp(label,0,8)),102,White,Ink,51,command);
   connectControl.Padding=new Thickness(0);connectControl.Width=102;
   if(!active&&!o)connectControl.Opacity=.92;
   connectControl.IsEnabled=o||active;connectControl.Click+=delegate{_Power();};
   Pin(box,connectControl,489,57);
   var body=Col(box);pane.Children.Add(body);
   var entry=Quick("\uE968","接入方式",Channel(api.Prefs),1);
   var rules=Quick("\uE8B1","分流模式",Mode(api.Prefs),2);
   body.Children.Add(Sp(Split(entry,rules,true,14),0,15));
   usage=Short("",20,Ink,133);remaining=Short("",12,Gray,133,false);expires=Latin("",20,Ink,true);summary=T("",12,Gray);
   speedDown=Latin("",14,Ink,true);speedUp=Latin("",14,Ink,true);
   var upper=Col(T("已用流量",13,Gray),Sp(usage,0,8),Sp(remaining,0,6));
   var left=Box(Split(upper,Meter()),Surface,17,19);left.Width=250;
   var right=Box(Col(Split(T("到期时间",13,Gray),Icon("\uE787",16,Teal)),Sp(expires,0,6),Sp(summary,0,6)),Surface,17,19);right.Width=207;
   var rates=Col(T("账号限速",13,Gray),
    Sp(Row(Icon("\uE74B",14,Blue),Sp(T("下载",12,Gray),7,0,12),speedDown),0,9),
    Sp(Row(Icon("\uE74A",14,Teal),Sp(T("上传",12,Gray),7,0,12),speedUp),0,8));
   rates.ToolTip="显示账号的下载和上传上限，实际速度取决于线路和网络。";
   var middle=Box(rates,Surface,17,19);middle.Width=219;
   left.Height=right.Height=middle.Height=117;
   body.Children.Add(Sp(Row(left,Sp(middle,14,0,14),right),0,14));
   UpdateAccount();
   string note=a.status=="pending"?"管理员开通后，可刷新账号状态。":a.status!="active"?"请联系管理员更新账号权限或额度。":
       api.Prefs.Access=="local"?"仅供手动设置代理端口的应用使用，系统代理保持不变。":
       api.Prefs.Access=="tun"?"虚拟网卡接管 TCP 和 UDP，需要管理员权限。":"仅接管遵循系统代理的应用，断开后恢复原设置。";
   if(o){
    var addr=Row(Icon("\uE774",15,Teal),Sp(T("本机端口",13,Gray),7),Sp(CopyPort("HTTP",api.HttpPort),6),Sp(CopyPort("SOCKS5",api.SocksPort),2));
    body.Children.Add(Sp(addr,1,15));
   }else{
    var footer=Row(Icon("\uE946",15,Dim),Sp(T(note,12,Gray),8));
    if(active&&(api.Prefs.Access=="local"||api.Prefs.Access=="system"&&api.Prefs.Mode!="global")){
     var all=Btn(Row(Icon("\uE774",15,Blue),Sp(T("切至系统全局",13,Blue,true),8)),37,Select,Blue,11,"切至系统全局");
     all.ToolTip="保存为系统代理和全局分流。点击连接后才会接管系统代理，不会覆盖其他代理。";
     all.Click+=delegate{SaveSystemGlobal();};
     body.Children.Add(Sp(Split(footer,all),1,17));
    }else body.Children.Add(Sp(footer,1,25));
   }
  }
  void SaveSystemGlobal(){
   if(api.Connected||busy||exiting||updateInstalling)return;
   try{
    draft=null;
    var p=Draft();p.Access="system";p.Mode="global";
    api.Apply(p);draft=null;api.NeedsRepair=false;Render();
    Notify("已选择系统代理和全局分流。连接后生效，已有代理不会被覆盖。");
   }catch(Exception ex){draft=null;Notify(ex.Message,true);}
  }
  Button CopyPort(string protocol,int port){
   var bt=Btn(protocol+"   127.0.0.1:"+port+"   ⧉",32,"Transparent",Blue,8,"复制 "+protocol+" 地址");bt.FontSize=12;
   bt.Click+=delegate{try{Clipboard.SetText("127.0.0.1:"+port);Notify(protocol+" 地址已复制");}catch{Notify("剪贴板正在使用，请重试。",true);}};return bt;
  }
  Button Quick(string glyph,string caption,string value,int tab){
   var tile=IconTile(glyph,tab==1?Blue:Violet,tab==1?Select:"#F0EBFF",43);
   var g=Split(Row(tile,Sp(Col(T(caption,12,Gray),Sp(T(value,16,Ink,true),0,4)),13)),Icon("\uE76C",14,Dim));g.Width=301;
   var b=Btn(g,87,Surface,Ink,16,caption);b.Click+=delegate{Go(tab);};return b;
  }
  async Task Act(string kind){
   if(busy||exiting||updateInstalling||termsOverlay!=null)return;
   if(kind=="autoResume"&&(!api.Remembered||!api.TermsAccepted))return;
   if((kind=="login"||kind=="register"||kind=="resume")&&(agreement==null||agreement.IsChecked!=true)){
    Notify("请先阅读并同意服务与隐私条款。",true);return;
   }
   busy=true;
   if(pulsing){api.CancelRequest();while(pulsing)await Task.Delay(40);}
   if(exiting){busy=false;return;}
   var old=api.Me;bool was=api.Connected;content.IsEnabled=false;TrayStatus();banner.Visibility=Visibility.Collapsed;
   string error=null;
   if(api.Me==null && submit!=null)submit.Content=(kind=="resume"||kind=="autoResume")?"正在恢复登录…":"请稍候…";
   if(page==0 && connectControl!=null && (kind=="connect"||kind=="disconnect")){
     var spin=Icon("\uE895",28,Blue);spin.RenderTransformOrigin=new Point(.5,.5);var tr=new RotateTransform();spin.RenderTransform=tr;
     Loop(spin,tr,RotateTransform.AngleProperty,0,360,.9);
     connectControl.Content=spin;
     if(statusLabel!=null)statusLabel.Text=kind=="connect"?"连接中…":"断开中…";
   }
   try{
    if(kind=="login" || kind=="register"){
     string user=username.Text.Trim();
     if(!System.Text.RegularExpressions.Regex.IsMatch(user,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{2,31}\z"))throw new Exception("账号需为 3 至 32 位，首位为字母或数字。");
     if(password.Password.Length<10)throw new Exception("密码需为 10 至 128 个字符。");
     if(kind=="register"&&password.Password!=confirm.Password)throw new Exception("两次密码输入不一致。");
     api.AcceptTerms();
     if(kind=="register"){
      await api.Register(user,password.Password,false);
     }else await api.Login(user,password.Password,remember.IsChecked==true);
     password.Clear();confirm.Clear();register=false;page=0;
    }else if(kind=="resume"){api.AcceptTerms();password.Clear();confirm.Clear();await api.Refresh();}
    else if(kind=="logout"){await api.Logout();}
    else if(kind=="connect"){await api.Connect();watch.Restart();}
    else if(kind=="disconnect"){await api.Disconnect();}
    else await api.Refresh();
   }catch(Exception ex){error=ex.Message;}
   finally{
    busy=false;content.IsEnabled=!exiting&&updateOverlay==null&&termsOverlay==null;
    if(api.Me==null && old!=null){username.Clear();password.Clear();confirm.Clear();register=false;remember.IsChecked=false;page=0;draft=null;portDraft=null;chooseScope=false;}
    if(!api.Connected)watch.Reset();
    next=DateTime.UtcNow.AddSeconds(30);healthDue=DateTime.UtcNow.AddSeconds(3);
    bool redraw=kind!="pulse"&&kind!="refresh"||PolicyChanged(old,api.Me)||was!=api.Connected;
    if(redraw)Render();else{UpdateAccount();TrayStatus();}
    if(error!=null)Notify(error,true);
    else if(was&&!api.Connected&&kind!="disconnect"&&kind!="logout")Notify("当前连接已断开，请确认账号状态和网络。",true);
    else if(kind=="refresh")Notify("已刷新账号状态");
    else if(kind=="connect"&&api.OnTcp)Notify((Limited(api.Me)?"已通过 TCP 限速线路连接":"已通过 TCP 备用线路连接")+Location(api.Me)+"。");
    else if(kind=="connect"&&!IsVisible)Notify("已连接"+Location(api.Me));
   }
  }
  async void Tick(object sender,EventArgs e){
   if(DateTime.UtcNow>=toastUntil)banner.Visibility=Visibility.Collapsed;
   if(busy||exiting||updateInstalling||termsOverlay!=null)return;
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
    if(PolicyChanged(old,api.Me)||was!=api.Connected){
      if(api.Me==null){page=0;draft=null;portDraft=null;chooseScope=false;username.Clear();password.Clear();confirm.Clear();}
      if(!api.Connected)watch.Reset();
      if(was&&!api.Connected && problem==null)problem="权限或代理状态发生变化，已断开连接。";
      Render();
    }else UpdateAccount();
    if(!busy && problem!=null)Notify(problem,true);
   }
  }
 }
}
