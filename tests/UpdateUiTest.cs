using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HereInk
{
    // Drive a detached dialog with synthetic release data. No browser, network,
    // global input registration or install action is used in this test.
    internal static class UpdateUiTest
    {
        private static int assertions;
        private static void Check(bool ok,string label)
        {
            if(!ok) throw new Exception("FAIL "+label);
            assertions++;
        }
        private static void Prefs()
        {
            string file=Path.Combine(Path.GetTempPath(),"HereInk-prefs-"+Guid.NewGuid().ToString("N")+".txt");
            try {
                long now=DateTime.UtcNow.Ticks;
                var p=new UpdatePreferences(file);
                Check(p.Enabled && p.Due(now),"new install is eligible");
                p.Save(true,now);
                p=new UpdatePreferences(file);
                Check(p.LastCheck==now && !p.Due(now),"restart respects the persisted check");
                Check(!p.Due(now+TimeSpan.TicksPerDay-1) && p.Due(now+TimeSpan.TicksPerDay),"daily boundary");
                p.Save(false,now);
                p=new UpdatePreferences(file);
                Check(!p.Enabled && !p.Due(now+3*TimeSpan.TicksPerDay),"opt out survives restart");
                p.Save(true,now);
                Check(p.Enabled && !p.Due(now),"re-enabling keeps the last check");
                File.WriteAllText(file,"0\ninvalid");
                Check(!new UpdatePreferences(file).Enabled,"timestamp error retains opt out");
            } finally { if(File.Exists(file)) File.Delete(file); }
        }
        private static Button Get(UpdateDialog d,string name)
        {
            return (Button)typeof(UpdateDialog).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(d);
        }
        private static void Draw(UpdateDialog d)
        {
            var panel=(FrameworkElement)d.Content;
            panel.Measure(new Size(432,Double.PositiveInfinity));
            panel.Arrange(new Rect(0,0,432,panel.DesiredSize.Height));
            panel.UpdateLayout();
            var bitmap=new RenderTargetBitmap(432,(int)Math.Ceiling(panel.DesiredSize.Height),96,96,PixelFormats.Pbgra32);
            bitmap.Render(panel);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using(var f=File.Create("UpdatePreview.png")) png.Save(f);
        }
        [STAThread] public static int Main(string[] args)
        {
            try {
                Prefs();
                int installs=0, pages=0, retries=0;
                var dialog=new UpdateDialog(new Version(2,6,0,0));
                dialog.Install+=delegate { installs++; };
                dialog.ViewRelease+=delegate { pages++; };
                dialog.CheckAgain+=delegate { retries++; };
                var action=Get(dialog,"primary");
                var later=Get(dialog,"dismiss");
                dialog.Busy("checking","metadata");
                Check(action.Visibility==Visibility.Collapsed,"no action during check");
                dialog.Offer(new ReleaseInfo(new Version(2,7,0,0)));
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(pages==1 && installs==0,"unverified package is manual only");
                dialog.Offer(new ReleaseInfo(new Version(2,7,0,0),new string('a',64),125000));
                Check((string)action.Content=="更新并重启" && (string)later.Content=="稍后","explicit, optional install");
                Check(!action.IsDefault && installs==0,"no automatic consent");
                if(Array.IndexOf(args,"--render")>=0) Draw(dialog);
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(installs==1 && pages==1,"confirmation requests exactly one installation");
                dialog.Busy("downloading","wait");
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(installs==1 && action.Visibility==Visibility.Collapsed,"no repeated install while busy");
                dialog.Retry("network","retry");
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(retries==1 && installs==1,"retry only checks");
                dialog.ShowStatus("current","ready","done");
                Check(action.Visibility==Visibility.Collapsed && (string)later.Content=="done","no install for current release");
                dialog.Close();
                Console.WriteLine("PASS {0} update preference and dialog checks.",assertions);
                return 0;
            } catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
