namespace HereInk
{
    using System;
    using System.IO;
    using System.Windows;
    using System.Windows.Media;
    using System.Windows.Media.Imaging;

    public static class LabelTest
    {
        private static int count;
        private static readonly Color Red = Color.FromRgb(249, 38, 61);
        private static void Require(bool condition, string description)
        {
            if (!condition) throw new Exception("FAIL " + description);
            ++count;
        }
        private static RenderTargetBitmap Render(Size size, double scale, bool preview, params Mark[] items)
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                if (preview)
                {
                    dc.DrawRectangle(Brushes.White, null, new Rect(size));
                    dc.DrawRectangle(Brushes.SlateGray, null,
                        new Rect(size.Width / 2, 0, size.Width / 2, size.Height));
                }
                Mark.DrawAll(dc, items);
            }
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale),
                (int)Math.Ceiling(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            return bitmap;
        }
        private static Rect Check(string message, Size size, Point anchor, double scale)
        {
            Mark label = Mark.Label(message, anchor, Red, size);
            Rect box = label.Bounds;
            Require(label.IsLabel && !label.IsFixed && label.StrokeColor == Red &&
                    box.Width > 8 && box.Height > 8, "temporary label properties");
            Require(new Rect(size).Contains(box), "extent lies inside the viewport");
            label.Add(new Point(500, 500));
            Require(label.Bounds == box, "a label cannot be changed by a pointer update");
            RenderTargetBitmap bitmap = Render(size, scale, false, label);
            int stride = bitmap.PixelWidth * 4;
            byte[] pixels = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);
            int red = 0, white = 0, dark = 0, innerText = 0;
            Rect inner = box;
            inner.Inflate(-9, -9);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] == 0) continue;
                int x = (i % stride) / 4, y = i / stride;
                double sx = (x + .5) / scale, sy = (y + .5) / scale;
                if (x == 0 || y == 0 || x == bitmap.PixelWidth - 1 || y == bitmap.PixelHeight - 1)
                    throw new Exception("FAIL drawing reaches edge");
                if (!box.Contains(sx, sy))
                    throw new Exception(String.Format("FAIL ink at ({0}, {1}) outside {2}", sx, sy, box));
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                if (r > 195 && g < 90 && b < 100) ++red;
                if (r > 190 && g > 190 && b > 190) { ++white; if (inner.Contains(sx, sy)) ++innerText; }
                if (r < 40 && g < 55 && b < 75 && pixels[i + 3] > 235) ++dark;
            }
            Require(red > 5 && dark > 20 && white > 5 && innerText > 0, "accent, white rim, panel and text");
            label.Fix();
            label.Fix();
            Require(label.IsLabel && label.IsFixed && label.StrokeColor == Color.FromRgb(255, 221, 0) &&
                    label.Bounds == box, "fixed label keeps the original bounds and turns yellow");
            byte[] pinned = new byte[pixels.Length];
            Render(size, scale, false, label).CopyPixels(pinned, stride, 0);
            int yellowAccent = 0, yellowRim = 0, whiteLetters = 0, panel = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] != pinned[i + 3]) throw new Exception("FAIL fixed label silhouette changed");
                if (pixels[i + 3] == 0) continue;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                bool yellow = pinned[i + 2] > 195 && pinned[i + 1] > 155 && pinned[i] < 90;
                if (yellow && r > 195 && g < 90 && b < 100) ++yellowAccent;
                if (yellow && r > 190 && g > 190 && b > 190) ++yellowRim;
                if (b != pinned[i] || g != pinned[i + 1] || r != pinned[i + 2]) continue;
                if (r > 190 && g > 190 && b > 190) ++whiteLetters;
                if (r == 24 && g == 34 && b == 52) ++panel;
            }
            Require(yellowAccent > 5 && yellowRim > 5, "yellow pointer, stripe and rim");
            Require(whiteLetters > 5 && panel > 20, "white lettering and dark panel preserved");
            return box;
        }
        public static string Preview()
        {
            Size s = new Size(800, 450);
            Mark line = new Mark(InkTool.Arrow, new Point(420, 350), Red, 4.5);
            line.Add(new Point(320, 310));
            var bitmap = Render(s, 1, true,
                Mark.Label("这里只改文字", new Point(0, 0), Red, s),
                Mark.Label("Increase to 24 px\n保持原有的行距", new Point(800, 0), Colors.DodgerBlue, s),
                Mark.Label("将此处的标题与下方正文左对齐，保留图标和原来的配色。", new Point(270, 135), Red, s),
                Mark.Label("边缘测试", new Point(0, 450), Colors.SeaGreen, s),
                Mark.Label("不要移动标签 B", new Point(800, 450), Colors.DarkOrange, s), line);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var ms = new MemoryStream())
            {
                png.Save(ms);
                return Convert.ToBase64String(ms.ToArray());
            }
        }
        [STAThread]
        public static int Main()
        {
            try
            {
                count = 0;
                var s = new Size(720, 460);
                var corners = new[] { new Point(), new Point(s.Width, 0), new Point(0, s.Height),
                                      new Point(s.Width, s.Height), new Point(s.Width / 2, s.Height / 2) };
                foreach (Point p in corners)
                {
                    Check("调整大小 Size 18", s, p, 1);
                    Check("保留图标\r\n只改文字，字号 18 px", s, p, 1.5);
                    Check(new string('改', 180), s, p, 1);
                    Check(new string('W', 180), s, p, 1.25);
                }
                Rect one = Check("编辑文字", s, corners[0], 1);
                Rect two = Check("编辑\n文字", s, corners[0], 1);
                Rect many = Check(new string('字', 180), s, corners[0], 1);
                Rect token = Check(new string('X', 180), s, corners[0], 1);
                Require(two.Height >= one.Height + 18, "explicit line break adds a full line");
                Require(many.Height > two.Height * 2 && many.Width <= 427, "Chinese paragraph wraps");
                Require(token.Height > two.Height && token.Width <= 427, "long English identifier wraps");
                Check("请调整顶部标题的颜色和字号。\nUpdate title", new Size(260, 180), new Point(250, 105), 2);
                Check("左上角", new Size(310, 215), new Point(-5, -5), 1);
                Check("这里标为 0.75 mm", new Size(300, 210), new Point(301, 222), 1.5);
                foreach (InkTool t in Enum.GetValues(typeof(InkTool)))
                {
                    var m = new Mark(t, new Point(12, 12), Red, 4.5);
                    m.Add(new Point(142, 89));
                    Require(!m.IsLabel && !m.Bounds.IsEmpty, "regular tool " + t);
                    Render(s, 1, false, m, Mark.Label("标注 A", new Point(155, 70), Red, s));
                }
                Console.WriteLine("PASS {0} label assertions.", count);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
