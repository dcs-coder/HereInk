// Use the same state-change callbacks as the watcher without opening a microphone.
// No App.Setup, keyboard registration, cursor movement or desktop input subscription.
using System;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using SD=System.Drawing;

namespace HereInk
{
    internal static class MicModeTest
    {
        static App app;
        static int checks;
        const BindingFlags Flags=BindingFlags.NonPublic|BindingFlags.Instance;
        static object Field(string name) { return typeof(App).GetField(name,Flags).GetValue(app); }
        static void Call(string name,params object[] args) { typeof(App).GetMethod(name,Flags).Invoke(app,args); }
        static ReadyPen Pen { get { return (ReadyPen)Field("readyPen"); } }
        static InkWindow Layer { get { return (InkWindow)Field("overlay"); } }
        static bool Dual { get { return Pen!=null && Pen.IsVirtual; } }
        static void Check(bool condition,string label) {
            if(!condition) throw new Exception("FAIL "+label);
            checks++; Console.WriteLine("OK "+label);
        }
        static void Pump(int ms) {
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.Background,app.Dispatcher){Interval=TimeSpan.FromMilliseconds(ms)};
            timer.Tick+=delegate {timer.Stop(); frame.Continue=false;};
            timer.Start(); Dispatcher.PushFrame(frame);
        }
        static void Mic(bool live) { Call("MicrophoneChanged",live); Pump(65); }
        static void Tap() {
            Pen.RouteVirtual(ReadyPen.Down,SD.Point.Empty,SD.Point.Empty,false);
            Pen.RouteVirtual(ReadyPen.Up,SD.Point.Empty,SD.Point.Empty,false);
        }
        static void Run() {
            FollowSettings.AutoClear=false; FollowSettings.Float=FollowSettings.Resume=FollowSettings.MicDual=true;
            var area=new SD.Rectangle(25,70,600,450);
            var start=new SD.Point(107,132);
            Call("PresenceChanged",true);
            Check(Pen==null,"process presence alone does not enter dual");
            Mic(true);
            Check(Dual && (bool)Field("autoDual"),"confirmed active capture enters dual by default");
            Call("EndDual"); Pump(100);
            Mic(true); Call("RefreshPen");
            Check(Pen==null,"explicit exit lasts for this session");
            Call("Toggle"); Pump(55);
            Check(Dual,"regular pen button redirects to dual during voice");
            Mic(false);
            Check(Pen==null,"microphone stop releases auto-started dual");
            Call("BeginDualOn",area,start);
            var user=Pen;
            Mic(true); Mic(false);
            Check(user==Pen && Dual,"mic changes preserve manual dual");
            Call("EndDual");
            FollowSettings.MicDual=false;
            Mic(true);
            Check(Pen==null,"preference off leaves mouse alone");
            FollowSettings.MicDual=true; Call("ApplyMicPreference"); Pump(65);
            Check(Dual,"opting in while active takes effect");
            Tap(); Tap(); Pump(160);
            Check(Layer!=null && Layer.VirtualText && Pen.EditingNote,"auto-started dual uses the virtual editor");
            Layer.Editor.Text="放置后再退出";
            Mic(false); Pump(190);
            Check(Dual && Layer.Editor.Text=="放置后再退出","voice stop waits for typing");
            Tap(); Pump(300);
            Check(Pen==null && Layer!=null && Layer.Surface.Marks.Count==1 && Layer.Surface.Marks[0].IsLabel,
                "deferred stop preserves the committed label and returns mouse");
            Call("Clear");
            Call("BeginOn",area); Pump(80);
            var normal=Pen;
            normal.Route(ReadyPen.Down,start,false);
            normal.Route(ReadyPen.Move,new SD.Point(158,148),false);
            Pump(40); Mic(true); Pump(190);
            Check(Pen==normal && Layer.Surface.Current!=null,"no switch mid-drag");
            normal.Route(ReadyPen.Up,new SD.Point(178,164),false);
            Pump(280);
            Check(Dual,"resume switch after matching release");
            Call("PresenceChanged",false); Pump(100);
            Check(Pen==null && !(bool)Field("micActive"),"process loss releases automatic mode");
            Call("BeginOn",area); Pump(80);
            Check(Pen!=null && !Dual,"manual ordinary mode also available without Skydive");
            var ordinary=Pen;
            ordinary.Route(ReadyPen.Down,start,false); ordinary.Route(ReadyPen.Up,new SD.Point(153,145),false);
            Pump(80);
            Check(Pen==ordinary && Layer.Surface.Marks.Count==1,"standalone ordinary mode remains ready");
            ordinary.Route(0x207,start,false); ordinary.Route(0x208,start,false); Pump(70);
            Check(Layer==null && Pen==ordinary,"middle erases and keeps standalone pen");
            Call("EscapeDrawing");
            Check(Pen==null && !ordinary.Route(0x207,start,false),"exit restores middle button");
        }
        [STAThread] public static int Main() {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges",false);
            app=new App{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try { Run(); Console.WriteLine("PASS "+checks+" mic mode and standalone checks."); return 0; }
            catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { Call("Clear"); app.Shutdown(); }
        }
    }
}
