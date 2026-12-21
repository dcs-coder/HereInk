// Off-screen only. Render the palette itself, with no window or desktop input.
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HereInk
{
    internal static class RadialTest
    {
        private static readonly FigureKind[] Kinds = (FigureKind[])Enum.GetValues(typeof(FigureKind));
        private static readonly Size Preview = new Size(440, 400);
        private static readonly Color Paper = Color.FromRgb(231, 240, 249);
        private static int layouts, renders;

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        // Derive the shifted hub from opposing buttons, independently of the
        // original long-press point, which may be right against an edge.
        private static Point Hub(ShapePalette palette)
        {
            Point a = palette.Center(Kinds[0]), b = palette.Center(Kinds[4]);
            return a + (b - a) * .5;
        }

        private static void CheckLayout(ShapePalette palette, Size area, Point anchor)
        {
            palette.Open(anchor, area);
            Point hub = Hub(palette);
            double radius = (palette.Center(Kinds[0]) - hub).Length;
            string where = " in " + area + " at " + anchor;
            Check(radius > 0 && !palette.Hit(hub).HasValue, "Missing center gap" + where);
            if (area == Preview && anchor == new Point(220, 200))
                Check((hub - anchor).Length < 1, "Unnecessary center shift" + where);
            for (int i = 0; i < Kinds.Length; i++)
            {
                FigureKind kind = Kinds[i];
                double angle = i * Math.PI / 4;
                Vector direction = new Vector(Math.Sin(angle), -Math.Cos(angle));
                Point expected = hub + direction * radius;
                Point p = palette.Center(kind);
                Check((p - expected).Length < .01 * radius, "Wrong radial position of " + kind + where);
                Check(p.X >= 0 && p.Y >= 0 && p.X < area.Width && p.Y < area.Height,
                    "Unreachable " + kind + where);
                Check(palette.Hit(p) == kind, "Missed " + kind + where);
                // Check the interior of the wedge on either side of the icon.
                foreach (double offset in new[] { -.25, .25 })
                {
                    Vector v = new Vector(Math.Sin(angle + offset), -Math.Cos(angle + offset));
                    Check(palette.Hit(hub + v * radius) == kind, "Narrow or offset sector " + kind + where);
                }
                Check(!palette.Hit(hub + direction * (.1 * radius)).HasValue, "Center selects " + kind + where);
                Check(!palette.Hit(hub + direction * (3 * radius)).HasValue, "Hit beyond rim" + where);
                palette.Hover(p);
                Check(palette.Hit(p) == kind, "Hover moved " + kind + where);
            }
            palette.Hover(hub);
            layouts++;
        }

        private static RenderTargetBitmap Render(Border host, double scale)
        {
            host.Measure(Preview);
            host.Arrange(new Rect(Preview));
            host.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)(Preview.Width * scale), (int)(Preview.Height * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(host);
            renders++;
            return bitmap;
        }

        private static byte[] Patch(RenderTargetBitmap image, Point dip, double scale)
        {
            int half = (int)(10 * scale), side = 2 * half + 1;
            var box = new Int32Rect((int)(dip.X * scale) - half, (int)(dip.Y * scale) - half, side, side);
            byte[] data = new byte[side * side * 4];
            image.CopyPixels(box, data, side * 4, 0);
            return data;
        }

        private static int Changes(byte[] a, byte[] b)
        {
            int changed = 0;
            for (int i = 0; i < a.Length; i += 4)
                if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i+1] - b[i+1]) + Math.Abs(a[i+2] - b[i+2]) > 12)
                    changed++;
            return changed;
        }

        private static void Save(RenderTargetBitmap image, string name)
        {
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using (var file = File.Create(name)) png.Save(file);
        }

        private static void CheckRender(Point anchor, double scale, string file)
        {
            var palette = new ShapePalette();
            var host = new Border { Background = new SolidColorBrush(Paper), Child = palette };
            CheckLayout(palette, Preview, anchor);
            var idle = Render(host, scale);
            Point triangle = palette.Center(FigureKind.Triangle);
            palette.Hover(triangle);
            var hot = Render(host, scale);
            if (file != null) Save(hot, file);
            palette.Hover(Hub(palette));
            var reset = Render(host, scale);
            foreach (FigureKind kind in Kinds)
            {
                Point p = palette.Center(kind);
                byte[] cold = Patch(idle, p, scale);
                byte[] warm = Patch(hot, p, scale);
                string where = " on " + kind + " at scale " + scale + ", anchor " + anchor;
                int visible = 0;
                for (int i = 0; i < cold.Length; i += 4)
                    if (cold[i+3] > 240 && (cold[i] != Paper.B || cold[i+1] != Paper.G || cold[i+2] != Paper.R))
                        visible++;
                Check(visible > 30, "No rendered sector" + where);
                int changed = Changes(cold, warm);
                Check(kind == FigureKind.Triangle ? changed > 10 : changed == 0, "Wrong highlight" + where);
                Check(Changes(cold, Patch(reset, p, scale)) == 0, "Highlight did not clear" + where);
            }
            palette.Open(anchor, Preview, true);
            Point hub = Hub(palette);
            Point over = hub + (triangle - hub) * 1.6;
            // At a corner the outward overshoot could be beyond the screen.
            if (!new Rect(Preview).Contains(over)) over = triangle;
            palette.Hover(over);
            var slide = Render(host, scale);
            Check(Changes(Patch(hot, triangle, scale), Patch(slide, triangle, scale)) == 0,
                "Sweep and click disagree on the highlighted sector");
            Point top = palette.Center(FigureKind.Rectangle);
            palette.Hover(top);
            var turn = Render(host, scale);
            Check(Changes(Patch(idle, triangle, scale), Patch(turn, triangle, scale)) == 0 &&
                  Changes(Patch(idle, top, scale), Patch(turn, top, scale)) > 10,
                "Sweep did not follow a change of direction");
            palette.Hover(hub);
            var back = Render(host, scale);
            Check(Changes(Patch(idle, top, scale), Patch(back, top, scale)) == 0 &&
                  !palette.Release(hub).HasValue, "Returning to the hub must clear the sweep");
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                Check(Kinds.Length == 8, "Expected eight figures");
                var palette = new ShapePalette();
                Check(!palette.IsHitTestVisible, "Menu must leave input routing to the ink layer");
                foreach (Size size in new[] { Preview, new Size(1920, 1080), new Size(320, 260),
                    new Size(168, 600), new Size(420, 115), new Size(112, 76) })
                    foreach (double x in new[] { 0, size.Width / 2, size.Width - .5 })
                        foreach (double y in new[] { 0, size.Height / 2, size.Height - .5 })
                            CheckLayout(palette, size, new Point(x, y));
                foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0 })
                {
                    CheckRender(new Point(220, 200), scale, scale == 1.5 ? "RadialMenu.png" : null);
                    CheckRender(new Point(436, 396), scale, scale == 1.5 ? "RadialCorner.png" : null);
                }
                Console.WriteLine("PASS {0} radial layouts and {1} off-screen renders.", layouts, renders);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
