// Uses known points on a test-owned board only. No mouse hook, OS input,
// screenshots, clipboard access or controls in other applications.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SD=System.Drawing;

namespace HereInk
{
    public static class InteractiveTest
    {
        private static Window board,overlay;
        private static IntPtr handle;
        private static InteractiveProbe probe;
        private static int count;
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(SD.Point point);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h,int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h,int index,int value);

        private static void Pump(int milliseconds)
        {
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick+=delegate { timer.Stop(); frame.Continue=false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        private static void Assert(bool condition,string label)
        {
            if(!condition) throw new InvalidOperationException("FAIL "+label);
            count++;
            Console.WriteLine("OK "+label);
        }
        private static SD.Point At(FrameworkElement item,double x,double y)
        {
            Point pt=item.PointToScreen(new Point(x,y));
            return new SD.Point((int)Math.Round(pt.X),(int)Math.Round(pt.Y));
        }
        private static void Probe(SD.Point p,bool active,string label)
        {
            if(WindowFromPoint(p)!=handle)
                throw new InvalidOperationException("Local board is obstructed at "+label);
            probe.Observe(p);
            var elapsed=Stopwatch.StartNew();
            bool found=false;
            while(elapsed.ElapsedMilliseconds<2500) {
                bool result;
                if(probe.TryCached(p,out result) && result==active) { found=true; break; }
                Pump(12);
            }
            Assert(found && probe.IsInteractive(p)==active,label);
        }
        private static T Cell<T>(Grid grid,int row,int column,T item) where T:FrameworkElement
        {
            item.Margin=new Thickness(5);
            Grid.SetRow(item,row); Grid.SetColumn(item,column);
            grid.Children.Add(item);
            return item;
        }
        private static void Check()
        {
            Rect work=SystemParameters.WorkArea;
            var grid=new Grid { Margin=new Thickness(8) };
            for(int i=0;i<2;i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for(int i=0;i<5;i++) grid.RowDefinitions.Add(new RowDefinition());
            var button=Cell(grid,0,0,new Button { Content="Button" });
            var edit=Cell(grid,0,1,new TextBox());
            var link=Cell(grid,1,0,new TextBlock(new Hyperlink(new Run("Hyperlink"))) { VerticalAlignment=VerticalAlignment.Center });
            var check=Cell(grid,1,1,new CheckBox { Content="Check", VerticalAlignment=VerticalAlignment.Center });
            var list=Cell(grid,2,0,new ListBox());
            var row=new ListBoxItem { Content="List item" };
            list.Items.Add(row);
            var combo=Cell(grid,2,1,new ComboBox());
            var menu=Cell(grid,3,0,new Menu());
            var menuItem=new MenuItem { Header="Menu" };
            menu.Items.Add(menuItem);
            var label=Cell(grid,3,1,new TextBlock { Text="Static text",VerticalAlignment=VerticalAlignment.Center });
            var canvas=Cell(grid,4,0,new Canvas { Background=Brushes.LightBlue });
            var blank=Cell(grid,4,1,new Border { Background=Brushes.WhiteSmoke });
            board=new Window {
                Title="HereInk local test", Width=344,Height=278,Content=grid,ShowActivated=false,
                WindowStartupLocation=WindowStartupLocation.Manual, ShowInTaskbar=false, Topmost=true,
                ResizeMode=ResizeMode.NoResize,Left=work.Right-382,Top=work.Bottom-315
            };
            board.Show(); Pump(125);
            handle=new WindowInteropHelper(board).Handle;
            probe=new InteractiveProbe(handle);
            var buttonPt=At(button,35,12);
            var blankPt=At(blank,30,12);
            Probe(buttonPt,true,"button");
            Assert(!probe.IsInteractive(blankPt),"old button sample cannot leak to a distant area");
            Probe(At(edit,25,13),true,"text input");
            Probe(At(link,10,8),true,"hyperlink");
            Probe(At(check,7,8),true,"checkbox");
            Probe(At(row,26,8),true,"list item");
            Probe(At(combo,40,10),true,"combo box");
            Probe(At(menuItem,14,8),true,"menu item");
            Probe(At(grid,65,-18),true,"native title bar");
            Probe(At(label,10,8),false,"plain text");
            Probe(At(canvas,15,12),false,"drawing canvas");
            Probe(blankPt,false,"empty background");

            overlay=new Window {
                Title="HereInk passive layer", WindowStyle=WindowStyle.None, AllowsTransparency=true,
                Background=new SolidColorBrush(Color.FromArgb(50,200,10,20)), ShowActivated=false,
                IsHitTestVisible=false, ShowInTaskbar=false, Topmost=true, ResizeMode=ResizeMode.NoResize,
                WindowStartupLocation=WindowStartupLocation.Manual,Width=154,Height=56,
                Left=board.Left+8, Top=board.Top+30
            };
            var h=new WindowInteropHelper(overlay).EnsureHandle();
            SetWindowLong(h,-20,GetWindowLong(h,-20)|0x080000a0);
            overlay.Show();Pump(70);
            Probe(buttonPt,true,"button below passive overlay");
            // A blocked UI thread must never be required to serve the reader.
            for(int i=0;i<20000;i++) probe.Observe((i&1)==0 ? buttonPt : blankPt);
            probe.Observe(blankPt);
            Probe(blankPt,false,"latest point wins after a movement burst");
            Probe(buttonPt,true,"return to button");
            int clicks=0,down=0,up=0,erase=0;
            using(var pen=new ReadyPen(board.Dispatcher,SD.Rectangle.FromLTRB(buttonPt.X-8,buttonPt.Y-8,blankPt.X+20,blankPt.Y+25),
                p=>false,delegate(int kind, SD.Point p) {
                    if(kind==ReadyPen.DesktopClick) ++clicks;
                    if(kind==ReadyPen.Down) ++down;
                    if(kind==ReadyPen.Up) ++up;
                    if(kind==ReadyPen.Erase) ++erase;
                })) {
                pen.Controls=probe;
                Assert(!pen.Route(ReadyPen.Down,buttonPt,false) && !pen.Route(ReadyPen.Up,buttonPt,false),
                    "ordinary left click passes both edges to button");
                Assert(pen.Route(0x207,buttonPt,false) && pen.Route(0x208,buttonPt,false),
                    "ordinary middle click still erases over button");
                Probe(blankPt,false,"ordinary drawing start");
                Assert(pen.Route(ReadyPen.Down,blankPt,false),"blank starts drawing");
                pen.Route(ReadyPen.Move,buttonPt,false);
                Assert(pen.Route(ReadyPen.Up,buttonPt,false),"drag across a button remains one stroke");
                Probe(buttonPt,true,"button during shape selection");
                pen.SelectingShape=true;
                Assert(pen.Route(ReadyPen.Down,buttonPt,false) && pen.Route(ReadyPen.Up,buttonPt,false),
                    "selection and placement own their clicks");
                Pump(55);
                Assert(clicks==1 && down==2 && up==2 && erase==1 && !pen.HasInput,"desktop click makes no stroke or unmatched up");
            }
            probe.Dispose();
            Assert(!probe.IsInteractive(buttonPt),"disposing invalidates prior result immediately");
        }
        [STAThread] public static int Main()
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges",false);
            var application=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            try { Check(); Console.WriteLine("PASS {0} interactive checks.",count);return 0; }
            catch(Exception ex) { Console.Error.WriteLine(ex);return 1; }
            finally {
                if(probe!=null) probe.Dispose();
                if(overlay!=null) overlay.Close();
                if(board!=null) board.Close();
                application.Shutdown();
            }
        }
    }
}
