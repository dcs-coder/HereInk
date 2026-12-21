using System;
using System.Windows;
using System.Windows.Threading;
using SD=System.Drawing;
using Forms=System.Windows.Forms;

namespace HereInk
{
    internal sealed partial class InkWindow
    {
        private DispatcherTimer dwell;
        private Point endpoint;
        private long dwellDue;

        private void StopDwell()
        {
            if(dwell!=null) { dwell.Stop(); dwell=null; }
        }
        // A new movement starts a new dwell interval. Never create a timer
        // per mouse packet. The existing timer rechecks the latest deadline.
        private void WatchEndpoint(Point p,long at)
        {
            if(Options==null || Options.FixMs<=0 || Surface.Current==null || Surface.Current.IsFixed) return;
            if(dwell!=null && (p-endpoint).LengthSquared<=16) return;
            endpoint=p;
            dwellDue=at+Options.FixMs;
            if(dwell!=null) return;
            var timer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher);
            dwell=timer;
            timer.Interval=TimeSpan.FromMilliseconds(Math.Max(1,dwellDue-ReplyGate.Now));
            timer.Tick+=delegate {
                if(timer!=dwell) { timer.Stop(); return; }
                if(closing || !Editing || Surface.Current==null) { StopDwell(); return; }
                long now=ReplyGate.Now;
                if(!FixIfDue(now)) timer.Interval=TimeSpan.FromMilliseconds(Math.Max(1,dwellDue-now));
            };
            timer.Start();
        }
        private bool FixIfDue(long at)
        {
            if(Surface.Current==null) return false;
            if(Surface.Current.IsFixed) return true;
            if(dwell==null || at<dwellDue) return false;
            StopDwell();
            ResetTap();
            Surface.Current.Fix();
            Surface.InvalidateVisual();
            return true;
        }
    }

    internal sealed partial class App
    {
        private void FixLast()
        {
            if(stopping || overlay==null || overlay.TextMode || overlay.Shaping ||
               overlay.Surface.Current!=null || preview!=null || takingPreview || settingsWindow!=null) return;
            var marks=overlay.Surface.Marks;
            if(marks.Count==0) return;
            var last=marks[marks.Count-1];
            last.Fix();
            overlay.Surface.InvalidateVisual();
            if(!overlay.Surface.Marks.Exists(m=>!m.IsFixed)) CancelTimer();
        }
        private void ExpireTemporary(InkWindow layer)
        {
            if(layer==null || overlay!=layer || layer.Editing || layer.Surface.Current!=null) return;
            var marks=layer.Surface.Marks;
            if(!marks.Exists(m=>m.IsFixed)) { ErasePinned(layer); return; }
            CancelTimer();
            marks.RemoveAll(m=>!m.IsFixed);
            layer.Surface.InvalidateVisual();
            reply.Reset();
        }
        private void EscapeDrawing()
        {
            if(overlay!=null && overlay.VirtualText) { overlay.NoteClick(false); return; }
            if(overlay!=null && overlay.Shaping) { overlay.CancelShape(); return; }
            if(Dual) { EndDual(); return; }
            LeaveDrawing();
        }
        private void LeaveDrawing()
        {
            if(overlay==null || !overlay.Surface.Marks.Exists(m=>m.IsFixed)) { Clear(); return; }
            releasedToDesktop=true;
            ReleaseDrawing();
            if(overlay!=null && overlay.Shaping) overlay.CancelShape();
            if(overlay!=null && overlay.Editing && !overlay.TextMode) {
                overlay.Surface.Current=null;
                overlay.Finish();
            }
            ExpireTemporary(overlay);
            RefreshPen();
        }
        private void ShapesAtPointer()
        {
            if(stopping || preview!=null || takingPreview || settingsWindow!=null ||
               (readyPen!=null && (readyPen.HasInput || readyPen.Paused)) ||
               (overlay!=null && (overlay.Shaping || overlay.TextMode || overlay.Surface.Current!=null))) return;
            if(!Dual && VoiceTool() && !Dual) return;
            var pos=Dual?readyPen.VirtualPoint:Forms.Cursor.Position;
            if(card!=null) card.Close();
            if(overlay==null || !overlay.Editing || !overlay.BoundsPx.Contains(pos)) {
                if(readyPen!=null && readyBounds.Contains(pos)) {
                    if(pen!=null) pen.Hide();
                    if(overlay==null) OpenLayer(readyBounds,true,false);
                    else overlay.AppendStroke();
                } else BeginOn(Forms.Screen.FromPoint(pos).Bounds);
            }
            if(overlay==null) return;
            if(readyPen!=null) readyPen.WatchMoves=true;
            overlay.UpdateLayout();
            overlay.ShowShapes(overlay.Surface.PointFromScreen(new Point(pos.X,pos.Y)));
        }
    }
}
