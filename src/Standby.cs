using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace HereInk
{
    // Closing to standby ignores the current session until a new process
    // appears. An empty snapshot also permits later reuse of a process ID.
    internal sealed class StartGate
    {
        private int[] ignored;
        internal StartGate(int[] initial) { ignored=(int[])initial.Clone(); }
        internal bool Observe(int[] current)
        {
            if(current==null) return false;
            if(current.Length==0) { ignored=new int[0]; return false; }
            foreach(int id in current) if(Array.IndexOf(ignored,id)<0) return true;
            return false;
        }
    }

    internal sealed partial class App
    {
        private int launchMode;
        private bool waiting, checking;
        private Forms.ContextMenuStrip normalMenu, waitMenu;
        private Forms.ToolStripMenuItem closeToStandby;
        private DispatcherTimer standbyPoll;
        private StartGate startGate;
        private int localSession;
        private static readonly string[] LaunchNames={"仅手动打开","登录时在托盘待命","随 Skydive 启动"};

        private void ChangeLaunchMode(int value)
        {
            if(launchMode==value) return;
            FollowSettings.SetLaunchMode(value);
            launchMode=value;
        }

        private Forms.ToolStripMenuItem CreateLaunchMenu()
        {
            var parent=new Forms.ToolStripMenuItem("启动方式");
            for(int i=0;i<LaunchNames.Length;i++) {
                int mode=i;
                var item=new Forms.ToolStripMenuItem(LaunchNames[i]);
                item.Click+=delegate {
                    try { ChangeLaunchMode(mode); }
                    catch(Exception ex) { MessageBox.Show("未能更改启动方式。\n"+ex.GetBaseException().Message,"圈这里"); }
                };
                parent.DropDownItems.Add(item);
                parent.DropDownOpening+=delegate { item.Checked=launchMode==mode; };
            }
            return parent;
        }
        private void OpenManually()
        {
            if(stopping) return;
            if(waiting) WakeFromStandby(false);
            if(settingsWindow!=null) { settingsWindow.Activate(); return; }
            if(!Dual && (overlay==null || !overlay.Editing)) Welcome(true);
        }
        private void CloseToStandby()
        {
            if(stopping || waiting || launchMode!=2 || settingsWindow!=null || takingPreview) return;
            int[] current;
            try {
                using(var self=Process.GetCurrentProcess()) current=SkydiveWatch.TargetPids(self.SessionId);
            } catch(Exception) {
                tray.ShowBalloonTip(2600,"圈这里","暂时无法检查 Skydive，已保留画笔。",Forms.ToolTipIcon.Info);
                return;
            }
            StartStandby(current);
        }
        private void StartStandby(int[] initial)
        {
            waiting=true;
            if(watcher!=null) { watcher.Dispose(); watcher=null; }
            Dismiss();
            skyRunning=micActive=false;
            if(pen!=null) pen.Hide();
            UnbindKeys();
            if(waitMenu==null) {
                waitMenu=new Forms.ContextMenuStrip { Font=new Font("Microsoft YaHei UI",10) };
                Menu(waitMenu,"打开圈这里",OpenManually);
                Menu(waitMenu,"画笔设置…",delegate { WakeFromStandby(false); EditControls(); });
                waitMenu.Items.Add(new Forms.ToolStripSeparator());
                AddUpdateMenu(waitMenu);
                waitMenu.Items.Add(new Forms.ToolStripSeparator());
                Menu(waitMenu,"彻底退出圈这里",delegate { Shutdown(); });
            }
            tray.ContextMenuStrip=waitMenu;
            tray.Text=controls.ToggleMs>0 ? "圈这里 · 等候 Skydive，长按 Ctrl 或点击打开" : "圈这里 · 等候 Skydive，点击打开";
            using(var self=Process.GetCurrentProcess()) localSession=self.SessionId;
            startGate=new StartGate(initial);
            if(!desktopInput) return;
            standbyPoll=new DispatcherTimer(DispatcherPriority.Background,Dispatcher);
            standbyPoll.Interval=TimeSpan.FromMilliseconds(1200);
            standbyPoll.Tick+=delegate { CheckForStart(); };
            standbyPoll.Start();
            CheckForStart();
        }
        private void CheckForStart()
        {
            if(checking || !waiting || stopping) return;
            checking=true;
            var gate=startGate;
            int session=localSession;
            ThreadPool.QueueUserWorkItem(delegate {
                int[] current=null;
                try { current=SkydiveWatch.TargetPids(session); }
                catch(Exception) { /* Failure is not proof of process exit. */ }
                Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate {
                    if(gate!=startGate || stopping || !waiting) return;
                    checking=false;
                    if(gate.Observe(current)) WakeFromStandby(true);
                }));
            });
        }
        private void StopStandby()
        {
            if(standbyPoll!=null) { standbyPoll.Stop(); standbyPoll=null; }
            checking=false;
            startGate=null;
        }
        private void WakeFromStandby(bool fromSkydive)
        {
            if(!waiting || stopping) return;
            StopStandby();
            waiting=false;
            tray.ContextMenuStrip=normalMenu;
            BindKeys(controls,true);
            UpdateKeys();
            if(desktopInput) StartFollowing();
            if(fromSkydive && !FollowSettings.Float)
                tray.ShowBalloonTip(2400,"圈这里","已随 Skydive 启动，点击托盘图标即可绘画。",Forms.ToolTipIcon.Info);
        }
    }
}
