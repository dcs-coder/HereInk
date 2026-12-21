using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SD = System.Drawing;

namespace HereInk
{
    // Only the explicit "放大标注区域" menu command requests a desktop crop.
    internal static class Detail
    {
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        internal static BitmapSource Snapshot(InkWindow window)
        {
            double scale = window.Scale;
            Rect crop = Rect.Empty;
            foreach (var mark in window.Surface.Marks) crop.Union(mark.Bounds);
            if (crop.IsEmpty) throw new InvalidOperationException("请先标注。");
            crop.Inflate(48, 48);
            SD.Rectangle bounds = window.BoundsPx;
            int x = Math.Max(0, (int)Math.Floor(scale * crop.X));
            int y = Math.Max(0, (int)Math.Floor(scale * crop.Y));
            int w = Math.Min(bounds.Width, (int)Math.Ceiling(scale * crop.Right)) - x;
            int h = Math.Min(bounds.Height, (int)Math.Ceiling(scale * crop.Bottom)) - y;
            if (w < 1 || h < 1) throw new InvalidOperationException("请在当前显示器重新标注。");
            var visual = new DrawingVisual();
            using (var b = new SD.Bitmap(w, h, SD.Imaging.PixelFormat.Format32bppRgb))
            {
                using (var g = SD.Graphics.FromImage(b))
                    g.CopyFromScreen(bounds.X + x, bounds.Y + y, 0, 0, b.Size, SD.CopyPixelOperation.SourceCopy);
                var obj = b.GetHbitmap();
                try
                {
                    var source = Imaging.CreateBitmapSourceFromHBitmap(obj, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    source.Freeze();
                    using (var dc = visual.RenderOpen())
                    {
                        dc.DrawImage(source, new Rect(0, 0, w, h));
                        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, -x, -y));
                        Mark.DrawAll(dc, window.Surface.Marks);
                        dc.Pop();
                    }
                }
                finally { DeleteObject(obj); }
            }
            var result = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            result.Render(visual);
            result.Freeze();
            return result;
        }
        internal static Window Create(BitmapSource image)
        {
            double w = Math.Min(SystemParameters.WorkArea.Width * .77, Math.Max(420, image.Width * 1.18));
            double h = Math.Min(SystemParameters.WorkArea.Height * .79, Math.Max(280, (w - 36) * image.Height / image.Width + 100));
            var window = new Window { Title = "圈这里  ·  标注区域快照", Width = w, Height = h, MinWidth = 325, MinHeight = 190,
                Background = new SolidColorBrush(Color.FromRgb(24,34,52)), Topmost = true,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, FontFamily = new FontFamily("Microsoft YaHei UI") };
            var stack = new DockPanel { Margin = new Thickness(14) };
            var line = new DockPanel { Margin = new Thickness(0,0,0,10) };
            var copy = new Button { Content = "复制图片", Padding = new Thickness(12,5,12,5) };
            copy.Click += delegate {
                try { Clipboard.SetImage(image); copy.Content = "已复制"; }
                catch (Exception ex) { MessageBox.Show(window, ex.Message, "剪贴板暂不可用"); }
            };
            DockPanel.SetDock(copy, Dock.Right);
            line.Children.Add(copy);
            line.Children.Add(new TextBlock { Text = "局部快照    ·    Esc 返回原画面", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White });
            DockPanel.SetDock(line, Dock.Top);
            stack.Children.Add(line);
            var view = new Image { Source = image, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
            stack.Children.Add(view);
            window.Content = stack;
            window.PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) { e.Handled = true; window.Close(); } };
            return window;
        }
    }
}
