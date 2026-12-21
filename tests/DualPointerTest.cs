// In-process test. No system input is emitted, moved or blocked.
using System;
using System.Windows.Threading;
using System.Threading;
using SD=System.Drawing;

namespace HereInk
{
    internal static class DualPointerTest
    {
        static int count;
        static void Check(bool ok,string what) {
            if(!ok) throw new Exception("FAIL "+what);
            ++count; Console.WriteLine("OK "+what);
        }
        static void Flush() {
            var f=new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate {f.Continue=false;}));
            Dispatcher.PushFrame(f);
        }
        static int MainTest()
        {
            int down=0, up=0, aborted=0, canceled=0;
            var area=new SD.Rectangle(-2100,-350,2100,1200);
            var origin=new SD.Point(-1960,30);
            SD.Point shown=SD.Point.Empty;
            Action<int,SD.Point> observe=delegate(int kind,SD.Point pos){
                if(kind==ReadyPen.Down) ++down;
                if(kind==ReadyPen.Up) ++up;
                if(kind==ReadyPen.Abort) ++aborted;
                if(kind==ReadyPen.Cancel) ++canceled;
            };
            var d=Dispatcher.CurrentDispatcher;
            using(var r=new ReadyPen(d,area,p=>false,observe,origin)) {
                r.TipChanged=p=>shown=p;
                var basis=SD.Point.Empty;
                var former=new SD.Point(200,180);
                var next=new SD.Point(200,180);
                Check(r.IsVirtual && r.VirtualPoint==origin,"negative monitor origin");
                bool passed=true,handled=true;
                // Deliver a high-rate burst while the renderer is behind.
                var worker=new Thread(new ThreadStart(delegate {
                    for(int i=0;i<12000;i++) {
                        basis=new SD.Point((i*479)%3200,(i*18)%1240);
                        next=new SD.Point(basis.X+1,basis.Y);
                        passed &= !r.RouteVirtual(ReadyPen.Move,basis,former,true);
                        passed &= !r.RouteVirtual(ReadyPen.Down,basis,basis,true);
                        handled &= r.RouteVirtual(ReadyPen.Move,next,basis,false);
                        passed &= !r.RouteVirtual(ReadyPen.Up,basis,basis,true);
                        former=basis;
                    }
                }));
                worker.Start(); Check(worker.Join(1500),"input producer never waits for the renderer");
                Flush();
                Check(passed && handled && !r.Paused && down==0 && up==0,"12,000 interleaved foreign clicks never create ink");
                Check(shown==new SD.Point(-1,30) && r.VirtualPoint==shown,"clamping and last hover retained after backlog");
                SD.Point prior=shown;
                r.RouteVirtual(ReadyPen.Move,new SD.Point(-4500,-3200),basis,false);Flush();
                Check(shown==prior,"oversized discontinuity rejected");
                r.RouteVirtual(ReadyPen.Down,basis,basis,false);
                bool both=true;
                for(int i=0;i<850;i++) {
                    both &= !r.RouteVirtual(ReadyPen.Move,new SD.Point(72,8),basis,true);
                    both &= r.RouteVirtual(ReadyPen.Move,new SD.Point(-1,0),SD.Point.Empty,false);
                    both &= !r.RouteVirtual(ReadyPen.Up,basis,basis,true);
                }
                Check(r.HasInput && both,"unrelated injected releases cannot end a physical drag");
                r.RouteVirtual(ReadyPen.Up,basis,basis,false);
                Flush();
                Check(!r.HasInput && !r.Paused && down==1 && up==1 && aborted==0 &&
                      shown==new SD.Point(-851,30),"independent position and complete edges despite burst");
                r.RouteVirtual(ReadyPen.Down,basis,basis,false);
                r.RouteVirtual(ReadyPen.Down,basis,basis,false);
                r.RouteVirtual(ReadyPen.Up,basis,basis,false);
                Flush();
                Check(aborted==1 && down==3 && up==2 && !r.HasInput,"new press repairs missed release");
                Check(!r.RouteVirtual(0x204,basis,basis,true) && !r.RouteVirtual(0x205,basis,basis,true),
                      "software right click never takes over our mode");
                Check(r.RouteVirtual(0x204,basis,basis,false) &&
                      !r.RouteVirtual(ReadyPen.Move,next,basis,false) &&
                      r.RouteVirtual(0x205,basis,basis,false),"physical right press unlocks before UI cleanup");
                Flush();Check(canceled==1 && !r.RouteVirtual(ReadyPen.Down,basis,basis,false),"exit posted once");
            }
            using(var r=new ReadyPen(d,area,p=>false,observe,origin)) {
                r.RefreshHeartbeat(ReplyGate.Now+1950);
                Check(!r.RouteVirtual(ReadyPen.Move,origin,origin,false),"late UI immediately releases motion");
                Flush();Check(canceled==2,"watchdog closes the mode");
            }
            using(var r=new ReadyPen(d,area,p=>false,observe,origin)) {
                long t=ReplyGate.Now;
                for(int n=1;n<=61;n++) r.RefreshHeartbeat(t+n*1000);
                Flush();
                Check(canceled==3 && !r.RouteVirtual(ReadyPen.Down,origin,origin,false),"idle limit releases control");
            }
            return 0;
        }
        [STAThread] public static int Main() {
            try { int result=MainTest(); Console.WriteLine("PASS {0} dual routing assertions.",count); return result; }
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
