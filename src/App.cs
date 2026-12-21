using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using SD = System.Drawing;

[assembly: AssemblyTitle("圈这里 · 屏幕画笔")]
[assembly: AssemblyProduct("HereInk")]
[assembly: AssemblyDescription("本地屏幕标注工具，配合 Skydive 使用")]
[assembly: AssemblyVersion("2.6.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace HereInk
{
    internal sealed partial class App : Application
    {
        private const string Instance = @"Local\HereInk.66bb3c37.v1";
        private const string Prompt = "我会边说边画，也会在屏幕上写临时文字标注。我说“这里”时，请结合圈内、箭头所指的对象和旁边的文字理解我的意思，等我说明完再操作原窗口。黄色标注由我手动清除，其他标注会自动清除，不用点击画笔，也不要把标记写进原文件。看不清时先问我。";
        private readonly Preferences prefs = new Preferences();
        private Forms.NotifyIcon tray;
        private HwndSource messages;
        private InkWindow overlay;
        private Window card, preview;
        private string draw, clear, dualKey;
        private VirtualTip tip;
        private bool releasedToDesktop;
        private bool Dual { get { return readyPen!=null && readyPen.IsVirtual; } }
        private EventWaitHandle wake;
        private RegisteredWaitHandle waiter;
        private bool stopping, takingPreview;
        private Forms.ToolStripMenuItem previewItem;
        private SD.Icon icon;
        private SkydiveWatch watcher;
        private FloatingPen pen;
        private bool skyRunning, desktopInput, standalone;
        private bool NormalAvailable { get { return FollowSettings.Resume && (standalone || (skyRunning && FollowSettings.Float)); } }
        private readonly ReplyGate reply = new ReplyGate();
        private Forms.ToolStripMenuItem floatItem, voiceItem;
        private ReadyPen readyPen;
        private SD.Rectangle readyBounds;
        private bool escapeBound;
        private DispatcherTimer expiration;
        private long expiresFrom;

        [STAThread]
        public static int Main(string[] args)
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);
            if(!UpdateInstaller.WaitForPrevious(args)) return 1;
            bool first;
            using (var mutex = new Mutex(true, Instance, out first))
            {
                if (!first)
                {
                    if (Array.IndexOf(args,"--quiet")>=0 || Array.IndexOf(args,"--wait-skydive")>=0) return 0;
                    try { using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, Instance + ".Wake")) signal.Set(); }
                    catch (WaitHandleCannotBeOpenedException) { }
                    return 0;
                }
                try
                {
                    var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
                    {
                        e.Handled = true;
                        app.Clear();
                        MessageBox.Show("本次标注已结束。\n" + e.Exception.Message, "圈这里", MessageBoxButton.OK, MessageBoxImage.Warning);
                    };
                    app.desktopInput=true;
                    app.wake=new EventWaitHandle(false, EventResetMode.AutoReset, Instance + ".Wake");
                    if (Array.IndexOf(args,"--enable-follow")>=0) FollowSettings.SetLaunchMode(1);
                    app.waiting=Array.IndexOf(args,"--wait-skydive")>=0;
                    app.Setup();
                    if(app.waiting) {
                        int[] ignore=new int[0];
                        if(args.Length>0 && args[0]=="--hereink-restart") {
                            try { using(var self=Process.GetCurrentProcess()) ignore=SkydiveWatch.TargetPids(self.SessionId); }
                            catch(Exception) { /* The next scan will retry. */ }
                        }
                        app.StartStandby(ignore);
                    } else app.StartFollowing();
                    app.StartDailyKey();
                    app.StartUpdateChecks();
                    if (!app.waiting && (Array.IndexOf(args, "--quiet") < 0 || app.draw == null || app.clear == null)) app.Welcome(true);
                    return app.Run();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "圈这里 · 启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        internal static string Register(IntPtr handle, int id, string options)
        {
            foreach (char k in options)
                if (Native.RegisterHotKey(handle, id, 0x4003, (uint)k)) return "Ctrl + Alt + " + k;
            return null;
        }
        private static string FileAt(string file) { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, file); }
        private static void Open(string file)
        {
            if (!File.Exists(FileAt(file))) { MessageBox.Show("请将 " + file + " 和程序放在同一文件夹。", "圈这里"); return; }
            Process.Start(new ProcessStartInfo(FileAt(file)) { UseShellExecute = true });
        }
        private void Menu(Forms.ContextMenuStrip menu, string name, Action click)
        {
            menu.Items.Add(name, null, delegate { Dispatcher.BeginInvoke(DispatcherPriority.Background, click); });
        }
        private void Setup()
        {
            FollowSettings.Load();
            var cfg = new HwndSourceParameters("HereInk hotkeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 0, Height = 0 };
            messages = new HwndSource(cfg);
            messages.AddHook(Hotkey);
            controls=InkOptions.Load();
            if(!waiting) BindKeys(controls,true);
            launchMode=desktopInput ? FollowSettings.LaunchMode : 0;
            UpdateKeys();
            var menu = new Forms.ContextMenuStrip();
            menu.Font = new SD.Font("Microsoft YaHei UI", 10);
            Menu(menu, "开始标注      " + draw, Toggle);
            Menu(menu, "清除笔迹      " + clear, UserErase);
            Menu(menu, "放大标注区域…", ShowPreview);
            previewItem = (Forms.ToolStripMenuItem)menu.Items[2];
            Menu(menu, "添加文字标注", BeginText);
            Menu(menu, "双光标画笔（实验）    " + dualKey, ToggleDual);
            Menu(menu,"固定上一笔",FixLast);
            Menu(menu,"选择图形",ShapesAtPointer);
            Menu(menu,"画笔设置…",EditControls);
            menu.Opening += delegate { previewItem.Enabled = overlay != null && !overlay.Editing && !takingPreview; };
            menu.Items.Add(new Forms.ToolStripSeparator());
            floatItem = Option(menu,"Skydive 运行时显示画笔",delegate {
                FollowSettings.Float = !FollowSettings.Float;
                if (!FollowSettings.Float && !standalone) ReleaseDrawing();
                RefreshPen(); FollowSettings.Save();
            });
            var passItem=Option(menu,"画笔开启时放行可点击控件",delegate {
                FollowSettings.PassControls=!FollowSettings.PassControls;
                if(readyPen!=null && !Dual) LeaveDrawing();
                FollowSettings.Save();
            });
            var micItem=Option(menu,"Skydive 使用麦克风时自动开启双光标",delegate {
                FollowSettings.MicDual=!FollowSettings.MicDual;
                ApplyMicPreference();
                FollowSettings.Save();
            });
            voiceItem = Option(menu,"允许播放声音提前清除（实验）",delegate {
                FollowSettings.AutoClear = !FollowSettings.AutoClear;
                ResetReply(); FollowSettings.Save();
            });
            var delays = new Forms.ToolStripMenuItem("最后一笔松手后清除临时标注");
            foreach (int seconds in new [] { 1,3,5,10,0 })
            {
                int value=seconds;
                var item=new Forms.ToolStripMenuItem(value==0 ? "关闭定时清除" : value + " 秒");
                delays.DropDownItems.Add(item);
                delays.DropDownOpening += delegate { item.Checked = FollowSettings.ClearSeconds == value; };
                item.Click += delegate {
                    FollowSettings.ClearSeconds=value;
                    ScheduleErase(true); FollowSettings.Save();
                };
            }
            menu.Items.Add(delays);
            var resumeItem = Option(menu,"连续画多笔，清除后继续画",delegate {
                FollowSettings.Resume=!FollowSettings.Resume;
                if (!FollowSettings.Resume) ReleaseDrawing();
                RefreshPen(); FollowSettings.Save();
            });
            var startMenu=CreateLaunchMenu();
            menu.Items.Add(startMenu);
            menu.Opening += delegate {
                resumeItem.Checked = FollowSettings.Resume;
                passItem.Checked=FollowSettings.PassControls;
                floatItem.Checked = FollowSettings.Float;
                micItem.Checked=FollowSettings.MicDual;
                voiceItem.Checked = FollowSettings.AutoClear;
                closeToStandby.Available=launchMode==2;
            };
            menu.Items.Add(new Forms.ToolStripSeparator());
            Menu(menu, "查看快捷键", delegate { Welcome(false); });
            Menu(menu, "复制 Skydive 自定义指令", CopyPrompt);
            if (File.Exists(FileAt("练习一下.html"))) Menu(menu, "打开练习页", delegate { Open("练习一下.html"); });
            if (File.Exists(FileAt("使用说明.txt"))) Menu(menu, "使用说明", delegate { Open("使用说明.txt"); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            AddUpdateMenu(menu);
            menu.Items.Add(new Forms.ToolStripSeparator());
            Menu(menu,"关闭画笔，等候下次 Skydive",CloseToStandby);
            closeToStandby=(Forms.ToolStripMenuItem)menu.Items[menu.Items.Count-1];
            Menu(menu, "彻底退出圈这里", delegate { Shutdown(); });
            normalMenu=menu;
            icon = SD.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
            tray = new Forms.NotifyIcon { Icon = icon, Text = "圈这里  ·  " + (draw ?? "单击标注") + " 标注   " + (clear ?? "右键") + " 清除",
                ContextMenuStrip = menu, Visible = true };
            UpdateKeys();
            tray.MouseClick += delegate(object o, Forms.MouseEventArgs e)
            {
                if (waiting) {
                    if(e.Button==Forms.MouseButtons.Left) Dispatcher.BeginInvoke(new Action(OpenManually));
                    return;
                }
                if (e.Button == Forms.MouseButtons.Left) Dispatcher.BeginInvoke(new Action(Toggle));
                if (e.Button == Forms.MouseButtons.Middle) UserErase();
            };
            if(wake==null) wake=new EventWaitHandle(false,EventResetMode.AutoReset);
            waiter = ThreadPool.RegisterWaitForSingleObject(wake, delegate {
                Dispatcher.BeginInvoke(new Action(OpenManually));
            }, null, -1, false);
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplayChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch += OnSession;
        }
        private Forms.ToolStripMenuItem Option(Forms.ContextMenuStrip menu, string label, Action option)
        {
            Menu(menu, label, delegate {
                try { option(); }
                catch(Exception e) { MessageBox.Show("未能保存该设置。\n" + e.GetBaseException().Message, "圈这里"); }
            });
            return (Forms.ToolStripMenuItem)menu.Items[menu.Items.Count-1];
        }
        private void StartFollowing()
        {
            watcher = new SkydiveWatch(Dispatcher, PresenceChanged, AudioSample, MicrophoneChanged);
        }
        private void PresenceChanged(bool value)
        {
            if (stopping || waiting || value == skyRunning) return;
            skyRunning = value;
            if(!value) { micActive=micRequested=autoDual=false; if(micRetry!=null) micRetry.Stop(); }
            if (!value && Dual) { if(overlay!=null && overlay.VirtualText) overlay.NoteClick(false); LeaveDrawing(); return; }
            if (!value && !standalone) ReleaseDrawing();
            ScheduleErase(true);
            ResetReply(); RefreshPen();
        }
        private void RefreshPen()
        {
            if (stopping || waiting || Dispatcher.HasShutdownStarted) return;
            if (settingsWindow!=null || Dual || (!standalone && (!skyRunning || !FollowSettings.Float)) || (overlay != null && overlay.Editing) || preview != null || takingPreview)
            {
                if (pen != null && pen.IsVisible) pen.Hide();
                return;
            }
            if (pen == null) pen = new FloatingPen(Toggle, UserErase, LeaveDrawing, BeginText, ToggleDual, dualKey, EditControls,controls.SwapButtons);
            if (overlay!=null && !overlay.Editing && !releasedToDesktop && !PreferDual && FollowSettings.Resume && readyPen==null)
                StartReady(overlay.BoundsPx);
            pen.Present(overlay != null && !overlay.Editing, readyPen != null,escapeBound,readyPen!=null && readyPen.Paused,PreferDual);
        }
        private void ResetReply()
        {
            reply.Reset();
            bool active=skyRunning && FollowSettings.AutoClear && overlay != null && !overlay.TextMode && !takingPreview && preview == null;
            if (active && (overlay.Surface.Current!=null || overlay.Surface.Marks.Count>0))
            {
                long now=ReplyGate.Now;
                reply.NewStroke(now);
                if (!overlay.Editing) reply.Pin(now);
            }
            if (watcher != null) watcher.WatchAudio = active;
        }
        private void AudioSample(long at, float peak)
        {
            if (stopping || overlay == null || overlay.TextMode || !skyRunning || !FollowSettings.AutoClear || preview != null || takingPreview) return;
            reply.Sample(at,peak);
            if (!overlay.Editing && overlay.Surface.Current == null && reply.Check(at) &&
                (readyPen==null || !readyPen.HasInput)) ExpireTemporary(overlay);
        }
        private void DisplayChanged(object sender, EventArgs args) { Dispatcher.BeginInvoke(new Action(Clear)); }
        private void OnSession(object sender, Microsoft.Win32.SessionSwitchEventArgs args)
        {
            if (args.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock)
                Dispatcher.BeginInvoke(new Action(Clear));
        }
        private IntPtr Hotkey(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg==0xff) CheckChord(l);
            if (msg == 0x312)
            {
                unchecked { chordActivity++; }
                if ((int)w == 11) { handled = true; Dispatcher.BeginInvoke(new Action(Toggle)); }
                if ((int)w == 12) { handled = true; Dispatcher.BeginInvoke(new Action(UserErase)); }
                if ((int)w == 13 && escapeBound) {
                    handled=true;
                    var before=readyPen;
                    Dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(delegate {
                        if(before!=readyPen) return;
                        EscapeDrawing();
                    }));
                }
                if ((int)w == 14) { handled=true; Dispatcher.BeginInvoke(new Action(ToggleDual)); }
                if ((int)w == 15) { handled=true; Dispatcher.BeginInvoke(new Action(FixLast)); }
                if ((int)w == 16) { handled=true; Dispatcher.BeginInvoke(new Action(ShapesAtPointer)); }
            }
            return IntPtr.Zero;
        }
        private void CopyPrompt()
        {
            try { Clipboard.SetText(Prompt); tray.ShowBalloonTip(2600, "已复制自定义指令", "可以粘贴到 Skydive 设置中的 Custom instructions。", Forms.ToolTipIcon.Info); }
            catch (Exception ex) { MessageBox.Show("剪贴板暂不可用。\n" + ex.Message, "圈这里"); }
        }
        private void Welcome(bool brief)
        {
            if (card != null) { card.Activate(); return; }
            var info = Native.Load("Welcome.xaml");
            ((TextBlock)info.FindName("DrawKey")).Text = draw ?? "单击托盘图标";
            ((TextBlock)info.FindName("ClearKey")).Text = clear ?? "右键菜单清除";
            ((TextBlock)info.FindName("DualKey")).Text = dualKey ?? "点击悬浮条的「双光标」";
            ((TextBlock)info.FindName("Gestures")).Text=GuideText();
            ((TextBlock)info.FindName("PinKey")).Text=boundKeys[3]??"未绑定";
            ((TextBlock)info.FindName("ShapeKey")).Text=boundKeys[4]??"未绑定";
            var win = new Window {
                Title = "圈这里 · 使用提示", Content = info, WindowStyle = WindowStyle.None, AllowsTransparency = true,
                Background = Brushes.Transparent, ShowInTaskbar = false, Topmost = true, ShowActivated = false,
                ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0
            };
            card = win;
            ((Button)info.FindName("Close")).Click += delegate { win.Close(); };
            ((Button)info.FindName("Begin")).Click += delegate { win.Close(); Dispatcher.BeginInvoke(new Action(Toggle)); };
            var practice = (Button)info.FindName("Practice");
            practice.IsEnabled = File.Exists(FileAt("练习一下.html"));
            practice.Click += delegate { win.Close(); Open("练习一下.html"); };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(13) };
            timer.Tick += delegate { if (!win.IsMouseOver) win.Close(); };
            win.Closed += delegate { timer.Stop(); card = null; };
            win.KeyDown += delegate(object o, System.Windows.Input.KeyEventArgs e) {
                if (e.Key == System.Windows.Input.Key.Escape) win.Close();
            };
            SD.Rectangle area = Forms.Screen.PrimaryScreen.WorkingArea;
            win.Loaded += delegate {
                var src = PresentationSource.FromVisual(win);
                double s = src.CompositionTarget.TransformToDevice.M11;
                Native.SetWindowPos(new WindowInteropHelper(win).Handle, Native.TopMost,
                    Math.Max(area.Left, area.Right - (int)Math.Ceiling((win.ActualWidth + 5)*s)),
                    Math.Max(area.Top, area.Bottom - (int)Math.Ceiling((win.ActualHeight + 5)*s)), 0, 0, 0x11);
            };
            win.Show();
            if (brief && draw != null && clear != null) timer.Start();
        }
        private void Clear()
        {
            Dismiss(); RefreshPen();
        }
        private void CancelTimer()
        {
            if (expiration != null) { expiration.Stop(); expiration=null; }
        }
        private void ScheduleErase(bool fresh)
        {
            CancelTimer();
            var mark = overlay;
            if ((!skyRunning && !standalone && !Dual && !releasedToDesktop) || mark == null || mark.Editing || !mark.Surface.Marks.Exists(m=>!m.IsFixed) ||
                preview!=null || takingPreview || FollowSettings.ClearSeconds<=0 || stopping) return;
            long now=ReplyGate.Now;
            expiresFrom=fresh || mark.LastRelease==0 ? now : mark.LastRelease;
            long due = expiresFrom + 1000L*FollowSettings.ClearSeconds;
            var timer=new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            expiration=timer;
            timer.Interval=TimeSpan.FromMilliseconds(Math.Max(1,due-now));
            timer.Tick+=delegate {
                timer.Stop();
                if (timer!=expiration || mark!=overlay) return;
                expiration=null;
                if (readyPen!=null && readyPen.HasInput) return;
                if ((skyRunning || standalone || Dual || releasedToDesktop) && !stopping && !takingPreview && preview==null) ExpireTemporary(mark);
            };
            timer.Start();
        }
        private void UserErase()
        {
            if (readyPen!=null && (readyPen.HasInput || readyPen.Paused)) return;
            if (overlay!=null && overlay.VirtualText) { overlay.NoteClick(false); }
            if (readyPen!=null && overlay==null) return;
            if (overlay!=null && overlay.Editing && overlay.RoutedStroke && readyPen!=null) {
                RemoveInk(); RefreshPen(); return;
            }
            if (overlay!=null && !overlay.Editing && preview==null && !takingPreview) ErasePinned(overlay);
            else Clear();
        }
        private void RemoveInk()
        {
            CancelTimer();
            if(overlay!=null && overlay.Shaping && readyPen!=null) {
                readyPen.SelectingShape=false;
                if(tip!=null) tip.Editing(false,readyPen.VirtualPoint);
            }
            if (overlay != null) { var old=overlay; overlay=null; old.Close(); }
            ResetReply();
        }
        private void ErasePinned(InkWindow mark)
        {
            if (mark==null || overlay!=mark || mark.Editing || mark.Surface.Current!=null) return;
            var bounds=mark.BoundsPx;
            // Do not tear down and recreate the mouse hook at the boundary
            // between groups. A queued physical down must keep its matching up.
            RemoveInk();
            if(Dual) return;
            if(releasedToDesktop) { releasedToDesktop=false; RefreshPen(); return; }
            if (!stopping && NormalAvailable) {
                if (readyPen==null) StartReady(bounds);
            } else StopReady();
            RefreshPen();
        }
        private void DropPartial()
        {
            if(overlay==null || !overlay.Editing || !overlay.RoutedStroke) return;
            overlay.InterruptStroke();
            if(overlay!=null && overlay.Surface.Marks.Count==0) RemoveInk();
        }
        private void ReleaseDrawing()
        {
            standalone=false;
            if(overlay!=null && overlay.VirtualText) overlay.NoteClick(false);
            StopReady();
            DropPartial();
        }
        private void StopReady()
        {
            if (readyPen!=null) { readyPen.Dispose(); readyPen=null; }
            if (escapeBound && messages!=null) Native.UnregisterHotKey(messages.Handle,13);
            escapeBound=false;
            if (tip!=null) { var old=tip; tip=null; old.Dispose(); }
        }
        private void ToggleDual()
        {
            if(Dual) { EndDual(); return; }
            micRequested=false;
            var pointer=Forms.Cursor.Position;
            var bounds=Forms.Screen.FromPoint(pointer).Bounds;
            var origin=pointer;
            if(pen!=null && pen.Contains(pointer))
                origin=new SD.Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2);
            BeginDualOn(bounds,origin);
        }
        private void BeginDualOn(SD.Rectangle bounds,SD.Point origin)
        {
            if(stopping || settingsWindow!=null || Dual || takingPreview || preview!=null ||
               (overlay!=null && (overlay.TextMode || overlay.Surface.Current!=null))) return;
            if(card!=null) card.Close();
            standalone=false;
            StopReady();
            releasedToDesktop=false;
            if(overlay!=null && overlay.Editing && overlay.BoundsPx==bounds && overlay.Surface.Marks.Count>0) {
                releasedToDesktop=true;
                overlay.InterruptStroke();
                overlay.Finish();
                releasedToDesktop=false;
            }
            if(overlay!=null && (overlay.Editing || overlay.BoundsPx!=bounds)) RemoveInk();
            if(overlay!=null) overlay.ResetTap();
            if(pen!=null) pen.Hide();
            StartReady(bounds,origin);
            if(!Dual) { releasedToDesktop=overlay!=null; RefreshPen(); return; }
            var owner=readyPen;
            tip=new VirtualTip(bounds,escapeBound?"Esc":dualKey,controls);
            owner.TipChanged=delegate(SD.Point pt) {
                if(readyPen==owner && tip!=null) tip.MoveTo(pt,overlay!=null && overlay.Surface.Current!=null);
            };
            owner.TipChanged(owner.VirtualPoint);
            ScheduleErase(true);
        }
        private void EndDual()
        {
            if(!Dual) return;
            autoDual=micRequested=false;
            if(overlay!=null && overlay.VirtualText) overlay.NoteClick(false);
            releasedToDesktop=true;
            ReleaseDrawing();
            releasedToDesktop=overlay!=null;
            ScheduleErase(true);
            RefreshPen();
        }
        private void StartReady(SD.Rectangle bounds,SD.Point? origin=null)
        {
            var area=origin.HasValue ? bounds : SD.Rectangle.Intersect(bounds,Forms.Screen.FromRectangle(bounds).WorkingArea);
            ReadyPen next=null;
            next=new ReadyPen(Dispatcher,area,delegate(SD.Point pos) {
                var floating=pen;
                var layer=overlay;
                return (floating!=null && floating.Contains(pos)) || (layer!=null && layer.OverTools(pos));
            },delegate(int kind,SD.Point pt) {
                if (readyPen!=next || stopping) return;
                if(kind==ReadyPen.Cancel) { if(Dual) EndDual(); else LeaveDrawing(); return; }
                if(kind==ReadyPen.CancelFigure) {
                    if(overlay!=null && overlay.Shaping) overlay.CancelShape();
                    return;
                }
                if(kind==ReadyPen.DesktopClick) {
                    if(overlay!=null) overlay.ResetTap();
                    return;
                }
                if(kind==ReadyPen.PressNote || kind==ReadyPen.PlaceNote || kind==ReadyPen.CancelNote) {
                    if(overlay!=null && overlay.VirtualText) {
                        if(kind==ReadyPen.PressNote) overlay.PressNote(next.EventTime);
                        else overlay.NoteClick(kind==ReadyPen.PlaceNote,next.EventTime);
                    }
                    return;
                }
                if(kind==ReadyPen.Erase && next.EditingNote) { UserErase(); return; }
                if(next.EditingNote) {
                    if(kind==ReadyPen.Up && overlay!=null) overlay.NoteClick(true);
                    return;
                }
                if(kind==ReadyPen.Hover) {
                    if(overlay!=null && overlay.Shaping)
                        overlay.FigureHover(overlay.Surface.PointFromScreen(new Point(pt.X,pt.Y)));
                    else if(!next.HasInput) next.WatchMoves=false;
                    return;
                }
                if(kind==ReadyPen.Erase) {
                    if(overlay!=null) { RemoveInk(); RefreshPen(); }
                    return;
                }
                if(kind==ReadyPen.Abort || kind==ReadyPen.Busy || kind==ReadyPen.Idle) {
                    if(kind==ReadyPen.Abort || (kind==ReadyPen.Busy && (overlay==null || !overlay.Shaping)))
                        DropPartial();
                    RefreshPen();
                    return;
                }
                if(kind==ReadyPen.Down)
                {
                    next.WatchMoves=true;
                    CancelTimer();
                    if (overlay==null) OpenLayer(bounds,true,false);
                    else if (!overlay.Editing)
                    {
                        if (pen!=null) pen.Hide();
                        overlay.AppendStroke();
                    }
                }
                if(overlay==null || !overlay.Editing || !overlay.RoutedStroke) return;
                var active=overlay;
                var pos=active.Surface.PointFromScreen(new Point(pt.X,pt.Y));
                if (kind==ReadyPen.Down) active.BeginStrokeAt(pos,next.EventTime);
                else if (kind==ReadyPen.Move) active.ContinueStrokeAt(pos,next.EventTime);
                else if (kind==ReadyPen.Up)
                {
                    if (!Dual && !NormalAvailable) StopReady();
                    active.EndStrokeAt(pos,!Dual && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift)!=0,next.EventTime);
                }
            },origin);
            readyBounds=bounds;
            next.SwapButtons=controls.SwapButtons;
            readyPen=next;
            // Standalone test hosts do not register desktop input.
            if (messages==null || !desktopInput) return;
            if(!origin.HasValue && FollowSettings.PassControls) {
                next.Controls=new InteractiveProbe();
                next.Controls.Observe(Forms.Cursor.Position);
            }
            if (!next.Install())
            {
                StopReady();
                tray.ShowBalloonTip(2400,"圈这里","暂时无法安全接收鼠标，已退出续画。",Forms.ToolTipIcon.Info);
                return;
            }
            escapeBound=Native.RegisterHotKey(messages.Handle,13,0x4000,0x1b);
        }
        private void Dismiss()
        {
            standalone=autoDual=micRequested=false;
            if(micRetry!=null) micRetry.Stop();
            releasedToDesktop=false;
            StopReady(); CancelTimer();
            if (card != null) card.Close();
            if (overlay != null) { var old = overlay; overlay = null; old.Close(); }
            if (preview != null) preview.Close();
            ResetReply();
        }
        private void Toggle()
        {
            if(VoiceTool()) return;
            if(Dual) { EndDual(); return; }
            if(!CanToggleDaily()) return;
            if(readyPen!=null || (overlay!=null && overlay.Editing)) { LeaveDrawing(); return; }
            BeginOn(Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds);
            // An explicit daily session is independent of the Skydive process.
            standalone=readyPen!=null;
        }
        private void BeginOn(SD.Rectangle bounds)
        {
            var retained=overlay!=null && overlay.BoundsPx==bounds ? overlay.Surface.Marks.FindAll(m=>m.IsFixed) : null;
            Dismiss();
            standalone=FollowSettings.Resume && (!skyRunning || !FollowSettings.Float);
            if(NormalAvailable) {
                StartReady(bounds);
                if(readyPen==null) { RefreshPen(); return; }
                OpenLayer(bounds,true);
            } else OpenLayer(bounds,false);
            if(retained!=null && retained.Count>0) {
                overlay.Surface.Marks.AddRange(retained);
                overlay.Surface.InvalidateVisual();
            }
        }
        private void BeginText()
        {
            if(VoiceTool()) return;
            if (Dual || stopping || settingsWindow!=null || takingPreview || preview!=null || (readyPen!=null && (readyPen.Paused || readyPen.HasInput))) return;
            if (overlay!=null && (overlay.Surface.Current!=null || overlay.Shaping || overlay.TextMode)) return;
            CancelTimer();
            releasedToDesktop=false;
            StopReady();
            if (card!=null) card.Close();
            if (pen!=null) pen.Hide();
            if(!skyRunning) standalone=FollowSettings.Resume;
            if (overlay==null) OpenLayer(Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds,false);
            overlay.SelectText();
        }
        private void OpenLayer(SD.Rectangle bounds,bool routed,bool tools=true)
        {
            overlay = new InkWindow(prefs, bounds) { Options=controls };
            overlay.RoutedStroke=routed;
            var current = overlay;
            current.Closed += delegate {
                if (overlay == current) { overlay = null; StopReady(); CancelTimer(); ResetReply(); RefreshPen(); }
            };
            overlay.Canceled += LeaveDrawing;
            current.ShapeModeChanged+=delegate(bool choosing) {
                if(overlay!=current || readyPen==null) return;
                readyPen.SelectingShape=choosing;
                if(tip!=null) tip.Editing(choosing,readyPen.VirtualPoint);
            };
            current.EmptyShapeCanceled+=delegate { if(current==overlay) { RemoveInk(); RefreshPen(); } };
            bool fromDual=false, fromReady=false;
            current.TextActivity+=delegate {
                if(overlay==current && Dual) readyPen.NoteActivity();
            };
            current.TextModeChanged += delegate {
                if (current!=overlay) return;
                if (current.TextMode) {
                    fromDual=Dual;
                    fromReady=readyPen!=null;
                    CancelTimer();
                    if(fromReady && current.QuickText) {
                        current.UseVirtualText();
                        readyPen.EditingNote=true;
                        if(tip!=null) tip.Editing(true,readyPen.VirtualPoint);
                        // Let the active IME handle its own Escape key.
                        if(escapeBound && messages!=null) Native.UnregisterHotKey(messages.Handle,13);
                        escapeBound=false;
                    } else StopReady();
                } else if(readyPen!=null && readyPen.EditingNote) {
                    readyPen.EditingNote=false;
                    readyPen.NoteActivity();
                    if(tip!=null) tip.Editing(false,readyPen.VirtualPoint);
                    if(!escapeBound && messages!=null)
                        escapeBound=Native.RegisterHotKey(messages.Handle,13,0x4000,0x1b);
                }
                ResetReply();
            };
            current.QuickFinished += delegate(Point anchor,bool resume) {
                if (current!=overlay || stopping) return;
                if(fromReady && readyPen!=null) {
                    // Keep the same input route until the matching button is released.
                    if(current.Surface.Marks.Count>0) current.Finish();
                    else { RemoveInk(); RefreshPen(); }
                    return;
                }
                // First close the editor without re-arming the ordinary hook.
                // Losing focus must never silently re-capture the pointer.
                releasedToDesktop=true;
                if(current.Surface.Marks.Count>0) current.Finish();
                else RemoveInk();
                releasedToDesktop=overlay!=null;
                if(resume && fromReady && !fromDual && NormalAvailable && !PreferDual) {
                    releasedToDesktop=false;
                    StartReady(bounds);
                }
                RefreshPen();
            };
            current.ReturnToTools += delegate {
                if (current!=overlay || !NormalAvailable || PreferDual) return;
                if (readyPen==null) StartReady(bounds);
                if (readyPen!=null) current.UseRoutedTools();
                else Clear();
            };
            current.StrokeStarted += delegate {
                if (current == overlay) { CancelTimer(); reply.NewStroke(ReplyGate.Now); }
            };
            current.Pinned += delegate {
                if (current == overlay) { reply.Pin(ReplyGate.Now); ScheduleErase(false); RefreshPen(); }
            };
            if (pen != null) pen.Hide();
            ResetReply();
            overlay.Start(tools);
            if (routed) overlay.UpdateLayout();
        }
        private void ShowPreview()
        {
            if (Dual || takingPreview || overlay == null || overlay.Editing) return;
            if (preview != null) { preview.Activate(); return; }
            takingPreview = true;
            StopReady(); CancelTimer();
            ResetReply(); RefreshPen();
            var target = overlay;
            target.Hide();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
            timer.Tick += delegate {
                timer.Stop();
                takingPreview = false;
                if (overlay != target || stopping) { RefreshPen(); return; }
                try
                {
                    var image = Detail.Snapshot(target);
                    preview = Detail.Create(image);
                    preview.Closed += delegate {
                        preview = null;
                        if (!stopping && overlay == target) { target.ShowActivated = false; target.Show(); }
                        ResetReply(); ScheduleErase(true);
                        RefreshPen();
                    };
                    preview.Show();
                }
                catch (Exception ex) { MessageBox.Show("无法显示局部预览。\n" + ex.Message, "圈这里"); }
                finally { if (preview == null && overlay == target && !target.IsVisible) { target.ShowActivated = false; target.Show(); ResetReply(); ScheduleErase(true); } RefreshPen(); }
            };
            timer.Start();
        }
        protected override void OnExit(ExitEventArgs e)
        {
            stopping = true;
            if(updatePoll!=null) updatePoll.Stop();
            StopStandby();
            if(ctrlPoll!=null) ctrlPoll.Stop();
            StopChordGuard();
            if(micRetry!=null) micRetry.Stop();
            StopReady(); CancelTimer();
            if (watcher != null) watcher.Dispose();
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplayChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSession;
            if (waiter != null) waiter.Unregister(null);
            if (wake != null) wake.Dispose();
            if (messages != null)
            {
                UnbindKeys();
                messages.Dispose();
            }
            if (tray != null) { tray.Visible = false; tray.ContextMenuStrip=null; tray.Dispose(); }
            if(normalMenu!=null) normalMenu.Dispose();
            if(waitMenu!=null) waitMenu.Dispose();
            if (icon != null) icon.Dispose();
            base.OnExit(e);
        }
    }
}
