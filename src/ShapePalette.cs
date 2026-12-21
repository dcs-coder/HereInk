using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HereInk
{
    // Drawing and hit testing use the same local coordinate system. The
    // wheel can move to fit the screen, but never moves the figure's origin.
    internal sealed class ShapePalette : Canvas
    {
        private const double Step=Math.PI/4, Inner=55, Outer=132, LabelRadius=94, MarginRadius=146;
        private const double SweepSlop=10, SweepReach=Outer+34;
        private static readonly Brush White=Paint(242,248,255), Mint=Paint(144,234,213),
            Muted=Paint(182,199,221), Night=Paint(18,28,44), Tile=Paint(35,50,72),
            AccentInk=Paint(14,51,55), Red=Paint(249,38,61);
        private static readonly Typeface Font=new Typeface(new FontFamily("Microsoft YaHei UI, Segoe UI"),
            FontStyles.Normal,FontWeights.Medium,FontStretches.Normal);

        private static SolidColorBrush Paint(byte r,byte g,byte b)
        {
            var brush=new SolidColorBrush(Color.FromRgb(r,g,b));
            brush.Freeze();
            return brush;
        }
        private static Point Polar(double angle,double radius)
        {
            return new Point(Math.Sin(angle)*radius,-Math.Cos(angle)*radius);
        }
        private static void Text(DrawingContext dc,string value,double size,Brush ink,double x,double y)
        {
            var label=new FormattedText(value,CultureInfo.GetCultureInfo("zh-CN"),
                System.Windows.FlowDirection.LeftToRight,Font,size,ink,1.0);
            dc.DrawText(label,new Point(x-label.Width/2,y-label.Height/2));
        }

        // Round each end of the radial separators, keeping a constant
        // two-DIP seam from the inner ring all the way to the outside.
        private static Geometry Wedge(double angle)
        {
            double a=angle-Step/2,b=angle+Step/2;
            const double gap=1.15,corner=5;
            double i=gap/Inner,o=gap/Outer,di=(gap+corner)/Inner,dO=(gap+corner)/Outer;
            var path=new StreamGeometry();
            using(var c=path.Open()) {
                c.BeginFigure(Polar(a+dO,Outer),true,true);
                c.ArcTo(Polar(b-dO,Outer),new Size(Outer,Outer),0,false,SweepDirection.Clockwise,true,false);
                c.QuadraticBezierTo(Polar(b-o,Outer),Polar(b-o,Outer-corner),true,false);
                c.LineTo(Polar(b-i,Inner+corner),true,false);
                c.QuadraticBezierTo(Polar(b-i,Inner),Polar(b-di,Inner),true,false);
                c.ArcTo(Polar(a+di,Inner),new Size(Inner,Inner),0,false,SweepDirection.Counterclockwise,true,false);
                c.QuadraticBezierTo(Polar(a+i,Inner),Polar(a+i,Inner+corner),true,false);
                c.LineTo(Polar(a+o,Outer-corner),true,false);
                c.QuadraticBezierTo(Polar(a+o,Outer),Polar(a+dO,Outer),true,false);
            }
            path.Freeze();
            return path;
        }
        private sealed class Segment
        {
            internal readonly FigureKind Kind;
            internal readonly Point Position;
            internal readonly DrawingGroup Normal,Hot;
            internal Segment(FigureKind kind,string name,Geometry icon)
            {
                Kind=kind;
                double angle=(int)kind*Step;
                Position=Polar(angle,LabelRadius);
                var cell=Wedge(angle);
                Normal=Build(name,cell,icon,false);
                Hot=Build(name,cell,icon,true);
            }
            private DrawingGroup Build(string name,Geometry cell,Geometry icon,bool hot)
            {
                var group=new DrawingGroup();
                using(var dc=group.Open()) {
                    dc.DrawGeometry(hot?Mint:Tile,null,cell);
                    var stroke=new Pen(hot?AccentInk:White,2.05) {
                        LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round
                    };
                    dc.PushTransform(new TranslateTransform(Position.X,Position.Y-10));
                    dc.DrawGeometry(null,stroke,icon);
                    dc.Pop();
                    Text(dc,name,13,hot?AccentInk:White,Position.X,Position.Y+13);
                }
                group.Freeze();
                return group;
            }
        }
        private static readonly Segment[] Items={
            new Segment(FigureKind.Rectangle,"矩形",new RectangleGeometry(new Rect(-12,-8,24,16),2,2)),
            new Segment(FigureKind.Circle,"圆形",new EllipseGeometry(new Point(),10,10)),
            new Segment(FigureKind.Triangle,"三角形",Geometry.Parse("M0,-10 L11,9 -11,9 Z")),
            new Segment(FigureKind.Ellipse,"椭圆",new EllipseGeometry(new Point(),13,8)),
            new Segment(FigureKind.Square,"正方形",new RectangleGeometry(new Rect(-9,-9,18,18),1.5,1.5)),
            new Segment(FigureKind.Diamond,"菱形",Geometry.Parse("M0,-11 L12,0 0,11 -12,0 Z")),
            new Segment(FigureKind.Line,"直线",Geometry.Parse("M-10,9 L10,-9")),
            new Segment(FigureKind.Arrow,"箭头",Geometry.Parse("M-10,9 L10,-9 M-1,-9 H10 V2"))
        };
        private static readonly DrawingGroup Wheel=BuildWheel();
        private static readonly DrawingGroup ClickHint=Hint("左键选择"),
            SlideHint=Hint("滑动选择"), ReleaseHint=Hint("松开选中");
        private static DrawingGroup Hint(string text)
        {
            var group=new DrawingGroup();
            using(var dc=group.Open()) Text(dc,text,14,Mint,0,-20);
            group.Freeze();
            return group;
        }
        private static DrawingGroup BuildWheel()
        {
            var group=new DrawingGroup();
            using(var dc=group.Open()) {
                for(int k=9;k>=1;k--) {
                    var b=new SolidColorBrush(Color.FromArgb((byte)(2+(10-k)*1.25),7,16,31));
                    dc.DrawEllipse(b,null,new Point(0,3),Outer+3+k,Outer+3+k);
                }
                dc.DrawEllipse(Night,new Pen(Paint(91,110,136),1.1),new Point(),Outer+3,Outer+3);
                dc.DrawEllipse(null,new Pen(Paint(70,89,113),1),new Point(),Inner-4,Inner-4);
                Text(dc,"右键取消",12.5,Muted,0,20);
                var rule=new Pen(Paint(67,85,109),1);
                dc.DrawLine(rule,new Point(-35,0),new Point(-14,0));
                dc.DrawLine(rule,new Point(14,0),new Point(35,0));
            }
            group.Freeze();
            return group;
        }
        private Point hub,anchor,pressPoint;
        private double scale;
        private bool sweeping;
        private FigureKind? hovered,choice;
        internal ShapePalette()
        {
            HorizontalAlignment=HorizontalAlignment.Stretch;
            VerticalAlignment=VerticalAlignment.Stretch;
            IsHitTestVisible=false;
            ClipToBounds=true;
        }
        private static double Clamp(double p,double low,double high) { return Math.Max(low,Math.Min(p,high)); }
        internal void Open(Point point,Size viewport,bool pressed=false)
        {
            hovered=choice=null;
            sweeping=pressed;
            pressPoint=point;
            scale=0;
            InvalidateVisual();
            double w=viewport.Width,h=viewport.Height;
            if(!(w>0 && h>0) || double.IsInfinity(w) || double.IsInfinity(h)) return;
            scale=Math.Min(1,Math.Min(w,h)/(2*MarginRadius));
            double margin=MarginRadius*scale;
            hub=new Point(Clamp(point.X,margin,w-margin),Clamp(point.Y,margin,h-margin));
            double dot=6*scale;
            anchor=new Point(Clamp(point.X,dot,w-dot),Clamp(point.Y,dot,h-dot));
        }
        internal FigureKind? Hit(Point p)
        {
            if(scale<=0) return null;
            // At an edge the wheel may have moved an entire sector under
            // the press. Always measure jitter from the actual press, but
            // measure the chosen direction from the visible wheel center.
            if(sweeping && (p-pressPoint).LengthSquared<=SweepSlop*SweepSlop) return null;
            Vector v=(p-hub)/scale;
            double reach=sweeping ? SweepReach : Outer;
            if(v.LengthSquared<Inner*Inner || v.LengthSquared>reach*reach) return null;
            double angle=Math.Atan2(v.X,-v.Y);
            int index=(int)Math.Floor(angle/Step+.5);
            return Items[(index+Items.Length)%Items.Length].Kind;
        }
        internal void Press(Point p)
        {
            sweeping=false;
            hovered=choice=Hit(p);
            InvalidateVisual();
        }
        internal FigureKind? Release(Point p)
        {
            // The final packet can arrive without a preceding move. A
            // regular click still has to end on the same sector it began on.
            var hit=Hit(p);
            bool accept=sweeping || choice==hit;
            hovered=sweeping ? null : hit;
            sweeping=false;
            choice=null;
            InvalidateVisual();
            return accept ? hit : null;
        }
        internal Point Center(FigureKind kind)
        {
            int index=(int)kind;
            if(index<0 || index>=Items.Length) throw new ArgumentOutOfRangeException("kind");
            var p=Items[index].Position;
            return hub+new Vector(p.X*scale,p.Y*scale);
        }
        internal void Hover(Point p)
        {
            var next=Hit(p);
            if(next==hovered) return;
            hovered=next;
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            if(scale<=0) return;
            dc.PushTransform(new MatrixTransform(scale,0,0,scale,hub.X,hub.Y));
            dc.DrawDrawing(Wheel);
            dc.DrawDrawing(!sweeping ? ClickHint : hovered.HasValue ? ReleaseHint : SlideHint);
            foreach(var item in Items) dc.DrawDrawing(item.Kind==hovered?item.Hot:item.Normal);
            dc.Pop();
            // Show the real press point without covering a shifted menu label.
            double distance=(anchor-hub).Length/scale;
            if(distance<10 || distance>Outer+3) {
                dc.DrawEllipse(Brushes.White,new Pen(Night,scale),anchor,5.5*scale,5.5*scale);
                dc.DrawEllipse(Red,null,anchor,3.6*scale,3.6*scale);
            }
        }
    }
}
