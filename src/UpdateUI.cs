using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Forms=System.Windows.Forms;

namespace PcLink
{
 internal sealed partial class Shell
 {
  static readonly string LocalVersion=typeof(Shell).Assembly.GetName().Version.ToString(3);
  DateTime nextUpdateCheck=DateTime.UtcNow.AddSeconds(10);
  DateTime lastCheck, lastReminder;
  string remindedVersion, updateError, installer;
  bool updateInstalling,updateBalloon,downloading;
  int downloadPercent;
  UpdateInfo offered;
  CancellationTokenSource updateOperation;
  Grid updateOverlay;
  TextBlock updateSummary, progressLabel;
  Button updateButton;
  Border progressFill;

  Grid UpdateRow(){
   updateSummary=T("",12,Gray);
   updateButton=Primary("检查更新",37);
   updateButton.Click+=delegate{OpenUpdates();};
   var label=T("在线更新",14,Ink,true);
   return Split(Row(IconTile("\uE895",Blue,Pale,37),Sp(Col(label,Sp(updateSummary,0,4)),14)),updateButton,false,12);
  }

  void UpdateTick(){
   if(!Updater.Enabled||preview||done||exiting||updateInstalling||updateOperation!=null||updateOverlay!=null)return;
   if(DateTime.UtcNow>=nextUpdateCheck)CheckUpdates(false);
  }

  void StopUpdates(){
   if(updateOperation!=null)updateOperation.Cancel();
   updateBalloon=false;
  }

  void OpenUpdates(){
   if(termsOverlay!=null)return;
   if(!Updater.Enabled){Notify(UpdateStatus(),true);return;}
   if(done||exiting||updateInstalling||preview)return;
   Reveal();
   if(updateOverlay!=null)return;
   updateBalloon=false;
   banner.Visibility=Visibility.Collapsed;
   updateOverlay=new Grid{Background=B("#AF060C19"),Focusable=true};
   updateOverlay.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
    if(e.Key==Key.Escape){DismissUpdates();e.Handled=true;}
   };
   content.IsEnabled=false;
   host.Children.Add(updateOverlay);
   if(updateOperation==null&&offered==null)CheckUpdates(true);
   else RefreshUpdateUI();
   updateOverlay.Focus();
  }

  void DismissUpdates(){
   if(updateInstalling||updateOverlay==null)return;
   host.Children.Remove(updateOverlay);
   updateOverlay=null;
   progressFill=null;progressLabel=null;
   content.IsEnabled=!busy&&!exiting;
   if(api.Me==null&&IsVisible&&content.IsEnabled)username.Focus();
  }

  void AnnounceUpdate(bool ready){
   if(offered==null||exiting||done||updateOverlay!=null||tray==null)return;
   if(!ready&&remindedVersion==offered.Version&&DateTime.Now.Date==lastReminder.Date)return;
   remindedVersion=offered.Version;
   lastReminder=DateTime.Now;
   string title=ready?"新版已下载并校验":"发现新版本";
   string line="sitsike "+offered.Version+"  ·  "+title;
   updateBalloon=true;
   try{tray.ShowBalloonTip(7000,line,ready?"点击查看安装选项。":"点击查看更新内容，选择何时下载。",Forms.ToolTipIcon.Info);}
   catch(System.ComponentModel.Win32Exception){updateBalloon=false;}
   if(IsVisible)Notify(line+"，可在托盘菜单中查看。");
  }

  static string UpdateProblem(Exception e){
   if(e is InvalidDataException)return e.Message;
   if(e is OperationCanceledException||e is TimeoutException)return "更新请求超时，请稍后重试。";
   if(e is UnauthorizedAccessException)return "无法写入更新目录，请检查文件权限。";
   if(e is IOException)return "文件传输失败，请检查网络和磁盘空间。";
   return "更新服务暂时不可用，请稍后重试。";
  }

