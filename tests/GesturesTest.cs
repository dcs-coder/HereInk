// In-process samples only. No desktop hook, keyboard/mouse injection or user settings.
using System;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SD=System.Drawing;

namespace HereInk
{
    internal static class GesturesTest
    {
        private static App app;
        private static readonly SD.Rectangle Area=new SD.Rectangle(50,75,805,550);
        private static readonly SD.Point Start=new SD.Point(388,291);
        private const BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
        private static object Field(string id) { return typeof(App).GetField(id,Flags).GetValue(app); }
        private static void Call(string id,params object[] args) { typeof(App).GetMethod(id,Flags).Invoke(app,args); }
        private static InkWindow Layer { get { return (InkWindow)Field("overlay"); } }
        private static ReadyPen Ready { get { return (ReadyPen)Field("readyPen"); } }
        private static InkOptions Config { get { return (InkOptions)Field("controls"); } }
        private static void Pump(int ms)
        {
            var frame=new DispatcherFrame();
            var end=new DispatcherTimer(DispatcherPriority.Background,app.Dispatcher);
            end.Interval=TimeSpan.FromMilliseconds(ms);
            end.Tick+=delegate { end.Stop(); frame.Continue=false; };
            end.Start(); Dispatcher.PushFrame(frame);
        }
        private static void Check(bool ok,string msg)
        {
            if(!ok) throw new Exception("FAIL "+msg);
            Console.WriteLine("OK "+msg);
        }
        private static void V(int kind,int dx=0,int dy=0)
        {
            if(!Ready.RouteVirtual(kind,new SD.Point(dx,dy),SD.Point.Empty,false)) throw new Exception("lost virtual input");
        }
        private static void Go(SD.Point to)
        {
            var pos=Ready.VirtualPoint;
            V(ReadyPen.Move,to.X-pos.X,to.Y-pos.Y);
        }
        private static SD.Point Screen(Point local)
        {
            var pt=Layer.Surface.PointToScreen(local);
            return new SD.Point((int)Math.Round(pt.X),(int)Math.Round(pt.Y));
        }
        private static void Click() { V(ReadyPen.Down); V(ReadyPen.Up); Pump(48); }
        private static void Stroke()
        {
            V(ReadyPen.Down); V(ReadyPen.Move,50,-5); V(ReadyPen.Up); Pump(50);
        }
        private static void Middle() { V(0x207); V(0x208); Pump(46); }
        private static bool FixedNow(Mark mark)
        {
            return Layer!=null && Layer.Editing && mark!=null && Layer.Surface.Current==mark &&
                mark.IsFixed && mark.StrokeColor==Color.FromRgb(255,221,0);
        }
        private static void Pick(FigureKind shape)
        {
            var tile=Layer.Palette.Center(shape);
            Check(Layer.Palette.Hit(tile)==shape,"DIP hit test "+shape);
            Go(Screen(tile)); Click();
            Check(Layer.Palette==null && Layer.Surface.Current!=null && Layer.Shaping,"live preview "+shape);
        }
        private static void Dual()
        {
            Call("BeginDualOn",Area,Start); Pump(90);
            var original=Ready;
            Stroke();
            var first=Layer.Surface.Marks[0];
            Pump(2120);
            Check(!first.IsFixed && Layer.Surface.Marks.Count==1 && Layer.Surface.Current==null,
                "staying at a released endpoint for over two seconds never fixes a stroke");
            V(ReadyPen.Move,12,25);
            V(ReadyPen.Down);
            long at=ReplyGate.Now;
            V(ReadyPen.Move,50,-5); Pump(85);
            var second=Layer.Surface.Current;
            Check(second!=null && Ready.HasInput && Field("expiration")==null,"active drag suspends group expiry");
            Check(!Ready.RouteVirtual(ReadyPen.Move,new SD.Point(180,240),SD.Point.Empty,true),"automation movement is independent");
            Pump(1490);
            Check(!second.IsFixed && !first.IsFixed,"no early pin");
            while(!second.IsFixed && ReplyGate.Now-at<2600) Pump(20);
            long delay=ReplyGate.Now-at;
            Console.WriteLine("Observed yellow pin while held at "+delay+" ms");
            Check(delay>=1970 && delay<2600 && Ready.HasInput && FixedNow(second) && !first.IsFixed,
                "only the held stroke turns bright yellow at two seconds");
            Rect frozen=second.Bounds;
            Pump(1140);
            Check(ReplyGate.Now-at>3000 && FixedNow(second) &&
                Layer.Surface.Marks.Count==1 && Layer.Surface.Marks[0]==first,
                "holding still past three seconds prevents expiry");
            V(ReadyPen.Move,86,97); Pump(65);
            Check(FixedNow(second) && second.Bounds==frozen,"moving the held pen adds no tail");
            V(ReadyPen.Up); Pump(65);
            Check(Layer.Surface.Current==null && Layer.Surface.Marks.Count==2 && Layer.Surface.Marks[1]==second &&
                second.Bounds==frozen && second.IsFixed && !first.IsFixed,"release preserves the frozen endpoint");
            Pump(3080);
            Check(Layer.Surface.Marks.Count==1 && Layer.Surface.Marks[0]==second,"3 second expiry keeps fixed mark only");
            Go(Start); V(ReadyPen.Down); Pump(360);
            Check(Layer.Palette==null,"short click has no palette");
            Pump(340);
            Check(Layer.Palette!=null && Layer.Surface.Current==null && Layer.Surface.Marks.Count==1,"long press replaces tap with palette");
            Check((Native.GetWindowLong(Layer.Hwnd,Native.ExStyle)&Native.Through)!=0,"dual palette stays click-through");
            var center=Layer.Surface.PointFromScreen(new Point(Start.X,Start.Y));
            V(ReadyPen.Up); Pump(32);
            Pick(FigureKind.Rectangle);
            var preview=Layer.Surface.Current;
            Rect before=preview.Bounds;
            Go(new SD.Point(Start.X+128,Start.Y+87)); Pump(50);
            var after=preview.Bounds;
            Check(after.Width!=before.Width && Math.Abs(after.Left+after.Width/2-center.X)<1 &&
                  Math.Abs(after.Top+after.Height/2-center.Y)<1,"unpressed movement resizes around original anchor");
            Click();
            Check(!Layer.Shaping && !Layer.Editing && Layer.Surface.Marks.Count==2 && Layer.Surface.Marks[1]==preview,
                "confirmation creates a single shape, no extra dot");
            Check(!preview.IsFixed,"normal figure confirmation remains temporary");
            Call("FixLast");
            Check(preview.IsFixed && Field("expiration")==null,"instant fix shortcut works for figures");
            Call("ShapesAtPointer"); Pump(40);
            Pick(FigureKind.Triangle);
            Call("EscapeDrawing");
            Check(Ready==original && !Layer.Shaping && Layer.Surface.Marks.Count==2,"Escape cancels only the pending figure");
            Middle();
            Check(Ready==original && Layer==null && Field("expiration")==null,"middle erases all fixed shapes and keeps dual input");
            Config.FixMs=500; Config.HoldMs=900;
            V(ReadyPen.Down); Pump(620);
            Check(Layer.Surface.Current!=null && !Layer.Surface.Current.IsFixed && !Layer.Shaping,
                "an unstarted drag cannot fix even when the dwell is shorter than the palette delay");
            V(ReadyPen.Up); Pump(600);
            Check(Layer.Surface.Marks.Count==1 && !Layer.Surface.Marks[0].IsFixed,"a click ring cannot auto-fix");
            Middle();
            Config.HoldMs=300;
            V(ReadyPen.Down); V(ReadyPen.Move,-47,18); V(ReadyPen.Move,47,-18); Pump(380);
            Check(!Layer.Shaping && Layer.Surface.Current!=null,"closed freehand path cannot trigger long press");
            var loop=Layer.Surface.Current;
            Check(!loop.IsFixed,"half-second dwell has not elapsed");
            Pump(260);
            Check(FixedNow(loop),"custom half-second dwell fixes a closed drag before release");
            V(ReadyPen.Up); Pump(55);
            Check(Layer.Surface.Marks[0]==loop && loop.IsFixed,"fixed loop survives release");
            Middle();
            Go(Start);
            V(ReadyPen.Down); V(ReadyPen.Move,50,0); Pump(320);
            V(ReadyPen.Up); V(ReadyPen.Down); V(ReadyPen.Move,40,0); Pump(300);
            var fresh=Layer.Surface.Current;
            Check(fresh!=null && !fresh.IsFixed && !Layer.Surface.Marks[0].IsFixed,
                "a new drag inherits no time from the previous stroke");
            V(ReadyPen.Move,-50,45); Pump(310);
            Check(!fresh.IsFixed,"movement while held restarts the dwell at the new endpoint");
            Pump(290);
            Check(FixedNow(fresh) && !Layer.Surface.Marks[0].IsFixed,"only the new stationary endpoint fixes");
            V(ReadyPen.Up); Pump(50); Middle();

            Go(Start); V(ReadyPen.Down); Pump(640);
            Check(Layer.Palette!=null && Layer.Surface.Current==null && Layer.Surface.Marks.Count==0,
                "holding at the start opens the palette without fixing a ring");
            V(ReadyPen.Up); Pump(30);
            Pick(FigureKind.Circle);
            Go(new SD.Point(Start.X+83,Start.Y)); Pump(630);
            var circle=Layer.Surface.Current;
            Check(!circle.IsFixed && Layer.Shaping && Layer.Surface.Marks.Count==0,"hovering a preview cannot fix it");
            V(ReadyPen.Down); Pump(310);
            Check(!circle.IsFixed && Layer.Surface.Current==circle,"only the final press starts figure dwell");
            Pump(310);
            Check(FixedNow(circle),"holding the final placement turns the preview yellow before release");
            Rect circleBounds=circle.Bounds;
            V(ReadyPen.Move,-78,-62); Pump(45);
            Check(FixedNow(circle) && circle.Bounds==circleBounds,"fixed preview no longer resizes");
            V(ReadyPen.Up); Pump(60);
            Check(Layer.Surface.Marks.Count==1 && Layer.Surface.Marks[0]==circle && circle.IsFixed &&
                circle.Bounds==circleBounds,"shape placement retains the frozen figure");
            FollowSettings.ClearSeconds=1; Config.FixMs=1500;
            Stroke(); V(ReadyPen.Move,-20,20);
            V(ReadyPen.Down); V(ReadyPen.Move,50,-5); Pump(1080);
            var slow=Layer.Surface.Current;
            Check(slow!=null && !slow.IsFixed && Layer.Surface.Marks.Count==2 && !Layer.Surface.Marks[1].IsFixed,
                "an active drag protects existing marks past the old expiry");
            Pump(550);
            Check(FixedNow(slow),"custom dwell longer than expiry can finish while held");
            V(ReadyPen.Up); Pump(1150);
            Check(Layer.Surface.Marks.Count==2 && Layer.Surface.Marks[0]==circle && Layer.Surface.Marks[1]==slow,
                "expiry after release keeps both fixed marks");
            Config.FixMs=Config.HoldMs=0;
            V(ReadyPen.Down); Pump(730);
            Check(!Layer.Shaping && !Layer.Surface.Current.IsFixed,"long press can be disabled");
            V(ReadyPen.Move,44,20); Pump(1600);
            Check(!Layer.Surface.Current.IsFixed,"disabled dwell leaves held ink temporary");
            V(ReadyPen.Up); Pump(1090);
            Check(Layer.Surface.Marks.Count==2 && Field("expiration")==null,"disabled dwell expires normally");
            Call("ShapesAtPointer"); Pump(40); Middle();
            Check(Layer==null && Ready==original,"middle also clears an open palette");
            Stroke(); Call("FixLast"); Call("EndDual");
            Config.SwapButtons=true;
            Call("BeginDualOn",Area,Start); Pump(40);
            Check(Layer.Surface.Marks.Count==1 && Layer.Surface.Marks[0].IsFixed,"fixed ink survives leaving and returning");
            V(0x204); V(0x205); Pump(50);
            Check(Layer==null && Ready!=null,"custom right button erases");
            Middle();
            Check(Ready==null,"custom middle button exits");
        }
        private static void Ordinary()
        {
            Config.SwapButtons=false;
            FollowSettings.ClearSeconds=1; Config.HoldMs=300; Config.FixMs=500;
            Call("PresenceChanged",true); Call("BeginOn",Area); Pump(90);
            var input=Ready;
            input.Route(ReadyPen.Down,Start,false); Pump(395);
            input.Route(ReadyPen.Up,Start,false); Pump(50);
            Check(Layer.Palette!=null,"ordinary long press");
            var pt=Screen(Layer.Palette.Center(FigureKind.Arrow));
            Check(input.Route(ReadyPen.Down,pt,false) && input.Route(ReadyPen.Up,pt,false),"ordinary tile selected at "+pt); Pump(50);
            Check(Layer.Palette==null && Layer.Surface.Current!=null,"ordinary palette becomes preview");
            var edge=new SD.Point(Start.X+121,Start.Y-18);
            Check(!input.Route(ReadyPen.Move,edge,false),"ordinary hover never consumes motion"); Pump(50);
            var arrow=Layer.Surface.Current;
            Check(input.Route(ReadyPen.Down,edge,false),"ordinary placement press"); Pump(660);
            Check(FixedNow(arrow),"ordinary shape turns yellow while placement is held");
            Check(input.Route(ReadyPen.Up,edge,false),"ordinary confirmation"); Pump(65);
            Check(!Layer.Editing && Layer.Surface.Marks.Count==1 && Layer.Surface.Marks[0].IsFixed,"ordinary shape fixed");
            Call("BeginOn",Area); Pump(75);
            Check(Layer.Surface.Marks.Count==1,"ordinary toolbar re-entry retains fixed marks");
            input=Ready;
            Check(input.Route(0x207,Start,false) && input.Route(0x208,Start,false),"ordinary middle down/up pair");
            Pump(65);
            Check(Ready==input && Layer==null && !input.Route(0x207,new SD.Point(-500,-700),false),"no effect on another screen");
            input.Route(ReadyPen.Down,Start,false); input.Route(ReadyPen.Up,Start,false);
            input.Route(ReadyPen.Move,edge,false); input.Route(ReadyPen.Move,Start,false); Pump(630);
            Check(Layer.Surface.Marks.Count==1 && !Layer.Surface.Marks[0].IsFixed,"returning to a released ring cannot fix it");
            Pump(470);
            Check(Layer==null && Ready==input,"auto-clear after leaving endpoint");
            input.Route(ReadyPen.Down,Start,false); input.Route(ReadyPen.Move,edge,false); Pump(620);
            var ink=Layer.Surface.Current;
            Check(FixedNow(ink),"ordinary freehand fixes before release");
            Rect frozen=ink.Bounds;
            var away=new SD.Point(edge.X+67,edge.Y+97);
            input.Route(ReadyPen.Move,away,false); input.Route(ReadyPen.Up,away,false); Pump(90);
            Check(Layer.Surface.Marks.Count==1 && Layer.Surface.Marks[0]==ink && ink.IsFixed && ink.Bounds==frozen,
                "ordinary release keeps the fixed stroke at its original endpoint");
            input.Route(0x207,Start,false); input.Route(0x208,Start,false); Pump(55);
            Check(Layer==null && Ready==input,"ordinary middle clears fixed freehand without disarming");
            Config.FixMs=2400;
            input.Route(ReadyPen.Down,Start,false); input.Route(ReadyPen.Move,edge,false); Pump(1130);
            Check(Layer!=null && Layer.Surface.Current!=null && !Layer.Surface.Current.IsFixed && Field("expiration")==null,
                "ordinary drag can outlast expiry before the configured dwell");
            Call("ReleaseDrawing");
            Check(Layer==null && Ready==null,"leaving during dwell discards the unfinished drag");
            Config.FixMs=500;
            Call("Clear");
            FollowSettings.Resume=false;
            Call("BeginOn",Area); Pump(80);
            var p=new Point(90,85);
            var q=new Point(195,101);
            Layer.BeginStroke(p); Layer.ContinueStroke(q); Layer.EndStroke(q,false); Pump(650);
            Check(!Layer.Editing && Layer.Surface.Marks.Count==1 && !Layer.Surface.Marks[0].IsFixed,
                "one-shot release cancels the pending dwell");
            Pump(490);
            Check(Layer==null,"temporary one-shot ink expires after release");
            Call("BeginOn",Area); Pump(80);
            var local=Layer;
            local.BeginStroke(p); Pump(380); local.EndStroke(p,false);
            p=local.Palette.Center(FigureKind.Square);
            local.BeginStroke(p); local.EndStroke(p,false); p=new Point(135,160); local.FigureHover(p);
            var square=local.Surface.Current;
            local.BeginStroke(p); Pump(620);
            Check(FixedNow(square),"one-shot figure turns yellow while pressed");
            local.EndStroke(p,false); Pump(65);
            Check(!local.Editing && local.Surface.Marks.Count==1 && local.Surface.Marks[0].IsFixed,"one-shot canvas completion");
            Call("BeginOn",Area); Pump(75);
            Layer.ShowShapes(new Point(70,75)); Pump(65);
            Layer.Cancel(); Pump(65);
            Check(!Layer.Shaping && !Layer.Editing && !Layer.IsHitTestVisible && !Layer.Surface.Drawing &&
                Layer.Surface.Marks.Count==1 && Layer.Surface.Marks[0].IsFixed,"switch away closes palette and preserves click-through fixed ink");
        }
        [STAThread] public static int Main()
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges",false);
            app=new App { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            try {
                FollowSettings.Resume=FollowSettings.Float=true;
                FollowSettings.AutoClear=false; FollowSettings.ClearSeconds=3;
                Dual(); Ordinary();
                Console.WriteLine("Gestures passed");
                return 0;
            } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
            finally { Call("Clear"); app.Shutdown(); }
        }
    }
}
