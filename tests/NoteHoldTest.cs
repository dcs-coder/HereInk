// Local WPF integration. Input is delivered directly to the pen queue and
// the app's hotkey callback. No Setup, native hooks or system input.
using System;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SD=System.Drawing;

namespace HereInk
{
    internal static class NoteHoldTest
    {
        private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        private static readonly SD.Rectangle Area=new SD.Rectangle(55,73,760,445);
        private static readonly SD.Point Origin=new SD.Point(265,215);
        private static readonly SD.Point SystemPoint=new SD.Point(657,425);
        private static readonly Color Yellow=Color.FromRgb(255,221,0);
        private static App app;
        private static ReadyPen pen;
        private static VirtualTip tip;
        private static SD.Point point;
        private static bool dual;
        private static int checks;
        private static object Field(string name) { return typeof(App).GetField(name,Private).GetValue(app); }
        private static void Call(string name,params object[] args)
        {
            typeof(App).GetMethod(name,Private).Invoke(app,args);
        }
        private static InkWindow Layer { get { return (InkWindow)Field("overlay"); } }
        private static int Count { get { return Layer==null ? 0 : Layer.Surface.Marks.Count; } }
        private static void Check(bool ok,string message)
        {
            if(!ok) throw new InvalidOperationException("FAIL "+message);
            ++checks;
        }
        private static void Pump(int ms)
        {
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.Background,app.Dispatcher);
            timer.Interval=TimeSpan.FromMilliseconds(ms);
            timer.Tick+=delegate { timer.Stop(); frame.Continue=false; };
            timer.Start(); Dispatcher.PushFrame(frame);
        }
        private static void WaitFor(Func<bool> condition,string message,int timeout=1600)
        {
            long end=ReplyGate.Now+timeout;
            do {
                Pump(20);
                if(condition()) return;
            } while(ReplyGate.Now<end);
            throw new TimeoutException(message);
        }
        private static void SamePen(string stage)
        {
            Check(pen!=null && ReferenceEquals(pen,Field("readyPen")) && pen.IsVirtual==dual && !pen.Paused &&
                ReferenceEquals(tip,Field("tip")) && (dual ? tip!=null && tip.Handle!=IntPtr.Zero : tip==null),
                stage+" keeps the original input route and pointer");
        }
        private static void Move(SD.Point to)
        {
            if(dual) {
                var from=pen.VirtualPoint;
                var proposed=new SD.Point(SystemPoint.X+to.X-from.X,SystemPoint.Y+to.Y-from.Y);
                Check(pen.RouteVirtual(ReadyPen.Move,proposed,SystemPoint,false),"virtual motion accepted");
            } else pen.Route(ReadyPen.Move,to,false);
            point=to;
        }
        private static void Button(int kind)
        {
            bool accepted=dual ? pen.RouteVirtual(kind,SystemPoint,SystemPoint,false) : pen.Route(kind,point,false);
            Check(accepted,"physical button edge paired "+kind);
        }
        private static void Click() { Button(ReadyPen.Down); Button(ReadyPen.Up); }
        private static Point Draft(SD.Point location,string text)
        {
            int before=Count;
            Move(location);
            Click(); Click();
            WaitFor(()=>Layer!=null && Layer.Editing && Layer.TextMode && Layer.Editor!=null,
                "double-click did not open the editor");
            SamePen("double-click");
            Check(Count==before && Layer.Surface.Current==null && Field("expiration")==null,
                "no click ring remains and existing annotations are protected");
            var anchor=Layer.Surface.PointFromScreen(new Point(location.X,location.Y));
            Layer.Editor.Text=text;
            return anchor;
        }
        private static void Returned(int expected)
        {
            WaitFor(()=>Count==expected && !pen.HasInput &&
                (Layer==null || (!Layer.Editing && !Layer.TextMode && Layer.Editor==null &&
                 Layer.Surface.Current==null && !Layer.Shaping)), "drawing mode did not resume");
            SamePen("editor completion");
        }
        private static bool FixedLabel(Mark item)
        {
            return item.IsLabel && item.IsFixed && item.StrokeColor==Yellow;
        }
        private static void FixShortcut(Mark item)
        {
            Check(Layer.Options.Keys[3]=="Ctrl+Alt+P","default fixed-mark binding");
            // WM_HOTKEY, id 15, VK_P and MOD_CONTROL | MOD_ALT.
            object[] args={IntPtr.Zero,0x312,new IntPtr(15),new IntPtr((0x50<<16)|3),false};
            Call("Hotkey",args);
            Check((bool)args[4],"fix command handled");
            WaitFor(()=>FixedLabel(item),"FixLast did not fix a placed label");
            Check(Count==1 && Layer.Surface.Marks[0]==item && Field("expiration")==null,
                "shortcut recolors the same label and disarms its timeout");
        }
        private static void Exercise(bool useDual)
        {
            Call("Clear");
            dual=useDual;
            var options=(InkOptions)Field("controls");
            options.FixMs=dual ? 750 : 1050;
            FollowSettings.ClearSeconds=3;
            if(dual) Call("BeginDualOn",Area,Origin);
            else Call("BeginOn",Area);
            Pump(75);
            pen=(ReadyPen)Field("readyPen");
            tip=(VirtualTip)Field("tip");
            SamePen("start");

            Point anchor=Draft(Origin,"短按放置");
            Button(ReadyPen.Down); Pump(50);
            Check(Count==0 && Layer.Editor!=null,"a short press waits for release");
            Button(ReadyPen.Up);
            Returned(1);
            var first=Layer.Surface.Marks[0];
            Check(first.IsLabel && !first.IsFixed && first.Bounds.Contains(anchor) && Field("expiration")!=null,
                "release places one temporary label at the double-click location");
            Pump(options.FixMs+120);
            Check(!first.IsFixed && Count==1,"waiting after release never fixes a label");
            FixShortcut(first);

            anchor=Draft(new SD.Point(412,282),"保持固定\r\n第二行");
            int threshold=Layer.Options.FixMs;
            long pressed=ReplyGate.Now;
            Button(ReadyPen.Down);
            WaitFor(()=>Count==2 && FixedLabel(Layer.Surface.Marks[1]),
                "held left button did not produce yellow text before release",threshold+700);
            long elapsed=ReplyGate.Now-pressed;
            var held=Layer.Surface.Marks[1];
            Check(elapsed>=threshold-25 && Layer.IsVisible && Layer.Surface.IsVisible &&
                held.Bounds.Contains(anchor) && Layer.Surface.Marks[0]==first && !Layer.Shaping,
                "visible yellow label respects the configured dwell and anchor while still held");
            SamePen("held label");
            Button(ReadyPen.Up);
            Returned(2);
            Check(Layer.Surface.Marks[1]==held && FixedLabel(held) && Field("expiration")==null,
                "release keeps the fixed label without a second label or dot");

            Draft(new SD.Point(355,335),"取消这条草稿");
            Button(0x204); Button(0x205);
            Returned(2);
            Check(Layer.Surface.Marks[0]==first && Layer.Surface.Marks[1]==held && FixedLabel(first) &&
                FixedLabel(held),"right click cancels only the active draft");
            Button(0x207); Button(0x208);
            WaitFor(()=>Layer==null && !pen.HasInput,"middle click did not clear both fixed labels");
            SamePen("middle click");
            Move(Origin); Button(ReadyPen.Down);
            Move(new SD.Point(378,236)); Button(ReadyPen.Up);
            Returned(1);
            Check(!Layer.Surface.Marks[0].IsLabel && !Layer.Surface.Marks[0].IsFixed,
                "first drag after clearing draws fresh ink");
            options.FixMs=0;
            Draft(Origin,"关闭固定手势");
            Button(ReadyPen.Down); Pump(1100);
            Check(Count==1 && Layer.Editor!=null,"disabled hold cannot fix or submit a draft");
            Button(ReadyPen.Up); Returned(2);
            Check(Layer.Surface.Marks[1].IsLabel && !Layer.Surface.Marks[1].IsFixed,"disabled hold still allows placement");
            options.FixMs=500;
            Draft(new SD.Point(346,233),"取消未完成的长按");
            Button(ReadyPen.Down); Pump(50); Button(0x207); Button(0x208);
            Returned(0);
            Button(ReadyPen.Up); Pump(600);
            SamePen("clear during an unfinished hold");
            Check(Layer==null && !pen.HasInput,"middle clears a draft without leaving a timer or orphan release");
            Console.WriteLine("OK dual={0}, configured={1} ms, observed={2} ms",dual,threshold,elapsed);
        }
        [STAThread] public static int Main()
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges",false);
            app=new App { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            try {
                FollowSettings.Resume=FollowSettings.Float=true;
                FollowSettings.AutoClear=false;
                Check(Field("messages")==null,"no desktop registration");
                Call("PresenceChanged",true); Pump(50);
                Exercise(false);
                Exercise(true);
                Console.WriteLine("PASS {0} note hold assertions.",checks);
                return 0;
            } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
            finally { Call("Clear"); app.Shutdown(); }
        }
    }
}