  async void CheckUpdates(bool requested){
   if(updateOperation!=null||updateInstalling||exiting||preview||done)return;
   var op=new CancellationTokenSource();
   updateOperation=op;
   updateError=null;
   RefreshUpdateUI();
   bool found=false,cancelled=false;
   nextUpdateCheck=DateTime.UtcNow.AddHours(1);
   try{
    var info=await Updater.Check(op.Token);
    if(op.IsCancellationRequested||exiting||done)return;
    lastCheck=DateTime.Now;
    if(info==null||offered==null||info.Version!=offered.Version||info.Sha256!=offered.Sha256)installer=null;
    offered=info;
    found=info!=null;
   }catch(Exception e){
    if(!op.IsCancellationRequested){
     updateError=UpdateProblem(e);
     if(e is InvalidDataException){offered=null;installer=null;}
    }
    nextUpdateCheck=DateTime.UtcNow.AddMinutes(15);
   }finally{
    cancelled=op.IsCancellationRequested;
    updateOperation=null;op.Dispose();
    if(!exiting&&!done)RefreshUpdateUI();
   }
   if(found)AnnounceUpdate(false);
   else if(requested&&updateOverlay==null&&!exiting&&!done&&!cancelled)
      Notify(UpdateStatus(),updateError!=null);
  }

  async void DownloadUpdate(){
   if(updateOperation!=null||offered==null||updateInstalling||exiting||preview||done)return;
   var op=new CancellationTokenSource();
   updateOperation=op;downloading=true;
   downloadPercent=0;installer=null;updateError=null;
   RefreshUpdateUI();
   var progress=new Progress<int>(delegate(int percent){
    if(op!=updateOperation||exiting||done)return;
    percent=Math.Min(100,Math.Max(0,percent));
    if(percent==downloadPercent)return;
    downloadPercent=percent;
    PaintProgress();
   });
   try{
    var path=await Updater.Download(offered,progress,op.Token);
    if(!op.IsCancellationRequested)installer=path;
   }catch(Exception e){
    if(!op.IsCancellationRequested)updateError=UpdateProblem(e);
   }finally{
    downloading=false;updateOperation=null;op.Dispose();
    if(!exiting&&!done)RefreshUpdateUI();
   }
   if(installer!=null)AnnounceUpdate(true);
   else if(!exiting&&!done&&updateError!=null&&updateOverlay==null)Notify(updateError,true);
  }

