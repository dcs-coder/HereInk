using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using SD = System.Drawing;

namespace HereInk
{
    // Two small, passive windows. Coordinates passed by the pen are already
    // screen pixels, including negative coordinates on secondary monitors.
    internal sealed class VirtualTip : IDisposable
    {
        private sealed class Passive : Window
        {
            internal readonly IntPtr Handle;

            internal Passive(string title, FrameworkElement content)
            {
                Title=title;
                WindowStyle=WindowStyle.None;
                AllowsTransparency=true;
                Background=Brushes.Transparent;
                ResizeMode=ResizeMode.NoResize;
                ShowActivated=false;
                IsHitTestVisible=false;
                Focusable=false;
                ShowInTaskbar=false;
                Topmost=true;
                WindowStartupLocation=WindowStartupLocation.Manual;
                Left=Top=0;
                if(content is Target) { SizeToContent=SizeToContent.Manual; Width=Height=2*Target.Radius; }
                else SizeToContent=SizeToContent.WidthAndHeight;
                Content=content;
                Handle=new WindowInteropHelper(this).EnsureHandle();
                Native.SetWindowLong(Handle,Native.ExStyle,Native.GetWindowLong(Handle,Native.ExStyle)
                    | Native.ToolWindow | Native.NoActivate | Native.Through);
                HwndSource.FromHwnd(Handle).AddHook(PassThrough);
            }

            private static IntPtr PassThrough(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled)
            {
                if(msg==0x84) { handled=true; return new IntPtr(-1); } // HTTRANSPARENT
                if(msg==0x21) { handled=true; return new IntPtr(3); }  // MA_NOACTIVATE
                return IntPtr.Zero;
            }

            internal double Scale { get { return PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice.M11; } }
            internal void Position(int x,int y)
            {
                if(Content is Target && IsVisible) {
                    int size=(int)Math.Round(2*Target.Radius*Scale);
                    Native.SetWindowPos(Handle,Native.TopMost,x,y,size,size,0x210);
                } else Native.SetWindowPos(Handle,Native.TopMost,x,y,0,0,0x211);
            }
        }

        private sealed class Target : FrameworkElement
        {
            internal const int Radius=16;
            private static readonly Brush Red=new SolidColorBrush(Color.FromRgb(249,38,61));
            private static readonly Pen Shade=new Pen(new SolidColorBrush(Color.FromArgb(165,10,19,35)),5.6);
            private static readonly Pen Halo=new Pen(Brushes.White,4.1);
            private static readonly Pen Rim=new Pen(Red,1.85);
            private static readonly Pen Edge=new Pen(Brushes.White,1.5);
            private bool pressed;

            static Target() { Red.Freeze(); Shade.Freeze(); Halo.Freeze(); Rim.Freeze(); Edge.Freeze(); }
            internal Target() { Width=Height=2*Radius; }
            internal bool Pressed
            {
                set { if(value!=pressed) { pressed=value; InvalidateVisual(); } }
            }
            protected override void OnRender(DrawingContext dc)
            {
                var center=new Point(Radius,Radius);
                // The centre dot, not the surrounding ring, is the pen point.
                if(!pressed)
                {
                    dc.DrawEllipse(null,Shade,center,9.5,9.5);
                    dc.DrawEllipse(null,Halo,center,9.5,9.5);
                    dc.DrawEllipse(null,Rim,center,9.5,9.5);
                }
                dc.DrawEllipse(Red,Edge,center,pressed?3.5:2.6,pressed?3.5:2.6);
            }
        }

