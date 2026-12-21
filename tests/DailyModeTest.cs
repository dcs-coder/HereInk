using System;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using SD=System.Drawing;

namespace HereInk
{
    internal static class DailyModeTest
    {
        const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
        static App app;
        static int checks;
        static long time;
        static object Field(string key) { return typeof(App).GetField(key,Private).GetValue(app); }
        static void Call(string key,params object[] args) { typeof(App).GetMethod(key,Private).Invoke(app,args); }
        static ReadyPen Pen { get { return (ReadyPen)Field("readyPen"); } }
        static InkWindow Layer { get { return (InkWindow)Field("overlay"); } }
        static void Check(bool ok,string label) {
            if(!ok) throw new Exception("FAIL "+label);
            checks++;
            Console.WriteLine("OK "+label);
        }
        static void Pump(int ms) {
            var frame=new DispatcherFrame();
            var tick=new DispatcherTimer(DispatcherPriority.Background,app.Dispatcher){ Interval=TimeSpan.FromMilliseconds(ms) };
            tick.Tick+=delegate { tick.Stop(); frame.Continue=false; };
            tick.Start(); Dispatcher.PushFrame(frame);
        }
        static void Key(long offset,bool held,bool blocked=false,uint stamp=650) {
            Call("HandleDailyKey",time+offset,held,blocked,stamp);
        }
        static void Hold() {
            Key(0,true); Key(600,true); Key(2000,true); Key(2010,false);
            time+=2050;
            Pump(70);
        }
        static void Exercise() {
            var parameters=new System.Windows.Interop.HwndSourceParameters("HereInk gesture test")
                { ParentWindow=new IntPtr(-3), WindowStyle=0, Width=0, Height=0 };
            using(var target=new System.Windows.Interop.HwndSource(parameters)) {
                var window=typeof(App).GetField("messages",Private);
                window.SetValue(app,target);
                var register=typeof(App).GetMethod("GuardRegistration",Private);
                try {
                    Check((bool)register.Invoke(app,new object[]{true}),"Windows accepts the temporary shortcut guard");
                    Check((bool)register.Invoke(app,new object[]{false}),"Windows releases the temporary shortcut guard");
                } finally { window.SetValue(app,null); }
            }
            var ctrl=new ControlHold();
            Check(!App.IsChord(0,0,0) && !App.IsChord(1,0,0x11) && !App.IsChord(1,0,0xa2) &&
                  !App.IsChord(1,0,0xa3),"movement and left/right Ctrl repeats do not cancel the hold");
            Check(App.IsChord(1,0,0x43) && App.IsChord(1,0,0x56) && App.IsChord(0,0x400,0) &&
                  App.IsChord(0,1,0) && App.IsChord(0,0x800,0),"copy, paste, wheel and click still cancel the hold");
            Check(!ctrl.Sample(100,600,true,false,1) && !ctrl.Sample(699,600,true,false,1) &&
                  ctrl.Sample(700,600,true,false,1),"hold reaches threshold once");
            Check(!ctrl.Sample(5000,600,true,false,1) && !ctrl.Sample(5100,600,false,false,1),
                "repeat and up do not retrigger");
            Check(!ctrl.Sample(5200,600,true,false,2) && !ctrl.Sample(5250,600,true,false,3) &&
                  !ctrl.Sample(7200,600,true,false,3),"typing or scrolling invalidates the entire hold");
            ctrl.Sample(7300,600,false,false,3);
            Check(!ctrl.Sample(7400,300,true,true,4) && !ctrl.Sample(8500,300,true,false,4),
                "combination cannot become a hold until Ctrl released");
            ctrl.Sample(8550,300,false,false,4);
            Check(!ctrl.Sample(8600,0,true,false,5) && !ctrl.Sample(12600,0,true,false,5),"disabled");
            ctrl.Sample(12700,0,false,false,5);
            Check(!ctrl.Sample(12800,1200,true,false,6) && !ctrl.Sample(13999,1200,true,false,6) &&
                ctrl.Sample(14000,1200,true,false,6),"custom interval");

            FollowSettings.Resume=FollowSettings.Float=true;
            FollowSettings.ClearSeconds=1;
            Check(!FollowSettings.PassControls && Pen==null && Layer==null,"normal startup has no mouse hook or canvas");
            Key(0,true); Key(520,false); Key(550,true); Key(620,true,true); Key(1980,true); Key(2020,false);
            time+=2100;
            Check(Pen==null,"short press and shortcut leave normal clicks alone");
            Hold();
            var first=Pen;
            Check(Pen!=null && !Pen.IsVirtual && Pen.Controls==null && Layer.Editing,"standalone drawing stays active after release");
            var bounds=Layer.BoundsPx;
            var pt=new SD.Point(bounds.Left+bounds.Width/3,bounds.Top+bounds.Height/2);
            var end=new SD.Point(pt.X+36,pt.Y+10);
            Check(first.Route(ReadyPen.Down,pt,false) && first.Route(ReadyPen.Up,end,false),"drawing receives physical clicks");
            Pump(95);
            Check(Layer!=null && Field("expiration")!=null,"independent timer without Skydive");
            Pump(1100);
            Check(Layer==null && Pen==first,"temporary marks clear without leaving drawing");
            Hold();
            Check(Pen==null && Layer==null && !first.Route(ReadyPen.Down,pt,false) &&
                !first.Route(ReadyPen.Up,pt,false) && !first.Route(0x207,pt,false),"toggle after timeout restores left and middle clicks");
            Call("PresenceChanged",true);
            Check(Pen==null,"Skydive presence alone does not capture input");
            Hold(); Pump(50);
            var current=Pen;
            Call("PresenceChanged",false);
            Check(current!=null && current==Pen,"daily session persists if Skydive closes");
            current.Route(ReadyPen.Down,pt,false); current.Route(ReadyPen.Up,end,false); Pump(90);
            Call("FixLast"); Hold();
            Check(Pen==null && Layer!=null && Layer.Surface.Marks.Count==1 && Layer.Surface.Marks[0].IsFixed &&
                 !Layer.IsHitTestVisible && (Native.GetWindowLong(Layer.Hwnd,Native.ExStyle)&Native.Through)!=0,
                 "fixed annotations remain transparent in normal mouse mode");
            Call("RefreshPen"); Call("PresenceChanged",true);
            Check(Pen==null,"floating controls cannot re-arm a released pen");
            Hold();
            Check(Pen!=null && Layer.Surface.Marks.Count==1 && Layer.Surface.Marks[0].IsFixed,
                "returning to the same screen keeps fixed ink");
            Pen.Route(0x207,pt,false); Pen.Route(0x208,pt,false); Pump(85);
            Check(Layer==null && Pen!=null,"middle clears and retains daily mode");
            Pen.Route(ReadyPen.Down,pt,false); Pen.Route(ReadyPen.Up,pt,false);
            Pen.Route(ReadyPen.Down,pt,false); Pen.Route(ReadyPen.Up,pt,false);
            Pump(135);
            Check(Layer!=null && Layer.Editor!=null && Pen.EditingNote,"double click opens a note");
            var editor=Layer.Editor;
            Hold();
            Check(Layer.Editor==editor && Pen.EditingNote,"typing is isolated from the Ctrl toggle");
            Pen.Route(0x204,pt,false); Pen.Route(0x205,pt,false); Pump(80);
            Call("Toggle"); Pump(60);
            Check(Pen==null && Layer==null,"combination shortcut can leave a continuous session");
            Call("BeginDualOn",bounds,pt);
            var dual=Pen;
            Hold();
            Check(Pen==dual && dual.IsVirtual,"manual dual session ignores the Ctrl hold");
            Call("EndDual"); Call("MicrophoneChanged",true);
            Hold();
            Check(Pen!=null && Pen.IsVirtual && (bool)Field("autoDual"),"automatic dual session ignores the Ctrl hold");
            Call("EndDual"); Hold();
            Check(Pen==null,"explicit exit during a call is respected");
            Call("MicrophoneChanged",false);
            Hold(); Call("Toggle"); Pump(50);
            Check(Pen==null && Layer==null,"empty daily canvas exits cleanly");
        }
        [STAThread] public static int Main() {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges",false);
            app=new App{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try { Exercise(); Console.WriteLine("PASS "+checks+" daily mode checks."); return 0; }
            catch(Exception e) { Console.Error.WriteLine(e); return 1; }
            finally { Call("Clear"); app.Shutdown(); }
        }
    }
}
