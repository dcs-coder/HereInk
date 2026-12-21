using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Diagnostics;
using SD=System.Drawing;
namespace HereInk
{
    class ContinueTest
    {
        static App a;
        static readonly SD.Rectangle Area=new SD.Rectangle(50,60,485,288);
        const BindingFlags access=BindingFlags.NonPublic|BindingFlags.Instance;
        static object Field(string f){return typeof(App).GetField(f,access).GetValue(a);}
        static void Call(string m,params object[] args){typeof(App).GetMethod(m,access).Invoke(a,args);}
        static ReadyPen Ready { get {return Field("readyPen") as ReadyPen;} }
        static InkWindow Layer {get{return Field("overlay") as InkWindow;}}
        static Button Button(string id){ return (Button)((FrameworkElement)((FloatingPen)Field("pen")).Content).FindName(id); }
        static void Click(string id){ Button(id).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); Pump(45); }
        static void Pump(int ms){
            var f=new DispatcherFrame();var t=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(ms)};
            t.Tick+=delegate {t.Stop();f.Continue=false;}; t.Start();Dispatcher.PushFrame(f);
        }
        static void Check(bool condition,string label){
            if(!condition) throw new Exception("FAIL "+label);
            Console.WriteLine("OK "+label);
        }
        static void First(){
            Call("BeginOn",Area);Pump(65);
            Layer.BeginStroke(new Point(16,20)); Layer.ContinueStroke(new Point(60,21)); Layer.EndStroke(new Point(121,27),false);Pump(40);
        }
        static void Continue(){
            var pen=Ready;
            Check(pen!=null && Layer==null && Button("Leave").IsVisible,"visible direct-draw state with no full-screen window");
            var start=new SD.Point(90,105);
            Check(!pen.Route(ReadyPen.Down,new SD.Point(10,10),false),"ignore other screens");
            Check(pen.Route(ReadyPen.Down,start,false),"user can start stroke without clicking a tool");
            pen.Route(ReadyPen.Move,new SD.Point(125,126),false);
            Pump(80);
            Check(Layer!=null && Layer.Editing && Layer.Surface.Current!=null && Layer.Surface.Marks.Count==0,"new stroke renders in progress");
            Check(pen.Route(ReadyPen.Up,new SD.Point(195,119),false),"accept release");
            Pump(75);
            Check(Ready!=null && !Layer.Editing && Layer.Surface.Marks.Count==1 && Button("Erase").IsVisible,"pin exactly one fresh mark and stay ready for the next one");
        }
        [STAThread] public static int Main(){
            a=new App {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try {
                // Exercise installation only with an empty capture area. The
                // remaining test inputs are in-process coordinates, not OS clicks.
                using (var neverCapture=new ReadyPen(a.Dispatcher,SD.Rectangle.Empty,p=>true,(k,p)=>{}))
                    Check(neverCapture.Install(),"native subscription available on this Windows account");
                FollowSettings.AutoClear=true;FollowSettings.Resume=true;FollowSettings.Float=true;FollowSettings.ClearSeconds=3;
                Call("PresenceChanged",true);Pump(60);
                First();
                var mark=Layer;
                long release=mark.LastRelease;
                Check(Field("expiration")!=null,"timer starts when pen is released");
                Ready.Route(ReadyPen.Move,new SD.Point(84,113),false); // Leave the endpoint to keep the line temporary.
                Pump(2480);
                Check(mark==Layer && Ready!=null,"silent mark still present and pen available before three seconds");
                while (Layer!=null && ReplyGate.Now-release<4200) Pump(12);
                long elapsed=ReplyGate.Now-release;
                Console.WriteLine("Silent clear observed after "+elapsed+" ms.");
                Check(Layer==null && Ready!=null && elapsed>=2970 && elapsed<=4000,"no voice callback needed for three-second clearing");
                Continue();
                Click("Erase");
                Continue();
                var ink=Layer;
                Call("UserErase");
                Check(Ready!=null && Layer==null,"manual clear always re-arms");
                Click("Leave");
                Check(Ready==null && Layer==null && !Button("Leave").IsVisible,"exit returns ordinary input");
                FollowSettings.ClearSeconds=1;
                First();Pump(430);Click("Erase"); Continue();
                ink=Layer;Pump(500);Check(ink==Layer,"previous timer does not remove a newer stroke");
                Call("Clear");Pump(520);Check(Ready==null && Layer==null,"cancellation cannot re-arm on its old timer");
                Call("BeginOn",Area);Pump(60);
                Layer.BeginStroke(new Point(14,17));
                Layer.ContinueStroke(new Point(70,26)); // Start dragging before the long-press threshold.
                Pump(1130);
                Check(Layer.Editing && Layer.Surface.Current!=null && Field("expiration")==null,"no timeout while still drawing");
                Layer.EndStroke(new Point(164,42),false);Pump(55);
                Ready.Route(ReadyPen.Move,new SD.Point(80,90),false); Pump(30);
                long time=ReplyGate.Now;
                for(int i=0;i<26;i++) Call("AudioSample",time+i*80L,i<7?0f:.14f);
                Check(Ready!=null && Layer==null,"voice clear allows next stroke");
                Continue();
                Call("PresenceChanged",false);Pump(1100);
                Check(Layer!=null && Ready==null && Field("expiration")==null,"no timed clear outside Skydive");
                Call("PresenceChanged",true);
                Check(Field("expiration")!=null,"late Skydive detection arms existing ink");
                Call("UserErase");Call("PresenceChanged",false);
                Check(Ready==null,"Skydive exit releases the pen");
                Console.WriteLine("Continuation checks passed");
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
            finally{ Call("Clear");a.Shutdown(); }
        }
    }
}
