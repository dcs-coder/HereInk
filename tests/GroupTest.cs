// Standalone STA test, compile with /main:HereInk.GroupTest.
// No App.Setup, watcher, hook installation, OS input synthesis or audio access.
// All gestures use the test window's drawing methods and ReadyPen.Route.
using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SD = System.Drawing;

namespace HereInk
{
    public static class GroupTest
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly SD.Rectangle Area = new SD.Rectangle(50, 60, 485, 288);
        private static App app;
        private static int assertions;

        private static object Field(string name)
        {
            return typeof(App).GetField(name, Private).GetValue(app);
        }
        private static void Call(string name, params object[] args)
        {
            typeof(App).GetMethod(name, Private).Invoke(app, args);
        }
        private static ReadyPen Ready { get { return Field("readyPen") as ReadyPen; } }
        private static InkWindow Layer { get { return Field("overlay") as InkWindow; } }
        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("FAIL " + message);
            ++assertions;
            Console.WriteLine("OK " + message);
        }

        private static void Pump(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background, app.Dispatcher);
            timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, milliseconds));
            timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        private static void WaitUntil(long target)
        {
            long left;
            while ((left = target - ReplyGate.Now) > 0) Pump((int)Math.Min(left, 200));
        }

        private static void ExpectPinned(InkWindow group, int count, string stage)
        {
            Check(group != null && Layer == group && group.IsVisible && !group.Editing &&
                  group.Surface.Current == null && group.Surface.Marks.Count == count,
                  stage + " keeps the expected marks on one pinned overlay");
            Check(Ready != null && Field("expiration") != null,
                  stage + " immediately permits the next stroke and arms the idle timer");
            Check(!group.IsHitTestVisible &&
                  (Native.GetWindowLong(group.Hwnd, Native.ExStyle) & Native.Through) != 0,
                  stage + " passes underlying input through");
        }

        private static ReadyPen StartRouted(int row, int previousCount)
        {
            ReadyPen pen = Ready;
            Check(pen != null, "ready for a direct stroke");
            var start = new SD.Point(Area.X + 42, Area.Y + row);
            Check(pen.Route(ReadyPen.Down, start, false), "direct down accepted");
            pen.Route(ReadyPen.Move, new SD.Point(start.X + 58, start.Y + 8), false);
            Pump(65);
            Check(Layer != null && Layer.Surface.Current != null &&
                  Layer.Surface.Marks.Count == previousCount,
                  "active stroke is rendered alongside all previous marks");
            return pen;
        }
        private static long Release(ReadyPen pen, int row)
        {
            pen.Route(ReadyPen.Move, new SD.Point(Area.X + 174, Area.Y + row - 6), false);
            Check(pen.Route(ReadyPen.Up, new SD.Point(Area.X + 218, Area.Y + row), false),
                  "direct release accepted");
            Pump(75);
            Check(Layer != null, "layer survives release");
            return Layer.LastRelease;
        }
        private static void SimulatedReply(long start)
        {
            // Sufficient quiet, sustained peaks and post-onset time to trigger
            // the optional voice rule if it were enabled.
            for (int i = 0; i < 26; ++i)
                Call("AudioSample", start + i * 80L, i < 7 ? 0f : .14f);
        }

        private static void Exercise()
        {
            FollowSettings.AutoClear = false;
            FollowSettings.Resume = true;
            FollowSettings.Float = true;
            FollowSettings.ClearSeconds = 3;
            Check(Field("messages") == null, "test host has no desktop hotkey or mouse hook setup");
            Call("PresenceChanged", true);
            Pump(55);
            Call("BeginOn", Area);
            Pump(80);
            InkWindow group = Layer;
            Check(group != null && group.Editing, "small test canvas started");
            group.BeginStroke(new Point(22, 28));
            group.ContinueStroke(new Point(64, 23));
            group.EndStroke(new Point(128, 35), false);
            long firstUp = group.LastRelease;
            Pump(75);
            ExpectPinned(group, 1, "first release");
            Mark first = group.Surface.Marks[0];

            // The second stroke begins well before the first mark would expire
            // and remains held longer than the entire three-second idle period.
            ReadyPen second = StartRouted(91, 1);
            long heldAt = ReplyGate.Now;
            Check(Layer == group && heldAt - firstUp < 2600,
                  "second stroke resumes the same group before the old deadline");
            WaitUntil(heldAt + 1550);
            second.Route(ReadyPen.Move, new SD.Point(Area.X + 139, Area.Y + 95), false);
            WaitUntil(heldAt + 3280);
            Check(ReplyGate.Now - firstUp > 3100 && Layer == group && group.IsVisible &&
                  group.Surface.Marks.Count == 1 && group.Surface.Marks[0] == first &&
                  group.Surface.Current != null,
                  "neither the held stroke nor the first mark expires during a long drag");
            long secondUp = Release(second, 91);
            ExpectPinned(group, 2, "second release");
            Check(secondUp > firstUp && group.Surface.Marks[0] == first,
                  "second release advances the deadline and retains the first mark");
            Mark secondMark = group.Surface.Marks[1];

            // The second deadline must pass before the 2.5-second assertion
            // below, otherwise an implementation using that old timer could pass.
            WaitUntil(secondUp + 850);
            ReadyPen third = StartRouted(141, 2);
            long thirdUp = Release(third, 141);
            ExpectPinned(group, 3, "third release");
            Check(thirdUp > secondUp && group.Surface.Marks[0] == first &&
                  group.Surface.Marks[1] == secondMark, "third stroke appends without replacing old marks");
            Ready.Route(ReadyPen.Move, new SD.Point(Area.X + 170, Area.Y + 141), false);
            WaitUntil(thirdUp + 2110);
            SimulatedReply(thirdUp + 10);
            Check(Layer == group && group.Surface.Marks.Count == 3,
                  "simulated voice cannot clear the group when voice clearing is off");
            WaitUntil(thirdUp + 2500);
            Check(ReplyGate.Now - secondUp > 3000 && Layer == group &&
                  group.IsVisible && group.Surface.Marks.Count == 3,
                  "all three marks remain 2.5 s after the final release, past the previous deadline");
            while (Layer != null && ReplyGate.Now - thirdUp < 4300) Pump(15);
            long elapsed = ReplyGate.Now - thirdUp;
            Console.WriteLine("Group cleared {0} ms after the third release.", elapsed);
            Check(elapsed >= 2950 && elapsed < 4300 && Layer == null && !group.IsVisible &&
                  Ready != null && Field("expiration") == null,
                  "idle expiry removes the complete group and leaves the pen armed");

            ReadyPen next = StartRouted(68, 0);
            InkWindow fresh = Layer;
            Check(fresh != group, "first gesture after idle starts a fresh group");
            Release(next, 68);
            ExpectPinned(fresh, 1, "fresh group");
            var view = (FrameworkElement)((FloatingPen)Field("pen")).Content;
            var erase = (Button)view.FindName("Erase");
            Check(erase != null && erase.IsVisible, "manual erase is available");
            erase.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(75);
            Check(Layer == null && !fresh.IsVisible && Ready != null && Field("expiration") == null,
                  "manual erase also removes the layer and keeps direct drawing armed");
            ReadyPen afterErase = StartRouted(106, 0);
            InkWindow last = Layer;
            Release(afterErase, 106);
            ExpectPinned(last, 1, "first stroke after manual erase");
            // Three whole gestures delivered before the dispatcher paints.
            ReadyPen rapid = Ready;
            for (int i=0;i<3;++i)
            {
                int y=Area.Y+120+i*20;
                Check(rapid.Route(ReadyPen.Down,new SD.Point(Area.X+42,y),false), "accept immediate repeated down");
                Check(rapid.Route(ReadyPen.Up,new SD.Point(Area.X+185,y+10),false), "accept immediate repeated up");
            }
            Check(rapid.HasInput,"pending input guards the previous deadline");
            Pump(180);
            ExpectPinned(last,4,"three quick strokes after a manual reset");
            Check(!rapid.HasInput,"release input guard once the queue drains");
            Call("Clear");
            Pump(45);
            Check(Ready == null && Layer == null && Field("expiration") == null,
                  "leaving drawing mode releases both the layer and the continuation state");
        }

        [STAThread]
        public static int Main()
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);
            app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                Exercise();
                Console.WriteLine("PASS {0} group assertions.", assertions);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
            finally
            {
                try { Call("Clear"); }
                finally { app.Shutdown(); }
            }
        }
    }
}
