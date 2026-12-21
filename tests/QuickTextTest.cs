// In-process pointer samples and local WPF KeyDown events only. No native
// registrations, system keystrokes, cursor movement, screenshots or clipboard.
using System;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using SD = System.Drawing;

namespace HereInk
{
    internal static class QuickTextTest
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly SD.Rectangle Area = new SD.Rectangle(55, 73, 760, 445);
        private static readonly SD.Point Origin = new SD.Point(176, 180);
        private static App app;
        private static bool dual;
        private static SD.Point system;
        private static ReadyPen originalPen;
        private static VirtualTip originalTip;
        private static int checks;
        private static object Field(string name) { return typeof(App).GetField(name, Private).GetValue(app); }
        private static void Call(string name, params object[] args)
        {
            typeof(App).GetMethod(name, Private).Invoke(app, args);
        }
        private static InkWindow Layer { get { return Field("overlay") as InkWindow; } }
        private static ReadyPen Ready { get { return Field("readyPen") as ReadyPen; } }
        private static VirtualTip Tip { get { return Field("tip") as VirtualTip; } }
        private static Point Anchor { get { return (Point)typeof(InkWindow).GetField("anchor", Private).GetValue(Layer); } }
        private static int Count { get { return Layer == null ? 0 : Layer.Surface.Marks.Count; } }
        private static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("FAIL " + label);
            Console.WriteLine("OK " + label);
            ++checks;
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
        private static void SamePointer(string stage)
        {
            Check(Ready != null && Ready == originalPen && Ready.IsVirtual && !Ready.Paused &&
                  Tip != null && Tip == originalTip && Tip.Handle != IntPtr.Zero,
                  stage + " keeps the original virtual pen and tip");
        }
        private static void VerifyMode(string stage)
        {
            Check(Ready != null && Ready.IsVirtual == dual && !Ready.Paused &&
                  (Tip != null) == dual && (Layer == null || (!Layer.TextMode && Layer.Editor == null)),
                  stage + " returns to " + (dual ? "dual pointer" : "compatibility drawing"));
            if (dual) SamePointer(stage);
        }
        private static void Start()
        {
            Call("Clear");
            system = new SD.Point(657, 425);
            if (dual) Call("BeginDualOn", Area, Origin);
            else Call("BeginOn", Area);
            Pump(65);
            originalPen = Ready;
            originalTip = Tip;
            VerifyMode("start");
        }
        private static void KeyPress(Key key)
        {
            var input = Layer.Editor;
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(input),
                                     Environment.TickCount, key);
            e.RoutedEvent = Keyboard.PreviewKeyDownEvent;
            input.RaiseEvent(e);
            Pump(95);
        }
        private static void MoveTo(SD.Point destination)
        {
            if (!dual) { Ready.Route(ReadyPen.Move, destination, false); return; }
            var current = Ready.VirtualPoint;
            var proposal = new SD.Point(system.X + destination.X - current.X, system.Y + destination.Y - current.Y);
            if (!Ready.RouteVirtual(ReadyPen.Move, proposal, system, false))
                throw new InvalidOperationException("virtual move rejected");
        }
        private static void Button(int kind, SD.Point p)
        {
            bool accepted = dual ? Ready.RouteVirtual(kind, system, system, false) : Ready.Route(kind, p, false);
            if (!accepted) throw new InvalidOperationException("physical button edge rejected " + kind);
        }
        private static void Tap(SD.Point at)
        {
            MoveTo(at);
            Button(ReadyPen.Down, at);
            Button(ReadyPen.Up, at);
        }
        private static void Drag(SD.Point at, bool loop)
        {
            var end = new SD.Point(at.X + 100, at.Y + 16);
            MoveTo(at);
            Button(ReadyPen.Down, at);
            MoveTo(end);
            if (loop) { MoveTo(new SD.Point(at.X + 45, at.Y + 60)); MoveTo(at); }
            Button(ReadyPen.Up, loop ? at : end);
        }
        private static void OtherClick()
        {
            var next = system.X == 526 ? new SD.Point(657, 425) : new SD.Point(526, 308);
            var before = Ready.VirtualPoint;
            Check(!Ready.RouteVirtual(ReadyPen.Move, next, system, true) &&
                  !Ready.RouteVirtual(ReadyPen.Down, next, next, true) &&
                  !Ready.RouteVirtual(ReadyPen.Up, next, next, true) &&
                  !Ready.RouteVirtual(0x204, next, next, true) &&
                  !Ready.RouteVirtual(0x205, next, next, true) &&
                  Ready.VirtualPoint == before && !Ready.Paused, "injected motion and both clicks pass through");
            system = next;
        }
        private static void EditorAt(SD.Point location, int existing)
        {
            Pump(115);
            Check(Layer != null && Layer.Editing && Layer.TextMode && Layer.Editor != null &&
                  Layer.Editor.IsKeyboardFocusWithin, "second release opens a focused editor without a placement click");
            Check(Count == existing && Layer.Surface.Current == null && Field("expiration") == null,
                  "temporary click ring removed; existing marks retained and timeout paused");
            var pixel = Layer.Surface.PointToScreen(Anchor);
            Check(Math.Abs(pixel.X - location.X) <= 2 && Math.Abs(pixel.Y - location.Y) <= 2,
                  "editor anchor matches the drawing pointer in physical pixels");
            if (dual)
            {
                SamePointer("double click");
                int flags = Native.GetWindowLong(Layer.Hwnd, Native.ExStyle);
                Check((flags & (Native.Through | Native.NoActivate)) == Native.Through,
                      "dual editor passes mouse input through while accepting keyboard focus");
            }
        }
        private static void EditClick(bool right)
        {
            var draft = Layer.Editor;
            var point = Ready.VirtualPoint;
            Button(right ? 0x204 : ReadyPen.Down, point);
            Pump(35);
            Check(Layer != null && Layer.Editor == draft && Layer.Surface.Current == null,
                  "press alone keeps the editor and creates no stroke");
            Button(right ? 0x205 : ReadyPen.Up, point);
            Pump(95);
            SamePointer(right ? "right release" : "left release");
            Check(!Ready.HasInput && Ready.VirtualPoint == point, "button pair drains without repositioning the tip");
        }
        private static void ExerciseDualEditor(bool swap)
        {
            dual = true;
            ((InkOptions)Field("controls")).SwapButtons = swap;
            Start();
            Check(Ready.SwapButtons == swap, "dual drawing button swap = " + swap);
            Drag(Origin, false);
            Pump(65);
            var first = Layer.Surface.Marks[0];
            var at = new SD.Point(300, 192);
            Tap(at); Tap(at);
            EditorAt(at, 1);
            var draft = Layer.Editor;
            Point anchor = Anchor;
            var destination = new SD.Point(475, 368);
            MoveTo(destination);
            Pump(60);
            var marker = (FrameworkElement)typeof(VirtualTip).GetField("marker", Private).GetValue(Tip);
            Point center = marker.PointToScreen(new Point(marker.ActualWidth / 2, marker.ActualHeight / 2));
            Check(Ready.VirtualPoint == destination && Math.Abs(center.X - destination.X) <= 2 &&
                  Math.Abs(center.Y - destination.Y) <= 2 && Layer.Editor == draft && Anchor == anchor &&
                  Layer.Surface.Current == null && Count == 1, "physical movement moves only the virtual tip");

            // Trigger WPF Deactivated in this process without sending desktop input.
            var focus = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Width = 1, Height = 1 };
            try
            {
                focus.Show();
                focus.Activate();
                Pump(95);
                Check(focus.IsActive && Layer != null && !Layer.IsActive && Layer.Editor == draft,
                      "losing focus keeps the empty editor");
                EditClick(false);
                Check(Layer.Editor == draft && draft.IsKeyboardFocusWithin && Count == 1 && Field("expiration") == null,
                      "empty left click restores editing without committing or clearing");
                draft.Text = "保留原位置";
                focus.Activate();
                Pump(95);
                Check(focus.IsActive && Layer != null && !Layer.IsActive && Layer.Editor == draft &&
                      draft.Text == "保留原位置", "losing focus keeps the existing draft");
                SamePointer("focus loss");
                OtherClick();
                Pump(60);
                Check(Layer.Editor == draft && draft.Text == "保留原位置" && Anchor == anchor &&
                      Ready.VirtualPoint == destination && Count == 1 && Field("expiration") == null,
                      "automation cannot submit, dismiss or retarget the draft");
                EditClick(false);
            }
            finally { focus.Close(); }
            VerifyMode("left click with text");
            Check(Count == 2 && Layer.Surface.Marks[0] == first && Layer.Surface.Marks[1].IsLabel &&
                  Layer.Surface.Marks[1].Bounds.Contains(anchor) && Field("expiration") != null,
                  "left release adds one label at the original double-click anchor");
            var label = Layer.Surface.Marks[1];
            Tap(destination); Tap(destination);
            EditorAt(destination, 2);
            Layer.Editor.Text = "取消文字";
            EditClick(true);
            VerifyMode("right click with text");
            Check(Count == 2 && Layer.Surface.Marks[0] == first && Layer.Surface.Marks[1] == label &&
                  Field("expiration") != null, "right release cancels only the draft in either button layout");
            Drag(at, false);
            Pump(75);
            Check(Count == 3 && !Layer.Surface.Marks[2].IsLabel, "next physical drag draws immediately");
        }
        private static void Exercise(bool useDual)
        {
            dual = useDual;
            Console.WriteLine("Quick text mode: " + (dual ? "dual" : "compatibility"));
            Start();
            Drag(Origin, false);
            Pump(75);
            Check(Count == 1 && !Layer.TextMode, "single drag draws immediately");
            var original = Layer.Surface.Marks[0];
            var a = new SD.Point(309, 202);
            var b = new SD.Point(a.X + 1, a.Y);
            Tap(a);
            Pump(40);
            Check(Count == 2 && !Layer.Editing && !Layer.Surface.Marks[1].IsLabel &&
                  Layer.Surface.Marks[1].Bounds.Contains(Layer.Surface.PointFromScreen(new Point(a.X, a.Y))),
                  "first tap immediately pins a visible point indication");
            if (dual) OtherClick();
            MoveTo(b);
            Button(ReadyPen.Down, b);
            Pump(25);
            Check(Layer.Editor == null, "second press remains available for dragging");
            Button(ReadyPen.Up, b);
            EditorAt(b, 1);
            var draft = Layer.Editor;
            draft.Text = "这里只改颜色";
            if (dual) Pump(3130);
            Check(Layer.Editor == draft && draft.Text == "这里只改颜色" && Layer.Surface.Marks[0] == original,
                  "the previous mark and draft survive editing");
            KeyPress(Key.Enter);
            VerifyMode("Enter");
            Check(Count == 2 && Layer.Surface.Marks[0] == original && Layer.Surface.Marks[1].IsLabel &&
                  Field("expiration") != null, "Enter adds exactly one label and arms a new deadline");
            var label = Layer.Surface.Marks[1];
            Drag(new SD.Point(215, 255), false);
            Pump(85);
            Check(Count == 3 && Layer.Surface.Marks[1] == label, "immediate continuation keeps committed text");
            Tap(a); Tap(a);
            EditorAt(a, 3);
            Layer.Editor.Text = "丢弃这条草稿";
            KeyPress(Key.Escape);
            VerifyMode("Escape with a draft");
            Check(Count == 3 && Layer.Surface.Marks[1] == label && Field("expiration") != null,
                  "cancel leaves the existing label and strokes intact");

            Start();
            Tap(Origin); Tap(Origin);
            EditorAt(Origin, 0);
            KeyPress(Key.Escape);
            VerifyMode("Escape on an empty canvas");
            Check(Count == 0 && Field("expiration") == null, "empty cancellation leaves no ring or deadline");
            Drag(Origin, false);
            Pump(75);
            Check(Count == 1 && !Layer.TextMode, "drawing immediately works after empty cancellation");

            Start();
            Drag(Origin, true); Drag(Origin, true);
            Pump(90);
            Check(Count == 2 && !Layer.TextMode && !Layer.Editing, "two fast loops ending at their starts are still drawings");
            Tap(a); Drag(a, false);
            Pump(75);
            Check(Count == 4 && !Layer.TextMode && !Layer.Editing, "drag on the second press prevents a false double-click");
            Tap(Origin); Tap(a);
            Pump(75);
            Check(Count == 6 && !Layer.TextMode && !Layer.Editing, "two widely spaced clicks remain separate marks");
        }
        [STAThread] public static int Main()
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);
            app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                FollowSettings.Resume = FollowSettings.Float = true;
                FollowSettings.AutoClear = false;
                FollowSettings.ClearSeconds = 3;
                Check(Field("messages") == null, "host has no desktop input registration");
                Call("PresenceChanged", true);
                Pump(45);
                Exercise(true);
                Exercise(false);
                ExerciseDualEditor(false);
                ExerciseDualEditor(true);
                Console.WriteLine("PASS {0} quick text assertions.", checks);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
            finally { try { Call("Clear"); } finally { app.Shutdown(); } }
        }
    }
}
