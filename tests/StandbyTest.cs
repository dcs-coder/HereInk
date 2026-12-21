// Synthetic process snapshots and direct in-process callbacks only. Setup
// registers test hotkeys, but the desktop input loop and watcher stay off.
using System;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace HereInk
{
    internal static class StandbyTest
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        private static App app;
        private static int checks;
        private static object Field(string name) { return typeof(App).GetField(name, Flags).GetValue(app); }
        private static void Set(string name, object value) { typeof(App).GetField(name, Flags).SetValue(app, value); }
        private static void Call(string name, params object[] args) { typeof(App).GetMethod(name, Flags).Invoke(app, args); }
        private static bool Waiting { get { return (bool)Field("waiting"); } }
        private static string[] Keys { get { return (string[])Field("boundKeys"); } }
        private static Forms.NotifyIcon Tray { get { return (Forms.NotifyIcon)Field("tray"); } }

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("FAIL " + message);
            ++checks;
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            app.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(delegate { frame.Continue = false; }));
            Dispatcher.PushFrame(frame);
        }

        private static void GateChecks()
        {
            var login = new StartGate(new int[0]);
            Check(!login.Observe(null) && !login.Observe(new int[0]), "no process at login");
            Check(login.Observe(new[] { 18 }), "already running at login");
            var first = new[] { 100, 200 };
            var gate = new StartGate(first);
            first[0] = 777;
            Check(!gate.Observe(new[] { 200, 100 }), "current session is ignored regardless of order");
            Check(!gate.Observe(new[] { 100 }), "closing one process is not a start");
            Check(!gate.Observe(null) && !gate.Observe(new[] { 100, 200 }), "failed query preserves ignored IDs");
            Check(gate.Observe(new[] { 100, 300 }), "a new PID starts even if an older process remains");
            gate = new StartGate(new[] { 16 });
            Check(gate.Observe(new[] { 17 }), "restart between polls");
            gate = new StartGate(new[] { 16 });
            Check(!gate.Observe(new int[0]) && gate.Observe(new[] { 16 }), "confirmed exit permits PID reuse");
        }

        private static void CheckStandby()
        {
            Check(Waiting && Field("startGate") != null && Tray.ContextMenuStrip == Field("waitMenu"),
                "standby menu and gate");
            Check(Array.TrueForAll(Keys, String.IsNullOrEmpty), "standby releases global shortcuts");
            Check(Field("card") == null && Field("overlay") == null && Field("readyPen") == null &&
                Field("tip") == null, "no welcome panel, drawing route or pointer in standby");
            Check(!(bool)Field("desktopInput") && Field("standbyPoll") == null && Field("watcher") == null,
                "test host does not start process or input monitoring");
        }

        private static void CheckAwake()
        {
            Check(!Waiting && Field("startGate") == null && Tray.ContextMenuStrip == Field("normalMenu"),
                "regular menu restored and old gate retired");
            Check(Keys.Length == 5 && Array.TrueForAll(Keys, key => !String.IsNullOrEmpty(key)),
                "all five hotkeys restored");
            Check(Field("watcher") == null && !(bool)Field("desktopInput"), "no live watcher or native pointer route");
        }

        private static void Exercise()
        {
            Check(!(bool)Field("desktopInput"), "nonproduction host");
            Set("waiting", true);
            Call("Setup");
            FollowSettings.Float = FollowSettings.Resume = true;
            ((InkOptions)Field("controls")).ToggleMs = 600;
            Set("launchMode", 2);
            Check(Array.TrueForAll(Keys, String.IsNullOrEmpty), "waiting startup does not acquire shortcuts");
            Call("StartStandby", new int[0]);
            CheckStandby();
            Call("WakeFromStandby", false);
            CheckAwake();
            Check(Field("card") == null, "wake alone does not show a panel");
            Call("OpenManually");
            Pump();
            Check(Field("card") is Window && ((Window)Field("card")).IsVisible, "manual launch shows a panel");

            // Inject the snapshot after the process lookup in CloseToStandby.
            Call("StartStandby", new[] { 52 });
            CheckStandby();
            Check(!((StartGate)Field("startGate")).Observe(new[] { 52 }), "closing ignores the active session");
            Call("OpenManually");
            Pump();
            CheckAwake();
            Check(Field("card") is Window && ((Window)Field("card")).IsVisible, "manual launch wakes waiting app");
            Call("StartStandby", new[] { 52 });
            Call("HandleDailyKey", 0L, true, false, 41u);
            CheckStandby();
            Call("HandleDailyKey", 700L, true, false, 41u);
            Call("HandleDailyKey", 710L, false, false, 42u);
            Pump();
            CheckAwake();
            var ready = Field("readyPen") as ReadyPen;
            var overlay = Field("overlay") as InkWindow;
            Check(ready != null && !ready.IsVirtual && overlay != null && overlay.Editing && Field("card") == null,
                "Ctrl wakes directly into ordinary drawing");
            Call("Clear");
            Call("StartStandby", new[] { 52 });
            CheckStandby();
            var next = (StartGate)Field("startGate");
            Check(next.Observe(new[] { 62 }), "a later session is eligible after clearing");
            Call("WakeFromStandby", true);
            CheckAwake();
            Check(Field("card") == null && Field("readyPen") == null, "automatic wake does not seize the pointer");
            Call("Toggle");
            Check(Field("readyPen") != null, "normal drawing starts after automatic wake");
            Call("StartStandby", new[] { 62 });
            CheckStandby();
        }

        [STAThread]
        public static int Main()
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);
            app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                GateChecks();
                Exercise();
                app.Shutdown();
                if (!app.Dispatcher.HasShutdownStarted) Pump();
                Check((bool)Field("stopping") && Field("startGate") == null, "full exit retires standby");
                Call("WakeFromStandby", false);
                Check(Array.TrueForAll(Keys, String.IsNullOrEmpty), "late wake cannot reacquire shortcuts after exit");
                Console.WriteLine("PASS {0} standby checks.", checks);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { if (!app.Dispatcher.HasShutdownStarted) app.Shutdown(); }
        }
    }
}
