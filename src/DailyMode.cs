using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace HereInk
{
    // One decision per press. An interrupted hold cannot restart until
    // the modifier has been released, even if the other input stops.
    internal sealed class ControlHold
    {
        private bool tracking, consumed;
        private long since;
        private uint stamp;

        internal bool Sample(long now, int delay, bool down, bool blocked, uint lastInput)
        {
            if(!down) { tracking=consumed=false; return false; }
            if(consumed) return false;
            if(delay<=0 || blocked || (tracking && stamp!=lastInput)) {
                consumed=true;
                return false;
            }
            if(!tracking) {
                since=now;
                stamp=lastInput;
                tracking=true;
            }
            if(now-since<delay) return false;
            consumed=true;
            return true;
        }
    }

    internal sealed partial class App
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LastInput { public uint Size, Time; }
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput value);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        private static bool Pressed(int vk) { return (GetAsyncKeyState(vk)&0x8000)!=0; }

        private readonly ControlHold ctrlHold=new ControlHold();
        private DispatcherTimer ctrlPoll;
        private bool CanToggleDaily()
        {
            return !stopping && !Dual && !PreferDual && settingsWindow==null && !takingPreview && preview==null &&
                (overlay==null || (!overlay.TextMode && (overlay.Surface.Current==null || overlay.Shaping))) &&
                (readyPen==null || (!readyPen.HasInput && !readyPen.Paused));
        }
        private void StartDailyKey()
        {
            // No keyboard hook, key capture or input replay. A change to the
            // last-input timestamp also catches a shortcut between two polls.
            if(Pressed(0x11)) ctrlHold.Sample(ReplyGate.Now,controls.ToggleMs,true,true,0);
            ctrlPoll=new DispatcherTimer(DispatcherPriority.Background,Dispatcher);
            ctrlPoll.Interval=TimeSpan.FromMilliseconds(32);
            ctrlPoll.Tick+=delegate {
                bool down=Pressed(0x11);
                var input=new LastInput { Size=8 };
                bool blocked=down && (controls.ToggleMs<=0 || Pressed(0x10) || Pressed(0x12) ||
                    Pressed(0x5b) || Pressed(0x5c) || (Pressed(0xa2) && Pressed(0xa3)) ||
                    Pressed(1) || Pressed(2) || Pressed(4) || Pressed(5) || Pressed(6) ||
                    !GetLastInputInfo(ref input));
                HandleDailyKey(ReplyGate.Now,down,blocked,input.Time);
            };
            ctrlPoll.Start();
        }
        private void HandleDailyKey(long now,bool down,bool blocked,uint lastInput)
        {
            if(ctrlHold.Sample(now,controls.ToggleMs,down,blocked || (down && !CanToggleDaily()),lastInput)) Toggle();
        }
    }
}
