// Headless path probes for App.AudioSample, PresenceChanged, ResetReply and
// Clear. No Startup, watcher, registered hotkeys, shown windows or audio I/O.
// Run in a fresh STA process with the same sources and resources as FollowTest.
namespace HereInk
{
    using System;
    using System.Reflection;
    using System.Windows;
    using System.Windows.Media;

    public static class VoicePathTest
    {
        static App app;
        static long first;
        static int errors;
        static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static FieldInfo Field(string name) { return typeof(App).GetField(name, Private); }
        static void Call(string name, params object[] args)
        {
            typeof(App).GetMethod(name, Private).Invoke(app, args);
        }
        static void MarkPinned(bool skydivePresent)
        {
            Call("Clear");
            FollowSettings.AutoClear = true;
            Call("PresenceChanged", skydivePresent);
            var layer = new InkWindow(new Preferences(), new System.Drawing.Rectangle(0, 0, 200, 180));
            Field("overlay").SetValue(app, layer);
            Call("ResetReply");
            var mark = new Mark(InkTool.Oval, new Point(40, 40), Colors.Red, 3);
            mark.Add(new Point(110, 110));
            layer.Surface.Marks.Add(mark);
            var gate = (ReplyGate)Field("reply").GetValue(app);
            first = ReplyGate.Now + 20;
            gate.NewStroke(first - 20);
            gate.Pin(first - 10);
        }
        // Samples are scheduled on a virtual timeline, at the watcher's nominal polling rate.
        // Time zero is shortly after release. A negative start describes queued pre-stroke audio.
        static int Trace(Func<int,float> sample, int firstTick = 0, int duration = 3200)
        {
            for (int at = firstTick; at <= duration; at += 80)
            {
                Call("AudioSample", first + at, sample(at));
                if (Field("overlay").GetValue(app) == null) return at;
            }
            return -1;
        }
        static void Report(string label, int actual, bool? shouldClear = null)
        {
            string status = !shouldClear.HasValue ? "PROBE" :
                (actual >= 0) == shouldClear.Value ? "OK" : "FAIL";
            if (status == "FAIL") ++errors;
            Console.WriteLine("{0,-6} {1,-58} {2}", status, label,
                actual < 0 ? "remains" : "clears at " + actual + " ms");
        }
        static float Reply(int t) { return t >= 640 && t < 2000 ? .08f : 0f; }

        [STAThread]
        public static int Main()
        {
            FollowSettings.Float = false;
            FollowSettings.ClearSeconds = 0; // isolate voice path from timer
            FollowSettings.AutoClear = true;
            app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                MarkPinned(true);
                Report("quiet then sustained reply", Trace(Reply), true);
                MarkPinned(true);
                Report("text only with a quiet render session for 60 s", Trace(t => 0f, 0, 60000), false);
                MarkPinned(true);
                Report("text only without a render session for 60 s", Trace(t => -1f, 0, 60000), false);
                MarkPinned(true);
                Report("speech already active at pen down", Trace(t => .08f, -240), false);
                MarkPinned(true);
                Report("preexisting speech, 320 ms pause then resumes",
                    Trace(t => t >= 0 && t < 320 ? 0f : .08f, -240), false);
                MarkPinned(true);
                Report("preexisting speech, 480 ms pause then resumes",
                    Trace(t => t >= 0 && t < 480 ? 0f : .08f, -240),false);
                MarkPinned(true);
                Report("reply at 400 ms after only 320 ms sampled quiet",
                    Trace(t => t >= 400 ? .08f : 0f),true);
                MarkPinned(true);
                Report("short reply: 4 measured peaks then silence",
                    Trace(t => t >= 640 && t < 960 ? .08f : 0f),false);
                MarkPinned(true);
                Report("first render session appears at 960 ms, then voice",
                    Trace(t => t < 960 ? -1f : .08f), true);
                MarkPinned(true);
                Report("new device after a previously silent session",
                    Trace(t => t < 640 ? 0f : t < 1600 ? -1f : .08f),false);
                MarkPinned(true);
                FollowSettings.AutoClear = false;
                Call("ResetReply");
                Report("option off", Trace(Reply), false);
                MarkPinned(false);
                Call("PresenceChanged", true);
                Report("process detected after pin: quiet then reply", Trace(Reply),true);
                MarkPinned(true);
                Call("PresenceChanged", false);
                Call("PresenceChanged", true);
                Report("PID set changed: quiet then reply", Trace(Reply),true);
                MarkPinned(true);
                FollowSettings.AutoClear = false;
                Call("ResetReply");
                FollowSettings.AutoClear = true;
                Call("ResetReply");
                Report("option enabled after pin: quiet then reply", Trace(Reply),true);
                MarkPinned(false);
                Call("PresenceChanged", true);
                Report("process detected after pin: speech already active", Trace(t => .08f), false);
                return errors == 0 ? 0 : 1;
            }
            finally { Call("Clear"); app.Shutdown(); }
        }
    }
}
