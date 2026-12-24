using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Automation;
using System.Windows.Data;
using System.Reflection;
using System.Collections.Generic;
namespace PcLink{
internal sealed partial class Shell : Window{
 const string Back="#0B1020", Side="#10172A", Surface="#131D33", Line="#25344F", Ink="#F4F7FF", Gray="#9BAECC", Dim="#8196BA", Blue="#70AEFF", Teal="#65E1D0", Warn="#FFBC83", Select="#20375D";
 static SolidColorBrush B(string code){var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(code));b.Freeze();return b;}
 static LinearGradientBrush Grad(string a,string b,double angle=0){return new LinearGradientBrush(B(a).Color,B(b).Color,angle);}
 static Thickness M(double l,double t=0,double r=0,double b=0){return new Thickness(l,t,r,b);}
 static TextBlock T(string text,double size=14,string color=Ink,bool bold=false){
  return new TextBlock{Text=text,Foreground=B(color),FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
   TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
 }
 new static TextBlock Icon(string code,double size=16,string color=Gray){
  var t=T(code,size,color);t.FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");t.TextWrapping=TextWrapping.NoWrap;return t;
 }
 static TextBlock Latin(string s,double size,string color,bool bold=false){
  var t=T(s,size,color,bold);t.FontFamily=new FontFamily(bold?"Segoe UI Semibold, Microsoft YaHei UI":"Segoe UI, Microsoft YaHei UI");return t;
 }
 static StackPanel Row(params UIElement[] items){var r=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};foreach(var e in items)r.Children.Add(e);return r;}
 static StackPanel Col(params UIElement[] items){var r=new StackPanel();foreach(var e in items)r.Children.Add(e);return r;}
 static Grid Split(UIElement left,UIElement right,bool equal=false,double gap=0){
  var g=new Grid();
  g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
  g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(gap)});
  g.ColumnDefinitions.Add(new ColumnDefinition{Width=equal?new GridLength(1,GridUnitType.Star):GridLength.Auto});
  Grid.SetColumn(right,2);g.Children.Add(left);g.Children.Add(right);return g;
 }
 static Border Box(UIElement content,string bg=Surface,double radius=16,double pad=0,string edge=Line){
  return new Border{Background=B(bg),CornerRadius=new CornerRadius(radius),Padding=new Thickness(pad),Child=content,
     BorderBrush=B(edge??bg),BorderThickness=new Thickness(edge==null?0:1)};
 }
 static Border Dot(string c,double size=8){return new Border{Background=B(c),CornerRadius=new CornerRadius(20),Height=size,Width=size,VerticalAlignment=VerticalAlignment.Center};}
 static TElement Sp<TElement>(TElement t,double l=0,double top=0,double r=0,double bottom=0) where TElement:FrameworkElement{t.Margin=M(l,top,r,bottom);return t;}
 static Border Rule(){return new Border{Height=1,Background=B(Line)};}
 static readonly Dictionary<string,BitmapImage> images=new Dictionary<string,BitmapImage>();
 static Image Img(string name,double width){
  if(!images.ContainsKey(name)){
   var bi=new BitmapImage();
   using(var f=Assembly.GetExecutingAssembly().GetManifestResourceStream("PcLink."+name+".png")){
    bi.BeginInit();bi.CacheOption=BitmapCacheOption.OnLoad;bi.StreamSource=f;bi.EndInit();bi.Freeze();
   }images[name]=bi;
  }
  var view=new Image{Width=width,Height=width,Source=images[name],Stretch=Stretch.Uniform,IsHitTestVisible=false};
  RenderOptions.SetBitmapScalingMode(view,BitmapScalingMode.HighQuality);return view;
 }
 static StackPanel Brand(){
   var txt=Latin("sitsike",26,Ink,true);txt.FontFamily=new FontFamily("Segoe UI");txt.FontWeight=FontWeights.Bold;
   return Row(Img("mark",37),Sp(txt,10,-3));
 }
 static DoubleAnimation Ease(double value,int ms){return new DoubleAnimation(value,TimeSpan.FromMilliseconds(ms)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};}
 static bool Motion{get{return SystemParameters.ClientAreaAnimation;}}
 static void Scale(FrameworkElement item,double n){
  if(!Motion)return;
  var tr=item.RenderTransform as ScaleTransform;if(tr==null)return;
  tr.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(n,140));tr.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(n,140));
 }
 static Button Btn(object content,double height=40,string bg="#20304B",string fg=Ink,double radius=10,string label=null){
  var b=new Button{Content=content,Height=height,Background=B(bg),Foreground=B(fg),FontSize=14,FontWeight=FontWeights.SemiBold,Cursor=Cursors.Hand,VerticalAlignment=VerticalAlignment.Center,
       Padding=M(12,0,12),RenderTransformOrigin=new Point(.5,.5),RenderTransform=new ScaleTransform(1,1)};
  var root=new FrameworkElementFactory(typeof(Border),"bkg");
  root.SetValue(Border.CornerRadiusProperty,new CornerRadius(radius));root.SetValue(Border.BorderBrushProperty,Brushes.Transparent);
  root.SetValue(Border.BorderThicknessProperty,new Thickness(1));
  foreach(string key in new[]{"Background","Padding"})root.SetBinding(key=="Background"?Border.BackgroundProperty:Border.PaddingProperty,new Binding(key){RelativeSource=RelativeSource.TemplatedParent});
  var cp=new FrameworkElementFactory(typeof(ContentPresenter));cp.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
  cp.SetBinding(HorizontalAlignmentProperty,new Binding("HorizontalContentAlignment"){RelativeSource=RelativeSource.TemplatedParent});
  cp.SetBinding(ContentPresenter.ContentProperty,new Binding("Content"){RelativeSource=RelativeSource.TemplatedParent});root.AppendChild(cp);
  b.HorizontalContentAlignment=HorizontalAlignment.Center;
  var tpl=new ControlTemplate(typeof(Button)){VisualTree=root};
  foreach(var prop in new[]{IsMouseOverProperty,IsKeyboardFocusedProperty}){
   var trig=new Trigger{Property=prop,Value=true};trig.Setters.Add(new Setter(Border.BorderBrushProperty,B("#618ECC"),"bkg"));tpl.Triggers.Add(trig);}
  var pressed=new Trigger{Property=Button.IsPressedProperty,Value=true};pressed.Setters.Add(new Setter(OpacityProperty,.7));tpl.Triggers.Add(pressed);
  var off=new Trigger{Property=IsEnabledProperty,Value=false};off.Setters.Add(new Setter(OpacityProperty,.48));tpl.Triggers.Add(off);
  b.Template=tpl;b.MouseEnter+=delegate{Scale(b,1.016);};b.MouseLeave+=delegate{Scale(b,1);};
  b.PreviewMouseDown+=delegate{Scale(b,.968);};b.PreviewMouseUp+=delegate{Scale(b,1);};
  if(label!=null){AutomationProperties.SetName(b,label);b.ToolTip=label;}return b;
 }
 static Button GlyphBtn(string glyph,string name){
  var bt=Btn(Icon(glyph,15,Gray),32,"Transparent",Ink,8,name);bt.Width=36;bt.Padding=new Thickness(0);return bt;
 }
 static Border Input(Control c,string text,double height=44){
  c.FontSize=14;c.Foreground=B(Ink);c.Background=Brushes.Transparent;c.BorderThickness=new Thickness(0);c.Padding=M(10,4,10,4);
  c.VerticalContentAlignment=height>60?VerticalAlignment.Top:VerticalAlignment.Center;
  var tb=c as TextBox;if(tb!=null){tb.CaretBrush=B(Teal);tb.SelectionBrush=B(Blue);}
  var pw=c as PasswordBox;if(pw!=null)pw.CaretBrush=B(Teal);
  AutomationProperties.SetName(c,text);
  var border=Box(c,"#0C1427",10,0,"#31415F");border.Height=height;
  c.GotKeyboardFocus+=delegate{border.BorderBrush=B(Blue);};c.LostKeyboardFocus+=delegate{border.BorderBrush=B("#31415F");};return border;
 }
 static void Radius(FrameworkElement el,double r){
  el.SizeChanged+=delegate{el.Clip=new RectangleGeometry(new Rect(0,0,el.ActualWidth,el.ActualHeight),r,r);};
 }
 static void AnimatePage(FrameworkElement e){
  if(!Motion || !e.IsVisible)return;
  var tr=new TranslateTransform();e.RenderTransform=tr;
  var a=Ease(0,260);a.From=12;tr.BeginAnimation(TranslateTransform.YProperty,a);
  a=Ease(1,250);a.From=.15;e.BeginAnimation(OpacityProperty,a);
 }
 static void Pin(Panel g,FrameworkElement o,double x,double y){
  o.HorizontalAlignment=HorizontalAlignment.Left;o.VerticalAlignment=VerticalAlignment.Top;o.Margin=M(x,y);g.Children.Add(o);
 }
 static Grid Orbit(double w,double h,double size,double left,double top,bool moving){
  var g=new Grid{Width=w,Height=h,ClipToBounds=true,IsHitTestVisible=false};
  var sky=new Canvas{Width=w,Height=h,ClipToBounds=true};g.Children.Add(sky);
  var rnd=new Random(56);
  for(int j=0;j<105;j++){var d=Dot("#BDDAFF",j%6==0?2:1.2);d.Opacity=.13+.44*rnd.NextDouble();Canvas.SetLeft(d,rnd.NextDouble()*w);Canvas.SetTop(d,rnd.NextDouble()*h);sky.Children.Add(d);}
  var world=Img("globe",size);Canvas.SetLeft(world,left);Canvas.SetTop(world,top);sky.Children.Add(world);
  double x=left+size*.52948,y=top+size*.41063;
  foreach(var pt in new[]{new Point(x+size*.286,y-.021*size),new Point(x-.25*size,y+.175*size),new Point(x+.15*size,y+.32*size)}){
   var geo=new PathGeometry();var fig=new PathFigure{StartPoint=new Point(x,y)};
   fig.Segments.Add(new QuadraticBezierSegment(new Point((x+pt.X)/2+18,(y+pt.Y)/2-size*.184),pt,true));geo.Figures.Add(fig);
   var curve=new Path{Data=geo,Stroke=B("#8EDAFF"),StrokeThickness=1.1,Opacity=.68};sky.Children.Add(curve);
   var dest=Dot("#AAE9FF",5);Canvas.SetLeft(dest,pt.X-2.5);Canvas.SetTop(dest,pt.Y-2.5);sky.Children.Add(dest);
   if(moving && Motion){
    var wave=new Path{Data=geo,Stroke=B("#F7FFFF"),StrokeThickness=2,StrokeDashArray=new DoubleCollection{7,160},StrokeDashCap=PenLineCap.Round};
    var beat=new DoubleAnimation(164,-3,TimeSpan.FromSeconds(2.8)){RepeatBehavior=RepeatBehavior.Forever};
    wave.BeginAnimation(Shape.StrokeDashOffsetProperty,beat);sky.Children.Add(wave);
   }
  }
  foreach(var n in new[]{32,18,9}){
   var d=Dot(n==9?"#EBFFFF":"#65FDEC",n);d.Opacity=n==32?.18:n==18?.52:1;
   if(n==32 && moving && Motion){
    d.RenderTransformOrigin=new Point(.5,.5);var tr=new ScaleTransform(1,1);d.RenderTransform=tr;
    var beat=new DoubleAnimation(.65,1.35,TimeSpan.FromSeconds(1.2)){RepeatBehavior=RepeatBehavior.Forever,AutoReverse=true};
    tr.BeginAnimation(ScaleTransform.ScaleXProperty,beat);tr.BeginAnimation(ScaleTransform.ScaleYProperty,beat);
   }
   Canvas.SetLeft(d,x-n/2.0);Canvas.SetTop(d,y-n/2.0);sky.Children.Add(d);
  }
  return g;
 }
}
}