        private static FrameworkElement BuildHint(string exitKey,InkOptions controls)
        {
            var row=new StackPanel { Orientation=Orientation.Horizontal };
            row.Children.Add(new System.Windows.Shapes.Ellipse {
                Width=9, Height=9, Fill=new SolidColorBrush(Color.FromRgb(255,67,93)),
                Stroke=Brushes.White, StrokeThickness=1.2, Margin=new Thickness(0,0,6,0)
            });
            string quit=(controls.SwapButtons?"中键":"右键")+(string.IsNullOrWhiteSpace(exitKey)?"":"或 "+exitKey+" ")+"退出";
            var hints=new System.Collections.Generic.List<string>{"双光标","左键画","双击写字"};
            if(controls.HoldMs>0) hints.Add("长按滑选图形");
            if(controls.FixMs>0) hints.Add("按住停 "+(controls.FixMs/1000.0)+" 秒变黄固定");
            hints.Add(controls.SwapButtons?"右键清除":"中键清除");
            hints.Add(quit);
            foreach(string label in hints)
            {
                bool title=label=="双光标";
                if(!title) row.Children.Add(new Border {
                    Background=new SolidColorBrush(Color.FromRgb(77,92,114)), Width=1, Height=13,
                    Margin=new Thickness(10,0,10,0)
                });
                row.Children.Add(new TextBlock {
                    Text=label, FontFamily=new FontFamily("Microsoft YaHei UI"), FontSize=12.5,
                    FontWeight=title?FontWeights.SemiBold:FontWeights.Normal,
                    Foreground=title?new SolidColorBrush(Color.FromRgb(144,234,213)):Brushes.White
                });
            }
            TextOptions.SetTextFormattingMode(row,TextFormattingMode.Display);
            return new Border {
                Child=row, CornerRadius=new CornerRadius(12), Padding=new Thickness(11,6,11,6),
                Background=new SolidColorBrush(Color.FromRgb(24,34,52)),
                BorderBrush=new SolidColorBrush(Color.FromRgb(99,113,138)), BorderThickness=new Thickness(1)
            };
        }

        private readonly Target marker=new Target();
        private readonly Passive tip, hint;
        private readonly SD.Rectangle bounds;
        private SD.Rectangle avoid;
        private SD.Point hintPosition;
        private int offset;
        private bool disposed, hideHint;
        internal IntPtr Handle { get { return disposed?IntPtr.Zero:tip.Handle; } }
        internal IntPtr HintHandle { get { return disposed?IntPtr.Zero:hint.Handle; } }

        internal VirtualTip(SD.Rectangle bounds,string exitKey,InkOptions controls=null)
        {
            this.bounds=bounds;
            tip=new Passive("圈这里 · 虚拟笔尖",marker);
            try {
                hint=new Passive("圈这里 · 双光标",new Viewbox {
                    Child=BuildHint(exitKey,controls??new InkOptions()), Stretch=Stretch.Uniform, StretchDirection=StretchDirection.DownOnly
                });
            }
            catch { tip.Close(); throw; }
        }

        private void Start(SD.Point pt)
        {
            // Place each HWND on its target monitor before measuring DIPs.
            hint.Position(bounds.Left+1,bounds.Top+1);
            tip.Position(pt.X,pt.Y);
            hint.Show();
            double scale=hint.Scale;
            int gap=(int)Math.Round(14*scale);
            hint.MaxWidth=Math.Max(1,(bounds.Width-2*gap)/scale);
            hint.UpdateLayout();
            hintPosition=new SD.Point(bounds.Left+gap,bounds.Top+gap);
            hint.Position(hintPosition.X,hintPosition.Y);
            avoid=new SD.Rectangle(hintPosition.X,hintPosition.Y,(int)Math.Ceiling(hint.ActualWidth*scale),
                (int)Math.Ceiling(hint.ActualHeight*scale));
            int pad=(int)Math.Ceiling((Target.Radius+8)*scale);
            avoid.Inflate(pad,pad);
            tip.Show();
            offset=(int)Math.Round(Target.Radius*tip.Scale);
        }

        internal void MoveTo(SD.Point pt,bool down)
        {
            if(disposed) return;
            marker.Pressed=down;
            if(!tip.IsVisible) Start(pt);
            if(hideHint || avoid.Contains(pt)) { if(hint.IsVisible) hint.Hide(); }
            else if(!hint.IsVisible) { hint.Show(); hint.Position(hintPosition.X,hintPosition.Y); }
            tip.Position(pt.X-offset,pt.Y-offset);
        }

        internal void Editing(bool value,SD.Point location)
        {
            hideHint=value;
            MoveTo(location,false);
        }
        public void Dispose()
        {
            if(disposed) return;
            disposed=true;
            try { tip.Close(); } finally { hint.Close(); }
        }
    }
}
