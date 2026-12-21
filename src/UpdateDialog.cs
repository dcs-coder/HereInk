using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace HereInk
{
    internal sealed class UpdateDialog : Window
    {
        internal event Action ViewRelease, Install, CheckAgain;
        private readonly TextBlock title, detail;
        private readonly Button primary, dismiss;
        private readonly ProgressBar progress;
        private Action selected;
        private static Brush Paint(byte r,byte g,byte b) { return new SolidColorBrush(Color.FromRgb(r,g,b)); }
        private static TextBlock Text(string value,double size,Brush brush)
        {
            return new TextBlock { Text=value, TextWrapping=TextWrapping.Wrap, FontSize=size, Foreground=brush };
        }
        private static Button Command(string caption,Brush background,Brush foreground)
        {
            return new Button { Content=caption, Background=background, Foreground=foreground,
                Cursor=Cursors.Hand, Padding=new Thickness(14,7,14,7), MinHeight=34,
                BorderThickness=new Thickness(0), FontWeight=FontWeights.SemiBold, FontSize=13 };
        }
        internal UpdateDialog(Version version)
        {
            Title="圈这里 · 检查更新";
            Width=Math.Min(452,SystemParameters.WorkArea.Width-18);
            SizeToContent=SizeToContent.Height;
            WindowStartupLocation=WindowStartupLocation.CenterScreen;
            ResizeMode=ResizeMode.NoResize;
            FontFamily=new FontFamily("Microsoft YaHei UI");
            Background=Brushes.White;
            var ink=Paint(25,40,60);
            var gray=Paint(74,92,114);
            var blue=Paint(30,87,187);
            var stack=new StackPanel { Margin=new Thickness(24,22,24,20), Background=Brushes.White };
            Content=stack;
            var top=new DockPanel();
            var page=Command("查看发布页 ↗",Brushes.Transparent,blue);
            page.Padding=new Thickness(2,0,2,0);
            page.MinHeight=24;
            page.Click+=delegate { if(ViewRelease!=null) ViewRelease(); };
            DockPanel.SetDock(page,Dock.Right);
            top.Children.Add(page);
            var current=Text("圈这里    /    当前版本 "+version.ToString(3),13,gray);
            current.VerticalAlignment=VerticalAlignment.Center;
            top.Children.Add(current);
            stack.Children.Add(top);
            title=Text("",22,ink);
            title.FontWeight=FontWeights.SemiBold;
            title.Margin=new Thickness(0,18,0,8);
            stack.Children.Add(title);
            detail=Text("",14,gray);
            detail.LineHeight=23;
            stack.Children.Add(detail);
            progress=new ProgressBar { Height=4, Foreground=blue, Margin=new Thickness(0,18,0,0) };
            stack.Children.Add(progress);
            var row=new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(0,24,0,0) };
            dismiss=Command("稍后",Paint(238,242,248),ink);
            dismiss.Click+=delegate { Close(); };
            row.Children.Add(dismiss);
            primary=Command("",blue,Brushes.White);
            primary.Margin=new Thickness(10,0,0,0);
            primary.Click+=delegate { if(selected!=null) selected(); };
            row.Children.Add(primary);
            stack.Children.Add(row);
            PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.Key==Key.Escape) { e.Handled=true; Close(); }
            };
        }
        internal void ShowStatus(string heading,string info,string exit)
        {
            title.Text=heading; detail.Text=info;
            progress.IsIndeterminate=false;
            progress.Visibility=Visibility.Collapsed;
            primary.Visibility=Visibility.Collapsed;
            selected=null;
            dismiss.Content=exit;
        }
        internal void Busy(string heading,string info)
        {
            ShowStatus(heading,info,"关闭");
            progress.Visibility=Visibility.Visible;
            progress.IsIndeterminate=true;
        }
        private void Choose(string caption,Action action)
        {
            primary.Content=caption;
            selected=action;
            primary.Visibility=Visibility.Visible;
        }
        internal void Retry(string heading,string info)
        {
            ShowStatus(heading,info,"关闭");
            Choose("重新检查",CheckAgain);
        }
        internal void Offer(ReleaseInfo release)
        {
            ShowStatus("发现新版本 "+release.Tag,release.CanInstall ?
                "确认后将从 GitHub 下载 Windows 版，校验通过后替换当前目录中的程序和随附文档并重启。你的设置会保留。" :
                "此版本没有可校验的 Windows 更新包。请前往 GitHub 发布页查看说明并手动下载。","稍后");
            if(release.CanInstall) Choose("更新并重启",Install);
            else Choose("打开 GitHub",ViewRelease);
        }
    }
}
