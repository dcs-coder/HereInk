using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace HereInk
{
    internal sealed partial class InkWindow
    {
        internal bool TextMode { get; private set; }
        internal TextBox Editor { get; private set; }
        internal event Action TextModeChanged;
        private FrameworkElement note;
        private Canvas editLayer;
        private Point anchor;
        private bool composing;
        internal bool VirtualText { get; private set; }
        internal event Action TextActivity;

        internal void UseVirtualText()
        {
            // Keep keyboard/IME focus, but make every pixel (even the TextBox)
            // transparent to system clicks. Our own tip is handled separately.
            VirtualText=true;
            Surface.Drawing=false;
            int style=Native.GetWindowLong(Hwnd,Native.ExStyle);
            Native.SetWindowLong(Hwnd,Native.ExStyle,(style|Native.Through)&~Native.NoActivate);
        }
        internal void NoteClick(bool place,long at=0)
        {
            if(!VirtualText || Editor==null) return;
            if(place && (composing || String.IsNullOrWhiteSpace(Editor.Text))) {
                StopNoteHold();
                if(!IsActive) Activate();
                Editor.Focus();
                Keyboard.Focus(Editor);
                return;
            }
            if(place) ReleaseNote(at==0 ? ReplyGate.Now : at);
            else EndText(false);
        }
        private void UpdateGuide()
        {
            if(Editor==null || note==null) return;
            var guide=(TextBlock)note.FindName("Guide");
            if(VirtualText) {
                string help=Options!=null && Options.FixMs>0 ? "左键放置 · 按住 "+(Options.FixMs/1000.0)+" 秒固定 · 右键取消" : "左键放置  ·  右键取消  ·  Shift + Enter 换行";
                guide.Text=Editor.IsKeyboardFocusWithin ? help :
                    String.IsNullOrWhiteSpace(Editor.Text) ? "输入已暂停  ·  左键继续输入  ·  右键取消" :
                    "输入已暂停  ·  左键放置  ·  右键取消";
            } else guide.Text=Editor.Text.Length<155 ? "Shift + Enter 换行" : Editor.Text.Length+" / 180";
        }

        private void NotifyTextMode()
        {
            if (TextModeChanged!=null) TextModeChanged();
        }

        internal void SelectText()
        {
            if(closing || Surface.Current!=null || Editor!=null) return;
            ResetTap();
            multiPause.Stop();
            Multi=false;
            bool routed=RoutedStroke;
            RoutedStroke=false;
            if (!Editing || routed)
            {
                var last = Native.GetForegroundWindow();
                if (last!=Hwnd) previous=last;
                Editing=true;
                IsHitTestVisible=true;
                SetThrough(false);
                Surface.Drawing=true;
                Place();
            }
            TextMode=true;
            Surface.Cursor=Cursors.IBeam;
            NotifyTextMode();
            Refresh();
            if (!IsActive) Activate();
        }

        internal void EditAt(Point location)
        {
            if(!Editing || !TextMode || closing) return;
            multiPause.Stop();
            anchor=Clamp(location);
            if(Editor==null)
            {
                editLayer=new Canvas();
                note=Native.Load("TextEditor.xaml");
                double room=Math.Max(1,Surface.ActualWidth-12);
                note.Width=Math.Min(note.Width,room);
                Editor=(TextBox)note.FindName("Editor");
                if (Surface.ActualHeight < 204) Editor.MaxLines=Surface.ActualHeight<142 ? 1 : 2;
                ((Border)note.FindName("Accent")).Background=new SolidColorBrush(prefs.Colors[prefs.ColorIndex]);
                Button place=(Button)note.FindName("CommitText");
                Button cancel=(Button)note.FindName("CancelText");
                place.Focusable=false; cancel.Focusable=false;
                place.IsEnabled=false;
                if(Options!=null && Options.FixMs>0)
                    place.ToolTip="单击放置，按住 "+(Options.FixMs/1000.0)+" 秒固定文字";
                if(VirtualText) {
                    place.Visibility=cancel.Visibility=Visibility.Collapsed;
                    Editor.GotKeyboardFocus+=delegate { UpdateGuide(); };
                    Editor.LostKeyboardFocus+=delegate { UpdateGuide(); };
                    UpdateGuide();
                }
                place.PreviewMouseLeftButtonDown+=delegate { PressNote(ReplyGate.Now); };
                place.PreviewMouseLeftButtonUp+=delegate {
                    if(!place.IsMouseOver) StopNoteHold();
                    else if(noteTimer!=null) ReleaseNote(ReplyGate.Now);
                };
                place.LostMouseCapture+=delegate { StopNoteHold(); };
                place.Click+=delegate { if(!composing) EndText(true); };
                cancel.Click+=delegate { EndText(false); };
                Editor.TextChanged+=delegate {
                    if(Editor==null)return;
                    StopNoteHold();
                    place.IsEnabled=!String.IsNullOrWhiteSpace(Editor.Text);
                    if(TextActivity!=null) TextActivity();
                    UpdateGuide();
                };
                note.SizeChanged+=delegate { LocateEditor(); };
                editLayer.Children.Add(note);
                ((Grid)Content).Children.Add(editLayer);
                Refresh();
                UpdateLayout();
            }
            LocateEditor();
            TextBox input=Editor;
            if(!IsActive) Activate();
            input.Focus();
            Keyboard.Focus(input);
            Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(delegate {
                if(!closing && IsActive && Editor==input && !input.IsKeyboardFocusWithin)
                    Keyboard.Focus(input);
            }));
        }

        private void LocateEditor()
        {
            if(note==null || editLayer==null)return;
            double width=note.ActualWidth, height=note.ActualHeight;
            double x=anchor.X+12, y=anchor.Y+12;
            if (x+width+6>Surface.ActualWidth) x=anchor.X-width-12;
            if (y+height+6>Surface.ActualHeight) y=anchor.Y-height-12;
            x=Math.Max(6,Math.Min(Surface.ActualWidth-width-6,x));
            y=Math.Max(6,Math.Min(Surface.ActualHeight-height-6,y));
            Canvas.SetLeft(note,x);
            Canvas.SetTop(note,y);
        }

        private void EditorKeys(KeyEventArgs e)
        {
            if(TextActivity!=null) TextActivity();
            // The IME owns candidate selection, including its Enter and Esc.
            // Let the textbox handle shortcuts and editing keys, including
            // Ctrl+Z, the number keys, Backspace, and Shift+Enter.
            if (composing || e.Key==Key.ImeProcessed || e.Key==Key.DeadCharProcessed) return;
            if(e.Key==Key.Escape)
            {
                e.Handled=true; EndText(false);
            }
            else if (e.Key==Key.Enter && (Keyboard.Modifiers&ModifierKeys.Shift)==0)
            {
                e.Handled=true;
                if(!e.IsRepeat)EndText(true);
            }
        }

        internal void EndText(bool commit,bool resume=true,bool fix=false,bool returnToPen=false)
        {
            if(!TextMode || closing)return;
            StopNoteHold();
            ReleaseCapture();
            string value=Editor==null ? "" : Editor.Text.Trim();
            if(commit && value.Length==0)
            {
                if(Editor!=null)Editor.Focus();
                return;
            }
            if(commit) {
                var label=Mark.Label(value,anchor,prefs.Colors[prefs.ColorIndex],Surface.RenderSize);
                if(fix) label.Fix();
                Surface.Marks.Add(label);
            }
            composing=false;
            TextMode=false;
            VirtualText=false;
            Editor=null;
            if(editLayer!=null)((Grid)Content).Children.Remove(editLayer);
            note=null;
            editLayer=null;
            LastRelease=ReplyGate.Now;
            NotifyTextMode();
            if(returnToPen) {
                QuickText=false;
                Surface.Drawing=true;
                Surface.Cursor=Cursors.Cross;
                if(ReturnToTools!=null) ReturnToTools();
                Refresh();
                WaitForNextStroke();
                return;
            }
            if(QuickText && QuickFinished!=null) {
                QuickText=false;
                QuickFinished(anchor,resume);
                return;
            }
            if(Surface.Marks.Count>0)Finish();
            else Cancel();
        }
    }
}
