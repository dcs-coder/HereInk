namespace HereInk
{
    using System;
    using System.IO;
    using System.Windows;
    using System.Windows.Media;
    using System.Windows.Media.Imaging;

    public static class InkTest
    {
        [STAThread]
        public static void Main() { Console.WriteLine(Verify()); }
        static Mark Make(InkTool t, double x, double y, double x2, double y2)
        {
            Mark m = new Mark(t, new Point(x, y), Color.FromRgb(245, 47, 72), 4);
            m.Add(new Point(x2, y2));
            return m;
        }

        static RenderTargetBitmap Render(Mark[] list, bool preview)
        {
            DrawingVisual v = new DrawingVisual();
            using (DrawingContext dc = v.RenderOpen())
            {
                if (preview)
                {
                    dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 300, 220));
                    dc.DrawRectangle(Brushes.MidnightBlue, null, new Rect(300, 0, 300, 220));
                }
                Mark.DrawAll(dc, list);
            }
            RenderTargetBitmap bitmap = new RenderTargetBitmap(preview ? 600 : 240, 220, 96, 96,
                                                               PixelFormats.Pbgra32);
            bitmap.Render(v);
            return bitmap;
        }

        static void Check(Mark m)
        {
            Rect bounds = m.Bounds;
            RenderTargetBitmap bitmap = Render(new[] { m }, false);
            byte[] px = new byte[240 * 220 * 4];
            bitmap.CopyPixels(px, 240 * 4, 0);
            int red = 0, white = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                if (px[i + 3] == 0) continue;
                if (!bounds.Contains((i / 4) % 240 + .5, i / 960 + .5))
                    throw new Exception("Ink outside Bounds");
                if (px[i + 2] > 200 && px[i + 1] < 100) ++red;
                if (px[i + 1] > 180) ++white;
            }
            if (red < 1 || white < 1) throw new Exception("Missing ink or white keyline");
        }

        public static string Verify()
        {
            int n = 0;
            foreach (InkTool t in Enum.GetValues(typeof(InkTool)))
            {
                foreach (Point p in new[] { new Point(120, 110), new Point(122, 110),
                    new Point(130, 110), new Point(200, 110), new Point(120, 20),
                    new Point(40, 40), new Point(194, 193), new Point(40, 199) })
                {
                    Mark m = Make(t, 120, 110, p.X, p.Y);
                    Check(m);
                    if ((p - new Point(120, 110)).Length < 4 && m.Bounds.Width < 32)
                        throw new Exception("Dot too small");
                    ++n;
                    m.Add(new Point(201, 101));
                    Check(m);
                    ++n;
                }
            }
            Mark loop = new Mark(InkTool.Pen, new Point(170, 110), Colors.Red, 4);
            for (int i = 0; i <= 2000; i++)
                loop.Add(new Point(120 + 50 * Math.Cos(i * Math.PI / 1000),
                                    110 + 44 * Math.Sin(i * Math.PI / 1000)));
            Check(loop);
            if (loop.Bounds.Height < 88) throw new Exception("Closed loop disappeared");
            return (n + 1) + " render checks passed";
        }

        public static string Preview()
        {
            Mark pen = Make(InkTool.Pen, 350, 68, 360, 60);
            for (int i = 0; i < 180; i++)
                pen.Add(new Point(i + 360, 60 + Math.Sin(i * .075) * 19));
            Mark[] marks = { Make(InkTool.Oval, 36, 26, 193, 100),
                             Make(InkTool.Box, 145, 128, 354, 182),
                             Make(InkTool.Arrow, 503, 183, 392, 121),
                             Make(InkTool.Arrow, 260, 85, 205, 57),
                             Make(InkTool.Arrow, 76, 150, 76, 150),
                             Make(InkTool.Oval, 513, 149, 522, 149), pen };
            PngBitmapEncoder png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(Render(marks, true)));
            using (MemoryStream ms = new MemoryStream())
            {
                png.Save(ms);
                return Convert.ToBase64String(ms.ToArray());
            }
        }
    }
}
