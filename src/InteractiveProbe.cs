using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using SD=System.Drawing;

namespace HereInk
{
    // Only the MTA worker talks to accessibility providers. The hook never
    // waits for a response and observations overwrite, rather than queue up.
    internal sealed class InteractiveProbe : IDisposable
    {
        private const long NoPoint=long.MinValue;
        private long latest=NoPoint;
        private volatile bool stopped;
        private volatile Result cached;
        private readonly IntPtr onlyWindow;
        private readonly int self;
        private readonly IntPtr hand,beam,resizeX,resizeY,resizeNW,resizeNE;
        private readonly int cursorSize;

        private sealed class Result
        {
            internal SD.Point At;
            internal int Time;
            internal bool Active;
            internal Rect Bounds;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct CursorInfo { internal int size,flags; internal IntPtr cursor; internal SD.Point point; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Box { internal int left,top,right,bottom; }
        [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr h,IntPtr id);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(SD.Point point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd,uint kind);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd,out Box box);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd,ref SD.Point pt);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd,StringBuilder name,int limit);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
        [DllImport("kernel32.dll")] private static extern int GetCurrentProcessId();

        internal InteractiveProbe() : this(IntPtr.Zero) { }
        // Tests constrain all point queries to a window they own.
        internal InteractiveProbe(IntPtr onlyWindow)
        {
            this.onlyWindow=onlyWindow;
            self=GetCurrentProcessId();
            cursorSize=Marshal.SizeOf(typeof(CursorInfo));
            hand=LoadCursor(IntPtr.Zero,new IntPtr(32649));
            beam=LoadCursor(IntPtr.Zero,new IntPtr(32513));
            resizeX=LoadCursor(IntPtr.Zero,new IntPtr(32644));
            resizeY=LoadCursor(IntPtr.Zero,new IntPtr(32645));
            resizeNW=LoadCursor(IntPtr.Zero,new IntPtr(32642));
            resizeNE=LoadCursor(IntPtr.Zero,new IntPtr(32643));
            var worker=new Thread(Run) { IsBackground=true,Name="HereInk control detection" };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        internal void Observe(SD.Point pt)
        {
            Interlocked.Exchange(ref latest,((long)pt.Y<<32)|(uint)pt.X);
        }

        internal bool TryCached(SD.Point pt,out bool active)
        {
            active=false;
            var r=cached;
            if(stopped || r==null) return false;
            uint age=unchecked((uint)(Environment.TickCount-r.Time));
            if(age>330) return false;
            if(pt!=r.At)
            {
                if(!r.Active || age>100 || !r.Bounds.Contains(pt.X,pt.Y) ||
                    Math.Abs((long)pt.X-r.At.X)>55 || Math.Abs((long)pt.Y-r.At.Y)>55) return false;
            }
            active=r.Active;
            return true;
        }
        internal bool IsInteractive(SD.Point pt)
        {
            if(stopped) return false;
            bool active;
            bool classified=TryCached(pt,out active);
            if(active) return true;
            // GetCursorInfo is a local snapshot, with no message sent to the
            // target. A hand can reveal custom links even if the app exposes
            // no role. An I-beam alone should not swallow known static text.
            if(onlyWindow!=IntPtr.Zero) return false;
            var c=new CursorInfo { size=cursorSize };
            if(!GetCursorInfo(ref c) || (c.flags&1)==0 || c.cursor==IntPtr.Zero ||
               Math.Abs((long)c.point.X-pt.X)>2 || Math.Abs((long)c.point.Y-pt.Y)>2) return false;
            return c.cursor==hand || (!classified && c.cursor==beam) || c.cursor==resizeX || c.cursor==resizeY ||
                   c.cursor==resizeNW || c.cursor==resizeNE;
        }
        public void Dispose() { stopped=true; cached=null; }

        private void Run()
        {
            try
            {
                // Never request names, text, values, automation IDs or document content.
                var request=new CacheRequest { TreeScope=TreeScope.Element, TreeFilter=Automation.RawViewCondition };
                request.Add(AutomationElement.ControlTypeProperty);
                request.Add(AutomationElement.BoundingRectangleProperty);
                request.Add(AutomationElement.ProcessIdProperty);
                request.Add(AutomationElement.NativeWindowHandleProperty);
                request.Add(AutomationElement.IsInvokePatternAvailableProperty);
                request.Add(AutomationElement.IsTogglePatternAvailableProperty);
                request.Add(AutomationElement.IsSelectionItemPatternAvailableProperty);
                long previous=NoPoint;
                int checkedAt=0;
                while(!stopped)
                {
                    Thread.Sleep(16);
                    long pos=Interlocked.Read(ref latest);
                    int at=Environment.TickCount;
                    if(stopped || pos==NoPoint || (pos==previous && unchecked((uint)(at-checkedAt))<190)) continue;
                    previous=pos;
                    checkedAt=at;
                    var sample=new Result { At=new SD.Point((int)pos,(int)(pos>>32)),Time=at,Bounds=Rect.Empty };
                    try { sample.Active=Inspect(sample,request); }
                    catch(Exception) { cached=null; continue; } // inaccessible or disappearing provider
                    if(!stopped && unchecked((uint)(Environment.TickCount-at))<300)
                        cached=sample;
                }
            }
            catch(Exception) { cached=null; } // UI Automation unavailable; keep cursor fallback
        }

        private static string ClassName(IntPtr handle)
        {
            var name=new StringBuilder(128);
            return GetClassName(handle,name,name.Capacity)==0 ? "" : name.ToString();
        }
        private static bool ControlRole(ControlType role)
        {
            return role==ControlType.Button || role==ControlType.Hyperlink || role==ControlType.Edit ||
                role==ControlType.ComboBox || role==ControlType.CheckBox || role==ControlType.RadioButton ||
                role==ControlType.SplitButton || role==ControlType.ListItem || role==ControlType.TreeItem ||
                role==ControlType.TabItem || role==ControlType.MenuItem || role==ControlType.Menu ||
                role==ControlType.ScrollBar || role==ControlType.Thumb || role==ControlType.Slider ||
                role==ControlType.Spinner || role==ControlType.HeaderItem || role==ControlType.DataItem ||
                role==ControlType.TitleBar || role==ControlType.Calendar;
        }
        private static bool Actionable(AutomationElement node)
        {
            return true.Equals(node.GetCachedPropertyValue(AutomationElement.IsInvokePatternAvailableProperty,true)) ||
                true.Equals(node.GetCachedPropertyValue(AutomationElement.IsTogglePatternAvailableProperty,true)) ||
                true.Equals(node.GetCachedPropertyValue(AutomationElement.IsSelectionItemPatternAvailableProperty,true));
        }
        private bool Inspect(Result result,CacheRequest request)
        {
            var pt=result.At;
            var hwnd=WindowFromPoint(pt);
            if(hwnd==IntPtr.Zero) return false;
            var root=GetAncestor(hwnd,2); // GA_ROOT
            if(onlyWindow!=IntPtr.Zero && root!=onlyWindow) return false;
            string frame=ClassName(root);
            if(frame=="Shell_TrayWnd" || frame=="Shell_SecondaryTrayWnd" || frame=="#32768") return true;
            var origin=SD.Point.Empty;
            Box client;
            if(GetClientRect(root,out client) && ClientToScreen(root,ref origin) &&
                (pt.X<origin.X || pt.Y<origin.Y || pt.X>=origin.X+client.right || pt.Y>=origin.Y+client.bottom))
                return true; // native title bar and sizing borders
            string kind=hwnd==root ? frame : ClassName(hwnd);
            if(kind=="Button" || kind=="Edit" || kind=="ComboBox" || kind=="ComboLBox" ||
                kind=="SysLink" || kind=="ScrollBar" || kind.StartsWith("RichEdit",StringComparison.OrdinalIgnoreCase))
                return true;

            int target;
            GetWindowThreadProcessId(root,out target);
            if(stopped) return false;
            var point=new Point(pt.X,pt.Y);
            AutomationElement element;
            using(request.Activate()) element=AutomationElement.FromPoint(point);
            if(stopped || element==null) return false;
            // Normally FromPoint honours WS_EX_TRANSPARENT. Some providers
            // still return the overlay; in that case start at the true HWND.
            if(element.Cached.ProcessId==self && (target!=self ||
                (element.Cached.NativeWindowHandle!=0 && new IntPtr(element.Cached.NativeWindowHandle)!=root)))
                return BehindOverlay(hwnd,point,request,result);
            for(int depth=0;depth<6 && !stopped && element!=null;depth++)
            {
                var info=element.Cached;
                if(info.ControlType==ControlType.Window || info.ControlType==ControlType.Document) break;
                if(ControlRole(info.ControlType) || Actionable(element))
                {
                    result.Bounds=info.BoundingRectangle;
                    return result.Bounds.IsEmpty || result.Bounds.Contains(point);
                }
                if(info.NativeWindowHandle!=0 && new IntPtr(info.NativeWindowHandle)==root) break;
                element=TreeWalker.RawViewWalker.GetParent(element,request);
            }
            return false;
        }
        private bool BehindOverlay(IntPtr hwnd,Point point,CacheRequest request,Result result)
        {
            // Bound both the number of nodes and the time spent looking at
            // geometry. Only descend into a child if it contains the pointer.
            AutomationElement node;
            using(request.Activate()) node=AutomationElement.FromHandle(hwnd);
            var walker=TreeWalker.ControlViewWalker;
            for(int i=0;i<32 && !stopped && node!=null && unchecked((uint)(Environment.TickCount-result.Time))<180;i++)
            {
                var info=node.Cached;
                if(i!=0 && !info.BoundingRectangle.Contains(point)) { node=walker.GetNextSibling(node,request); continue; }
                if(ControlRole(info.ControlType) || Actionable(node))
                { result.Bounds=info.BoundingRectangle; return true; }
                node=walker.GetFirstChild(node,request);
            }
            return false;
        }
    }
}
