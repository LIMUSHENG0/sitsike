using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PcLink
{
 internal sealed partial class Shell
 {
  // Motion is attached to visibility, so decorative animations stop in the tray.
  void Loop(FrameworkElement owner, IAnimatable target, DependencyProperty property, double from, double to, double seconds, bool reverse=false){
   if(preview||!Motion)return;
   Action sync=delegate{
    if(!owner.IsVisible){target.BeginAnimation(property,null);return;}
    var beat=new DoubleAnimation(from,to,TimeSpan.FromSeconds(seconds)){
     RepeatBehavior=RepeatBehavior.Forever,AutoReverse=reverse};
    Timeline.SetDesiredFrameRate(beat,30);
    target.BeginAnimation(property,beat);
   };
   owner.IsVisibleChanged+=delegate{sync();};
   sync();
  }
  static FrameworkElement Place(Canvas c,FrameworkElement e,double x,double y){
   Canvas.SetLeft(e,x);Canvas.SetTop(e,y);c.Children.Add(e);return e;
  }
  static Path Draw(Canvas c,string d,Brush fill,string line=null,double thickness=1){
   var p=new Path{Data=Geometry.Parse(d),Fill=fill,Stroke=line==null?null:B(line),StrokeThickness=thickness,
     StrokeLineJoin=PenLineJoin.Round,StrokeEndLineCap=PenLineCap.Round,StrokeStartLineCap=PenLineCap.Round};
   c.Children.Add(p);return p;
  }
  static Ellipse Disc(Canvas c,double x,double y,double r,string fill,string edge=null,double width=1){
   var d=new Ellipse{Width=r*2,Height=r*2,Fill=fill==null?null:B(fill),Stroke=edge==null?null:B(edge),StrokeThickness=width};
   Place(c,d,x-r,y-r);return d;
  }
  static void Halo(Canvas c,double x,double y,double radius,string color){
   var glow=Disc(c,x,y,radius,null);
   var col=B(color).Color;var end=col;end.A=0;
   glow.Fill=new RadialGradientBrush(col,end);
  }
  static Border IconTile(string glyph,string color=Blue,string bg=Select,int size=39){
   var icon=Icon(glyph,Math.Round(size*.46),color);icon.HorizontalAlignment=HorizontalAlignment.Center;
   var tile=Box(icon,bg,size*.32,0,null);tile.Width=tile.Height=size;return tile;
  }
  static Button Primary(object label,double h=42,string hint=null){
   var button=Btn(label,h,Blue,White,12,hint);button.Background=Grad("#2466F2","#6354EA",10);return button;
  }
  static TextBlock Short(string value,double size,string color,double width,bool strong=true){
   var label=T(value,size,color,strong);label.MaxWidth=width;
   label.TextWrapping=TextWrapping.NoWrap;label.TextTrimming=TextTrimming.CharacterEllipsis;
   label.ToolTip=value;return label;
  }
  static Border Chip(string name,string color=Blue,string bg=Select){
   var item=Box(T(name,12,color,true),bg,8,0,null);
   item.Padding=M(9,5,9,5);item.VerticalAlignment=VerticalAlignment.Center;return item;
  }
  void Trail(Canvas c,string d,int period){
   var line=Draw(c,d,null,"#85DBF0FF",1.2);
   line.StrokeDashArray=new DoubleCollection{3,4};
   var light=Draw(c,d,null,"#F3FAFF",2.6);
   light.StrokeDashCap=PenLineCap.Round;
   light.StrokeDashArray=new DoubleCollection{4,151};
   light.StrokeDashOffset=-45;
   Loop(light,light,Shape.StrokeDashOffsetProperty,0,-155,period);
  }
  void Beacon(Canvas c,double x,double y){
   var pulse=Disc(c,x,y,10,"#5077F8EF");
   pulse.RenderTransformOrigin=new Point(.5,.5);
   var scale=new ScaleTransform();pulse.RenderTransform=scale;
   Loop(pulse,scale,ScaleTransform.ScaleXProperty,.65,1.3,1.45,true);
   Loop(pulse,scale,ScaleTransform.ScaleYProperty,.65,1.3,1.45,true);
   Disc(c,x,y,4,"#85FFF4","#F3FFFE",1.6);
  }
  // Layered landscape in a fixed coordinate space. No map tiles or remote assets.
  Canvas Vista(bool tall,bool active=false){
   var w=tall?444:704;
   var h=tall?660:216;
   var sky=new Canvas{Width=w,Height=h,Clip=new RectangleGeometry(new Rect(0,0,w,h),tall?0:21,tall?0:21),
     Background=active?Grad("#0C4E91","#10ACAC",28):Grad("#153C9C","#5862F1",21),IsHitTestVisible=false};
   var c=new Canvas{Width=704,Height=216};
   if(tall){
    sky.Background=Grad("#0D2466","#5968F9",57);
    c.RenderTransform=new ScaleTransform(1.55,1.55);
    Place(sky,c,-637,325);
   }else Place(sky,c,0,0);
   var rnd=new Random(934);
   for(int i=0;i<(tall?97:48);i++)Disc(sky,rnd.Next(w),rnd.Next(h),i%7==0?1.3:.7,i%3==0?"#A1FFFFFF":"#57FFFFFC");
   Halo(c,567,106,204,active?"#B086FFF4":"#A8DE9BFF");
   Halo(c,653,115,146,active?"#80A9F4EF":"#E7FFCBB1");
   Halo(c,403,147,190,"#A660C8F9");
   double sunX=tall?605:632,sunY=tall?87:92;
   Disc(c,sunX,sunY,51,null,"#24FFFFFF");
   Disc(c,sunX,sunY,38,null,"#43FFFFFF");
   Disc(c,sunX,sunY,29,null).Fill=Grad("#FFFEED","#72FFE3C9",90);
   // High clouds and faint ridge lines.
   Draw(c,"M300,129 C370,99 468,115 598,101 L514,107 L424,120 Z",B("#39EDF6FF"));
   Draw(c,"M442,84 L533,77 L578,80 L510,82 Z M584,66 L674,59 L732,61 L625,65 Z",B("#42F4FBFF"));
   Draw(c,"M138,143 L224,117 L244,121 L295,97 L314,102 L326,98 L387,126 L436,109 L454,114 L501,90 L556,119 L608,86 L685,101 L704,94 V216 H138Z",Grad("#C1DCFF","#5489ED",90));
   Draw(c,"M198,177 L278,144 L323,149 L390,112 L408,114 L465,79 L542,131 L589,110 L643,126 L704,101 V216 H198Z",Grad("#87C0FB","#4D66CF",85));
   Draw(c,"M219,187 L334,150 L365,128 L377,131 L418,109 L430,94 L447,88 L465,66 L488,84 L495,86 L515,106 L543,106 L569,124 L602,132 L656,104 L708,121 V216 H219Z",Grad("#699FFB","#344FB7",75));
   Draw(c,"M465,66 L448,104 L435,111 L427,124 L395,141 L422,113 L391,127 L430,94 L447,88Z",B("#AFDFFF"));
   Draw(c,"M465,66 L488,84 L495,86 L515,106 L534,113 L488,97 L480,88 L475,89 L464,80 L452,90Z",B("#CDEAFF"));
   Draw(c,"M465,80 L458,116 L437,143 L457,129 L469,122 L485,137 L503,141 L487,120Z",B("#4579E1"));
   Draw(c,"M465,66 L452,83 L431,96 L442,96 L427,111 L449,96 L463,81 L471,86 L484,88 L477,81 L494,90 Z",B("#F3F5FF"));
   Draw(c,"M200,165 L292,152 L345,155 L385,143 L419,149 L488,127 L553,146 L619,133 L645,140 L704,118 L704,216 H200 Z",Grad("#4B77DC","#204296",60));
   Draw(c,"M258,141 C357,144 422,163 527,154 C606,149 623,142 704,124 V216 H258 Z",Grad("#8BDCF6","#4866C8",92));
   Draw(c,"M315,152 L568,154 L441,159 L539,163 L495,167 L553,173 L464,170 L430,162 L357,159 Z",B("#B8EBFF"));
   Draw(c,"M575,145 L680,128 L641,143 L604,145 L627,148 L577,151 L606,147 Z",B("#D1EFFF"));
   Draw(c,"M241,125 C291,117 345,145 376,149 L460,161 L432,165 L454,169 L364,173 L296,165 L239,157 Z",B("#3763C5"));
   Draw(c,"M704,129 C657,151 654,150 619,154 L567,165 L546,168 L589,172 L501,188 L471,205 L704,204 Z",Grad("#385AB6","#112F80",75));
   Draw(c,"M14,170 C181,144 275,137 339,161 L413,177 L444,178 L464,187 L552,204 L588,216 H0Z",Grad("#1C52B7","#18388D",30));
   Draw(c,"M704,151 L647,174 L578,182 L523,198 L433,216 H704 Z",Grad("#274799","#0C2A76",40));
   for(int j=0;j<91;j++){
    var x=535+rnd.Next(181);var y=202-(x-535)*.214+rnd.Next(16);
    double r=(.16+.53*rnd.NextDouble())*(x-506)/201;
    var pine=Draw(c,"M0,0 L-4,13 L-2,12 L-6,21 L-3,20 L-9,30 H9 L3,20 L6,21 L2,12 L4,13 Z",B("#142F7F"));
    pine.RenderTransform=new ScaleTransform(r,r);Canvas.SetLeft(pine,x);Canvas.SetTop(pine,y-r*27);
   }
   Draw(c,"M704,167 L668,176 L620,187 L594,189 L516,211 L481,216 H704 Z",B("#142F7F"));
   if(tall){
    var skyLine=Draw(sky,"M-33,433 C123,370 261,226 507,341",null,"#2FE6FAFF",1);
    skyLine.StrokeDashArray=new DoubleCollection{5,4};
    Trail(sky,"M-10,373 C131,476 308,193 471,280",4);
    Beacon(sky,108,381);Beacon(sky,368,264);
    var plane=Draw(sky,"M0,9 L46,0 L16,19 L11,32 L8,16Z",B("#F3FFFF"));
    Canvas.SetLeft(plane,246);Canvas.SetTop(plane,295);
    var shade=Draw(sky,"M9,15 L46,0 L16,19 L11,32Z",B("#72E4FC"));
    Canvas.SetLeft(shade,246);Canvas.SetTop(shade,295);
    var drift=new TranslateTransform();
    var motion=new TransformGroup();motion.Children.Add(new RotateTransform(-12));motion.Children.Add(drift);
    plane.RenderTransform=shade.RenderTransform=motion;
    Loop(plane,drift,TranslateTransform.YProperty,0,-5,2.7,true);
    var baseLayer=new Border{Width=w,Height=126,Background=Grad("#001647AE","#EA101F5C",90)};
    Place(sky,baseLayer,0,h-126);
   }else{
    var shadow=new Border{Width=492,Height=216,Background=Grad(active?"#0C4E91":"#163C9C","#00143498")};
    Place(c,shadow,0,0);
    var shade=new Border{Width=343,Height=216,Background=Grad(active?"#2200467A":"#56133590","#00143498")};
    Place(c,shade,0,0);
    Trail(c,"M298,127 Q350,21 462,108 T726,78",4);
    Beacon(c,315,100);Beacon(c,462,108);Beacon(c,666,111);
   }
   return sky;
  }
  // A missing quota has no percentage. Leave the ring empty in this case.
  Canvas Meter(){
   var surface=new Canvas{Width=74,Height=74};
   Disc(surface,37,37,31,null,"#E7EEFC",7);
   var arc=new Path{StrokeThickness=7,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
    Data=Geometry.Parse("M37,6 A31,31 0 1 1 36.99,6"),Stroke=Grad("#6084FF","#375DF7",32)};
   surface.Children.Add(arc);
   meterArc=arc;
   percent=Latin("",15,Blue,true);percent.TextAlignment=TextAlignment.Center;
   Place(surface,new Grid{Width=74,Height=74,Children={percent}},0,0);
   return surface;
  }
  Path meterArc;
  static readonly DependencyProperty MeterFill=DependencyProperty.Register("MeterFill",typeof(double),typeof(Shell),
   new PropertyMetadata(0d,(d,e)=>{
    var self=(Shell)d;
    if(self.meterArc==null)return;
    var progress=Math.Min(1,(double)e.NewValue);
    self.meterArc.Opacity=progress<=0?0:1;
    self.meterArc.StrokeDashArray=new DoubleCollection{progress*(62*Math.PI/7),100};
   }));
  void FillMeter(double value){
   meterArc.Stroke=value>.9?Grad("#FFA44B","#EE5638"):Grad("#6B6CEE","#2875FF",70);
   percent.Foreground=B(value>.9?Warn:Blue);
   if(!preview&&Motion&&IsVisible)BeginAnimation(MeterFill,Ease(value,440));
   else{
    BeginAnimation(MeterFill,null);
    SetValue(MeterFill,value);
   }
   meterArc.Opacity=value<=0?0:1;
   meterArc.StrokeDashArray=new DoubleCollection{(double)GetValue(MeterFill)*(62*Math.PI/7),100};
  }
 }
}