  async void InstallUpdate(){
   if(updateInstalling||updateOperation!=null||exiting||done||preview||offered==null||installer==null)return;
   if(api.Connected||busy||pulsing){RefreshUpdateUI();return;}
   updateInstalling=true;
   TrayStatus();
   try{
    if(MessageBox.Show(this,"将退出 sitsike 并打开 "+offered.Version+" 安装向导。\n请先保存未提交的设置。是否继续？",
         "安装更新",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
    if(exiting||done||api.Connected||busy||pulsing)return;
    RefreshUpdateUI();
    await Task.Run(delegate{Updater.Launch(offered,installer);});
    Quit();
   }catch(Exception e){
    installer=null;
    updateError=e is InvalidDataException?UpdateProblem(e):"无法启动安装向导，请用普通权限重新打开 sitsike 并检查更新。";
   }finally{
    updateInstalling=false;
    if(!exiting&&!done){TrayStatus();RefreshUpdateUI();}
   }
  }

  string UpdateStatus(){
   if(!Updater.Enabled&&!preview)return "当前构建未配置更新服务或签名公钥。";
   if(updateInstalling)return "正在校验并启动安装向导…";
   if(downloading)return downloadPercent>=100?"正在校验安装包…":"正在下载   "+downloadPercent+"%";
   if(updateOperation!=null)return "正在检查更新…";
   if(updateError!=null)return updateError;
   if(installer!=null)return "sitsike "+offered.Version+" 已下载，安装包校验通过。";
   if(offered!=null)return "发现新版本 "+offered.Version+"    ·    "+Amount(offered.Size);
   return lastCheck==default(DateTime)?"启动时及每小时自动检查，安装前会征求确认。":
    "已是最新版本    ·    上次检查 "+lastCheck.ToString("MM.dd  HH:mm");
  }

  void PaintProgress(){
   if(progressFill!=null){
    double size=416*downloadPercent/100d;
    if(!preview&&Motion&&progressFill.IsVisible&&progressFill.ActualWidth>0)
     progressFill.BeginAnimation(WidthProperty,Ease(size,150));
    else progressFill.Width=size;
   }
   if(progressLabel!=null)progressLabel.Text=UpdateStatus();
   if(updateSummary!=null)updateSummary.Text=UpdateStatus();
  }

  Button UpdateAction(string title,Action action,bool primary=false){
   var b=primary?Primary(title,39):Btn(title,39,Select,Blue,11);
   b.Click+=delegate{action();};
   return b;
  }

  void RefreshUpdateUI(){
   if(updateSummary!=null){
    updateSummary.Text=UpdateStatus();updateSummary.Foreground=B(updateError!=null?Warn:offered!=null?Teal:Gray);
   }
   if(updateButton!=null){
    updateButton.Content=downloading?"查看进度":installer!=null?"查看安装":offered!=null?"查看新版":"检查更新";
   }
   if(updateOverlay==null)return;
   progressFill=null;progressLabel=null;
   updateOverlay.Children.Clear();
   var actions=Row();actions.HorizontalAlignment=HorizontalAlignment.Right;
   var head=Row(Img("mark",44),Sp(Col(T("软件更新",18,Ink,true),Sp(T("当前版本   sitsike "+LocalVersion,12,Gray),0,3)),14));
   var body=Col(head,Sp(Rule(),0,19,0,16));
   if(offered!=null&&(updateOperation==null||downloading)){
    var trackVersion=Split(Row(Chip("新版",Violet,"#F0EAFF"),Sp(Latin("sitsike  "+offered.Version,20,Ink,true),11)),Chip(Amount(offered.Size)));
    body.Children.Add(trackVersion);
    if(!String.IsNullOrWhiteSpace(offered.Notes)){
     var notes=T(offered.Notes,13,Gray);notes.LineHeight=22;
     var scroll=new ScrollViewer{Content=notes,MaxHeight=170,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
     body.Children.Add(Sp(Box(scroll,Pale,12,13,null),0,14,0,12));
    }
   }
   if(downloading){
    progressFill=Box(null,Blue,5,0,null);progressFill.Background=Grad("#2675FD","#7555EC");
    progressFill.Height=7;progressFill.HorizontalAlignment=HorizontalAlignment.Left;
    var track=Box(progressFill,"#E3EAFB",5,0,null);track.Width=416;
    body.Children.Add(Sp(track,0,8,0,6));
   }
   if(offered==null||installer!=null||updateOperation!=null||updateError!=null||updateInstalling){
    progressLabel=T(UpdateStatus(),13,updateError!=null?Warn:installer!=null?Teal:Gray);
    body.Children.Add(Sp(progressLabel,0,4));
   }
   if(!updateInstalling){
    if(updateOperation!=null){
     var cancel=UpdateAction(downloading?"取消下载":"取消检查",delegate{
      if(updateOperation!=null)updateOperation.Cancel();
     });
     actions.Children.Add(cancel);
     actions.Children.Add(Sp(UpdateAction(downloading?"后台下载":"后台检查",DismissUpdates,true),10));
    }else{
     if(installer!=null&&api.Connected)body.Children.Add(Sp(T("请先回到连接概览，手动断开 sitsike 再安装。",13,Warn),0,10));
     else if(installer!=null&&Tun.IsAdministrator)body.Children.Add(Sp(T("请先退出 sitsike，再用普通权限打开后更新。",13,Warn),0,10));
     else if(installer!=null&&(busy||pulsing))body.Children.Add(Sp(T("正在刷新账号状态，请稍后重试。",13,Gray),0,10));
     if(offered!=null)
      actions.Children.Add(Sp(UpdateAction("重新检查",delegate{CheckUpdates(true);}),0,0,10));
     actions.Children.Add(UpdateAction(offered==null?"关闭":"稍后",DismissUpdates));
     if(offered==null)
      actions.Children.Add(Sp(UpdateAction("重新检查",delegate{CheckUpdates(true);},true),10));
     else if(installer==null)
      actions.Children.Add(Sp(UpdateAction(updateError==null?"下载更新":"重新下载",DownloadUpdate,true),10));
     else if(!api.Connected&&!Tun.IsAdministrator)
      actions.Children.Add(Sp(UpdateAction("安装更新",InstallUpdate,true),10));
     else if(api.Connected)
      actions.Children.Add(Sp(UpdateAction("返回概览",delegate{DismissUpdates();Go(0);},true),10));
    }
    body.Children.Add(Sp(actions,0,22));
   }
   var panel=Box(body,Surface,22,26,Line);panel.Width=470;panel.VerticalAlignment=VerticalAlignment.Center;
   updateOverlay.Children.Add(panel);
   AnimatePage(panel);
   PaintProgress();
  }
 }
}
