// In-process WPF regression. No Setup, desktop hooks or injected system events.
using System;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Input;
using SD=System.Drawing;

namespace HereInk
{
    internal static class ButtonMapTest
    {
        private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        private const int Right=0x204, Middle=0x207;
        private static readonly SD.Rectangle Area=new SD.Rectangle(55,73,760,445);
        private static readonly SD.Point Origin=new SD.Point(265,215);
        private static readonly SD.Point SystemPoint=new SD.Point(657,425);
        private static App app;
        private static ReadyPen pen;
        private static VirtualTip tip;
        private static SD.Point cursor;
        private static bool dual, swapped;
        private static int checks;

        private static object Field(string name) { return typeof(App).GetField(name,Private).GetValue(app); }
        private static void Call(string name,params object[] args) { typeof(App).GetMethod(name,Private).Invoke(app,args); }
        private static InkWindow Layer { get { return (InkWindow)Field("overlay"); } }
        private static int Count { get { return Layer==null ? 0 : Layer.Surface.Marks.Count; } }
        private static void Check(bool ok,string message)
        {
            if(!ok) throw new InvalidOperationException("FAIL dual="+dual+" swap="+swapped+" "+message);
            ++checks;
        }
        private static void Pump(int ms)
        {
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.Background,app.Dispatcher);
            timer.Interval=TimeSpan.FromMilliseconds(ms);
            timer.Tick+=delegate { timer.Stop(); frame.Continue=false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        private static void Active(string stage)
        {
            Check(pen!=null && Field("readyPen")==pen && pen.IsVirtual==dual && pen.SwapButtons==swapped &&
                !pen.Paused && Field("tip")==tip && (dual ? tip!=null && tip.Handle!=IntPtr.Zero : tip==null),
                stage+" retains the active pen and configured buttons");
        }
        private static void Drawing(int expected,string stage)
        {
            Pump(45);
            Active(stage);
            Check(Count==expected && !pen.HasInput && !pen.EditingNote &&
                (Layer==null || (!Layer.Editing && !Layer.TextMode && Layer.Editor==null && Layer.Surface.Current==null)),
                stage+" returns to drawing with "+expected+" marks");
        }
        private static void Move(SD.Point to)
        {
            if(dual) {
                var from=pen.VirtualPoint;
                var next=new SD.Point(SystemPoint.X+to.X-from.X,SystemPoint.Y+to.Y-from.Y);
                Check(pen.RouteVirtual(ReadyPen.Move,next,SystemPoint,false),"virtual movement accepted");
            } else pen.Route(ReadyPen.Move,to,false);
            cursor=to;
        }
        private static bool Route(int kind)
        {
            return dual ? pen.RouteVirtual(kind,SystemPoint,SystemPoint,false) : pen.Route(kind,cursor,false);
        }
        private static void ClickLeft()
        {
            Check(Route(ReadyPen.Down) && Route(ReadyPen.Up),"left click captured");
        }
        private static void ClickCommand(int down,string stage)
        {
            Check(Route(down),stage+" down captured");
            // Let the UI process Down before testing that the same pen owns Up.
            Pump(25);
            Active(stage+" down");
            Check(Route(down+1),stage+" up captured");
        }
        private static Mark Stroke()
        {
            int before=Count;
            Move(Origin);
            Check(Route(ReadyPen.Down),"stroke press");
            Move(new SD.Point(383,248));
            Check(Route(ReadyPen.Up),"stroke release");
            Drawing(before+1,"stroke");
            var mark=Layer.Surface.Marks[before];
            Check(!mark.IsLabel && !mark.IsFixed,"fresh ink");
            return mark;
        }
        private static void Draft(int y)
        {
            int before=Count;
            Move(new SD.Point(345,y));
            ClickLeft(); ClickLeft();
            Pump(55);
            Active("double click");
            Check(Layer!=null && Layer.Editing && Layer.TextMode && Layer.Editor!=null &&
                pen.EditingNote && Count==before,"double click opens a draft without a residual dot");
            Layer.Editor.Text="note "+y;
        }
        private static void PassThrough(string stage)
        {
            foreach(int button in new int[] { Right, Middle }) {
                Check(!Route(button),stage+" down passes through");
                Check(!Route(button+1),stage+" up passes through");
            }
        }
        private static void Exercise(bool useDual,bool swap)
        {
            Call("Clear");
            dual=useDual;
            swapped=swap;
            cursor=Origin;
            ((InkOptions)Field("controls")).SwapButtons=swap;
            if(dual) Call("BeginDualOn",Area,Origin);
            else Call("BeginOn",Area);
            Pump(70);
            pen=(ReadyPen)Field("readyPen");
            tip=(VirtualTip)Field("tip");
            Active("start");

            var first=Stroke();
            if(!dual) {
                Move(new SD.Point(Area.Right+100,Origin.Y));
                PassThrough("other screen");
                Drawing(1,"other screen");
                Check(Layer.Surface.Marks[0]==first,"off-screen click preserves ink");
            }
            // Draft commands stay physical even when drawing commands are swapped.
            Draft(310);
            ClickCommand(Right,"cancel draft");
            Drawing(1,"cancel draft");
            Check(Layer.Surface.Marks[0]==first,"cancel keeps original ink");
            Draft(325);
            ClickCommand(Middle,"clear while typing");
            Drawing(0,"clear while typing");
            Check(Layer==null,"draft and previous ink both removed");

            Stroke();
            Draft(295);
            ClickLeft();
            Drawing(2,"place label");
            var label=Layer.Surface.Marks[1];
            Check(label.IsLabel && !label.IsFixed,"temporary label placed");
            Call("FixLast");
            Check(label.IsFixed,"placed text fixed");
            Draft(363);
            ClickLeft();
            Drawing(3,"place second label");
            Check(Layer.Surface.Marks[1]==label && label.IsFixed && Layer.Surface.Marks[2].IsLabel &&
                !Layer.Surface.Marks[2].IsFixed,"fixed and temporary labels coexist with ink");
            ClickCommand(swap ? Right : Middle,"configured clear");
            Drawing(0,"configured clear");
            Check(Layer==null,"all placed marks removed");
            Stroke();
            ClickCommand(swap ? Middle : Right,"configured exit");
            Pump(65);
            Check(Field("readyPen")==null && Field("tip")==null && (tip==null || tip.Handle==IntPtr.Zero),
                "exit releases drawing and the virtual pointer");
            PassThrough("after exit");
            Console.WriteLine("OK dual={0}, swap={1}",dual,swapped);
        }
        private static void LocalClick(UIElement target, MouseButton button)
        {
            foreach(var ev in new[] { Mouse.PreviewMouseDownEvent, Mouse.PreviewMouseUpEvent }) {
                var args=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,button) { RoutedEvent=ev };
                target.RaiseEvent(args);
                Check(args.Handled,"local command handles "+ev.Name);
            }
            Pump(40);
        }
        private static void LocalCanvas(bool swap)
        {
            Call("Clear");
            dual=false; swapped=swap;
            ((InkOptions)Field("controls")).SwapButtons=swap;
            FollowSettings.Resume=false;
            Call("BeginOn",Area); Pump(50);
            Check(Layer!=null && Layer.Editing && !Layer.RoutedStroke,"local canvas opened");
            var canvas=Layer;
            var old=Mark.Label("old",new Point(80,60),System.Windows.Media.Colors.Red,canvas.Surface.RenderSize);
            canvas.Surface.Marks.Add(old);
            canvas.SelectText(); canvas.EditAt(new Point(200,150)); canvas.Editor.Text="cancel";
            LocalClick(canvas.Editor,MouseButton.Right);
            Check(Count==1 && Layer.Surface.Marks[0]==old && !Layer.TextMode && Layer.Editing,"local cancel preserves previous marks");
            canvas.SelectText(); canvas.EditAt(new Point(200,150)); canvas.Editor.Text="clear";
            LocalClick(canvas.Editor,MouseButton.Middle);
            Check(Layer==canvas && canvas.Editing && !canvas.TextMode && canvas.Surface.Drawing &&
                canvas.Editor==null && Count==0,"local text clear returns to pen");
            canvas.Surface.Marks.Add(old);
            LocalClick(canvas.Surface,swap ? MouseButton.Right : MouseButton.Middle);
            Check(Count==0 && Layer==canvas && canvas.Editing,"local drawing clear leaves pen on");
            LocalClick(canvas.Surface,swap ? MouseButton.Middle : MouseButton.Right);
            Check(Layer==null && Field("readyPen")==null,"local exit with empty canvas");
            FollowSettings.Resume=true;
            Call("BeginOn",Area); Pump(50);
            Layer.SelectText(); Layer.EditAt(new Point(210,170));
            Check(!Layer.VirtualText && Field("readyPen")==null,"toolbar editor owns input");
            LocalClick(Layer.Editor,MouseButton.Right);
            Check(!Layer.TextMode && Layer.RoutedStroke && Field("readyPen")!=null,"toolbar cancel restores drawing");
            pen=(ReadyPen)Field("readyPen");
            tip=null;
            int clear=swap ? Right : Middle, exit=swap ? Middle : Right;
            cursor=new SD.Point(Area.Right+100,Origin.Y);
            Check(!Route(clear) && !Route(exit),"presses outside the drawing screen pass through");
            cursor=Origin;
            Check(!Route(clear+1) && !Route(exit+1),"unowned releases pass through inside the canvas");
            Check(Route(clear),"clear on empty drawing");
            Move(new SD.Point(Area.Right+100,Origin.Y));
            Check(Route(clear+1),"clear release outside is paired");
            Drawing(0,"clear empty canvas");
            Move(Origin);
            Check(Route(exit),"exit on empty drawing");
            Pump(40); Active("pending exit");
            Move(new SD.Point(Area.Right+100,Origin.Y));
            Check(Route(exit+1),"exit release outside is paired");
            Pump(50);
            Check(Field("readyPen")==null && Layer==null,"empty exit releases cursor");
            Console.WriteLine("OK local and toolbar, swap={0}",swap);
        }
        [STAThread] public static int Main()
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges",false);
            app=new App { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            try {
                FollowSettings.Resume=FollowSettings.Float=true;
                FollowSettings.AutoClear=false;
                FollowSettings.ClearSeconds=0;
                Check(Field("messages")==null,"no desktop input registration");
                Exercise(false,false); Exercise(false,true);
                Exercise(true,false); Exercise(true,true);
                LocalCanvas(false); LocalCanvas(true);
                Console.WriteLine("PASS {0} button mapping assertions.",checks);
                return 0;
            } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
            finally { Call("Clear"); app.Shutdown(); }
        }
    }
}
