using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using SD = System.Drawing;

namespace HereInk
{
    internal static class AppTest
    {
        static App app;
        const BindingFlags Access = BindingFlags.Instance | BindingFlags.NonPublic;
        static void Call(string method, params object[] args) { typeof(App).GetMethod(method, Access).Invoke(app, args); }
        static object Field(string name) { return typeof(App).GetField(name, Access).GetValue(app); }
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(SD.Point p);
        static void Pump(int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
            timer.Start(); Dispatcher.PushFrame(frame);
        }
        static void Require(bool result, string name) {
            if (!result) throw new Exception("FAIL: " + name);
            Console.WriteLine("OK " + name);
        }
        static void Render(FrameworkElement ui, string name) {
            ui.Measure(new Size(1200, 800));
            ui.Arrange(new Rect(new Point(), ui.DesiredSize));
            ui.UpdateLayout();
            var target = new RenderTargetBitmap((int)Math.Ceiling(ui.DesiredSize.Width * 1.5), (int)Math.Ceiling(ui.DesiredSize.Height * 1.5), 144,144,PixelFormats.Pbgra32);
            target.Render(ui);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(target));
            using (var f = File.Create(name + ".png")) enc.Save(f);
        }
        [STAThread] public static int Main() {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges",false);
            app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                Call("Setup");
                Console.WriteLine("Registered keys: " + Field("draw") + " / " + Field("clear"));
                Require(Field("draw") != null && Field("clear") != null,"both hotkeys registered");
                Require(((System.Windows.Forms.NotifyIcon)Field("tray")).Visible,"tray icon active");
                var active=(string[])((string[])Field("boundKeys")).Clone();
                Console.WriteLine("Active keys: "+String.Join(" / ",active));
                Require(Array.TrueForAll(active,key=>!String.IsNullOrEmpty(key)),"all five active keys including fallback");
                Call("UnbindKeys");
                var swap=new InkOptions { Keys=(string[])active.Clone() };
                swap.Keys[0]=active[4]; swap.Keys[4]=active[0];
                Call("BindKeys",swap,false);
                Require(((string[])Field("boundKeys"))[4]==active[0],"can exchange two registered shortcuts");
                Call("UnbindKeys");
                var handle=((HwndSource)Field("messages")).Handle;
                uint mods,keyCode;
                Require(InkOptions.Parse(active[4],out mods,out keyCode) &&
                    Native.RegisterHotKey(handle,77,0x4000|mods,keyCode),"reserve one combination for conflict test");
                try {
                    Call("BindKeys",new InkOptions { Keys=active },false);
                    Require(Array.TrueForAll((string[])Field("boundKeys"),String.IsNullOrEmpty),
                        "failed apply unbinds partial registrations");
                } finally { Native.UnregisterHotKey(handle,77); }
                Call("BindKeys",new InkOptions { Keys=active },false);
                Call("UpdateKeys");
                Require(String.Join(",",active)==String.Join(",",(string[])Field("boundKeys")),"previous bindings fully restored");
                Call("Welcome",false); Pump(130);
                var card = (Window)Field("card");
                Require(card.IsVisible && card.ActualHeight > 240, "startup panel");
                Render((FrameworkElement)card.Content, "StartPanel");
                Call("Clear");
                Require(Field("card") == null, "dismiss");
                var board = new Window { Title = "HereInk local test", ShowInTaskbar = false, WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 42, Top = 62, Width = 510, Height = 290, Background = Brushes.Navy, Topmost = true };
                board.Show(); Pump(135);
                Point pt = board.PointToScreen(new Point(10, 10)), end = board.PointToScreen(new Point(500,280));
                var rect = SD.Rectangle.FromLTRB((int)pt.X, (int)pt.Y, (int)end.X, (int)end.Y);
                var boardHandle = new WindowInteropHelper(board).Handle;
                var layer = new InkWindow(new Preferences(), rect);
                typeof(App).GetField("overlay",Access).SetValue(app,layer);
                layer.Start(); Pump(100);
                Render(layer.Bar, "BarTest");
                layer.BeginStroke(new Point(135, 90));
                layer.EndStroke(new Point(325, 158),false);
                Pump(120);
                Require(!layer.Editing && layer.Surface.Marks.Count == 1,"single mark");
                layer.Hide(); Pump(100);
                for (int x = rect.Left; x < rect.Right; x+=12)
                    for (int y = rect.Top; y < rect.Bottom; y+=12)
                        if (WindowFromPoint(new SD.Point(x,y)) != boardHandle)
                            throw new Exception("Test board obscured. Stopping before capture.");
                var bitmap = Detail.Snapshot(layer);
                Require(bitmap.PixelWidth < rect.Width && bitmap.PixelHeight < rect.Height,"crop only");
                byte[] pixels = new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];
                bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
                int blue = 0, red = 0;
                for(int i=0; i<pixels.Length; i+=4) {
                    if(pixels[i+2] > 190 && pixels[i+1] < 90) red++;
                    if(pixels[i] > 90 && pixels[i+2] < 15) blue++;
                }
                Require(blue > bitmap.PixelWidth*bitmap.PixelHeight*.7 && red > 500, "crop has both board and ink");
                layer.ShowActivated = false; layer.Show(); Pump(100);
                Require(WindowFromPoint(new SD.Point(rect.X+60,rect.Y+50)) == boardHandle, "restore click-through");
                FollowSettings.Float=false;
                FollowSettings.AutoClear=true;
                FollowSettings.ClearSeconds=3;
                Call("PresenceChanged",true);
                Require(Field("expiration")!=null,"late process detection arms timeout");
                Call("ShowPreview"); Pump(420);
                var preview = (Window)Field("preview");
                Require(preview != null && preview.IsVisible && !layer.IsVisible, "preview window open");
                Require(Field("expiration")==null,"preview pauses timeout");
                preview.Close(); Pump(90);
                Require(Field("preview") == null && layer.IsVisible && !layer.Editing, "closing preview restores ink");
                Require(Field("expiration")!=null,"closing preview restores the deadline");
                long start=ReplyGate.Now;
                for(int i=0;i<24;i++) Call("AudioSample",start+i*80L,i<7?0f:.12f);
                Require(Field("overlay")==null && Field("expiration")==null, "voice detection resumes after closing the preview");
                Call("PresenceChanged",false);
                Call("BeginOn",rect);Pump(70);
                layer=(InkWindow)Field("overlay");
                layer.BeginStroke(new Point(135,90));layer.EndStroke(new Point(325,158),false);
                var source = (HwndSource) Field("messages");
                Call("Hotkey",source.Handle,0x312,new IntPtr(12),IntPtr.Zero,false);
                Pump(70);
                Require(Field("overlay")==null && !layer.IsVisible, "clear hotkey callback");
                board.Close();
                Console.WriteLine("App test passed");
                return 0;
            }
            catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { Call("Clear"); app.Shutdown(); }
        }
    }
}
