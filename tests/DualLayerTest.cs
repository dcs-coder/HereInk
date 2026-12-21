// Local STA board integration. No App.Setup, native input subscription,
// system input synthesis, cursor positioning, screen reads or external app.
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SD = System.Drawing;

namespace HereInk
{
    internal static class DualLayerTest
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Box { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Box rect);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(SD.Point p);
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static App app;
        private static Window board;
        private static IntPtr boardHandle, foreground;
        private static SD.Rectangle area;
        private static SD.Point expected, system;
        private static int checks, lostFocus;
        private static object Field(string name) { return typeof(App).GetField(name, Private).GetValue(app); }
        private static void Call(string name, params object[] args)
        {
            typeof(App).GetMethod(name, Private).Invoke(app, args);
        }
        private static ReadyPen Ready { get { return Field("readyPen") as ReadyPen; } }
        private static InkWindow Layer { get { return Field("overlay") as InkWindow; } }
        private static VirtualTip Tip { get { return Field("tip") as VirtualTip; } }
        private static FloatingPen Float { get { return Field("pen") as FloatingPen; } }
        private static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("FAIL " + label);
            ++checks;
            Console.WriteLine("OK " + label);
        }
        private static void Pump(int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background, app.Dispatcher);
            timer.Interval = TimeSpan.FromMilliseconds(ms);
            timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        private static void Until(long when)
        {
            long left;
            while ((left = when - ReplyGate.Now) > 0) Pump((int)Math.Min(100, left));
        }
        private static SD.Point At(int x, int y)
        {
            return new SD.Point(area.Left + area.Width*x/100, area.Top + area.Height*y/100);
        }
        private static void OpenBoard()
        {
            Rect work = SystemParameters.WorkArea;
            board = new Window {
                Title = "HereInk local dual pointer board", ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Topmost = true,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                Left = work.Left + 28, Top = work.Top + 48, Width = 456, Height = 264,
                Background = new SolidColorBrush(Color.FromRgb(28, 78, 140))
            };
            board.Show();
            board.Activate();
            Pump(100);
            boardHandle = new WindowInteropHelper(board).Handle;
            Point a = board.PointToScreen(new Point(6, 6));
            Point b = board.PointToScreen(new Point(board.ActualWidth - 6, board.ActualHeight - 6));
            area = SD.Rectangle.FromLTRB((int)Math.Ceiling(a.X), (int)Math.Ceiling(a.Y),
                                         (int)Math.Floor(b.X), (int)Math.Floor(b.Y));
            Check(WindowFromPoint(At(18, 48)) == boardHandle && WindowFromPoint(At(75, 68)) == boardHandle,
                  "unobstructed board at physical screen coordinates");
            foreground = Native.GetForegroundWindow();
            board.Deactivated += delegate { ++lostFocus; };
        }
        private static void Focus(string stage)
        {
            Check(lostFocus == 0 && Native.GetForegroundWindow() == foreground &&
                  (Layer == null || !Layer.IsActive), stage + " does not take keyboard focus");
        }
        private static void Passive(IntPtr hwnd, string stage)
        {
            int flags = Native.Through | Native.NoActivate;
            Check(hwnd != IntPtr.Zero && Native.IsWindowVisible(hwnd) &&
                  (Native.GetWindowLong(hwnd, Native.ExStyle) & flags) == flags,
                  stage + " is visible with click-through and no-activation flags");
        }
        private static SD.Point Center(IntPtr hwnd)
        {
            Box b;
            if (!GetWindowRect(hwnd, out b)) throw new InvalidOperationException("missing test window bounds");
            Console.WriteLine("hwnd rect {0},{1} {2} x {3}",b.Left,b.Top,b.Right-b.Left,b.Bottom-b.Top);
            return new SD.Point((b.Left + b.Right)/2, (b.Top + b.Bottom)/2);
        }
        private static void CheckTip(string stage)
        {
            Check(Tip != null && Ready != null && (Float == null || !Float.IsVisible),
                  stage + " retains dual mode and hides ordinary controls");
            Passive(Tip.Handle, stage + " tip");
            SD.Point center = Center(Tip.Handle);
            Console.WriteLine("Tip center {0} expected {1}",center,expected);
            Check(Math.Abs(center.X - expected.X) <= 1 && Math.Abs(center.Y - expected.Y) <= 1,
                  stage + " tip follows the local deltas in screen pixels");
            Check(WindowFromPoint(expected) == boardHandle, stage + " tip lets the underlying board receive input");
            Focus(stage);
        }
        private static void Move(int dx, int dy)
        {
            var candidate = new SD.Point(system.X + dx, system.Y + dy);
            if (!Ready.RouteVirtual(ReadyPen.Move, candidate, system, false))
                throw new InvalidOperationException("virtual motion fell through to the system");
            expected.Offset(dx, dy);
        }
        private static void OtherPointer()
        {
            // This is a different, fictional system cursor position. Button
            // edges at that location must never finish or retarget our line.
            SD.Point other = system.X > area.Left + area.Width/2 ? At(22, 85) : At(83, 84);
            Check(!Ready.RouteVirtual(ReadyPen.Move, other, system, true) &&
                  !Ready.RouteVirtual(ReadyPen.Down, other, other, true) &&
                  !Ready.RouteVirtual(ReadyPen.Up, other, other, true),
                  "foreign move, press and release pass through");
            system = other;
        }
        private static void Stroke(int previous, string stage, bool concurrent)
        {
            SD.Point start = expected;
            Check(Ready.RouteVirtual(ReadyPen.Down, system, system, false), stage + " consumes physical press");
            for (int i = 0; i < 6; ++i) Move(7, 0);
            Pump(80);
            Check(Layer != null && Layer.Editing && Layer.Surface.Current != null &&
                  Layer.Surface.Marks.Count == previous, stage + " renders while held and preserves earlier strokes");
            var path = Layer.Surface.Current;
            var group = Layer;
            if (concurrent)
            {
                OtherPointer();
                Pump(75);
                Check(!Ready.Paused && Layer == group && Layer.Surface.Current == path &&
                      Layer.Surface.Marks.Count == previous, "a concurrent click neither cancels nor pins the active path");
            }
            CheckTip(stage + " while held");
            Passive(group.Hwnd, stage + " drawing layer");
            for (int i = 0; i < 6; ++i) Move(7, 0);
            Pump(55);
            var middle = new SD.Point(start.X + 42, start.Y);
            var a = group.Surface.PointFromScreen(new Point(start.X, start.Y));
            var b = group.Surface.PointFromScreen(new Point(expected.X, expected.Y));
            var other = group.Surface.PointFromScreen(new Point(system.X, system.Y));
            Check(path.Bounds.Contains(a) && path.Bounds.Contains(b) && !path.Bounds.Contains(other),
                  stage + " geometry uses virtual coordinates before and after the other cursor moves");
            Check(WindowFromPoint(middle) == boardHandle && WindowFromPoint(system) == boardHandle,
                  stage + " active line and empty space pass input through");
            Check(Ready.RouteVirtual(ReadyPen.Up, system, system, false), stage + " consumes physical release");
            Pump(75);
            Check(Layer == group && !group.Editing && group.Surface.Current == null &&
                  group.Surface.Marks.Count == previous + 1 && group.Surface.Marks[previous] == path &&
                  !path.Bounds.Contains(other), stage + " pins one path without jumping to system coordinates");
            Passive(group.Hwnd, stage + " pinned layer");
            Check(WindowFromPoint(middle) == boardHandle, stage + " pinned line passes input through");
            CheckTip(stage + " after release");
        }
        private static void Enter()
        {
            expected = At(19, 46);
            system = At(76, 84);
            Call("BeginDualOn", area, expected);
            Pump(100);
            CheckTip("activation");
            Passive(Tip.HintHandle, "dual-mode instructions");
            var p = Center(Tip.HintHandle);
            Check(area.Contains(p) && WindowFromPoint(p) == boardHandle, "instructions pass input through to the board");
        }
        private static void Exercise()
        {
            FollowSettings.AutoClear = false;
            FollowSettings.Resume = FollowSettings.Float = true;
            FollowSettings.ClearSeconds = 3;
            Check(Field("messages") == null, "no desktop input registration in test host");
            OpenBoard();
            Call("PresenceChanged", true);
            Pump(60);
            Enter();
            Move(8, 4);
            OtherPointer();
            Pump(60);
            CheckTip("hover with a foreign click");
            Stroke(0, "first stroke", true);
            var group = Layer;
            long firstUp = group.LastRelease;
            Until(firstUp + 800);
            for (int i = 0; i < 7; ++i) Move(-8, 6);
            Stroke(1, "second stroke", true);
            long up = group.LastRelease;
            Move(-24, 0); // Move our own tip off the endpoint so both lines remain temporary.
            Until(up + 2480);
            Check(ReplyGate.Now - firstUp > 3000 && Layer == group && group.Surface.Marks.Count == 2,
                  "both lines survive the previous deadline");
            while (Layer != null && ReplyGate.Now - up < 4300) Pump(20);
            long delay = ReplyGate.Now - up;
            Console.WriteLine("Dual group cleared {0} ms after the last release.", delay);
            Check(delay >= 2950 && delay < 4300 && Layer == null && !group.IsVisible,
                  "idle clearing removes the whole group after three seconds");
            CheckTip("idle clearing");
            Stroke(0, "after automatic clearing", false);
            Ready.RouteVirtual(0x207, system, system, false);
            Ready.RouteVirtual(0x208, system, system, false);
            Pump(80);
            Check(Layer == null && Field("expiration") == null, "middle click clears ink and the timer");
            CheckTip("middle click");
            Stroke(0, "after middle click", false);
            var old = Ready;
            IntPtr tip = Tip.Handle, hint = Tip.HintHandle;
            old.RouteVirtual(0x204, system, system, false);
            old.RouteVirtual(0x205, system, system, false);
            Pump(95);
            Check(Ready == null && Tip == null && !Native.IsWindowVisible(tip) && !Native.IsWindowVisible(hint),
                  "right click releases the pointer and closes both passive windows");
            Check(!old.RouteVirtual(ReadyPen.Down, system, system, false), "released input route no longer consumes presses");
            Focus("right-click exit");
            Enter();
            Call("EndDual");
            Pump(75);
            Check(Tip == null && Ready == null && Float != null && Float.IsVisible,
                  "explicit exit restores ordinary floating controls");
            Call("BeginOn", area);
            Pump(70);
            var normal = Ready;
            Check(normal != null && Tip == null && normal.Route(ReadyPen.Down, At(15, 13), false),
                  "compatibility mode accepts a physical press after dual mode");
            normal.Route(ReadyPen.Move, At(25, 13), false);
            normal.Route(ReadyPen.Up, At(35, 13), false);
            Pump(90);
            Check(Layer != null && !Layer.Editing && Layer.Surface.Marks.Count == 1 && Tip == null,
                  "compatibility mode still pins the completed line");
        }
        [STAThread] public static int Main()
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);
            app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                Exercise();
                Console.WriteLine("PASS {0} dual layer assertions.", checks);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
            finally
            {
                try { Call("Clear"); }
                finally
                {
                    if (board != null) board.Close();
                    app.Shutdown();
                }
            }
        }
    }
}
