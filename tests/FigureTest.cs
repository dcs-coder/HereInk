using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HereInk
{
    internal static class FigureTest
    {
        private static readonly Point Anchor = new Point(100, 100);
        private static readonly Color FixedColor = Color.FromRgb(255, 221, 0);
        private static int renders;

        private static void Require(bool result, string description)
        {
            if (!result) throw new Exception("FAIL " + description);
        }

        private static byte[] Render(Mark mark, double scale)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) mark.Draw(dc);
            int size = (int)(200 * scale);
            var bitmap = new RenderTargetBitmap(size, size, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[size * size * 4];
            bitmap.CopyPixels(pixels, size * 4, 0);
            int color = 0, white = 0;
            Rect bounds = mark.Bounds;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] == 0) continue;
                double x = (i / 4 % size + .5) / scale, y = (i / 4 / size + .5) / scale;
                Require(bounds.Contains(x, y), "ink outside reported bounds");
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                if (r > 245 && b < 10 && Math.Abs(g - mark.StrokeColor.G) < 10) ++color;
                if (r > 235 && g > 235 && b > 235) ++white;
            }
            Require(color > 5 && white > 5, "colored ink and white rim or lettering");
            ++renders;
            return pixels;
        }

        private static byte[] CheckFix(Mark mark, double scale)
        {
            Require(!mark.IsFixed && mark.StrokeColor == Colors.Red, "temporary color");
            Rect bounds = mark.Bounds;
            byte[] before = Render(mark, scale);
            mark.Fix();
            mark.Fix();
            Require(mark.IsFixed && mark.StrokeColor == FixedColor, "persistent yellow color");
            Require(mark.Bounds == bounds, "fixed bounds unchanged");
            byte[] after = Render(mark, scale);
            for (int i = 3; i < before.Length; i += 4)
                Require(after[i] == before[i], "fixed geometry and edge coverage unchanged");
            return after;
        }

        private static void CheckFigure(FigureKind kind, double scale)
        {
            var mark = Mark.Figure(kind, Anchor, Anchor, Colors.Red, 4);
            Rect small = mark.Bounds;
            Require(small.Width >= 20 && small.Height > 0, "minimum size");
            Render(mark, scale);
            mark.Add(new Point(160, 132));
            Rect bounds = mark.Bounds;
            Require(bounds.Width > small.Width, "resize preview");
            mark.Add(new Point(40, 68));
            bool directed = kind == FigureKind.Line || kind == FigureKind.Arrow;
            if (!directed)
            {
                Require(mark.Bounds == bounds, "crossing anchor preserves extents");
                Require(bounds.Left + bounds.Width / 2 == Anchor.X &&
                        bounds.Top + bounds.Height / 2 == Anchor.Y, "original center");
                bool equalSides = kind == FigureKind.Circle || kind == FigureKind.Square;
                Require((bounds.Width == bounds.Height) == equalSides, "aspect ratio");
            }
            else Require(mark.Bounds.Contains(Anchor) && mark.Bounds.Contains(40, 68), "endpoints");
            byte[] pixels = CheckFix(mark, scale);
            int side = (int)(200 * scale);
            int middle = ((side / 2) * side + side / 2) * 4;
            Require((pixels[middle + 3] > 0) == directed, "hollow center or solid starting point");
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                foreach (FigureKind kind in Enum.GetValues(typeof(FigureKind)))
                    foreach (double scale in new[] { 1.0, 1.5 }) CheckFigure(kind, scale);
                var ring = new Mark(InkTool.Pen, Anchor, Colors.Red, 4);
                var pen = new Mark(InkTool.Pen, Anchor, Colors.Red, 4);
                pen.Add(new Point(120, 50));
                pen.Add(new Point(150, 75));
                CheckFix(pen, 1);
                CheckFix(ring, 1);
                var text = Mark.Label("Label", Anchor, Colors.Blue, new Size(200, 200));
                Require(text.IsLabel && !text.IsFixed && text.StrokeColor == Colors.Blue, "temporary label");
                text.Fix();
                Require(text.IsLabel && text.IsFixed && text.StrokeColor == FixedColor, "fixed yellow label");
                Render(text, 1);
                Console.WriteLine("PASS {0} renders of eight figures, freehand ink, a click ring and a label.", renders);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
