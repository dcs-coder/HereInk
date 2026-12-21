using System;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SD = System.Drawing;

namespace HereInk
{
    // The virtual tip has its own position. Only dual mode owns the
    // physical pointer. Never change the OS position, synthesize clicks, hide
    // its cursor, clip it to a screen or remap an automation event.
    internal sealed partial class ReadyPen
    {
        internal const int Hover=-5, Erase=-6, PlaceNote=-7, CancelNote=-8, PressNote=-11;
        internal volatile bool EditingNote;
        private int noteButtons;
        internal void NoteActivity() { Interlocked.Exchange(ref lastUser,ReplyGate.Now); }

        // Decide on the physical press, commit on the matching release.
        // A keyboard commit while a button is held must swallow its orphan up.
        private bool NoteButton(int kind,SD.Point at)
        {
            int bit=kind==Down || kind==Up ? 1 :
                    kind==0x204 || kind==0x205 ? 2 :
                    kind==0x207 || kind==0x208 ? 4 : 0;
            if(bit==0) return EditingNote && (kind==0x20B || kind==0x20C);
            if(kind==Down || kind==0x204 || kind==0x207) {
                noteButtons&=~bit;
                if(!EditingNote) return false;
                noteButtons|=bit;
                if(bit==1) Post(PressNote,at);
                if(bit==4) Post(Erase,at);
                return true;
            }
            if((noteButtons&bit)==0) return EditingNote && !(kind==Up && dragging);
            noteButtons&=~bit;
            if(EditingNote && bit!=4) Post(bit==1?PlaceNote:CancelNote,at);
            return true;
        }
        private const int HeartbeatLimit=1800, IdleLimit=60000;
        [DllImport("user32.dll")] static extern bool GetCursorPos(out SD.Point pt);
        private DispatcherTimer heartbeat;
        private long latestPoint;
        private SD.Point virtualPoint {
            get { long raw=Interlocked.Read(ref latestPoint); return new SD.Point(unchecked((int)(raw>>32)),unchecked((int)raw)); }
            set { Interlocked.Exchange(ref latestPoint,((long)value.X<<32) | unchecked((uint)value.Y)); }
        }
        private long lastUser, beat, rightSince;
        private int released;
        private volatile bool rightExit;
        internal bool IsVirtual { get { return heartbeat!=null; } }
        internal Action<SD.Point> TipChanged;
        internal SD.Point VirtualPoint { get { return virtualPoint; } }

        private void InitVirtual(SD.Point origin)
        {
            if(area.Width<1 || area.Height<1) throw new ArgumentOutOfRangeException("area");
            virtualPoint=Constrain(origin);
            lastUser=beat=ReplyGate.Now;
            heartbeat=new DispatcherTimer(DispatcherPriority.Normal,ui);
            heartbeat.Interval=TimeSpan.FromMilliseconds(150);
            heartbeat.Tick+=delegate { RefreshHeartbeat(ReplyGate.Now); };
            heartbeat.Start();
        }
        internal void RefreshHeartbeat(long now)
        {
            if(disposed) return;
            if(now-Interlocked.Read(ref beat)>HeartbeatLimit ||
               now-Interlocked.Read(ref lastUser)>=IdleLimit ||
               (rightExit && now-Interlocked.Read(ref rightSince)>600)) {
                ReleaseVirtual(); return;
            }
            Interlocked.Exchange(ref beat,now);
        }
        private void ReleaseVirtual()
        {
            // Immediately relinquish physical input even if the UI is busy.
            if(Interlocked.Exchange(ref released,1)!=0 || disposed) return;
            ui.BeginInvoke(DispatcherPriority.Send,new Action(delegate {
                if(!disposed) draw(Cancel,SD.Point.Empty);
            }));
        }
        private SD.Point Constrain(SD.Point pt)
        {
            return new SD.Point(Math.Max(area.Left,Math.Min(area.Right-1,pt.X)),
                                Math.Max(area.Top,Math.Min(area.Bottom-1,pt.Y)));
        }
        private bool Physical(int kind,IntPtr data)
        {
            SD.Point basis=SD.Point.Empty, proposed=SD.Point.Empty;
            if(kind==Move) {
                if(!GetCursorPos(out basis)) { ReleaseVirtual(); return false; }
                proposed=new SD.Point(Marshal.ReadInt32(data),Marshal.ReadInt32(data,4));
            }
            return RouteVirtual(kind,proposed,basis,false);
        }
        internal bool RouteVirtual(int kind, SD.Point proposed, SD.Point os, bool injected)
        {
            if(disposed || !IsVirtual || injected || Volatile.Read(ref released)!=0) return false;
            long now=ReplyGate.Now;
            if(now-Interlocked.Read(ref beat)>HeartbeatLimit || now-Interlocked.Read(ref lastUser)>=IdleLimit) {
                ReleaseVirtual();
                return false;
            }
            // Physical right-click always cancels a shape, even when the
            // drawing-mode exit and clear buttons have been exchanged.
            if(!rightExit && ShapeRight(kind,virtualPoint)) { NoteActivity(); return true; }
            if(!rightExit && NoteButton(kind,virtualPoint)) { NoteActivity(); return true; }
            if(SwapButtons) {
                if(kind==0x204 || kind==0x205) kind+=3;
                else if(kind==0x207 || kind==0x208) kind-=3;
            }
            if(rightExit) {
                if(kind==0x205) { ReleaseVirtual(); return true; }
                return false;
            }
            Interlocked.Exchange(ref lastUser,now);
            if(kind==0x204) {
                Interlocked.Exchange(ref rightSince,now);
                rightExit=true;
                return true;
            }
            if(kind==0x207 || kind==0x208) {
                if(kind==0x207 && !dragging) Post(Erase,virtualPoint);
                return true;
            }
            if(kind==Move) {
                // The hook runs before Windows commits the candidate position.
                // Re-sample the OS base on EACH packet. A synthetic move or
                // another program repositioning its cursor between packets
                // must never be integrated into the drawing.
                long dx=(long)proposed.X-os.X, dy=(long)proposed.Y-os.Y;
                if(Math.Abs(dx)>650 || Math.Abs(dy)>650 || dx*dx+dy*dy>650L*650L) return true;
                var p=Constrain(new SD.Point(virtualPoint.X+(int)dx,virtualPoint.Y+(int)dy));
                if(p!=virtualPoint) { virtualPoint=p; Post(dragging ? Move : Hover,p); }
                return true;
            }
            if(kind==Down) {
                AbortDrag(); swallowRelease=false;
                dragging=true;
                Interlocked.Increment(ref pending);
                Post(Down,virtualPoint);
                return true;
            }
            if(kind==Up) {
                if(!dragging) return false;
                dragging=false;
                Post(Up,virtualPoint);
                return true;
            }
            // Do not scroll the application under the unrelated OS cursor.
            return kind==0x20A || kind==0x20E;
        }
    }
}
