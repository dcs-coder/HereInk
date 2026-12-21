using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace HereInk
{
    // Do not re-arm a shortcut or a completed hold until Ctrl is released.
    internal sealed class ControlHold
    {
        private bool tracking;
        private long since;
        private uint activity;
        internal bool Consumed { get; private set; }

        internal bool Sample(long now,int delay,bool down,bool blocked,uint chordActivity)
        {
            if(!down) { tracking=Consumed=false; return false; }
            if(Consumed) return false;
            if(delay<=0 || blocked || (tracking && activity!=chordActivity)) {
                Consumed=true;
                return false;
            }
            if(!tracking) { since=now; activity=chordActivity; tracking=true; }
            if(now-since<delay) return false;
            Consumed=true;
            return true;
        }
    }

    internal sealed partial class App
    {
        // Receive button/wheel/shortcut activity only during a pending Ctrl
        // hold. No hook, no text conversion, no event storage or input replay.
        [StructLayout(LayoutKind.Sequential)]
        private struct InputDevice { public ushort Page, Usage; public uint Flags; public IntPtr Target; }
        // All builds are x64. RAWINPUTHEADER is 24 bytes. The union begins
        // with RAWMOUSE (button flags at +4) or RAWKEYBOARD (VKey at +6).
        [StructLayout(LayoutKind.Explicit,Size=48)]
        private struct Activity {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(28)] public ushort Buttons;
            [FieldOffset(30)] public ushort Key;
        }
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll",SetLastError=true)]
        private static extern bool RegisterRawInputDevices(InputDevice[] devices,uint count,uint size);
        [DllImport("user32.dll",SetLastError=true)]
        private static extern uint GetRawInputData(IntPtr handle,uint command,out Activity data,ref uint size,uint headerSize);
        private static bool Pressed(int vk) { return (GetAsyncKeyState(vk)&0x8000)!=0; }

        private readonly ControlHold ctrlHold=new ControlHold();
        private DispatcherTimer ctrlPoll;
        private bool guarding;
        private uint chordActivity;
        private bool GuardRegistration(bool listen)
        {
            if(messages==null || IntPtr.Size!=8) return false;
            const uint Sink=0x100, Remove=1;
            IntPtr target=listen ? messages.Handle : IntPtr.Zero;
            uint flags=listen ? Sink : Remove;
            var devices=new [] {
                new InputDevice{ Page=1, Usage=2, Flags=flags, Target=target },
                new InputDevice{ Page=1, Usage=6, Flags=flags, Target=target }
            };
            return RegisterRawInputDevices(devices,2,(uint)Marshal.SizeOf(typeof(InputDevice)));
        }
        private void StopChordGuard()
        {
            if(guarding && GuardRegistration(false)) guarding=false;
        }
        internal static bool IsChord(uint type,ushort mouseFlags,ushort key)
        {
            if(type==0) return mouseFlags!=0; // motion alone is allowed
            return type==1 && key!=0x11 && key!=0xa2 && key!=0xa3;
        }
        private void CheckChord(IntPtr handle)
        {
            if(!guarding) return;
            uint size=48;
            Activity input;
            uint read=GetRawInputData(handle,0x10000003,out input,ref size,24);
            if(read==uint.MaxValue || read<32 || IsChord(input.Type,input.Buttons,input.Key))
                unchecked { chordActivity++; }
        }
        private bool CanToggleDaily()
        {
            return !stopping && !Dual && !PreferDual && settingsWindow==null && !takingPreview && preview==null &&
                (overlay==null || (!overlay.TextMode && (overlay.Surface.Current==null || overlay.Shaping))) &&
                (readyPen==null || (!readyPen.HasInput && !readyPen.Paused));
        }
        private static bool ControlDown() { return Pressed(0xa2) || Pressed(0xa3) || Pressed(0x11); }
        private void StartDailyKey()
        {
            if(ControlDown()) ctrlHold.Sample(ReplyGate.Now,controls.ToggleMs,true,true,0);
            ctrlPoll=new DispatcherTimer(DispatcherPriority.Input,Dispatcher);
            ctrlPoll.Interval=TimeSpan.FromMilliseconds(25);
            ctrlPoll.Tick+=delegate {
                bool down=ControlDown();
                if(down && ctrlHold.Consumed) return;
                bool blocked=down && (controls.ToggleMs<=0 || !CanToggleDaily() ||
                    Pressed(0x10) || Pressed(0x12) || Pressed(0x5b) || Pressed(0x5c) ||
                    (Pressed(0xa2) && Pressed(0xa3)) ||
                    Pressed(1) || Pressed(2) || Pressed(4) || Pressed(5) || Pressed(6));
                if(down && !blocked && !guarding) {
                    guarding=GuardRegistration(true);
                    if(!guarding) {
                        blocked=true;
                        tray.ShowBalloonTip(2600,"圈这里","长按手势暂不可用，可点击托盘图标打开画笔。",System.Windows.Forms.ToolTipIcon.Info);
                    }
                }
                HandleDailyKey(ReplyGate.Now,down,blocked,chordActivity);
                if(!down || ctrlHold.Consumed) StopChordGuard();
            };
            ctrlPoll.Start();
        }
        private void HandleDailyKey(long now,bool down,bool blocked,uint lastInput)
        {
            if(!ctrlHold.Sample(now,controls.ToggleMs,down,blocked || (down && !CanToggleDaily()),lastInput)) return;
            StopChordGuard();
            if(waiting) WakeFromStandby(false);
            Toggle();
        }
    }
}
