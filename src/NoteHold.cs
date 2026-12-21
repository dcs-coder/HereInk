using System;
using System.Windows.Threading;

namespace HereInk
{
    internal sealed partial class InkWindow
    {
        private DispatcherTimer noteTimer;
        private long noteDue;

        private void StopNoteHold()
        {
            if(noteTimer!=null) { noteTimer.Stop(); noteTimer=null; }
        }
        internal void PressNote(long at)
        {
            StopNoteHold();
            if(closing || !TextMode || Editor==null || composing || String.IsNullOrWhiteSpace(Editor.Text) ||
                Options==null || Options.FixMs<=0) return;
            noteDue=at+Options.FixMs;
            var timer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher);
            noteTimer=timer;
            timer.Interval=TimeSpan.FromMilliseconds(Math.Max(1,noteDue-ReplyGate.Now));
            timer.Tick+=delegate {
                if(timer!=noteTimer) { timer.Stop(); return; }
                if(closing || !TextMode || Editor==null || composing || String.IsNullOrWhiteSpace(Editor.Text)) {
                    StopNoteHold();
                    return;
                }
                long remaining=noteDue-ReplyGate.Now;
                if(remaining>0) { timer.Interval=TimeSpan.FromMilliseconds(remaining); return; }
                // Show the finished yellow label immediately, before button-up.
                EndText(true,true,true);
            };
            timer.Start();
        }
        private void ReleaseNote(long at)
        {
            bool fix=noteTimer!=null && at>=noteDue;
            StopNoteHold();
            if(!composing) EndText(true,true,fix);
        }
    }
}
