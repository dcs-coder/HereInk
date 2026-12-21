using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;

namespace HereInk
{
    internal sealed partial class InkWindow
    {
        internal InkOptions Options;
        internal event Action EmptyShapeCanceled;
        internal event Action<bool> ShapeModeChanged;
        private void NotifyShape(bool value)
        {
            if(ShapeModeChanged!=null) ShapeModeChanged(value);
        }
        internal ShapePalette Palette { get; private set; }
        internal bool Shaping { get { return Palette!=null || sizing; } }
        private DispatcherTimer hold;
        private bool sizing, placing, releasing;
        private Point shapeAnchor, selectedAt;
        private bool resized;
        private Viewbox placementHint;

        private void ShowPlacementHint()
        {
            var keys=new StackPanel { Orientation=Orientation.Horizontal };
            keys.Children.Add(new TextBlock { Text="左键放置", Foreground=new SolidColorBrush(Color.FromRgb(144,234,213)) });
            keys.Children.Add(new Border { Width=1, Height=13, Background=new SolidColorBrush(Color.FromRgb(82,99,122)), Margin=new Thickness(12,0,12,0) });
            keys.Children.Add(new TextBlock { Text="右键取消", Foreground=Brushes.White });
            var box=new Border {
                Padding=new Thickness(14,7,14,7), CornerRadius=new CornerRadius(18), Child=keys,
                Background=new SolidColorBrush(Color.FromRgb(24,34,52)),
                BorderBrush=new SolidColorBrush(Color.FromRgb(99,113,138)), BorderThickness=new Thickness(1)
            };
            TextBlock.SetFontFamily(box,new FontFamily("Microsoft YaHei UI"));
            TextBlock.SetFontSize(box,13);
            placementHint=new Viewbox {
                Child=box, IsHitTestVisible=false, Margin=new Thickness(8,16,8,16),
                StretchDirection=StretchDirection.DownOnly, HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=shapeAnchor.Y<Surface.ActualHeight*.35 ? VerticalAlignment.Bottom : VerticalAlignment.Top
            };
            ((Grid)Content).Children.Add(placementHint);
        }
        private void ClosePlacementHint()
        {
            if(placementHint==null) return;
            ((Grid)Content).Children.Remove(placementHint);
            placementHint=null;
        }

        private void StopHold()
        {
            if (hold!=null) { hold.Stop(); hold=null; }
        }
        private void ArmHold()
        {
            StopHold();
            if(Options==null || Options.HoldMs==0) return;
            var timer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher);
            hold=timer;
            timer.Interval=TimeSpan.FromMilliseconds(Math.Max(1,pressedAt+Options.HoldMs-ReplyGate.Now));
            timer.Tick+=delegate {
                timer.Stop();
                if(timer!=hold) return;
                if(closing || !Editing || Surface.Current==null || TextMode) return;
                long remaining=pressedAt+Options.HoldMs-ReplyGate.Now;
                if(remaining>0) {
                    timer.Interval=TimeSpan.FromMilliseconds(remaining);
                    timer.Start();
                    return;
                }
                ShowShapes(pressPoint,true);
            };
            timer.Start();
        }
        internal void ShowShapes(Point p,bool pressed=false)
        {
            if(!Editing || TextMode || closing || Shaping) return;
            StopHold(); ResetTap(); multiPause.Stop();
            if(!pressed && StrokeStarted!=null) StrokeStarted();
            Surface.Current=null;
            shapeAnchor=Clamp(p);
            if(RoutedStroke) { ShowTools=false; IsHitTestVisible=false; SetThrough(true); }
            NotifyShape(true);
            Palette=new ShapePalette();
            ((Grid)Content).Children.Add(Palette);
            Palette.Open(shapeAnchor,Surface.RenderSize,pressed);
            Refresh();
        }
        private void ClosePalette()
        {
            if(Palette!=null) { ((Grid)Content).Children.Remove(Palette); Palette=null; }
        }
        private void ReleaseCapture()
        {
            if(!Surface.IsMouseCaptured) return;
            releasing=true;
            try { Surface.ReleaseMouseCapture(); } finally { releasing=false; }
        }
        private void ShapeDown(Point p,long at)
        {
            if(Palette!=null) {
                Palette.Press(p);
            } else if(sizing) {
                FigureHover(p);
                placing=true;
                WatchEndpoint(p,at);
            }
        }
        internal void FigureHover(Point p)
        {
            if(Palette!=null) { Palette.Hover(p); return; }
            if(!sizing || placing || Surface.Current==null) return;
            if(!resized && (p-selectedAt).LengthSquared<4) return;
            resized=true;
            Surface.Current.Add(Clamp(p));
            Surface.InvalidateVisual();
        }
        private void ShapeUp(Point p,long at)
        {
            ReleaseCapture();
            if(Palette!=null) {
                var selected=Palette.Release(p);
                if(!selected.HasValue) return;
                ClosePalette();
                sizing=true;
                resized=placing=false;
                selectedAt=p;
                ShowPlacementHint();
                var edge=shapeAnchor+new Vector(42,28);
                Surface.Current=Mark.Figure(selected.Value,shapeAnchor,edge,prefs.Colors[prefs.ColorIndex],prefs.Widths[prefs.WidthIndex]);
                Refresh();
                return;
            }
            if(!placing || Surface.Current==null) return;
            FixIfDue(at); StopDwell();
            sizing=placing=false;
            ClosePlacementHint();
            NotifyShape(false);
            LastRelease=ReplyGate.Now;
            CommitMark();
            Finish();
        }
        private void CommitMark()
        {
            Mark item=Surface.Current;
            Surface.Marks.Add(item);
            Surface.Current=null;
        }
        private void ResetShape()
        {
            StopDwell(); StopHold();
            ClosePlacementHint();
            if(Shaping) NotifyShape(false);
            ClosePalette();
            if(sizing) Surface.Current=null;
            sizing=placing=false;
        }
        internal void CancelShape()
        {
            if(!Shaping) return;
            ResetShape();
            ReleaseCapture();
            if(!RoutedStroke) { Refresh(); WaitForNextStroke(); return; }
            if(Surface.Marks.Count!=0) { LastRelease=ReplyGate.Now; Finish(); }
            else if(EmptyShapeCanceled!=null) EmptyShapeCanceled();
            else Refresh();
        }
    }
}
