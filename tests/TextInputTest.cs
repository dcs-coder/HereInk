using System;
using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SD=System.Drawing;

namespace HereInk
{
    // Exercises only controls created by this test. No keystrokes sent to the OS.
    internal class TextInputTest
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        static App app;
        static object Field(string name){return typeof(App).GetField(name,flags).GetValue(app);}
        static void Call(string method,params object[] args){typeof(App).GetMethod(method,flags).Invoke(app,args);}
        static InkWindow Layer {get{return (InkWindow)Field("overlay");}}
        static void Pump(int ms){
            var frame=new DispatcherFrame();
            var t=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(ms) };
            t.Tick+=delegate{ t.Stop();frame.Continue=false;};t.Start();Dispatcher.PushFrame(frame);
        }
        static void Click(FrameworkElement view,string name)
        {
            var b=(Button)view.FindName(name);
            if (!b.IsVisible || !b.IsEnabled)throw new Exception(name+" not available");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump(60);
        }
        static void Check(bool ok,string text){
            if(!ok)throw new InvalidOperationException(text);
            Console.WriteLine("OK "+text);
        }
        static void KeyPress(Key key)
        {
            UIElement target=(UIElement)Layer.Editor ?? Layer;
            var k=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(target),Environment.TickCount,key);
            k.RoutedEvent=Keyboard.PreviewKeyDownEvent;
            target.RaiseEvent(k);Pump(40);
        }
        static void ImageOf(FrameworkElement view,string name)
        {
            var b=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth*1.5),(int)Math.Ceiling(view.ActualHeight*1.5),144,144,PixelFormats.Pbgra32);
            b.Render(view);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(b));
            using(var f=File.Create(name+".png"))enc.Save(f);
        }
        [STAThread] public static int Main(){
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges",false);
            app=new App{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try{
                FollowSettings.AutoClear=false;FollowSettings.Resume=true;FollowSettings.Float=true;FollowSettings.ClearSeconds=3;
                Call("PresenceChanged",true);Pump(50);
                var floating=(FrameworkElement)((FloatingPen)Field("pen")).Content;
                var area=new SD.Rectangle(74,80,750,444);
                Call("BeginOn",area);Pump(90);
                var first=Layer;
                first.SetTool(InkTool.Oval);
                first.BeginStroke(new Point(38,26));first.EndStroke(new Point(198,101),false);Pump(75);
                Check(!first.Editing && first.Surface.Marks.Count==1 && Field("expiration")!=null,"circle is pinned and timed");
                ImageOf(floating,"NoteFloat");
                Click(floating,"TypeNote");
                Check(Layer==first && first.TextMode && first.Editing && Field("readyPen")==null && Field("expiration")==null,"text tool preserves circle and suspends continuation and timeout");
                Check(first.IsHitTestVisible && (Native.GetWindowLong(first.Hwnd,Native.ExStyle)&(Native.Through|Native.NoActivate))==0,"pinned surface can be edited");
                first.EditAt(new Point(166,96));Pump(85);
                Check(first.Editor!=null && first.Editor.IsKeyboardFocusWithin,"editor receives keyboard focus");
                var editor=first.Editor;
                editor.Text="这里向左移 20 px\r\n保留原有颜色";
                Pump(90);
                ImageOf((FrameworkElement)first.Content,"NoteEdit");
                Check(editor.Text.Contains("颜色") && editor.LineCount>=2 && editor.AcceptsReturn,"multiline Chinese text and English");
                KeyPress(Key.M); KeyPress(Key.T);KeyPress(Key.D1);
                Check(!first.Multi && first.TextMode && first.Editor==editor,"typing does not toggle drawing shortcuts");
                first.EditAt(new Point(491,290));Pump(80);
                var panel=(FrameworkElement)typeof(InkWindow).GetField("note",flags).GetValue(first);
                Point origin=panel.TranslatePoint(new Point(),first.Surface);
                Check(origin.X>=0 && origin.Y>=0 && origin.X+panel.ActualWidth<=first.ActualWidth+.5 && origin.Y+panel.ActualHeight<=first.ActualHeight+.5,"editor stays visible at screen edge");
                first.EditAt(new Point(166,96));
                Pump(2880);
                Check(Layer==first && first.Editor==editor && first.Editor.Text.Contains("20 px") && first.Surface.Marks.Count==1,"draft survives longer than the original three seconds");
                KeyPress(Key.Enter);
                Check(!first.TextMode && !first.Editing && first.Editor==null && first.Surface.Marks.Count==2 && first.Surface.Marks[1].IsLabel,"Enter commits label in existing group");
                Check(Field("readyPen")!=null && Field("expiration")!=null,"pen and three-second timeout resume");
                ImageOf((FrameworkElement)first.Content,"NotePlaced");
                Click(floating,"TypeNote");
                first.EditAt(new Point(48,45));Pump(50);
                first.Editor.Text="取消这次输入";
                KeyPress(Key.Escape);
                Check(first==Layer && !first.TextMode && first.Surface.Marks.Count==2 && !first.Editing,"Escape discards draft only");
                var ready=(ReadyPen)Field("readyPen");
                ready.Route(ReadyPen.Down,new SD.Point(210,242),false);
                ready.Route(ReadyPen.Up,new SD.Point(352,310),false);Pump(100);
                Check(first.Surface.Marks.Count==3 && first.Surface.Marks[1].IsLabel,"immediate freehand/shape continuation preserves text");
                Click(floating,"Erase");
                Call("BeginOn",area);Pump(80);
                Click(Layer.Bar,"TypeNote");
                var last=Layer;last.EditAt(new Point(17,25)); Pump(50);
                last.Editor.Text="   "; KeyPress(Key.Enter);Check(last.Editor!=null && last.Surface.Marks.Count==0,"empty text creates no annotation");
                last.Editor.Text="只改这一处";
                var box=(FrameworkElement)typeof(InkWindow).GetField("note",flags).GetValue(last);
                Click(box,"CommitText");Check(!last.Editing && last.Surface.Marks.Count==1 && last.Surface.Marks[0].IsLabel,"toolbar and place button allow a standalone label");
                long when=last.LastRelease;
                Pump(2500);Check(Layer==last,"label visible before deadline");
                while(Layer!=null && ReplyGate.Now-when<4200)Pump(15);
                Console.WriteLine("Text expiry after "+(ReplyGate.Now-when)+" ms.");
                Check(Layer==null && Field("readyPen")!=null,"label is cleared and next group is ready");
                Console.WriteLine("Text input integration passed");return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
            finally{Call("Clear");app.Shutdown();}
        }
    }
}
