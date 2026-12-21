// In-process gesture samples only. No installed hook, real input, visible
// windows, desktop capture, user settings, or interaction with other apps.
using System;
using System.Windows;
using System.Windows.Interop;
using SD=System.Drawing;

namespace HereInk
{
    internal static class SweepTest
    {
        private static readonly Size Area = new Size(600, 500);
        private static readonly Point Center = new Point(300, 250);
        private static int checks;

        private static void Check(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException(what);
            checks++;
        }

        private static void Directions()
        {
            var wheel = new ShapePalette();
            foreach (FigureKind kind in Enum.GetValues(typeof(FigureKind)))
            {
                wheel.Open(Center, Area, true);
                Point target = wheel.Center(kind);
                Vector v = target - Center;
                Check(!wheel.Hit(Center + v * .15).HasValue, "Center jitter " + kind);
                wheel.Hover(target);
                Check(wheel.Release(target) == kind, "Sweep " + kind);

                wheel.Open(Center, Area, true);
                Point beyond = Center + v * 1.6;
                Check(wheel.Release(beyond) == kind, "Final packet beyond rim " + kind);
                wheel.Open(Center, Area);
                wheel.Press(beyond);
                Check(!wheel.Release(beyond).HasValue, "Overshoot tolerance leaked into click " + kind);
                wheel.Open(Center, Area, true);
                wheel.Hover(target);
                Check(!wheel.Release(Center + v * 2.4).HasValue, "Stale hover far outside " + kind);
                wheel.Open(Center, Area, true);
                wheel.Hover(target);
                Check(!wheel.Release(Center).HasValue, "Stale hover at hub " + kind);
                wheel.Press(target);
                Check(wheel.Release(target) == kind, "Click after returning to hub " + kind);
            }
        }

        private static void Edges()
        {
            var wheel = new ShapePalette();
            Point start = new Point(50, 250);
            wheel.Open(start, Area, true);
            // A shifted wheel puts the Line button directly under the press.
            Point drift = start + new Vector(4, -3);
            wheel.Hover(drift);
            Check(!wheel.Hit(drift).HasValue && !wheel.Release(drift).HasValue, "Shifted wheel picked on jitter");
            Check(wheel.Hit(start) == FigureKind.Line, "Edge case must overlap a real sector");
            wheel.Press(start);
            Check(wheel.Release(start) == FigureKind.Line, "Deliberate click in original sector");
            wheel.Open(start, Area, true);
            var top = wheel.Center(FigureKind.Rectangle);
            Check(wheel.Release(top) == FigureKind.Rectangle, "Direction must use shifted hub");
            wheel.Open(start, Area);
            wheel.Press(start);
            Check(!wheel.Release(top).HasValue, "Click did not end where it began");

            foreach (Size area in new[] { Area, new Size(240, 164) })
                foreach (double x in new[] { 0, area.Width - 1 })
                    foreach (double y in new[] { 0, area.Height - 1 })
                    {
                        var corner = new Point(x, y);
                        wheel.Open(corner, area, true);
                        Check(!wheel.Release(corner).HasValue, "Corner picked without movement");
                        foreach (FigureKind kind in Enum.GetValues(typeof(FigureKind)))
                        {
                            wheel.Open(corner, area, true);
                            Point p = wheel.Center(kind);
                            wheel.Hover(p);
                            Check(wheel.Release(p) == kind, "Corner sweep " + kind);
                        }
                    }
        }

        private static void Preview(bool routed, bool pin)
        {
            var layer = new InkWindow(new Preferences(), new SD.Rectangle(0, 0, 600, 500));
            try
            {
                // Only the layer's own hidden handle is used for Finish and
                // pass-through styles. Never show, activate or capture it.
                new WindowInteropHelper(layer).EnsureHandle();
                layer.AppendStroke();
                layer.RoutedStroke = routed;
                layer.Options = new InkOptions { FixMs = 500 };
                var content = (FrameworkElement)layer.Content;
                content.Measure(Area);
                content.Arrange(new Rect(Area));
                Point start = new Point(38, 41);
                long t = ReplyGate.Now;
                layer.ShowShapes(start, true);
                Point p = layer.Palette.Center(FigureKind.Rectangle);
                layer.ContinueStrokeAt(p, t);
                Check(layer.Palette != null && layer.Surface.Current == null, "Selected before releasing");
                layer.EndStrokeAt(p, false, t + 10);
                var mark = layer.Surface.Current;
                Check(layer.Shaping && layer.Palette == null && mark != null &&
                    layer.Surface.Marks.Count == 0, "Release should start a preview only");
                Rect initial = mark.Bounds;
                Point edge = new Point(210, 150);
                if (routed) layer.FigureHover(edge);
                else layer.ContinueStrokeAt(edge, t + 20);
                Rect bounds = mark.Bounds;
                Check(bounds.Width > initial.Width && Math.Abs(bounds.Left + bounds.Width / 2 - start.X) < .01 &&
                    Math.Abs(bounds.Top + bounds.Height / 2 - start.Y) < .01, "Lost the original anchor during resize");
                layer.BeginStrokeAt(edge, t + 30);
                layer.EndStrokeAt(edge, false, t + (pin ? 560 : 60));
                Check(!layer.Shaping && !layer.Editing && layer.Surface.Marks.Count == 1 &&
                    layer.Surface.Marks[0] == mark && mark.IsFixed == pin, "Placement and hold-to-pin");

                layer.AppendStroke();
                layer.RoutedStroke = routed;
                layer.ShowShapes(Center, true);
                layer.EndStrokeAt(Center, false, t + 600);
                Check(layer.Palette != null && layer.Surface.Current == null, "Stationary release dismissed wheel");
                p = layer.Palette.Center(FigureKind.Arrow);
                layer.BeginStrokeAt(p, t + 610);
                layer.EndStrokeAt(p, false, t + 620);
                Check(layer.Palette == null && layer.Surface.Current != null, "Click fallback failed");
                layer.CancelShape();
                Check(!layer.Shaping && layer.Surface.Current == null && layer.Surface.Marks.Count == 1 &&
                    layer.Surface.Marks[0] == mark && !layer.IsVisible, "Cancel must preserve existing ink");
            }
            finally { layer.Close(); }
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                Directions();
                Edges();
                Preview(false, false);
                Preview(true, false);
                Preview(true, true);
                Console.WriteLine("PASS {0} sweep, click and placement checks.", checks);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
