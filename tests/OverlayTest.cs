// Standalone integration test. Compile with Overlay.cs, Ink.cs and Bar.xaml.
// No simulated input, clipboard operations, files or remote services.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SD = System.Drawing;

namespace HereInk
{
    internal static class OverlayTest
    {
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Bounds b);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref SD.Point p);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(SD.Point p);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr hdc, int x, int y);
        [DllImport("dwmapi.dll")] private static extern int DwmFlush();
        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { public int L, T, R, B; }
        private static Window board;
        private static IntPtr boardHandle;
        private static InkWindow layer;
        private static int checks;

        private static SD.Rectangle Area(IntPtr hwnd)
        {
            Bounds b;
            SD.Point p = new SD.Point(0, 0);
            if (!GetClientRect(hwnd, out b) || !ClientToScreen(hwnd, ref p))
                throw new Exception("Unable to determine test window position.");
            return new SD.Rectangle(p.X, p.Y, b.R - b.L, b.B - b.T);
        }

        private static void Pump(int ms)
        {
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate { t.Stop(); frame.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(frame);
            DwmFlush();
        }

        private static void Assert(bool ok, string what)
        {
            if (!ok) throw new Exception("FAIL " + what);
            Console.WriteLine("OK " + what);
            ++checks;
        }

        // Only read from the test board. While drawing, the topmost window must
        // be our editing layer with our board immediately below in the Z order.
        // Do not retain or print any pixel values.
        private static bool Sample(SD.Point p, bool ink)
        {
            bool drawing = layer != null && layer.Editing;
            if (!Area(boardHandle).Contains(p) || !Native.IsWindowVisible(boardHandle) ||
                Native.IsIconic(boardHandle) ||
                WindowFromPoint(p) != (drawing ? layer.Hwnd : boardHandle) ||
                (drawing && (GetWindow(layer.Hwnd, 2) != boardHandle || !Area(layer.Hwnd).Contains(p))))
                throw new Exception("Test board obstructed, refusing to read a pixel.");
            IntPtr hdc = GetDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero) throw new Exception("No display DC");
            try
            {
                uint c = GetPixel(hdc, p.X, p.Y);
                if (c == 0xffffffff) throw new Exception("No pixel returned");
                int r = (int)(c & 255), g = (int)((c >> 8) & 255), b = (int)((c >> 16) & 255);
                return ink ? r > 175 && r > g + 80 && r > b + 60
                           : b > 100 && b > g + 20 && b > r + 60;
            }
            finally { ReleaseDC(IntPtr.Zero, hdc); }
        }

        private static void Start(SD.Rectangle rect)
        {
            layer = new InkWindow(new Preferences(), rect);
            layer.Start();
            Pump(120);
            Assert(Area(layer.Hwnd) == rect, "small overlay matches the requested physical bounds");
            Assert(layer.Editing && layer.Surface.Drawing && layer.IsHitTestVisible &&
                   layer.Bar.IsVisible && layer.Bar.ActualWidth > 0, "editing mode and embedded toolbar");
            int style = Native.GetWindowLong(layer.Hwnd, Native.ExStyle);
            Assert((style & (Native.Through | Native.NoActivate)) == 0, "native capture flags");
            Assert(WindowFromPoint(new SD.Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 5)) == layer.Hwnd,
                   "transparent editing area intercepts input");
        }

        private static void DisposeLayer()
        {
            if (layer != null && layer.IsLoaded) layer.Close();
            layer = null;
        }

        private static Point ToLocal(SD.Point p)
        {
            return new Point((p.X - layer.BoundsPx.X + .5) / layer.Scale,
                             (p.Y - layer.BoundsPx.Y + .5) / layer.Scale);
        }

        private static void CheckLiveDrawing(SD.Rectangle r)
        {
            // Use only the same Begin/Continue/End calls used by the mouse
            // callbacks. The colored-pixel assertions run before EndStroke.
            Start(r);
            Assert(new Preferences().Tool == InkTool.Pen, "freehand is the initial tool");
            int y = r.Y + r.Height / 5, center = r.X + r.Width / 2;
            int unit = r.Width / 8;
            var left = new SD.Point(center - unit, y);
            var right = new SD.Point(center + unit, y);
            var start = ToLocal(new SD.Point(center - 2 * unit, y));
            var mid = ToLocal(new SD.Point(center, y));
            var end = ToLocal(new SD.Point(center + 2 * unit, y));
            Assert(Sample(left, false) && Sample(right, false), "editing canvas remains clear before drawing");
            layer.BeginStroke(start);
            layer.ContinueStroke(mid);
            Pump(80);
            Assert(layer.Editing && layer.Surface.Drawing && layer.Surface.Current != null &&
                   layer.Surface.Marks.Count == 0 && !layer.Bar.IsVisible,
                   "live stroke has not been released or committed");
            Assert(Sample(left, true), "unreleased first half is visible on the composited desktop");
            Assert(Sample(right, false), "unreached half is still blue");
            layer.ContinueStroke(end);
            Pump(80);
            Assert(Sample(left, true) && Sample(right, true),
                   "live stroke extends to second half before releasing");
            Assert(layer.Editing && layer.Surface.Drawing && layer.Surface.Current != null &&
                   layer.Surface.Marks.Count == 0, "still editing, no key or commit needed");
            layer.EndStroke(end, false);
            Pump(90);
            Assert(!layer.Editing && layer.Surface.Marks.Count == 1 &&
                   Sample(left, true) && Sample(right, true), "freehand remains visible after release");
            DisposeLayer();
            Pump(50);

            Start(r);
            layer.ToggleMulti();
            layer.BeginStroke(start);
            layer.EndStroke(end, false);
            Pump(175);
            Assert(layer.Multi && layer.Editing && layer.Surface.Marks.Count == 1,
                   "multi-stroke mode waits for more input after release");
            int y2 = y + r.Height / 7;
            SD.Point second = new SD.Point(center - unit, y2);
            Point start2 = ToLocal(new SD.Point(center - 2 * unit, y2));
            Point mid2 = ToLocal(new SD.Point(center, y2));
            Point end2 = ToLocal(new SD.Point(center + 2 * unit, y2));
            layer.BeginStroke(start2);
            layer.ContinueStroke(mid2);
            Pump(1650);
            Assert(layer.Editing && layer.Surface.Drawing && layer.Surface.Current != null &&
                   layer.Surface.Marks.Count == 1 && Sample(second, true),
                   "holding the second stroke past the previous timeout does not end drawing");
            layer.ContinueStroke(end2);
            layer.EndStroke(end2, false);
            Stopwatch watch = Stopwatch.StartNew();
            Pump(1180);
            Assert(layer.Editing && layer.Surface.Marks.Count == 2,
                   "timer restarts after the last stroke and does not fire early");
            while (layer.Editing && watch.ElapsedMilliseconds < 2100) Pump(25);
            watch.Stop();
            Console.WriteLine("Idle lock observed {0} ms after last release.", watch.ElapsedMilliseconds);
            Assert(!layer.Editing && watch.ElapsedMilliseconds >= 1425 && watch.ElapsedMilliseconds < 2100 &&
                   !layer.Bar.IsVisible && !layer.Surface.Drawing && !layer.IsHitTestVisible,
                   "multi-stroke idle timer automatically finishes without Enter");
            Assert(Sample(left, true) && Sample(right, true) && Sample(second, true),
                   "both strokes are visible and click-through after auto-finish");
            DisposeLayer();
        }

        [STAThread]
        public static int Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                board = new Window { Title = "HereInk test", ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 24, Top = 24, Width = 320, Height = 182, ResizeMode = ResizeMode.NoResize,
                    Background = new SolidColorBrush(Color.FromRgb(22, 80, 158)), Topmost = true };
                board.Show();
                boardHandle = new WindowInteropHelper(board).Handle;
                Pump(100);
                SD.Rectangle rect = Area(boardHandle);
                rect.Inflate(-9, -9);
                SD.Point top = new SD.Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 5);
                SD.Point center = new SD.Point(top.X, rect.Y + rect.Height * 2 / 5);
                Assert(Sample(top, false) && Sample(center, false), "solid blue baseline");
                Start(rect);
                layer.SetTool(InkTool.Oval);
                Console.WriteLine("DPI scale {0:F2}, layer size {1} x {2} px", layer.Scale, rect.Width, rect.Height);
                double x = (top.X - rect.X + .5) / layer.Scale;
                double y = (top.Y - rect.Y + .5) / layer.Scale;
                double half = rect.Width / layer.Scale * .2;
                Point a = new Point(x - half, y), b = new Point(x + half, y * 3);
                layer.BeginStroke(a);
                layer.ContinueStroke(new Point(x, y * 2));
                Assert(layer.Surface.Current != null && !layer.Bar.IsVisible, "toolbar hidden during drag");
                layer.EndStroke(b, true);
                Assert(layer.Editing && layer.Surface.Marks.Count == 1 && layer.Bar.IsVisible,
                       "Shift keeps editing after one stroke");
                layer.ToggleMulti();
                layer.SetTool(InkTool.Arrow);
                layer.BeginStroke(new Point(x, 2 * y));
                layer.EndStroke(b, false);
                Assert(layer.Editing && layer.Multi && layer.Surface.Marks.Count == 2, "multi-stroke retained");
                layer.Undo();
                Assert(layer.Surface.Marks.Count == 1 && layer.Surface.Current == null, "undo committed stroke");
                layer.BeginStroke(b);
                layer.Undo();
                Assert(layer.Surface.Marks.Count == 1 && layer.Surface.Current == null, "undo ongoing stroke");
                layer.Finish();
                Pump(110);
                Assert(!layer.Editing && !layer.Surface.Drawing && !layer.IsHitTestVisible && !layer.Bar.IsVisible,
                       "finished state and hidden toolbar");
                int bits = Native.Through | Native.NoActivate;
                Assert((Native.GetWindowLong(layer.Hwnd, Native.ExStyle) & bits) == bits, "native pass-through flags");
                Assert(WindowFromPoint(top) == boardHandle && WindowFromPoint(center) == boardHandle,
                       "pass-through at both colored stroke and center");
                Assert(Sample(top, true) && Sample(center, false), "composited red ellipse and clear blue center");
                DisposeLayer();
                Pump(65);
                Assert(Sample(top, false), "closing restores clear board");
                Start(rect);
                layer.SetTool(InkTool.Oval);
                layer.BeginStroke(a);
                layer.EndStroke(b, false);
                Pump(90);
                Assert(!layer.Editing && layer.Surface.Marks.Count == 1 && Sample(top, true),
                       "default release shows red ink and passes input through");
                DisposeLayer();
                Pump(50);
                CheckLiveDrawing(rect);
                Console.WriteLine("PASS {0} assertions.", checks);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
            finally
            {
                DisposeLayer();
                if (board != null) board.Close();
                app.Shutdown();
            }
        }
    }
}
