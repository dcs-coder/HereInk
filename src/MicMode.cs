using System;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace HereInk
{
    internal sealed partial class App
    {
        private bool micActive, micRequested, autoDual;
        private DispatcherTimer micRetry;
        private bool PreferDual { get { return skyRunning && micActive && FollowSettings.MicDual; } }

        private void MicrophoneChanged(bool active)
        {
            if(stopping || active==micActive) return;
            micActive=active;
            ApplyMicPreference();
        }
        private void ApplyMicPreference()
        {
            // Act once on the rising edge. Manual exit and the safety watchdog
            // must be respected until the next session or an explicit request.
            micRequested=PreferDual && !Dual;
            TryMicTransition();
            RefreshPen();
        }
        private bool WaitForGesture()
        {
            return settingsWindow!=null || preview!=null || takingPreview ||
                (overlay!=null && (overlay.TextMode || overlay.Shaping || overlay.Surface.Current!=null)) ||
                (readyPen!=null && readyPen.HasInput) ||
                (messages!=null && Forms.Control.MouseButtons!=Forms.MouseButtons.None);
        }
        private void TryMicTransition()
        {
            if(micRetry!=null) micRetry.Stop();
            if(stopping || (!micRequested && !(autoDual && Dual && !PreferDual))) return;
            if(WaitForGesture()) {
                if(micRetry==null) {
                    micRetry=new DispatcherTimer(DispatcherPriority.Background,Dispatcher);
                    micRetry.Interval=TimeSpan.FromMilliseconds(130);
                    micRetry.Tick+=delegate { TryMicTransition(); };
                }
                micRetry.Start();
                return;
            }
            micRequested=false;
            if(PreferDual && !Dual) {
                ToggleDual();
                autoDual=Dual;
            } else if(!PreferDual && autoDual && Dual) EndDual();
        }
        private bool VoiceTool()
        {
            if(!PreferDual) return false;
            if(!Dual) {
                micRequested=true;
                TryMicTransition();
            }
            return true;
        }
    }
}
