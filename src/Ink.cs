using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace HereInk
{
    internal enum InkTool { Oval, Pen, Arrow, Box }
    internal enum FigureKind { Rectangle, Circle, Triangle, Ellipse, Square, Diamond, Line, Arrow }

    /// <summary>A single screen-space annotation. Coordinates and widths are in DIPs.</summary>
    internal sealed class Mark
    {
        private static readonly Color FixedColor = Color.FromRgb(255, 221, 0);
        private readonly InkTool tool;
        private readonly Point start;
        private readonly double width;
        private readonly Pen outer, white, arrowOuter, arrowWhite;
        private Pen stroke;
        private FigureKind? figure;
        private readonly List<Point> samples;
        private readonly DrawingGroup label, fixedLabel;
        private Point end;
        private Geometry shape;
        private bool solid, moved;
        private Rect bounds;

        internal bool IsLabel { get { return label != null; } }
        internal bool IsFixed { get; private set; }
        internal Color StrokeColor { get; private set; }

        private Mark(DrawingGroup drawing, DrawingGroup fixedDrawing, Rect extent, Color color)
        {
            label = drawing;
            fixedLabel = fixedDrawing;
            bounds = extent;
            StrokeColor = color;
        }

        private static double Fit(double value, double min, double max)
        {
            return Math.Max(min, Math.Min(value, max));
        }

        // Labels are static vector drawings. Lay out text once, even when the
        // overlay is redrawn on every mouse move during a subsequent stroke.
        internal static Mark Label(string text, Point anchor, Color color, Size viewport)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new ArgumentException("Empty label", "text");
            double w = viewport.Width, h = viewport.Height;
            if (!(w >= 1 && h >= 1) || Double.IsInfinity(w) || Double.IsInfinity(h))
                throw new ArgumentOutOfRangeException("viewport");
            double edge = Math.Min(6, Math.Min(w, h) * .08);
            double gap = Math.Min(17, Math.Min(w, h) * .14);
            var tip = new Point(Fit(anchor.X, edge, w - edge), Fit(anchor.Y, edge, h - edge));
            var type = new Typeface(new FontFamily("Microsoft YaHei UI, Segoe UI"),
                                    FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
            var words = new FormattedText(text.Replace("\r\n", "\n").Replace('\r', '\n'),
                CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                type, 19.5, Brushes.White, 1.0);
            // Trimming.None also wraps continuous runs such as long file names.
            words.Trimming = TextTrimming.None;
            words.MaxTextWidth = Math.Max(40, Math.Min(420, w - edge * 2) - 34);
            double naturalWidth = Math.Max(54, Math.Ceiling(words.Width) + 34);
            double naturalHeight = Math.Ceiling(words.Height) + 16;

            // Prefer a vertical callout. For a tall label around mid-screen,
            // use whichever side preserves the most room and keep the text
            // out of the pointed-at area. Only scale if no side fits at 1:1.
            double spaceY = Math.Max(tip.Y, h - tip.Y) - edge - gap;
            double spaceX = Math.Max(tip.X, w - tip.X) - edge - gap;
            double vertical = Math.Min((w - 2 * edge) / naturalWidth, spaceY / naturalHeight);
            double horizontal = Math.Min(spaceX / naturalWidth, (h - 2 * edge) / naturalHeight);
            bool aboveOrBelow = vertical >= 1 || vertical >= horizontal;
            double scale = Math.Min(1, Math.Max(vertical, horizontal));
            double bw = naturalWidth * scale, bh = naturalHeight * scale;
            double inset = 17 * scale, half = 7 * scale;
            Point a, b;
            Rect box;
            if (aboveOrBelow)
            {
                bool below = tip.Y <= h / 2;
                box = new Rect(Fit(tip.X - 26 * scale, edge, w - edge - bw),
                               below ? tip.Y + gap : tip.Y - gap - bh, bw, bh);
                double x = Fit(tip.X, box.Left + inset, box.Right - inset);
                double y = below ? box.Top + scale : box.Bottom - scale;
                a = new Point(x - half, y);
                b = new Point(x + half, y);
            }
            else
            {
                bool right = tip.X <= w / 2;
                box = new Rect(right ? tip.X + gap : tip.X - gap - bw,
                               Fit(tip.Y - 22 * scale, edge, h - edge - bh), bw, bh);
                double y = Fit(tip.Y, box.Top + inset, box.Bottom - inset);
                double x = right ? box.Left + scale : box.Right - scale;
                a = new Point(x, y - half);
                b = new Point(x, y + half);
            }
            var tail = new StreamGeometry();
            using (var path = tail.Open())
            {
                path.BeginFigure(tip, true, true);
                path.LineTo(a, true, false);
                path.LineTo(b, true, false);
            }
            // Share one set of white glyphs between the two frames. Fixing the
            // callout never measures or lays out its text a second time.
            var glyphs = new DrawingGroup();
            using (var dc = glyphs.Open()) dc.DrawText(words, new Point(22, 8));
            glyphs.Freeze();
            var yellow = new SolidColorBrush(FixedColor);
            var normal = LabelFrame(tail, box, scale, naturalHeight, glyphs, new SolidColorBrush(color), Brushes.White);
            var pinned = LabelFrame(tail, box, scale, naturalHeight, glyphs, yellow, yellow);
            Rect extent = box;
            extent.Union(tip);
            extent.Inflate(3, 3);
            extent.Intersect(new Rect(viewport));
            return new Mark(normal, pinned, extent, color);
        }

        private static DrawingGroup LabelFrame(Geometry tail, Rect box, double scale, double naturalHeight,
                                               Drawing glyphs, Brush accent, Brush rimColor)
        {
            var panel = new SolidColorBrush(Color.FromRgb(24, 34, 52));
            Pen outline = MakePen(new SolidColorBrush(Color.FromArgb(90, 12, 20, 36)), 3.3);
            Pen rim = MakePen(rimColor, 1.45);
            var drawing = new DrawingGroup();
            using (DrawingContext dc = drawing.Open())
            {
                dc.DrawGeometry(null, outline, tail);
                dc.DrawGeometry(accent, rim, tail);
                double radius = 10 * scale;
                dc.DrawRoundedRectangle(null, outline, box, radius, radius);
                dc.DrawRoundedRectangle(panel, rim, box, radius, radius);
                dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, box.Left, box.Top));
                dc.DrawRoundedRectangle(accent, null, new Rect(10, 10, 4.5, naturalHeight - 20), 2.25, 2.25);
                dc.DrawDrawing(glyphs);
                dc.Pop();
            }
            drawing.Freeze();
            return drawing;
        }

        public Mark(InkTool tool, Point start, Color color, double width)
        {
            this.tool = tool;
            this.start = end = start;
            this.width = Math.Max(1.0, Math.Min(48.0, width));
            SetColor(color);
            // A narrow white keyline works on dark UI. The softer outside edge
            // keeps the same contour legible over white pages and mixed content.
            double edge = Math.Max(1.25, Math.Min(2.5, this.width * .38));
            Brush outline = new SolidColorBrush(Color.FromArgb(100, 22, 25, 35));
            outer = MakePen(outline, this.width + 2 * (edge + .95));
            white = MakePen(Brushes.White, this.width + 2 * edge);
            if (tool == InkTool.Arrow)
            {
                arrowOuter = MakePen(outline, 2 * (edge + .95));
                arrowWhite = MakePen(Brushes.White, 2 * edge);
            }
            if (tool == InkTool.Pen) samples = new List<Point> { start };
        }

        internal static Mark Figure(FigureKind kind, Point anchor, Point edge, Color color, double width)
        {
            InkTool tool = kind == FigureKind.Arrow ? InkTool.Arrow : InkTool.Box;
            return new Mark(tool, anchor, color, width) { figure = kind, end = edge };
        }

        private void SetColor(Color color)
        {
            StrokeColor = color;
            stroke = MakePen(new SolidColorBrush(color), width);
        }

        internal void Fix()
        {
            if (IsFixed) return;
            if (IsLabel) StrokeColor = FixedColor;
            else SetColor(FixedColor);
            IsFixed = true;
        }

        private static Pen MakePen(Brush brush, double size)
        {
            Pen pen = new Pen(brush, size);
            pen.LineJoin = PenLineJoin.Round;
            pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
            pen.Freeze();
            return pen;
        }

        public void Add(Point p)
        {
            if (IsLabel || p == end) return;
            end = p;
            if (samples != null)
            {
                if (!moved && (p - start).Length >= Math.Max(4.0, width)) moved = true;
                // Keep the tip responsive on high-rate mice and pens without
                // baking every subpixel event into the permanent path.
                double step = Math.Max(1.25, Math.Min(3.0, width * .52));
                if ((p - samples[samples.Count - 1]).LengthSquared >= step * step)
                    samples.Add(p);
            }
            shape = null;
        }

        public Rect Bounds
        {
            get { if (!IsLabel) Build(); return bounds; }
        }

        private void Build()
        {
            if (shape != null) return;
            solid = false;
            Rect box = new Rect(start, end);
            double click = Math.Max(4.0, width);
            if (figure.HasValue)
                shape = BuildFigure(figure.Value);
            else if (samples != null && moved)
                shape = Freehand();
            else if ((end - start).Length < click)
            {
                double radius = Math.Max(16.0, width * 3.4);
                shape = new EllipseGeometry(start, radius, radius);
            }
            else if (tool == InkTool.Arrow)
            {
                solid = true;
                shape = Arrow(end);
            }
            else if (tool == InkTool.Pen)
                shape = new LineGeometry(start, end);
            else
            {
                // A horizontal or vertical drag should still enclose content.
                double min = Math.Max(12.0, width * 2.8);
                if (box.Width < min) box.Inflate((min - box.Width) / 2, 0);
                if (box.Height < min) box.Inflate(0, (min - box.Height) / 2);
                if (tool == InkTool.Box)
                {
                    double r = Math.Min(9.0, Math.Min(box.Width, box.Height) * .2);
                    shape = new RectangleGeometry(box, r, r);
                }
                else shape = new EllipseGeometry(box);
            }
            shape.Freeze();
            // Round joins and caps never extend beyond half the pen width.
            // Include a little more room for device-pixel antialiasing.
            bounds = shape.Bounds;
            double pad = outer.Thickness / 2 + 2;
            bounds.Inflate(pad, pad);
        }

        private Geometry BuildFigure(FigureKind kind)
        {
            Vector delta = end - start;
            if (kind == FigureKind.Line || kind == FigureKind.Arrow)
            {
                double minLength = Math.Max(24, width * 3.6);
                if (delta.Length < minLength)
                {
                    if (delta.LengthSquared == 0) delta = new Vector(1, 0);
                    delta.Normalize();
                    delta *= minLength;
                }
                if (kind == FigureKind.Line) return new LineGeometry(start, start + delta);
                solid = true;
                return Arrow(start + delta);
            }

            // Mirror around the press point, even when the pointer crosses it.
            double min = Math.Max(10, width * 1.5);
            double x = Math.Max(min, Math.Abs(delta.X)), y = Math.Max(min, Math.Abs(delta.Y));
            if (kind == FigureKind.Circle) x = y = Math.Max(min, delta.Length);
            if (kind == FigureKind.Square) x = y = Math.Max(x, y);
            if (kind == FigureKind.Circle || kind == FigureKind.Ellipse)
                return new EllipseGeometry(start, x, y);
            Rect box = new Rect(start.X - x, start.Y - y, x * 2, y * 2);
            if (kind == FigureKind.Rectangle || kind == FigureKind.Square)
                return new RectangleGeometry(box);
            var polygon = new StreamGeometry();
            using (var path = polygon.Open())
            {
                path.BeginFigure(new Point(start.X, box.Top), false, true);
                if (kind == FigureKind.Triangle)
                {
                    path.LineTo(box.BottomRight, true, false);
                    path.LineTo(box.BottomLeft, true, false);
                }
                else if (kind == FigureKind.Diamond)
                {
                    path.LineTo(new Point(box.Right, start.Y), true, false);
                    path.LineTo(new Point(start.X, box.Bottom), true, false);
                    path.LineTo(new Point(box.Left, start.Y), true, false);
                }
                else throw new ArgumentOutOfRangeException("kind");
            }
            return polygon;
        }

        private Geometry Freehand()
        {
            StreamGeometry g = new StreamGeometry();
            using (StreamGeometryContext c = g.Open())
            {
                c.BeginFigure(start, false, false);
                for (int i = 1; i < samples.Count; ++i)
                {
                    Point current = samples[i];
                    Point next = i + 1 < samples.Count ? samples[i + 1] : end;
                    if (current == next) continue;
                    Vector a = current - samples[i - 1], b = next - current;
                    if (Vector.Multiply(a, b) <= 0)
                        c.LineTo(current, true, false);
                    else
                        c.QuadraticBezierTo(current, current + b * .5, true, true);
                }
                c.LineTo(end, true, true);
            }
            return g;
        }

        private Geometry Arrow(Point tip)
        {
            Vector axis = tip - start;
            double length = axis.Length;
            axis.Normalize();
            Vector normal = new Vector(-axis.Y, axis.X);
            double shaft = Math.Min(width * .5, length * .135);
            double head = Math.Min(length * .7, Math.Max(15.0, width * 5.3));
            double wing = Math.Min(head * .48, Math.Max(7.0, width * 2.3));
            Point basePoint = tip - axis * head;
            Point neck = basePoint + axis * (head * .2);
            StreamGeometry g = new StreamGeometry();
            using (StreamGeometryContext c = g.Open())
            {
                c.BeginFigure(start + normal * shaft, true, true);
                c.LineTo(neck + normal * shaft, true, false);
                c.LineTo(basePoint + normal * wing, true, false);
                c.LineTo(tip, true, false);
                c.LineTo(basePoint - normal * wing, true, false);
                c.LineTo(neck - normal * shaft, true, false);
                c.LineTo(start - normal * shaft, true, false);
                c.ArcTo(start + normal * shaft, new Size(shaft, shaft), 0,
                        false, SweepDirection.Counterclockwise, true, true);
            }
            return g;
        }

        public void Draw(DrawingContext dc)
        {
            if (IsLabel) { dc.DrawDrawing(IsFixed ? fixedLabel : label); return; }
            Build();
            dc.DrawGeometry(null, solid ? arrowOuter : outer, shape);
            dc.DrawGeometry(null, solid ? arrowWhite : white, shape);
            dc.DrawGeometry(solid ? stroke.Brush : null, solid ? null : stroke, shape);
        }

        public static void DrawAll(DrawingContext dc, IEnumerable<Mark> marks)
        {
            foreach (Mark mark in marks) mark.Draw(dc);
        }
    }
}
