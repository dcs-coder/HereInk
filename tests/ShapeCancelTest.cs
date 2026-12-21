// In-process button edges and pointer positions only. No desktop hook or input injection.
using System;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using SD=System.Drawing;

namespace HereInk
{
    internal static class ShapeCancelTest
    {
        private const BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
        private const int RightDown=0x204, RightUp=0x205;
        private static readonly SD.Rectangle Area=new SD.Rectangle(50,75,805,550);
        private static readonly SD.Point Anchor=new SD.Point(388,291);
        private static readonly SD.Point Other=new SD.Point(676,443);
        private static App app;
        private static ReadyPen owner;
        private static VirtualTip tip;
        private static SD.Point cursor;
        private static bool dual;
        private static int checks;
        private static object Field(string id) { return typeof(App).GetField(id,Flags).GetValue(app); }
        private static void Call(string id,params object[] args) { typeof(App).GetMethod(id,Flags).Invoke(app,args); }
        private static InkWindow Layer { get { return (InkWindow)Field("overlay"); } }
        private static ReadyPen Ready { get { return (ReadyPen)Field("readyPen"); } }
        private static VirtualTip Tip { get { return (VirtualTip)Field("tip"); } }
        private static int Count { get { return Layer==null ? 0 : Layer.Surface.Marks.Count; } }
        private static void Pump(int ms)
        {
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.Background,app.Dispatcher);
            timer.Interval=TimeSpan.FromMilliseconds(ms);
            timer.Tick+=delegate { timer.Stop(); frame.Continue=false; };
            timer.Start(); Dispatcher.PushFrame(frame);
        }
        private static void Check(bool ok,string message)
        {
            if(!ok) throw new InvalidOperationException("FAIL "+message);
            ++checks;
        }
        private static void SamePen(string stage)
        {
            Check(Ready==owner && owner.IsVirtual==dual && Tip==tip &&
                (!dual || (tip.Handle!=IntPtr.Zero && owner.VirtualPoint==cursor)),
                stage+" keeps the original pen, tip and position");
        }
        private static bool Button(int kind,bool injected=false)
        {
            return dual ? owner.RouteVirtual(kind,Other,Other,injected) :
                owner.Route(kind,injected ? Other : cursor,injected);
        }
        private static void Move(SD.Point to)
        {
            if(dual) {
                var proposed=new SD.Point(Other.X+to.X-cursor.X,Other.Y+to.Y-cursor.Y);
                Check(owner.RouteVirtual(ReadyPen.Move,proposed,Other,false),"virtual movement accepted");
            } else Check(!owner.Route(ReadyPen.Move,to,false),"ordinary movement passes through");
            cursor=to;
        }
        private static void Click()
        {
            Check(Button(ReadyPen.Down) && Button(ReadyPen.Up),"left button pair captured");
            Pump(60);
        }
        private static Mark Stroke(int y)
        {
            int count=Count;
            Move(new SD.Point(240,y));
            Check(Button(ReadyPen.Down),"continuation press");
            Move(new SD.Point(330,y+12));
            Check(Button(ReadyPen.Up),"continuation release");
            Pump(65);
            SamePen("continued drawing");
            Check(Count==count+1 && !Layer.Shaping && !Layer.Editing && !owner.HasInput,
                "continuation adds a single stroke");
            return Layer.Surface.Marks[count];
        }
        private static void Open(bool preview)
        {
            int count=Count;
            Move(Anchor);
            Check(Button(ReadyPen.Down),"long press accepted");
            Pump(395);
            Check(Button(ReadyPen.Up),"long press release accepted");
            Pump(55);
            Check(Layer!=null && owner.SelectingShape && Layer.Shaping && Layer.Palette!=null && Layer.Surface.Current==null &&
                Count==count && Field("expiration")==null,"long press opens menu without adding ink");
            if(!preview) return;
            Point center=Layer.Palette.Center(FigureKind.Triangle);
            Check(Layer.Palette.Hit(center)==FigureKind.Triangle,"triangle target on radial menu");
            var screen=Layer.Surface.PointToScreen(center);
            Move(new SD.Point((int)Math.Round(screen.X),(int)Math.Round(screen.Y)));
            Click();
            Check(owner.SelectingShape && Layer.Shaping && Layer.Palette==null && Layer.Surface.Current!=null && Count==count,
                "selection starts a preview");
            var old=Layer.Surface.Current.Bounds;
            Move(new SD.Point(Anchor.X+148,Anchor.Y+81));
            Pump(60);
            Check(old!=Layer.Surface.Current.Bounds,"hover resizes the selected figure");
        }
        private static void Cancel(bool preview,bool escape,bool inject)
        {
            Mark[] before=Layer==null ? new Mark[0] : Layer.Surface.Marks.ToArray();
            bool temporary=Array.Exists(before,mark=>!mark.IsFixed);
            Open(preview);
            var active=Layer;
            var menu=active.Palette;
            var figure=active.Surface.Current;
            if(inject) {
                Check(!Button(RightDown,true) && !Button(RightUp,true),"injected right pair passes through");
                Pump(dual ? 65 : 800);
                SamePen("injected right pair");
                Check(!owner.Paused && Layer==active && active.Shaping && active.Palette==menu &&
                    active.Surface.Current==figure,"injected click leaves selection intact");
            }
            if(escape) Call("EscapeDrawing");
            else {
                Check(Button(RightDown),"right press captured");
                // Hold one cancel press past the dual pointer's 600 ms exit guard.
                Pump(dual && !owner.SwapButtons && !preview && before.Length==0 ? 740 : 55);
                SamePen("right press");
                Check(Layer==active && active.Shaping && active.Palette==menu && active.Surface.Current==figure &&
                    Count==before.Length,"right press alone does not exit, erase or cancel");
                Check(Button(RightUp),"matching right release captured");
            }
            Pump(75);
            SamePen(escape ? "Escape" : "right release");
            Check(!owner.HasInput && !owner.SelectingShape && Count==before.Length &&
                (Layer==null || (!Layer.Shaping && Layer.Palette==null && Layer.Surface.Current==null)),
                "cancel removes just the pending menu or preview");
            for(int i=0;i<before.Length;i++)
                Check(Layer.Surface.Marks[i]==before[i],"existing mark retained in order");
            Check((Field("expiration")!=null)==temporary,"only existing temporary ink re-arms expiry");
        }
        private static void SweepAndCancel()
        {
            Move(Anchor);
            Check(Button(ReadyPen.Down),"hold for slide selection");
            Pump(405);
            Check(Layer!=null && owner.HasInput && Layer.Palette!=null,"wheel opens while still held");
            var point=Layer.Surface.PointToScreen(Layer.Palette.Center(FigureKind.Triangle));
            Move(new SD.Point((int)Math.Round(point.X),(int)Math.Round(point.Y)));
            Pump(55);
            Check(Layer.Palette!=null && Layer.Surface.Current==null && Count==0,"hover does not place the shape");
            Check(Button(ReadyPen.Up),"sweep release captured");
            Pump(70);
            Check(Layer.Palette==null && Layer.Shaping && Layer.Surface.Current!=null && !owner.HasInput &&
                Count==0 && owner.SelectingShape,"first release enters preview without another press");
            Rect original=Layer.Surface.Current.Bounds;
            Move(new SD.Point(Anchor.X+119,Anchor.Y+98));
            Pump(60);
            Check(Layer.Surface.Current.Bounds!=original,"released pointer resizes preview");
            Check(Button(RightDown) && Button(RightUp),"sweep preview cancellation");
            Pump(75);
            SamePen("cancel after sweep");
            Check(Layer==null && !owner.SelectingShape,"cancel after sweep allows immediate drawing");
        }
        private static void Exercise(bool useDual,bool swap)
        {
            Call("Clear");
            dual=useDual;
            cursor=Anchor;
            var options=(InkOptions)Field("controls");
            options.HoldMs=300;
            options.SwapButtons=swap;
            if(dual) Call("BeginDualOn",Area,Anchor);
            else Call("BeginOn",Area);
            Pump(85);
            owner=Ready;
            tip=Tip;
            Check(owner!=null && (tip!=null)==dual && owner.SwapButtons==swap,"configured pen started");
            SweepAndCancel();
            Cancel(false,false,false);
            Cancel(true,false,false);
            var fixedInk=Stroke(194);
            Call("FixLast");
            var temporary=Stroke(234);
            Cancel(false,false,true);
            Cancel(true,false,true);
            Cancel(true,true,false);
            Check(fixedInk.IsFixed && !temporary.IsFixed && Count==2,"prior fixed and temporary states survive");
            var next=Stroke(273);
            Check(!next.IsFixed && Count==3,"immediate continuation uses a new stroke");
            Open(true);
            var placed=Layer.Surface.Current;
            Click();
            SamePen("placement");
            Check(!owner.SelectingShape && !Layer.Shaping && !Layer.Editing && Count==4 &&
                Layer.Surface.Marks[3]==placed && Layer.Surface.Current==null,"left click places exactly one figure");
            if(dual) {
                if(!swap) {
                    Open(true);
                    Check(Button(0x207) && Button(0x208),"clear during preview");
                    Pump(75);
                    SamePen("middle clear");
                    Check(Count==0 && !owner.SelectingShape && Layer==null,"clear resets shape input");
                }
                Check(Button(RightDown) && Button(RightUp),"ordinary dual right pair captured");
                Pump(95);
                if(swap) {
                    SamePen("swapped right click");
                    Check(Count==0,"custom right click clears after placement");
                    Check(Button(0x207) && Button(0x208),"custom middle exit captured");
                    Pump(95);
                }
                Check(Ready==null && Tip==null && tip.Handle==IntPtr.Zero,"dual exit restored after placement");
            } else {
                Check(!Button(RightDown) && !Button(RightUp),"ordinary right click passes through after placement");
                SamePen("ordinary right click");
            }
            Console.WriteLine("OK dual={0}, swap={1}",dual,swap);
        }
        [STAThread] public static int Main()
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges",false);
            app=new App { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            try {
                FollowSettings.Resume=FollowSettings.Float=true;
                FollowSettings.AutoClear=false;
                FollowSettings.ClearSeconds=3;
                Check(Field("messages")==null,"no desktop input registration");
                Call("PresenceChanged",true); Pump(50);
                Exercise(true,false); Exercise(true,true);
                Exercise(false,false); Exercise(false,true);
                Console.WriteLine("PASS {0} shape cancellation assertions.",checks);
                return 0;
            } catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { Call("Clear"); app.Shutdown(); }
        }
    }
}
