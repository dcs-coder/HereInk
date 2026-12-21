using System;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using SD=System.Drawing;

namespace HereInk
{
    internal class FollowTest
    {
        static App a;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        static void Call(string name,params object[] args){ typeof(App).GetMethod(name,flags).Invoke(a,args); }
        static object Field(string name){return typeof(App).GetField(name,flags).GetValue(a);}
        static void Assert(bool ok,string what) {
            if (!ok) throw new Exception("FAIL "+what);
            Console.WriteLine("OK "+what);
        }
        static void Pump(int ms) {
            DispatcherFrame frame=new DispatcherFrame();
            DispatcherTimer t=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(ms)};
            t.Tick+=delegate { t.Stop();frame.Continue=false; };t.Start();Dispatcher.PushFrame(frame);
        }
        static InkWindow AddMark() {
            Call("BeginOn",new SD.Rectangle(80,115,400,255));
            var layer=(InkWindow)Field("overlay");
            Pump(65);layer.BeginStroke(new Point(30,40));layer.ContinueStroke(new Point(120,42));
            return layer;
        }
        [STAThread] public static int Main(){
            a=new App {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try {
                FollowSettings.AutoClear=true; // test the optional legacy audio path
                Call("PresenceChanged",true); Pump(85);
                var p=(FloatingPen)Field("pen");
                var b=(Button)((FrameworkElement)p.Content).FindName("Erase");
                Assert(p.IsVisible && !b.IsVisible && !p.IsActive,"idle floating pen is visible and does not steal focus");
                double compact=p.ActualWidth;
                var layer=AddMark();
                Assert(!p.IsVisible,"floating pen moves out of the way during a stroke");
                long now=ReplyGate.Now+20;
                for(int i=0;i<22;i++) Call("AudioSample",now+80*i,i<6?0f:.08f);
                Assert(layer.IsVisible && layer.Editing && layer.Surface.Current!=null,"a response during the stroke does not interrupt it");
                layer.EndStroke(new Point(143,42),false); Pump(65);
                Assert(p.IsVisible&&b.IsVisible && p.ActualWidth>compact && AutomationProperties.GetName(b)=="清除笔迹","visible, accessible clear button after release");
                var followPen=(ReadyPen)Field("readyPen");
                if(followPen!=null) { followPen.Route(ReadyPen.Move,new SD.Point(95,120),false); Pump(35); }
                Call("AudioSample",now+1900,0f); Pump(65);
                Assert(Field("overlay")==null && !b.IsVisible && p.IsVisible,"delayed voice response clears only temporary ink");
                layer=AddMark();
                layer.EndStroke(new Point(137,47),false); Pump(60);
                now=ReplyGate.Now+20;
                for(int i=0;i<20;i++)Call("AudioSample",now+80*i,-1f);
                Assert(layer.IsVisible&&b.IsVisible,"no reading keeps ink");
                b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(55);
                Assert(Field("overlay")==null && !b.IsVisible && p.IsVisible,"clear button clears the current overlay");
                Call("PresenceChanged",false);Pump(30);
                Assert(!p.IsVisible,"hide on Skydive exit");
                Call("PresenceChanged",true);Pump(30);
                Console.WriteLine("Width initial={0:F3} current={1:F3} visibility={2} erase={3}",compact,p.ActualWidth,p.IsVisible,b.IsVisible);
                Assert(p.IsVisible && !b.IsVisible && Math.Abs(p.ActualWidth-compact)<1 && p==Field("pen"),"reopen without duplicate or stale erase action");
                Call("PresenceChanged",false);
                int session=System.Diagnostics.Process.GetCurrentProcess().SessionId;
                bool running=SkydiveWatch.TargetPids(session).Length>0;
                Call("StartFollowing"); Pump(800);
                Console.WriteLine("Observed actual Skydive process: "+running);
                Assert(p.IsVisible==running,"watcher matches actual process state on this desktop");
                Console.WriteLine("Follow integration passed"); return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
            finally{Call("Clear");a.Shutdown();}
        }
    }
}
