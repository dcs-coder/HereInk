using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using SD = System.Drawing;

namespace HereInk
{
    internal static class Native
    {
        internal const int ExStyle = -20;
        internal const int Through = 0x20, NoActivate = 0x08000000, ToolWindow = 0x80;
        [DllImport("user32.dll")] internal static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] internal static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr window, int id, uint mods, uint key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
        internal static readonly IntPtr TopMost = new IntPtr(-1);

        internal static FrameworkElement Load(string name)
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                return (FrameworkElement)XamlReader.Load(stream);
        }
    }

    internal sealed class InkSurface : FrameworkElement
    {
        public readonly List<Mark> Marks = new List<Mark>();
        public Mark Current;
        public bool Drawing;
        private static readonly Brush CaptureSurface = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        protected override void OnRender(DrawingContext dc)
        {
            // Nonzero alpha only while editing. No screenshot or desktop texture.
            if (Drawing) dc.DrawRectangle(CaptureSurface, null, new Rect(RenderSize));
            Mark.DrawAll(dc, Marks);
            if (Current != null) Current.Draw(dc);
        }
    }

    internal sealed class Preferences
    {
        public InkTool Tool = InkTool.Pen;
        public int ColorIndex;
        public int WidthIndex = 1;
        public bool Top;
        public readonly Color[] Colors = { Color.FromRgb(249,38,61), Color.FromRgb(0,126,255),
                                         Color.FromRgb(0,184,116), Color.FromRgb(152,81,240) };
        public readonly double[] Widths = { 2.5, 4.5, 7 };
    }

    internal sealed partial class InkWindow : Window
    {
        internal readonly InkSurface Surface = new InkSurface();
        internal readonly SD.Rectangle BoundsPx;
        internal readonly FrameworkElement Bar;
        internal IntPtr Hwnd;
        internal bool Editing { get; private set; }
        internal bool Multi { get; private set; }
        internal double Scale { get { return PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice.M11; } }
        internal event Action Canceled;
        internal event Action StrokeStarted, Pinned, ReturnToTools;
        internal long LastRelease { get; private set; }
        internal bool RoutedStroke;
        // Only immutable screen rectangles are read from the pointer thread.
        private volatile object barArea;
        internal bool OverTools(SD.Point point)
        {
            object b=barArea;
            return b!=null && ((SD.Rectangle)b).Contains(point);
        }
        private void UpdateBarArea()
        {
            if (!RoutedStroke || closing || !Bar.IsVisible || !Bar.IsLoaded || !IsVisible)
            { barArea=null; return; }
            Point a=Bar.PointToScreen(new Point());
            Point b=Bar.PointToScreen(new Point(Bar.ActualWidth,Bar.ActualHeight));
            barArea=SD.Rectangle.FromLTRB((int)Math.Floor(a.X),(int)Math.Floor(a.Y),
                (int)Math.Ceiling(b.X),(int)Math.Ceiling(b.Y));
        }
        private readonly Preferences prefs;
        private readonly Brush selected = new SolidColorBrush(Color.FromRgb(62,87,115));
        private IntPtr previous;
        private bool closing;
        private bool finishing;
        private bool initialized;
        private readonly DispatcherTimer multiPause = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        private Button ButtonFor(string id) { return (Button)Bar.FindName(id); }
        private void OnButton(string id, Action action) { ButtonFor(id).Click += delegate { action(); }; }

        internal InkWindow(Preferences settings, SD.Rectangle bounds)
        {
            prefs = settings;
            BoundsPx = bounds;
            previous = Native.GetForegroundWindow();
            Title = "圈这里 · 屏幕标注";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowInTaskbar = false;
            Topmost = true;
            Width = 100; Height = 100;
            Left = 0; Top = 0;
            Grid grid = new Grid();
            Surface.Cursor = Cursors.Cross;
            grid.Children.Add(Surface);
            Bar = Native.Load("Bar.xaml");
            Bar.LayoutUpdated += delegate { if (RoutedStroke && Surface.Current==null) UpdateBarArea(); };
            var fit = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Center, Child = Bar };
            grid.Children.Add(fit);
            Content = grid;
            foreach (InkTool mode in Enum.GetValues(typeof(InkTool)))
            {
                InkTool captured = mode;
                OnButton(mode.ToString(), delegate { SetTool(captured); });
            }
            OnButton("MoveBar", SwapBar);
            OnButton("TypeNote",SelectText);
            OnButton("Color", ChangeColor);
            OnButton("Thickness", ChangeWidth);
            OnButton("Undo", Undo);
            OnButton("Multi", ToggleMulti);
            multiPause.Tick += delegate {
                multiPause.Stop();
                if (!closing && !TextMode && Editing && Surface.Current == null && Surface.Marks.Count != 0) Finish();
            };
            OnButton("Cancel", delegate { if (Shaping) CancelShape(); else if (TextMode) EndText(false); else Cancel(); });
            Surface.MouseLeftButtonDown += delegate(object o, MouseButtonEventArgs e) {
                if (!Editing || RoutedStroke || e.ButtonState != MouseButtonState.Pressed) return;
                e.Handled = true;
                if(TextMode) {
                    if(Editor!=null && !composing && !String.IsNullOrWhiteSpace(Editor.Text)) {
                        if(Surface.CaptureMouse()) PressNote(ReplyGate.Now);
                    } else EditAt(e.GetPosition(Surface));
                    return;
                }
                if (Surface.CaptureMouse()) BeginStroke(e.GetPosition(Surface));
            };
            Surface.MouseMove += delegate(object o, MouseEventArgs e) {
                if (RoutedStroke) return;
                if (Shaping) { ContinueStroke(e.GetPosition(Surface)); return; }
                if (Surface.Current != null && e.LeftButton == MouseButtonState.Pressed)
                    ContinueStroke(e.GetPosition(Surface));
            };
            Surface.MouseLeftButtonUp += delegate(object o, MouseButtonEventArgs e) {
                if(TextMode && Surface.IsMouseCaptured) {
                    e.Handled=true;
                    ReleaseCapture();
                    if(noteTimer!=null && ReplyGate.Now>=noteDue) ReleaseNote(ReplyGate.Now);
                    else {
                        StopNoteHold();
                        EditAt(e.GetPosition(Surface));
                    }
                    return;
                }
                if (RoutedStroke || (Surface.Current == null && !Shaping)) return;
                e.Handled = true;
                EndStroke(e.GetPosition(Surface), (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            };
            Surface.LostMouseCapture += delegate {
                if (releasing || RoutedStroke || closing) return;
                StopNoteHold();
                if (Shaping) { CancelShape(); return; }
                StopDwell(); StopHold();
                if (Surface.Current != null) { Surface.Current = null; Refresh(); WaitForNextStroke(); }
            };
            // Toolbar text entry and one-shot drawing do not use the pen hook.
            // Pair the press and release here too, including over the editor.
            MouseButton? localButton=null;
            bool wasText=false, wasShape=false;
            PreviewMouseDown += delegate(object o,MouseButtonEventArgs e) {
                if(!Editing || RoutedStroke || VirtualText ||
                   (e.ChangedButton!=MouseButton.Middle && e.ChangedButton!=MouseButton.Right)) return;
                localButton=e.ChangedButton;
                wasText=TextMode; wasShape=Shaping;
                e.Handled=true;
            };
            PreviewMouseUp += delegate(object o,MouseButtonEventArgs e) {
                if(localButton!=e.ChangedButton) return;
                localButton=null;
                e.Handled=true;
                if(!Editing || RoutedStroke || VirtualText || wasText!=TextMode || wasShape!=Shaping) return;
                bool middle=e.ChangedButton==MouseButton.Middle;
                if(TextMode) {
                    if(middle) Surface.Marks.Clear();
                    EndText(false,returnToPen:true);
                } else if(Shaping && !middle) CancelShape();
                else if(middle!=(Options!=null && Options.SwapButtons)) {
                    ResetShape(); ResetTap(); multiPause.Stop();
                    Surface.Current=null; Surface.Marks.Clear(); ReleaseCapture(); Refresh();
                } else Cancel();
            };
            PreviewKeyDown += Keys;
            // If the user switches away, never leave an invisible input blocker.
            Deactivated += delegate {
                if (!Editing || RoutedStroke || finishing || closing || !initialized || VirtualText) return;
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate {
                    if (Editing && !RoutedStroke && !IsActive && !closing && !finishing && !VirtualText) {
                        if (TextMode) EndText(false,false); else Cancel();
                    }
                }));
            };
            Closing += delegate { closing = true; StopNoteHold(); ResetShape(); barArea=null; multiPause.Stop(); StopTapTimer(); };
            SourceInitialized += delegate {
                Hwnd = new WindowInteropHelper(this).Handle;
                HwndSource.FromHwnd(Hwnd).AddHook(Hook);
                SetThrough(RoutedStroke && !ShowTools);
                Place();
            };
        }

        private IntPtr Hook(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            if (Editor!=null && (message==0x010D || message==0x010E)) {
                composing = message==0x010D;
                if(composing) StopNoteHold();
            }
            if(RoutedStroke && ShowTools && message==0x84) {
                int packed=unchecked((int)l.ToInt64());
                if(!OverTools(new SD.Point(unchecked((short)packed),unchecked((short)(packed>>16))))) {
                    handled=true; return new IntPtr(-1);
                }
            }
            if ((VirtualText || !Editing || (RoutedStroke && !ShowTools)) && message == 0x84) { handled = true; return new IntPtr(-1); }
            if ((VirtualText || !Editing || (RoutedStroke && !ShowTools)) && message == 0x21) { handled = true; return new IntPtr(3); }
            return IntPtr.Zero;
        }
        private void SetThrough(bool pass)
        {
            int style = Native.GetWindowLong(Hwnd, Native.ExStyle) | Native.ToolWindow;
            int bits = Native.Through | Native.NoActivate;
            Native.SetWindowLong(Hwnd, Native.ExStyle, pass ? style | bits : style & ~bits);
        }
        private void Place()
        {
            Native.SetWindowPos(Hwnd, Native.TopMost, BoundsPx.X, BoundsPx.Y, BoundsPx.Width, BoundsPx.Height, 0x0030);
        }
        private bool ShowTools { get; set; }
        internal void Start(bool tools=true)
        {
            ShowTools=tools;
            Editing=true;
            Surface.Drawing=!RoutedStroke;
            if(RoutedStroke) { ShowActivated=false; IsHitTestVisible=tools; }
            Refresh();
            Show();
            Place();
            if(!RoutedStroke) Activate();
            else { UpdateLayout(); UpdateBarArea(); }
            initialized = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate { if (!closing && Editing) Place(); }));
        }
        internal void AppendStroke()
        {
            // Re-use the same transparent surface. It keeps its normal
            // pass-through style and all previous strokes during the drag.
            if (closing || Editing) return;
            multiPause.Stop();
            Multi=false;
            RoutedStroke=true;
            ShowTools=false;
            Editing=true;
        }
        internal void SetTool(InkTool tool)
        {
            if (Editor!=null) return;
            if (TextMode) {
                TextMode=false;
                Surface.Cursor=Cursors.Cross;
                NotifyTextMode();
                if(ReturnToTools!=null) ReturnToTools();
            }
            prefs.Tool = tool;
            Refresh();
        }
        internal void UseRoutedTools()
        {
            RoutedStroke=true;
            ShowTools=true;
            Surface.Drawing=false;
            SetThrough(false);
            UpdateBarArea();
        }
        private void SwapBar() { prefs.Top = !prefs.Top; Refresh(); }
        private void ChangeColor() { prefs.ColorIndex = (prefs.ColorIndex + 1) % prefs.Colors.Length; Refresh(); }
        private void ChangeWidth() { prefs.WidthIndex = (prefs.WidthIndex + 1) % prefs.Widths.Length; Refresh(); }
        internal void ToggleMulti() { Multi = !Multi; Refresh(); WaitForNextStroke(); }
        private void WaitForNextStroke()
        {
            multiPause.Stop();
            if (Editing && !closing && !TextMode && Surface.Current == null && Surface.Marks.Count > 0) multiPause.Start();
        }
        private void Refresh()
        {
            var host = (Viewbox)Bar.Parent;
            host.VerticalAlignment = prefs.Top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            host.Visibility = Editing && !Shaping && (!RoutedStroke || ShowTools) && Surface.Current == null && Editor==null ? Visibility.Visible : Visibility.Collapsed;
            if (host.Visibility!=Visibility.Visible) barArea=null;
            Surface.InvalidateVisual();
            if (!Editing) return;
            foreach (InkTool tool in Enum.GetValues(typeof(InkTool)))
                ButtonFor(tool.ToString()).Background = !TextMode && prefs.Tool == tool ? selected : Brushes.Transparent;
            ButtonFor("TypeNote").Background = TextMode ? selected : Brushes.Transparent;
            ButtonFor("Multi").Background = Multi ? selected : Brushes.Transparent;
            ButtonFor("Undo").IsEnabled = Surface.Marks.Count > 0;
            ((Ellipse)Bar.FindName("Dot")).Fill = new SolidColorBrush(prefs.Colors[prefs.ColorIndex]);
            var nib = (Ellipse)Bar.FindName("Nib");
            nib.Width = nib.Height = prefs.Widths[prefs.WidthIndex] * 1.9;
            var operation = new [] { "拖动圈选", "按住左键", "拖出箭头", "拖出方框" }[(int)prefs.Tool];
            ((TextBlock)Bar.FindName("Hint")).Text = TextMode ? "单击要标注的位置，输入文字    ·    Esc 取消" : Multi || Surface.Marks.Count > 0 ?
                "工具栏保留 1.5 秒    ·    继续画或切换工具    ·    Esc 取消" :
                operation + "    ·    双击写字    ·    " +
                (Options!=null && Options.ToggleMs>0 ? "长按 Ctrl 或按 Esc 退出" : "Esc 退出");
        }
        private Point Clamp(Point p)
        {
            return new Point(Math.Max(0, Math.Min(Surface.ActualWidth, p.X)), Math.Max(0, Math.Min(Surface.ActualHeight, p.Y)));
        }
        internal void BeginStroke(Point p)
        {
            BeginStrokeAt(p,ReplyGate.Now);
        }
        internal void BeginStrokeAt(Point p,long at)
        {
            if (!Editing || TextMode) return;
            if (Shaping) { ShapeDown(Clamp(p),at); return; }
            if (Surface.Current!=null) return;
            multiPause.Stop();
            BeginTap(Clamp(p),at);
            ArmHold();
            if(RoutedStroke) {
                ShowTools=false;
                IsHitTestVisible=false;
                SetThrough(true);
            }
            Surface.Current = new Mark(prefs.Tool, Clamp(p), prefs.Colors[prefs.ColorIndex], prefs.Widths[prefs.WidthIndex]);
            if (StrokeStarted != null) StrokeStarted();
            Refresh();
        }
        internal void ContinueStroke(Point p)
        {
            ContinueStrokeAt(p,ReplyGate.Now);
        }
        internal void ContinueStrokeAt(Point p,long at)
        {
            p=Clamp(p);
            if (Shaping) {
                if(placing) { if(!FixIfDue(at)) WatchEndpoint(p,at); }
                else FigureHover(p);
                return;
            }
            if (Surface.Current == null || FixIfDue(at)) return;
            if (dwell!=null || (p-pressPoint).LengthSquared>25) {
                StopHold();
                WatchEndpoint(p,at);
            }
            TrackTap(p);
            Surface.Current.Add(p);
            Surface.InvalidateVisual();
        }
        internal void EndStroke(Point p, bool keep)
        {
            EndStrokeAt(p,keep,ReplyGate.Now);
        }
        internal void EndStrokeAt(Point p, bool keep,long at)
        {
            if (!Editing) return;
            if (Shaping) { ShapeUp(Clamp(p),at); return; }
            if (Surface.Current == null) return;
            ContinueStrokeAt(p,at);
            StopDwell();
            if (hold!=null && at-pressedAt>=Options.HoldMs) {
                ShowShapes(pressPoint,true);
                ShapeUp(Clamp(p),at);
                return;
            }
            StopHold();
            LastRelease = ReplyGate.Now;
            if(TryOpenNote(at)) return;
            CommitMark();
            if (!RoutedStroke) Surface.ReleaseMouseCapture();
            if (keep || Multi) {
                if(RoutedStroke) { ShowTools=true; IsHitTestVisible=true; SetThrough(false); }
                Refresh(); WaitForNextStroke();
            } else if(!WaitForDoubleClick()) Finish();
        }
        internal void InterruptStroke()
        {
            if(!RoutedStroke || !Editing) return;
            if(Surface.Current!=null && Surface.Current.IsFixed) CommitMark();
            ResetShape(); ResetTap();
            Surface.Current=null;
            multiPause.Stop();
            if(Surface.Marks.Count>0) {
                LastRelease=ReplyGate.Now;
                Finish();
            }
        }
        internal void Undo()
        {
            if(Shaping) { CancelShape(); return; }
            StopDwell(); StopHold(); ResetTap();
            if (Surface.Current != null) { Surface.Current = null; Surface.ReleaseMouseCapture(); }
            else if (Surface.Marks.Count > 0) Surface.Marks.RemoveAt(Surface.Marks.Count - 1);
            Refresh();
            WaitForNextStroke();
        }
        internal void Finish()
        {
            if (!Editing || TextMode || closing || Shaping || Surface.Current != null || Surface.Marks.Count == 0) return;
            multiPause.Stop();
            StopTapTimer();
            finishing = true;
            Editing = Surface.Drawing = false;
            Surface.Cursor = null;
            Refresh();
            IsHitTestVisible = false;
            SetThrough(true);
            // Return keyboard focus if the active window still belongs to this tool.
            if (!RoutedStroke && Native.GetForegroundWindow() == Hwnd && previous != IntPtr.Zero &&
                Native.IsWindowVisible(previous) && !Native.IsIconic(previous))
                Native.SetForegroundWindow(previous);
            if (Native.GetForegroundWindow() == Hwnd)
            {
                Hide(); ShowActivated = false; Show(); SetThrough(true);
            }
            Place();
            RoutedStroke=false;
            finishing = false;
            if (Pinned != null) Pinned();
        }
        internal void Cancel()
        {
            if (!Editing || closing) return;
            if (Canceled != null) Canceled(); else Close();
        }
        private void Keys(object sender, KeyEventArgs e)
        {
            if (!Editing) return;
            if (Editor!=null) { EditorKeys(e); return; }
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (TextMode && key==Key.Escape) { e.Handled=true; EndText(false); return; }
            if (key == Key.Escape) { e.Handled = true; if(Shaping) CancelShape(); else Cancel(); return; }
            if(Shaping) return;
            if (Surface.Current != null || e.IsRepeat || (Keyboard.Modifiers & ModifierKeys.Alt) != 0) return;
            e.Handled = true;
            switch (key)
            {
                case Key.D1: case Key.NumPad1: SetTool(InkTool.Oval); break;
                case Key.D2: case Key.NumPad2: SetTool(InkTool.Pen); break;
                case Key.D3: case Key.NumPad3: SetTool(InkTool.Arrow); break;
                case Key.D4: case Key.NumPad4: SetTool(InkTool.Box); break;
                case Key.T: SelectText(); break;
                case Key.Tab: SwapBar(); break;
                case Key.C: ChangeColor(); break;
                case Key.W: ChangeWidth(); break;
                case Key.M: ToggleMulti(); break;
                case Key.Back: Undo(); break;
                case Key.Z: if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) Undo(); break;
                case Key.Enter: Finish(); break;
                default: e.Handled = false; break;
            }
        }
    }
}
