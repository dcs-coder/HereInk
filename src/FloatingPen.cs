using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;
using SD = System.Drawing;

namespace HereInk
{
    internal sealed class FloatingPen : Window
    {
        private readonly FrameworkElement view;
        private readonly Button erase;
        private readonly IntPtr hwnd;
        private SD.Point? rightAnchor;
        private SD.Point dragStart, windowStart;
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);
        [StructLayout(LayoutKind.Sequential)] struct NativeRect { internal int L,T,R,B; }
        private volatile object region;
        internal bool Contains(SD.Point position)
        {
            object r=region;
            return r!=null && ((SD.Rectangle)r).Contains(position);
        }
        internal FloatingPen(Action draw, Action clear, Action leave, Action text, Action dual,string dualKey,Action settings=null,bool swap=false)
        {
            Title = "圈这里 · 画笔和清除笔迹";
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false; Topmost = true; ShowActivated = false;
            Background = System.Windows.Media.Brushes.Transparent; AllowsTransparency = true;
            WindowStartupLocation = WindowStartupLocation.Manual; Left = 0; Top = 0;
            SizeToContent = SizeToContent.Manual;
            view = Native.Load("Float.xaml");
            Content = view;
            MeasureView();
            erase = (Button)view.FindName("Erase");
            var parallel=(Button)view.FindName("Dual");
            UpdateHint(dualKey,swap);
            ((Button)view.FindName("Settings")).Click+=delegate {
                if(settings!=null) Dispatcher.BeginInvoke(DispatcherPriority.Background,settings);
            };
            parallel.Click += delegate { Dispatcher.BeginInvoke(DispatcherPriority.Background,dual); };
            ((Button)view.FindName("Draw")).Click += delegate { Dispatcher.BeginInvoke(DispatcherPriority.Background,draw); };
            ((Button)view.FindName("TypeNote")).Click += delegate { text(); };
            erase.Click += delegate { clear(); };
            ((Button)view.FindName("Leave")).Click += delegate { leave(); };
            var grip = (Border)view.FindName("Grip");
            grip.MouseLeftButtonDown += delegate(object o, MouseButtonEventArgs e) {
                NativeRect r;
                if (!GetWindowRect(hwnd,out r)) return;
                dragStart = Forms.Cursor.Position; windowStart = new SD.Point(r.L, r.T);
                grip.CaptureMouse(); e.Handled = true;
            };
            grip.MouseMove += delegate(object o, MouseEventArgs e) {
                if (!grip.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
                SD.Point pointer = Forms.Cursor.Position;
                Native.SetWindowPos(hwnd,Native.TopMost,windowStart.X+pointer.X-dragStart.X,windowStart.Y+pointer.Y-dragStart.Y,0,0,0x11);
            };
            grip.MouseLeftButtonUp += delegate { if (grip.IsMouseCaptured) grip.ReleaseMouseCapture(); };
            grip.LostMouseCapture += delegate {
                NativeRect r;
                if (GetWindowRect(hwnd,out r)) { rightAnchor = new SD.Point(r.R-1,r.T); MoveToAnchor(); }
            };
            hwnd = new WindowInteropHelper(this).EnsureHandle();
            Native.SetWindowLong(hwnd,Native.ExStyle,Native.GetWindowLong(hwnd,Native.ExStyle)|Native.NoActivate|Native.ToolWindow);
            HwndSource.FromHwnd(hwnd).AddHook(Hook);
            IsVisibleChanged += delegate { if(!IsVisible) region=null; };
            SizeChanged += delegate { if (IsVisible && !grip.IsMouseCaptured) MoveToAnchor(); };
        }
        private IntPtr Hook(IntPtr h, int m, IntPtr w, IntPtr l, ref bool handled)
        {
            if (m == 0x21) { handled = true; return new IntPtr(3); }
            return IntPtr.Zero;
        }
        private void MoveToAnchor()
        {
            if (!IsVisible) return;
            SD.Rectangle area = rightAnchor.HasValue ? Forms.Screen.FromPoint(rightAnchor.Value).WorkingArea : Forms.Screen.PrimaryScreen.WorkingArea;
            var src = PresentationSource.FromVisual(this);
            if (src == null || src.CompositionTarget == null) return;
            double scale = src.CompositionTarget.TransformToDevice.M11;
            int width = (int)Math.Ceiling(ActualWidth*scale), height=(int)Math.Ceiling(ActualHeight*scale);
            var at = rightAnchor ?? new SD.Point(area.Right-(int)(18*scale), area.Top+(int)(100*scale));
            int x = Math.Max(area.Left, Math.Min(area.Right-width,at.X-width+1));
            int y = Math.Max(area.Top, Math.Min(area.Bottom-height,at.Y));
            Native.SetWindowPos(hwnd,Native.TopMost,x,y,0,0,0x11);
            region = new SD.Rectangle(x,y,width,height);
        }
        private void MeasureView()
        {
            // A hidden WPF window can retain the previous child widths when
            // the text and button visibility change in the same dispatcher turn.
            InvalidateTree(view);
            view.InvalidateMeasure();
            view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Width = view.DesiredSize.Width;
            Height = view.DesiredSize.Height;
        }
        private static void InvalidateTree(DependencyObject node)
        {
            for (int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)
                InvalidateTree(System.Windows.Media.VisualTreeHelper.GetChild(node,i));
            var element=node as UIElement;
            if(element!=null) element.InvalidateMeasure();
        }
        private string mouseHint;
        internal void UpdateHint(string dualKey,bool swap)
        {
            mouseHint=swap ? "右键清空，中键退出" : "中键清空，右键退出";
            ((Button)view.FindName("Dual")).ToolTip="用红色笔尖画图，系统鼠标独立操作。"+
                mouseHint+(dualKey==null?"":"  ·  "+dualKey);
        }
        internal void Present(bool hasInk, bool ready=false, bool canEscape=true,bool busy=false,bool mic=false)
        {
            erase.Visibility = hasInk && !busy ? Visibility.Visible : Visibility.Collapsed;
            var label=(TextBlock)view.FindName("TitleText");
            label.Text=busy ? "鼠标忙 · 暂停绘制" : mic ? "语音中 · 双光标" : ready ? "可直接续画" : "画笔";
            ((Button)view.FindName("Draw")).ToolTip=mic ? "Skydive 正在使用麦克风，点击回到双光标" : ready ? mouseHint+"。按住 Alt 可临时放行点击" : "点击开始绘画，双击写字。"+mouseHint;
            label.Foreground=busy ? System.Windows.Media.Brushes.Wheat : ready ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(144,234,213)) : System.Windows.Media.Brushes.White;
            ((Button)view.FindName("Draw")).MinWidth=busy || mic ? 154 : ready ? 116 : 71;
            ((Button)view.FindName("TypeNote")).Visibility=busy || mic ? Visibility.Collapsed : Visibility.Visible;
            ((Button)view.FindName("Settings")).Visibility=busy ? Visibility.Collapsed : Visibility.Visible;
            ((Button)view.FindName("Dual")).Visibility=busy ? Visibility.Collapsed : Visibility.Visible;
            ((Border)view.FindName("Grip")).Visibility=busy ? Visibility.Collapsed : Visibility.Visible;
            var leave=(Button)view.FindName("Leave");
            leave.Visibility=ready && !busy ? Visibility.Visible : Visibility.Collapsed;
            leave.Content=canEscape ? "退出 Esc" : "退出续画";
            int style=Native.GetWindowLong(hwnd,Native.ExStyle);
            Native.SetWindowLong(hwnd,Native.ExStyle,busy ? style | Native.Through : style & ~Native.Through);
            IsHitTestVisible=!busy;
            MeasureView();
            if (!IsVisible) Show();
            UpdateLayout(); MoveToAnchor();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(MoveToAnchor));
        }
    }
}
