// Regression tests for shared pointer ownership. This only feeds local
// coordinates through the same classification path used by the mouse hook.
// No desktop events are installed, generated, redirected or replayed.
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Interop;
using SD=System.Drawing;

namespace HereInk
{
    internal static class PointerTest
    {
        private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        private static App app;
        private static int checks;
        private static readonly SD.Rectangle Area=new SD.Rectangle(30,55,740,412);
        private static readonly SD.Point A=new SD.Point(78,99), B=new SD.Point(150,110), C=new SD.Point(277,133);
        private static object Field(string name){return typeof(App).GetField(name,Private).GetValue(app);}
        private static void Call(string name,params object[] args){typeof(App).GetMethod(name,Private).Invoke(app,args);}
        private static ReadyPen Pen {get{return Field("readyPen") as ReadyPen;}}
        private static InkWindow Layer {get{return Field("overlay") as InkWindow;}}
        private static FloatingPen Float {get{return Field("pen") as FloatingPen;}}
        private static string Caption {get{return ((TextBlock)((FrameworkElement)Float.Content).FindName("TitleText")).Text;}}
        private static bool ClickThrough {get{return (Native.GetWindowLong(new WindowInteropHelper(Float).Handle,Native.ExStyle)&Native.Through)!=0;}}
        private static void Pump(int ms) {
            var f=new DispatcherFrame();
            var t=new DispatcherTimer(DispatcherPriority.Background,app.Dispatcher) { Interval=TimeSpan.FromMilliseconds(ms) };
            t.Tick+=delegate { t.Stop();f.Continue=false; };t.Start();Dispatcher.PushFrame(f);
        }
        private static void Assert(bool ok,string label) {
            if(!ok) throw new InvalidOperationException("FAIL "+label);
            Console.WriteLine("OK "+label);checks++;
        }
        private static void Mark()
        {
            Assert(Pen.Route(ReadyPen.Down,A,false),"physical down accepted");
            Pen.Route(ReadyPen.Move,B,false);
            Assert(Pen.Route(ReadyPen.Up,C,false),"physical up paired");
            Pump(65);
        }
        private static void Exercise()
        {
            FollowSettings.Resume=FollowSettings.Float=true;
            FollowSettings.ClearSeconds=3;
            FollowSettings.AutoClear=false;
            Call("PresenceChanged",true);Call("BeginOn",Area);Pump(90);
            var tool=(Button)Layer.Bar.FindName("Arrow");
            Point location=tool.PointToScreen(new Point(tool.ActualWidth/2,tool.ActualHeight/2));
            var buttonPoint=new SD.Point((int)location.X,(int)location.Y);
            Assert(!Pen.Route(ReadyPen.Down,buttonPoint,false) && !Pen.HasInput,"real toolbar buttons excluded without accessing WPF on the mouse thread");
            Layer.SelectText(); Pump(55);
            Assert(Pen==null && Layer.TextMode && Layer.Surface.Drawing,"explicit text mode restores local editing");
            Layer.SetTool(InkTool.Pen); Pump(55);
            Assert(Pen!=null && Layer.RoutedStroke && !Layer.Surface.Drawing,"switching back from text uses protected drawing");
            Mark();
            InkWindow group=Layer;
            Mark first=group.Surface.Marks[0];
            var r=Pen;
            Assert(r.Route(ReadyPen.Down,A,false),"begin second stroke");
            r.Route(ReadyPen.Move,B,false);Pump(45);
            Assert(group.Surface.Current!=null && r.HasInput,"physical drag is active");
            Assert(!r.Route(ReadyPen.Move,new SD.Point(720,400),true) &&
                   !r.Route(ReadyPen.Down,C,true) && !r.Route(ReadyPen.Up,C,true),
                   "foreign move and click are forwarded without consuming either edge");
            Assert(!r.Route(ReadyPen.Move,C,false) && r.Route(ReadyPen.Up,C,false),
                   "release of interrupted drag cannot finish a phantom stroke");
            Pump(65);
            Assert(!r.HasInput && r.Paused && Pen==r && group==Layer && !group.Editing &&
                   group.Surface.Current==null && group.Surface.Marks.Count==1 && group.Surface.Marks[0]==first,
                   "only the interrupted stroke is discarded, earlier mark unchanged");
            Assert(Caption.Contains("暂停") && ClickThrough && !Float.IsHitTestVisible,
                   "pause banner is passive and click-through");
            Assert(r.Route(ReadyPen.Down,A,false) && !r.HasInput,"physical attempt during pause cannot click underlying content");
            Pump(390);
            Assert(!r.Route(ReadyPen.Move,C,true),"a new injected movement extends the quiet period");
            Pump(395);
            Assert(r.Paused && r.Route(ReadyPen.Up,B,false) && !r.HasInput,"wait for last foreign action, then pair the suppressed up");
            Pump(455);
            Assert(!r.Paused && !ClickThrough && Caption=="可直接续画" && Float.IsHitTestVisible,
                   "quiet period restores the floating pen and readiness");
            Mark();
            Assert(Pen==r && Layer==group && group.Surface.Marks.Count==2 && !r.HasInput,"next real stroke appends and restarts timer");
            r.Route(ReadyPen.Down,A,false); r.Route(ReadyPen.Move,C,false); Pump(55);
            Assert(r.Route(ReadyPen.Down,B,false) && r.Route(ReadyPen.Up,C,false),"fresh down recovers from lost physical up");
            Pump(95);
            Assert(!r.HasInput && group.Surface.Marks.Count==3 && !group.Editing && Field("expiration")!=null,
                   "no stuck drag or orphan timer after missing release");
            Call("UserErase"); Pump(50);
            Assert(Pen==r && Layer==null,"manual reset preserves input subscription");
            Assert(!r.Route(ReadyPen.Down,C,true),"foreign button down passes through on empty screen");Pump(820);
            Assert(r.Paused && r.Route(ReadyPen.Down,A,false) && r.Route(ReadyPen.Up,A,false) && Layer==null,
                   "a held foreign button stays protected beyond 700 ms");
            Assert(!r.Route(ReadyPen.Up,C,true),"foreign release passes through");
            Pump(820);
            Assert(!r.Paused && !r.HasInput && Layer==null,"foreign gesture creates no ink");
            r.Route(ReadyPen.Down,A,false); r.Route(ReadyPen.Move,B,false);
            r.Route(ReadyPen.Move,new SD.Point(2200,275),false); r.Route(ReadyPen.Up,C,false);
            Pump(85);
            Assert(r.Paused && !r.HasInput && Layer==null,"large unflagged warp cannot join two distant paths");
            Pump(780);Mark();
            Assert(Layer.Surface.Marks.Count==1 && Pen==r,"fresh group after pointer contention");
            Call("Clear");
            Assert(!r.Route(ReadyPen.Down,A,false) && !r.HasInput && !r.Paused,"exit releases routing and all guards");
            Call("BeginOn",Area);Pump(60);
            var before=Pen;
            Assert(!before.Route(ReadyPen.Down,A,true),"injected click before the first stroke passes through");
            Pump(80);
            Assert(before.Paused && Layer==null && ClickThrough && Caption.Contains("暂停"),"drop idle toolbar instead of intercepting a click");
            Pump(3100);
            Assert(!before.Paused && Pen==before && Layer==null,"missing injected up has a bounded recovery");
            Mark();
            Assert(Layer!=null && Layer.Surface.Marks.Count==1,"recovered pen immediately usable");
        }
        [STAThread] public static int Main()
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges",false);
            app=new App {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try { Exercise();Console.WriteLine("PASS {0} pointer arbitration assertions.",checks);return 0; }
            catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
            finally {Call("Clear");app.Shutdown();}
        }
    }
}
