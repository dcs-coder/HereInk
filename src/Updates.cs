using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace HereInk
{
    internal sealed class UpdatePreferences
    {
        private readonly string path;
        internal bool Enabled { get; private set; }
        internal long LastCheck { get; private set; }
        internal UpdatePreferences(string file)
        {
            path=file;
            Enabled=true;
            try {
                if(!File.Exists(path)) return;
                string[] values=File.ReadAllLines(path);
                Enabled=values.Length>0 && values[0]=="1";
                long ticks;
                if(values.Length>1 && Int64.TryParse(values[1],NumberStyles.None,CultureInfo.InvariantCulture,out ticks))
                    LastCheck=ticks;
            } catch(IOException) { Enabled=false; }
              catch(UnauthorizedAccessException) { Enabled=false; }
        }
        internal bool Due(long now)
        {
            return Enabled && (LastCheck<=0 || now<LastCheck || now-LastCheck>=TimeSpan.TicksPerDay);
        }
        internal void Save(bool enabled,long ticks)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllLines(temp,new[] { enabled ? "1" : "0", ticks.ToString(CultureInfo.InvariantCulture) });
                if(File.Exists(path)) File.Replace(temp,path,null);
                else File.Move(temp,path);
                Enabled=enabled;
                LastCheck=ticks;
            } finally { if(File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal sealed partial class App
    {
        private const string ReleasesUrl=UpdateFeed.Releases+"/latest";
        private static readonly Version RunningVersion=Assembly.GetExecutingAssembly().GetName().Version;
        private readonly UpdatePreferences updates=new UpdatePreferences(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HereInk","updates.txt"));
        private DispatcherTimer updatePoll;
        private UpdateDialog updateWindow;
        private bool queryingUpdate,pendingNotice,downloading;
        private ReleaseInfo available;
        private long lastAttempt;

        private void AddUpdateMenu(Forms.ContextMenuStrip menu)
        {
            Menu(menu,"检查更新…",OpenUpdates);
            var check=(Forms.ToolStripMenuItem)menu.Items[menu.Items.Count-1];
            var automatic=Option(menu,"自动检查更新",delegate {
                updates.Save(!updates.Enabled,updates.LastCheck);
                if(!updates.Enabled) pendingNotice=false;
                else PollForUpdates();
            });
            menu.Opening+=delegate {
                automatic.Checked=updates.Enabled;
                check.Text=downloading ? "正在下载更新…" : queryingUpdate ? "正在检查更新…" :
                    available==null ? "检查更新…" : "发现新版 "+available.Tag+"，查看更新…";
            };
        }
        private void StartUpdateChecks()
        {
            // Only the desktop entry point starts the timer.
            tray.BalloonTipClicked+=delegate {
                if(available!=null && !waiting && !stopping && tray.BalloonTipTitle=="圈这里有新版本")
                    Dispatcher.BeginInvoke(new Action(OpenUpdates));
                tray.BalloonTipTitle="";
            };
            tray.BalloonTipClosed+=delegate { tray.BalloonTipTitle=""; };
            updatePoll=new DispatcherTimer(DispatcherPriority.Background,Dispatcher);
            updatePoll.Interval=TimeSpan.FromSeconds(15);
            updatePoll.Tick+=delegate {
                updatePoll.Interval=TimeSpan.FromMinutes(1);
                PollForUpdates();
            };
            updatePoll.Start();
        }
        private bool UpdateIdle()
        {
            return !stopping && readyPen==null && overlay==null && preview==null && !takingPreview &&
                (settingsWindow==null || settingsWindow==updateWindow);
        }
        private void NotifyUpdate()
        {
            if(!pendingNotice || available==null || !updates.Enabled || waiting || updateWindow!=null ||
               !UpdateIdle() || micActive || tray==null) return;
            pendingNotice=false;
            tray.BalloonTipTitle="圈这里有新版本";
            tray.BalloonTipText="已发布 "+available.Tag+"。点击查看更新，确认后才会下载。";
            tray.BalloonTipIcon=Forms.ToolTipIcon.Info;
            tray.ShowBalloonTip(6000);
        }
        private void PollForUpdates()
        {
            if(!desktopInput || stopping || waiting || !updates.Enabled || queryingUpdate || downloading || updateWindow!=null) return;
            NotifyUpdate();
            long now=DateTime.UtcNow.Ticks;
            if(updates.Due(now) && (lastAttempt==0 || now<lastAttempt || now-lastAttempt>=TimeSpan.TicksPerDay))
                CheckRelease();
        }
        private void OpenUpdates()
        {
            if(stopping) return;
            if(updateWindow!=null) { updateWindow.Activate(); return; }
            if(!UpdateIdle()) {
                tray.ShowBalloonTip(3800,"圈这里","请先结束绘画、清空标注并关闭设置或预览，再检查更新。",Forms.ToolTipIcon.Info);
                return;
            }
            if(card!=null) card.Close();
            pendingNotice=false;
            var dialog=new UpdateDialog(RunningVersion);
            updateWindow=dialog;
            settingsWindow=dialog; // Existing input guards suspend drawing and mic transitions.
            RefreshPen();
            dialog.ViewRelease+=delegate {
                try { Process.Start(new ProcessStartInfo(available==null ? ReleasesUrl : available.PageUrl) { UseShellExecute=true }); }
                catch(Exception) { MessageBox.Show(dialog,"请在浏览器中打开 "+ReleasesUrl,"圈这里"); }
            };
            dialog.CheckAgain+=CheckRelease;
            dialog.Install+=InstallUpdate;
            dialog.Closed+=delegate {
                if(dialog!=updateWindow) return;
                updateWindow=null;
                settingsWindow=null;
                if(!stopping) RefreshPen();
            };
            if(downloading) dialog.ShowStatus("上次下载尚未结束","已取消安装。请稍后重新检查更新。","关闭");
            else if(available!=null && !queryingUpdate) dialog.Offer(available);
            else CheckRelease();
            dialog.Show();
        }
        private async void CheckRelease()
        {
            if(stopping || downloading) return;
            if(updateWindow!=null) updateWindow.Busy("正在检查更新","正在连接 GitHub，查询最新稳定版。");
            if(queryingUpdate) return;
            queryingUpdate=true;
            lastAttempt=DateTime.UtcNow.Ticks;
            try { updates.Save(updates.Enabled,lastAttempt); }
            catch(Exception) { /* A read-only profile must not prevent manual checks. */ }
            try {
                var release=await Task.Run(new Func<ReleaseInfo>(UpdateFeed.Latest));
                if(stopping || (updateWindow==null && !updates.Enabled)) return;
                available=release.Version>RunningVersion ? release : null;
                pendingNotice=available!=null && updateWindow==null;
                if(updateWindow!=null) {
                    if(available!=null) updateWindow.Offer(available);
                    else updateWindow.ShowStatus("已是最新版本","当前版本已是最新稳定版，无需更新。","完成");
                } else NotifyUpdate();
            } catch(Exception) {
                if(!stopping && updateWindow!=null)
                    updateWindow.Retry("暂时无法检查更新","请检查网络，或前往 GitHub 发布页查看最新版本。");
            } finally { queryingUpdate=false; }
        }
        private async void InstallUpdate()
        {
            var dialog=updateWindow;
            var release=available;
            if(dialog==null || downloading || queryingUpdate || release==null || !release.CanInstall ||
               release.Version<=RunningVersion || !UpdateIdle()) return;
            downloading=true;
            dialog.Busy("正在下载 "+release.Tag,"下载完成后将核对 SHA-256 并重启画笔。关闭本窗口可取消安装。");
            try {
                byte[] package=await Task.Run(new Func<byte[]>(delegate { return UpdateFeed.Download(release); }));
                // A closed dialog no longer authorizes installation.
                if(stopping || dialog!=updateWindow) return;
                if(!UpdateIdle()) { dialog.Retry("安装已暂停","请结束绘画并清空标注，再重新检查更新。"); return; }
                UpdateInstaller.Start(package,release.Version,release.Digest,waiting);
                Shutdown();
            } catch(Exception) {
                if(!stopping && dialog==updateWindow)
                    dialog.Retry("未能完成更新","请检查网络和程序目录的写入权限。也可以从 GitHub 发布页手动下载 Windows 版。");
            } finally { downloading=false; }
        }
    }
}
