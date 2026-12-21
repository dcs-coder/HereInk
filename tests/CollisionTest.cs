// STA integration test. Compile with /main:HereInk.CollisionTest.
// The application is deliberately created without Setup or StartFollowing.
// Only the local ready-pen queue is exercised. No OS input or screenshots.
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
    public static class CollisionTest
    {
        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(SD.Point location);

        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static App app;
        private static Window board;
        private static SD.Rectangle area;
        private static IntPtr boardHwnd, initialFocus;
        private static int lostFocus, checks;

        private static object Field(string name)
        {
            return typeof(App).GetField(name, Private).GetValue(app);
        }
        private static void Call(string name, params object[] args)
        {
            typeof(App).GetMethod(name, Private).Invoke(app, args);
        }
        private static InkWindow Layer { get { return Field("overlay") as InkWindow; } }
        private static ReadyPen Ready { get { return Field("readyPen") as ReadyPen; } }

        private static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("FAIL " + label);
            ++checks;
            Console.WriteLine("OK " + label);
        }

        private static void Pump(int ms)
        {
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer(DispatcherPriority.Background, app.Dispatcher);
            t.Interval = TimeSpan.FromMilliseconds(ms);
            t.Tick += delegate { t.Stop(); frame.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(frame);
        }

        private static SD.Point At(int xPercent, int yPercent)
        {
            return new SD.Point(area.X + area.Width * xPercent / 100,
                                area.Y + area.Height * yPercent / 100);
        }

        private static void OpenBoard()
        {
            Rect work = SystemParameters.WorkArea;
            board = new Window
            {
                Title = "HereInk input routing test",
                ShowInTaskbar = false, WindowStyle = WindowStyle.None,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ResizeMode = ResizeMode.NoResize, Topmost = true,
                Left = work.Left + 22, Top = work.Top + 28,
                Width = 330, Height = 212,
                Background = new SolidColorBrush(Color.FromRgb(28, 78, 140))
            };
            board.Show();
            board.Activate();
            Pump(110);
            boardHwnd = new WindowInteropHelper(board).Handle;
            // Screen coordinates are device pixels even at non-integral DPI.
            Point a = board.PointToScreen(new Point(7, 7));
            Point b = board.PointToScreen(new Point(board.ActualWidth - 7, board.ActualHeight - 7));
            area = SD.Rectangle.FromLTRB((int)Math.Ceiling(a.X), (int)Math.Ceiling(a.Y),
                                         (int)Math.Floor(b.X), (int)Math.Floor(b.Y));
            Check(area.Width >= 240 && area.Height >= 145 &&
                  WindowFromPoint(At(30, 20)) == boardHwnd && WindowFromPoint(At(72, 13)) == boardHwnd,
                  "test surface is inside the unobstructed local board");
            initialFocus = Native.GetForegroundWindow();
            Check(initialFocus != IntPtr.Zero, "foreground baseline established");
            Console.WriteLine("Board initially foreground: {0}. Overlay size: {1} x {2} px.",
                              initialFocus == boardHwnd, area.Width, area.Height);
            board.Deactivated += delegate { ++lostFocus; };
        }

        private static void CheckFocus(string stage)
        {
            Check(lostFocus == 0 && Native.GetForegroundWindow() == initialFocus &&
                  (Layer == null || !Layer.IsActive), stage + " leaves foreground focus unchanged");
        }

        private static void CheckThrough(InkWindow layer, int row, string stage)
        {
            Check(layer != null && layer.IsVisible && layer.Hwnd != IntPtr.Zero,
                  stage + " has a visible overlay");
            int required = Native.Through | Native.NoActivate;
            int styles = Native.GetWindowLong(layer.Hwnd, Native.ExStyle);
            Check((styles & required) == required, stage + " is transparent to input and cannot activate");
            // Check a point directly on the stroke and another in blank space.
            SD.Point on = At(26, row);
            Check(WindowFromPoint(on) == boardHwnd && WindowFromPoint(At(74, 13)) == boardHwnd,
                  stage + " routes both ink and empty area to the board");
            CheckFocus(stage);
        }

        private static ReadyPen Begin(int row, int completed, string stage)
        {
            ReadyPen pen = Ready;
            Check(pen != null && pen.Route(ReadyPen.Down, At(10, row), false),
                  stage + " accepts a direct down");
            pen.Route(ReadyPen.Move, At(26, row), false);
            pen.Route(ReadyPen.Move, At(44, row), false);
            Pump(85);
            var layer = Layer;
            Check(layer != null && layer.Surface.Current != null &&
                  layer.Surface.Marks.Count == completed,
                  stage + " draws live while preserving completed strokes");
            SD.Point on = At(26, row);
            Point local = layer.Surface.PointFromScreen(new Point(on.X, on.Y));
            Check(layer.Surface.Current.Bounds.Contains(local) &&
                  layer.Surface.Current.Bounds.Width > 35, stage + " live path reaches the probe point");
            CheckThrough(layer, row, stage + " before release");
            return pen;
        }

        private static void Stroke(int row, int completed, string stage)
        {
            ReadyPen pen = Begin(row, completed, stage);
            var layer = Layer;
            Check(pen.Route(ReadyPen.Up, At(58, row), false), stage + " accepts release");
            Pump(75);
            Check(Layer == layer && !layer.Editing && layer.Surface.Current == null &&
                  layer.Surface.Marks.Count == completed + 1 && Ready != null && !Ready.HasInput,
                  stage + " pins exactly one stroke and remains ready");
            CheckThrough(layer, row, stage + " after release");
        }

        private static void Burst()
        {
            // Complete several high-rate gestures before allowing one UI turn.
            // A bounded/coalescing implementation may discard intermediate
            // points, but it must preserve stroke boundaries, order and ends.
            const int strokes = 5, moves = 1200;
            ReadyPen pen = Ready;
            InkWindow group = Layer;
            int prior = group.Surface.Marks.Count;
            for (int n = 0; n < strokes; ++n)
            {
                int row = 6 + n * 4;
                SD.Point from = At(10, row), to = At(60, row);
                Check(pen.Route(ReadyPen.Down, from, false), "burst down " + n);
                for (int j = 1; j <= moves; ++j)
                {
                    int x = from.X + (to.X - from.X) * j / moves;
                    pen.Route(ReadyPen.Move, new SD.Point(x, from.Y + j / 90 % 3), false);
                }
                Check(pen.Route(ReadyPen.Up, to, false), "burst up " + n);
            }
            long started = ReplyGate.Now;
            do { Pump(30); } while (pen.HasInput && ReplyGate.Now - started < 3500);
            Pump(65);
            Check(!pen.HasInput && Ready != null && !Ready.HasInput && Layer == group &&
                  !group.Editing && group.Surface.Current == null &&
                  group.Surface.Marks.Count == prior + strokes,
                  "6000 moves and five releases drain without merged or missing strokes");
            for (int n = 0; n < strokes; ++n)
            {
                SD.Point start = At(10, 6 + n * 4), end = At(60, 6 + n * 4);
                Rect bounds = group.Surface.Marks[prior + n].Bounds;
                Check(bounds.Contains(group.Surface.PointFromScreen(new Point(start.X, start.Y))) &&
                      bounds.Contains(group.Surface.PointFromScreen(new Point(end.X, end.Y))),
                      "burst path retains ordered endpoints " + n);
            }
            CheckThrough(group, 22, "high-rate input");
        }

        private static void Exercise()
        {
            FollowSettings.AutoClear = false;
            FollowSettings.Resume = true;
            FollowSettings.Float = true;
            FollowSettings.ClearSeconds = 1;
            Check(Field("messages") == null, "host has no desktop input registration");
            OpenBoard();
            Call("PresenceChanged", true);
            Pump(50);
            Call("BeginOn", area);
            Pump(90);
            Check(Ready != null, "first stroke can use the same route as subsequent strokes");
            CheckFocus("arming the first stroke");
            Stroke(9, 0, "first stroke");
            Stroke(18, 1, "subsequent stroke");
            long lastUp = Layer.LastRelease;
            Ready.Route(ReadyPen.Move, At(44, 18), false);
            while (Layer != null && ReplyGate.Now - lastUp < 2600) Pump(25);
            Check(Layer == null && Ready != null, "auto-clear leaves the pen armed");
            CheckFocus("auto-clear");
            Stroke(22, 0, "first stroke after auto-clear");
            Call("UserErase");
            Pump(65);
            Check(Layer == null && Ready != null, "manual clear leaves the pen armed");
            CheckFocus("manual clear");
            FollowSettings.ClearSeconds = 0;
            Stroke(14, 0, "first stroke after manual clear");
            Burst();

            int committed = Layer.Surface.Marks.Count;
            ReadyPen previous = Begin(24, committed, "interrupted stroke");
            // A final queued move must not resurrect a dropped stroke.
            previous.Route(ReadyPen.Move, At(50, 24), false);
            Call("PresenceChanged", false);
            Pump(115);
            var remaining = Layer;
            Check(Ready == null && (remaining == null ||
                  (!remaining.Editing && remaining.Surface.Current == null &&
                   remaining.Surface.Marks.Count <= committed)),
                  "Skydive exit stops capture and discards the unfinished stroke");
            Check(!previous.Route(ReadyPen.Down, At(14, 20), false),
                  "old subscription is inert after exit");
            if (remaining != null && remaining.IsVisible) CheckThrough(remaining, 14, "retained marks");
            CheckFocus("leaving during a stroke");
            Check(WindowFromPoint(At(26, 24)) == boardHwnd, "no input barrier remains on exit");
        }

        [STAThread]
        public static int Main()
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);
            app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                Exercise();
                Console.WriteLine("PASS {0} collision assertions.", checks);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
            finally
            {
                try { Call("Clear"); }
                finally { app.Shutdown(); }
            }
        }
    }
}
