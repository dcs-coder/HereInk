using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using System.Collections.Generic;

namespace HereInk
{
    // The UI thread owns this state. Volume is a hint, never a transcript
    // or evidence that the assistant understood a particular instruction.
    internal sealed class ReplyGate
    {
        private long quietSince, gapSince, onset, lastLoud, lastSample, armed, pinned;
        private int strong;
        private bool ready, heard, hadSession, previousSpeech;
        internal static long Now { get { return (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency)); } }
        internal ReplyGate() { Reset(); }
        internal void Reset()
        {
            quietSince = gapSince = onset = lastLoud = lastSample = armed = pinned = -1;
            strong = 0; ready = heard = hadSession = previousSpeech = false;
        }
        internal void NewStroke(long now)
        {
            if (heard) { ready = false; quietSince = gapSince = -1; }
            armed = now; pinned = -1; heard = false; onset = -1; strong = 0;
            if (lastLoud >= 0 && now - lastLoud < 420) ready = false;
        }
        internal void Pin(long now) { pinned = now; }
        internal bool Check(long now)
        {
            // Only after release, with time for the user to see the mark.
            return heard && pinned >= 0 && now - pinned >= 850 && now - onset >= 900;
        }
        internal void Sample(long now, float peak)
        {
            if (now <= lastSample || heard) return;
            if (lastSample >= 0 && now - lastSample > 500)
            {
                ready = false; onset = quietSince = gapSince = -1; strong = 0;
            }
            lastSample = now;
            if (peak < 0 || float.IsNaN(peak))
            {
                // No session is not an acknowledgement. Some first replies
                // create the render session only when speech starts.
                if (gapSince < 0) gapSince = now;
                quietSince = onset = -1; strong = 0; ready = false;
                return;
            }
            if (!hadSession && gapSince >= 0 && now - gapSince >= 700) ready = true;
            gapSince = -1; hadSession = true;
            if (peak < .004f)
            {
                if (quietSince < 0) quietSince = now;
                // A brief breath in speech already in progress is not a new answer.
                if (now - quietSince >= (previousSpeech ? 720 : 320))
                { ready = true; previousSpeech=false; onset = -1; strong = 0; }
                return;
            }
            quietSince = -1;
            if (now < armed || armed < 0 || !ready)
            {
                if(now < armed || armed < 0) previousSpeech=true;
                lastLoud = now; ready = false; return;
            }
            if (onset < 0 || now - lastLoud > 245)
            {
                onset = now; strong = 0;
            }
            lastLoud = now;
            ++strong;
            // Reject transients, and never treat speech that predates
            // this mark as its answer.
            if (strong >= 5 && now - onset >= 320) heard = true;
        }
    }

    // Two consecutive matching observations per transition. Losing the target
    // entirely, including process replacement, invalidates a pending start.
    internal sealed class CaptureGate
    {
        private bool active, pending;
        internal bool? Observe(bool hasTarget, bool running)
        {
            if (!hasTarget)
            {
                pending = false;
                if (!active) return null;
                active = false;
                return false;
            }
            if (running == active) { pending = false; return null; }
            if (!pending) { pending = true; return null; }
            active = running;
            pending = false;
            return active;
        }
    }

    internal sealed class SkydiveWatch : IDisposable
    {
        private readonly Dispatcher ui;
        private readonly Action<bool> presence;
        private readonly Action<long,float> sample;
        private readonly Action<bool> micChanged;
        private readonly CaptureGate capture = new CaptureGate();
        private int captureVersion;
        private bool reportedMic;
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly Thread thread;
        private volatile bool watchAudio, stopped;
        private readonly int desktopSession;
        internal SkydiveWatch(Dispatcher ui, Action<bool> presence, Action<long,float> sample, Action<bool> micChanged=null)
        {
            this.ui = ui; this.presence = presence; this.sample = sample;
            this.micChanged = micChanged;
            using (var self = Process.GetCurrentProcess()) desktopSession = self.SessionId;
            thread = new Thread(Run) { IsBackground = true, Name = "HereInk Skydive status" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
        internal bool WatchAudio
        {
            set { lock (wake) if (watchAudio != value && !stopped) { watchAudio = value; wake.Set(); } }
        }
        // Process lists can still contain an exiting UIAccess process. Query
        // only its exit status, without acquiring SYNCHRONIZE or control rights.
        // A hidden background window or low thread count alone proves nothing.
        private const uint LimitedQuery=0x1000, StillActive=259;
        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern bool GetExitCodeProcess(Microsoft.Win32.SafeHandles.SafeProcessHandle process,out uint status);
        internal static uint? ExitStatus(int pid)
        {
            using(var handle=OpenProcess(LimitedQuery,false,pid))
            {
                uint code;
                if(!handle.IsInvalid && GetExitCodeProcess(handle,out code)) return code;
                return null;
            }
        }
        internal static bool MayBeRunning(uint? status)
        {
            // Access failure is inconclusive. Keep the original session-based
            // fallback, in particular for UIAccess on restricted desktops.
            return !status.HasValue || status.Value==StillActive;
        }
        internal static bool HasContinuity(int[] previous, int[] current)
        {
            foreach(int id in previous)
                if(Array.IndexOf(current,id)>=0) return true;
            return false;
        }
        internal static int[] TargetPids(int session)
        {
            var ids=new List<int>();
            var targets=Process.GetProcessesByName("Skydive");
            try
            {
                foreach(var proc in targets)
                    if(proc.SessionId==session && MayBeRunning(ExitStatus(proc.Id))) ids.Add(proc.Id);
            }
            finally { foreach (var proc in targets) proc.Dispose(); }
            ids.Sort();
            return ids.ToArray();
        }
        private void ReportPresence(bool running)
        {
            if (!stopped) ui.BeginInvoke(DispatcherPriority.Normal, new Action(delegate { if (!stopped) presence(running); }));
        }
        private void ReportSample(long time, float level)
        {
            if (!stopped) ui.BeginInvoke(DispatcherPriority.Normal, new Action(delegate {
                if (!stopped && watchAudio && ReplyGate.Now - time < 500) sample(time,level);
            }));
        }
        private void NotifyMic(bool active)
        {
            if (reportedMic == active) return;
            reportedMic = active;
            micChanged(active);
        }
        private void ObserveCapture(bool hasTarget, bool running)
        {
            if (micChanged == null || stopped) return;
            bool? changed = capture.Observe(hasTarget, running);
            if (!changed.HasValue) return;
            int version = Interlocked.Increment(ref captureVersion);
            ui.BeginInvoke(DispatcherPriority.Normal, new Action(delegate {
                // A delayed start must not seize the pointer after a stop.
                if (stopped || (changed.Value && version != Volatile.Read(ref captureVersion))) return;
                NotifyMic(changed.Value);
            }));
        }
        private void Run()
        {
            VoiceMeter meter = null;

            long next = 0, nextCapture = 0;
            bool targetsFresh = false;
            int[] ids = new int[0];
            try
            {
                while (!stopped)
                {
                    if (ReplyGate.Now >= next)
                    {
                        try
                        {
                            int[] current = TargetPids(desktopSession);
                            targetsFresh = true;
                            if (!System.Linq.Enumerable.SequenceEqual(ids,current))
                            {
                                if (meter != null) { meter.Dispose(); meter = null; }
                                // Another process starting or fading out must
                                // not interrupt ink in a surviving session.
                                if (!HasContinuity(ids,current))
                                {
                                    ObserveCapture(false, false);
                                    if (ids.Length > 0) ReportPresence(false);
                                    if (current.Length > 0) ReportPresence(true);
                                    nextCapture = 0;
                                }
                                ids = current;
                            }
                        }
                        catch (Exception) { targetsFresh = false; /* No fresh capture claim from stale PIDs. */ }
                        next = ReplyGate.Now + 1400;
                    }
                    bool pollCapture = micChanged != null && ids.Length != 0;
                    if (pollCapture && ReplyGate.Now >= nextCapture)
                    {
                        bool running = false;
                        try { running = targetsFresh && VoiceMeter.HasActiveCapture(ids); }
                        catch (Exception) { /* Permissions, device switches and audio service loss count as misses. */ }
                        ObserveCapture(true, running);
                        nextCapture = ReplyGate.Now + 320;
                    }
                    if (watchAudio && ids.Length != 0)
                    {
                        float level = -1;
                        try { if (meter == null) meter = new VoiceMeter(); level = meter.Peak(ids); }
                        catch (Exception) { level = -1; }
                        ReportSample(ReplyGate.Now, level);
                        wake.WaitOne(80);
                    }
                    else
                    {
                        if (meter != null) { meter.Dispose(); meter = null; }
                        long deadline = pollCapture ? Math.Min(next, nextCapture) : next;
                        wake.WaitOne((int)Math.Max(40, Math.Min(1400, deadline - ReplyGate.Now)));
                    }
                }
            }
            finally
            {
                if (meter != null) meter.Dispose();
                lock (wake) { stopped = true; wake.Dispose(); }
            }
        }
        public void Dispose()
        {
            // Never wait on the UI thread for the audio service to return.
            // The worker owns cleanup of its COM objects and wait handle.
            lock (wake)
            {
                if (stopped) return;
                stopped = true;
                wake.Set();
            }
            if (micChanged == null) return;
            if (ui.CheckAccess()) NotifyMic(false);
            else if (!ui.HasShutdownStarted)
                ui.BeginInvoke(DispatcherPriority.Normal, new Action(delegate { NotifyMic(false); }));
        }
    }

    internal static class FollowSettings
    {
        private static readonly string Login = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "圈这里 - Skydive 画笔.lnk");
        private static readonly string Target = Assembly.GetExecutingAssembly().Location;
        private static readonly string Settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HereInk","settings.txt");
        internal static bool AutoClear = false, Float = true, Resume = true, MicDual = true, PassControls = false;
        internal static int ClearSeconds = 3;
        internal static void Load()
        {
            try
            {
                if (!File.Exists(Settings)) return;
                string[] lines = File.ReadAllLines(Settings);
                // Before 1.3, voice=on was written even without opt-in.
                AutoClear = Array.IndexOf(lines,"voiceOptIn=on") >= 0;
                Float = Array.IndexOf(lines,"float=off") < 0;
                Resume = Array.IndexOf(lines,"resume=off") < 0;
                PassControls = Array.IndexOf(lines,"passControls=on") >= 0;
                MicDual = Array.IndexOf(lines,"micDual=off") < 0;
                foreach (var t in new int[] {0,1,3,5,10})
                    if (Array.IndexOf(lines,"seconds="+t)>=0) ClearSeconds=t;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        internal static void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Settings));
            File.WriteAllLines(Settings,new [] { AutoClear ? "voiceOptIn=on" : "voiceOptIn=off", Float ? "float=on" : "float=off",
                Resume ? "resume=on" : "resume=off", MicDual ? "micDual=on" : "micDual=off", PassControls ? "passControls=on" : "passControls=off", "seconds="+ClearSeconds });
        }
        internal static bool AtLogin { get { return File.Exists(Login); } }
        private static object Prop(object target, string name, params object[] args)
        {
            var flags = args.Length == 0 ? BindingFlags.GetProperty : BindingFlags.SetProperty;
            return target.GetType().InvokeMember(name, flags, null, target, args);
        }
        internal static void SetLogin(bool enable)
        {
            if (!enable && !AtLogin) return;
            object shell = null, link = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
                link = shell.GetType().InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[] { Login });
                if (AtLogin && !string.Equals((string)Prop(link,"TargetPath"), Target, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("此名称的快捷方式已经指向其他程序，已保留原文件。");
                if (!enable) { File.Delete(Login); return; }
                Prop(link, "TargetPath", Target);
                Prop(link, "Arguments", "--quiet");
                Prop(link, "WorkingDirectory", Path.GetDirectoryName(Target));
                Prop(link, "Description", "在本机托盘待命，Skydive 运行时显示画笔。");
                link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null,link,null);
            }
            finally
            {
                if (link != null) Marshal.ReleaseComObject(link);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }
    }
}
