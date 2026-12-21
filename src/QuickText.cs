using System;
using System.Windows;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace HereInk
{
    internal sealed partial class InkWindow
    {
        // Tap detection uses the user's Windows double-click time and screen
        // pixel tolerance. Inspect the whole path, not just its two ends: a
        // hand-drawn circle is allowed to finish at its starting point.
        private long pressedAt, firstAt;
        private Point pressPoint, firstPoint;
        private Mark firstTap;
        private bool simpleTap;
        private int tapLimit;
        private double maxDX, maxDY;
        private DispatcherTimer tapTimer;
        internal bool QuickText { get; private set; }
        internal event Action<Point,bool> QuickFinished;

        private void StopTapTimer()
        {
            if(tapTimer!=null) { tapTimer.Stop(); tapTimer=null; }
        }
        internal void ResetTap()
        {
            StopTapTimer();
            firstTap=null;
            simpleTap=false;
        }
        private void BeginTap(Point point,long at)
        {
            StopTapTimer();
            var size=Forms.SystemInformation.DoubleClickSize;
            double scale=Scale;
            maxDX=Math.Max(1,size.Width/2.0)/scale;
            maxDY=Math.Max(1,size.Height/2.0)/scale;
            tapLimit=Forms.SystemInformation.DoubleClickTime;
            pressedAt=at;
            pressPoint=point;
            simpleTap=true;
            if(firstTap!=null && (at<firstAt || at-firstAt>tapLimit || !Near(firstPoint,point)))
                firstTap=null;
        }
        private bool Near(Point a,Point b)
        {
            return Math.Abs(a.X-b.X)<=maxDX && Math.Abs(a.Y-b.Y)<=maxDY;
        }
        private void TrackTap(Point point)
        {
            if(simpleTap && !Near(pressPoint,point)) { simpleTap=false; firstTap=null; }
        }
        private bool TryOpenNote(long at)
        {
            if(!simpleTap || at<pressedAt || at-pressedAt>tapLimit || QuickFinished==null) {
                firstTap=null; return false;
            }
            int n=Surface.Marks.Count;
            if(firstTap!=null && n>0 && Surface.Marks[n-1]==firstTap) {
                Surface.Marks.RemoveAt(n-1);
                Surface.Current=null;
                if(Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
                QuickText=true;
                SelectText();
                // Only the routed editor can receive clicks through the pen
                // hook. A local editor still needs the canvas for mouse commands.
                Surface.Drawing=!VirtualText;
                Surface.InvalidateVisual();
                EditAt(firstPoint);
                return true;
            }
            firstTap=Surface.Current;
            firstAt=pressedAt;
            firstPoint=pressPoint;
            return false;
        }
        private bool WaitForDoubleClick()
        {
            // A one-shot local canvas needs to remain available briefly for a
            // second tap. Continuous and virtual modes can pin immediately.
            if(RoutedStroke || firstTap==null || !Surface.Drawing) return false;
            Refresh();
            tapTimer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher);
            tapTimer.Interval=TimeSpan.FromMilliseconds(Math.Max(1,tapLimit-(ReplyGate.Now-firstAt)));
            tapTimer.Tick+=delegate { StopTapTimer(); if(!closing && Editing && !TextMode && Surface.Current==null) Finish(); };
            tapTimer.Start();
            return true;
        }
    }
}
