using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using SD = System.Drawing;

namespace HereInk
{
    // The hook runs on its own message loop. It only classifies events and
    // queues points. No rendering, focus changes, synchronous calls to the
    // WPF thread, cursor warps, replay or input injection inside the hook.
    internal sealed partial class ReadyPen : IDisposable
    {
        internal const int Down=0x201, Move=0x200, Up=0x202, Abort=-1, Busy=-2, Idle=-3, Cancel=-4;
        internal const int QuietMs=700, DesktopClick=-9, CancelFigure=-10;
        internal InteractiveProbe Controls;
        internal volatile bool SelectingShape;
        private bool shapeRightHeld;

        // Pair the physical edges even if Escape, a clear or a mode change
        // closes the preview between them. Never reinterpret a late Up as exit.
        private bool ShapeRight(int kind,SD.Point at)
        {
            if(kind==0x204) {
                shapeRightHeld=SelectingShape;
                return shapeRightHeld;
            }
            if(kind!=0x205 || !shapeRightHeld) return false;
            shapeRightHeld=false;
            if(SelectingShape) Post(CancelFigure,at);
            return true;
        }
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        private bool LetDesktopClick(SD.Point pt)
        {
            if(SelectingShape) return false;
            // Only sample the modifier state for this particular left button press.
            if((installed || Controls!=null) && (GetAsyncKeyState(0x12)&0x8000)!=0) return true;
            if(Controls==null) return false;
            if((GetAsyncKeyState(0x11)&0x8000)!=0) return false;
            return Controls.IsInteractive(pt);
        }
        private const int MouseHook=14, Quit=0x12;
        private delegate IntPtr MouseProc(int code,IntPtr message,IntPtr data);
        [StructLayout(LayoutKind.Sequential)]
        private struct Message { internal IntPtr window; internal uint id; internal UIntPtr w; internal IntPtr l; internal uint time; internal int x,y; internal uint extra; }
        [DllImport("user32.dll",SetLastError=true)] static extern IntPtr SetWindowsHookEx(int type,MouseProc proc,IntPtr module,uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr handle);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr msg,IntPtr data);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern int GetMessage(out Message msg,IntPtr h,uint min,uint max);
        [DllImport("user32.dll")] static extern bool PeekMessage(out Message msg,IntPtr h,uint min,uint max,uint flags);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint id,uint message,IntPtr w,IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref Message msg);
        private readonly MouseProc callback;
        private readonly Dispatcher ui;
        private readonly Action<int,SD.Point> draw;
        private readonly SD.Rectangle area;
        // Must only read immutable snapshots, never WPF controls.
        private readonly Func<SD.Point,bool> excluded;
        private readonly ConcurrentQueue<Sample> samples = new ConcurrentQueue<Sample>();
        private readonly Action drain;
        private volatile uint workerId;
        private volatile bool installed,disposed;
        private bool dragging, swallowRelease, clearHeld, exitHeld;
        internal volatile bool WatchMoves;
        internal bool SwapButtons;
        private int pending, scheduled, queuedMoves, buttons;
        private long quietUntil, lastForeign, lastPointAt;
        private SD.Point previous;
        private DispatcherTimer resume;
        private int busyPosted;
        internal bool HasInput { get { return !disposed && Volatile.Read(ref pending)>0; } }
        internal bool Paused { get { return !disposed && ReplyGate.Now<Interlocked.Read(ref quietUntil); } }
        private struct Sample { internal int kind; internal SD.Point point; internal long at; }
        internal long EventTime { get; private set; }

        internal ReadyPen(Dispatcher ui, SD.Rectangle area, Func<SD.Point,bool> excluded, Action<int,SD.Point> draw,
            SD.Point? virtualStart=null)
        {
            this.ui=ui; this.area=area; this.excluded=excluded; this.draw=draw;
            callback=Mouse; drain=Drain;
            if(virtualStart.HasValue) InitVirtual(virtualStart.Value);
        }
        internal bool Install()
        {
            if(disposed || installed) return false;
            var started=new ManualResetEventSlim();
            var worker=new Thread(new ThreadStart(delegate {
                Message msg;
                IntPtr hook=IntPtr.Zero;
                try {
                    PeekMessage(out msg,IntPtr.Zero,0,0,0);
                    workerId=GetCurrentThreadId();
                    if(!disposed) hook=SetWindowsHookEx(MouseHook,callback,GetModuleHandle(null),0);
                    installed=hook!=IntPtr.Zero;
                    started.Set();
                    while(installed && !disposed && GetMessage(out msg,IntPtr.Zero,0,0)>0)
                        DispatchMessage(ref msg);
                }
                finally {
                    if(hook!=IntPtr.Zero) UnhookWindowsHookEx(hook);
                    workerId=0;
                    installed=false;
                    started.Set();
                    GC.KeepAlive(callback);
                }
            })) { IsBackground=true, Name="HereInk pointer" };
            worker.Start();
            if(started.Wait(800) && installed) return true;
            Dispose();
            return false;
        }
        private IntPtr Mouse(int code, IntPtr message, IntPtr data)
        {
            if(code==0 && data!=IntPtr.Zero && !disposed)
            {
                try {
                    bool injected=(Marshal.ReadInt32(data,12)&3)!=0;
                    int kind=(int)message;
                    if(IsVirtual) {
                        // Leave all flagged automation on its normal path.
                        if(!injected && Physical(kind,data)) return new IntPtr(1);
                    }
                    else if((injected || kind!=Move || dragging || WatchMoves || HasInput || Controls!=null) &&
                       Route(kind,new SD.Point(Marshal.ReadInt32(data),Marshal.ReadInt32(data,4)),injected))
                        return new IntPtr(1);
                }
                catch(Exception) { if(IsVirtual) ReleaseVirtual(); }
            }
            return CallNextHookEx(IntPtr.Zero,code,message,data);
        }
        private void Post(int kind,SD.Point pt)
        {
            if(kind==Move || kind==Hover) {
                if(Volatile.Read(ref queuedMoves)>=512) return;
                Interlocked.Increment(ref queuedMoves);
            }
            samples.Enqueue(new Sample{kind=kind,point=pt,at=ReplyGate.Now});
            if(Interlocked.Exchange(ref scheduled,1)==0) ui.BeginInvoke(DispatcherPriority.Input,drain);
        }
        private void Drain()
        {
            Sample sample;
            bool updateTip=false;
            SD.Point last=SD.Point.Empty;
            for(int n=0;n<128 && !disposed && samples.TryDequeue(out sample);n++)
            {
                if(sample.kind==Move || sample.kind==Hover) Interlocked.Decrement(ref queuedMoves);
                if(sample.kind==Up || sample.kind==Abort) Interlocked.Decrement(ref pending);
                if(sample.kind==Busy) ArmResume();
                if(IsVirtual && sample.kind!=Abort && sample.kind!=Erase) {
                    last=sample.point;
                    updateTip=true;

                }
                if(sample.kind==Hover && !WatchMoves) continue;
                EventTime=sample.at;
                draw(sample.kind,sample.point);
            }
            if(!disposed && updateTip && TipChanged!=null) TipChanged(samples.IsEmpty ? VirtualPoint : last);
            Interlocked.Exchange(ref scheduled,0);
            if(!disposed && !samples.IsEmpty && Interlocked.Exchange(ref scheduled,1)==0)
                ui.BeginInvoke(DispatcherPriority.Input,drain);
        }
        private void ArmResume()
        {
            if(resume==null) {
                resume=new DispatcherTimer(DispatcherPriority.Background,ui);
                resume.Interval=TimeSpan.FromMilliseconds(60);
                resume.Tick+=delegate {
                    if(Paused) return;
                    resume.Stop();
                    Interlocked.Exchange(ref busyPosted,0);
                    if(!disposed) draw(Idle,SD.Point.Empty);
                };
            }
            resume.Start();
        }
        private void AbortDrag()
        {
            if(!dragging) return;
            dragging=false;
            swallowRelease=true;
            Post(Abort,SD.Point.Empty);
        }
        private void Foreign(int kind,long now)
        {
            // Do not infer which application generated this input. Always let
            // it through. A missing synthetic up cannot disable drawing forever.
            if(now-lastForeign>=3000) buttons=0;
            lastForeign=now;
            switch(kind) {
                case Down: buttons|=1; break;
                case Up: buttons&=~1; break;
                case 0x204: buttons|=2; break;
                case 0x205: buttons&=~2; break;
                case 0x207: buttons|=4; break;
                case 0x208: buttons&=~4; break;
            }
            Interlocked.Exchange(ref quietUntil,now+(buttons==0?QuietMs:3000));
            AbortDrag();
            if(Interlocked.Exchange(ref busyPosted,1)==0) Post(Busy,SD.Point.Empty);
        }
        // The normal and virtual pen share the same drawing controls. Drafts
        // and shape previews get first refusal on the physical buttons.
        private int DrawingButton(int kind)
        {
            if(!SwapButtons) return kind;
            switch(kind) {
                case 0x204: return 0x207;
                case 0x205: return 0x208;
                case 0x207: return 0x204;
                case 0x208: return 0x205;
                default: return kind;
            }
        }
        internal bool Route(int kind, SD.Point p, bool injected)
        {
            if(disposed) return false;
            long now=ReplyGate.Now;
            if(injected) { Foreign(kind,now); return false; }
            int button=DrawingButton(kind);
            // Own both edges, even after the pointer leaves the drawing area.
            // Waiting for release keeps the exit click out of the desktop.
            if(button==0x208 && clearHeld) { clearHeld=false; return true; }
            if(button==0x205 && exitHeld) {
                exitHeld=false;
                Post(Cancel,p);
                return true;
            }
            if(ShapeRight(kind,p) || NoteButton(kind,p)) return true;
            if(Controls!=null && !dragging && (kind==Move || kind==Down || kind==Up))
                Controls.Observe(p);
            // Keep quick movements immediately after selecting a shape.
            if(kind==Move && !dragging && (WatchMoves || HasInput)) { if(!Paused) Post(Hover,p); return false; }
            if((button==0x207 || button==0x204) && area.Contains(p)) {
                AbortDrag();
                if(button==0x207) {
                    clearHeld=true;
                    Post(Erase,p);
                } else exitHeld=true;
                return true;
            }
            if(kind==Down)
            {
                // If a physical up was lost, retire its unfinished path before
                // accepting another down. Never fabricate input for Windows.
                AbortDrag();
                swallowRelease=false;
                if(!area.Contains(p)) return false;
                if(Paused) { swallowRelease=true; return true; }
                if(excluded(p)) return false;
                if(LetDesktopClick(p)) {
                    Post(DesktopClick,p);
                    return false;
                }
                dragging=true;
                Interlocked.Increment(ref pending);
            }
            else if(kind==Up && swallowRelease) { swallowRelease=false; return true; }
            else if(!dragging || (kind!=Move && kind!=Up)) return false;
            if(kind!=Down) {
                // Some cursor warps arrive without an injected flag. Avoid
                // connecting widely separated locations into one stray line.
                long dx=(long)p.X-previous.X, dy=(long)p.Y-previous.Y;
                if(now-lastPointAt<=45 && dx*dx+dy*dy>650L*650L) {
                    Foreign(Move,now);
                    if(kind==Up) swallowRelease=false;
                    return kind==Up;
                }
            }
            previous=p; lastPointAt=now;
            if(kind==Up) dragging=false;
            Post(kind,p);
            return kind!=Move;
        }
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;
            if(Controls!=null) Controls.Dispose();
            if(heartbeat!=null) heartbeat.Stop();
            if(resume!=null) resume.Stop();
            uint id=workerId;
            if(id!=0) PostThreadMessage(id,Quit,IntPtr.Zero,IntPtr.Zero);
            // Never wait for another hook or the OS input queue on the UI thread.
        }
    }
}
