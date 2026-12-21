using System;
using System.Collections.Generic;

namespace HereInk
{
    // Synthetic session metadata only. No recording client, device access,
    // process discovery, global hooks, windows or changes to user settings.
    internal static class CaptureTest
    {
        private static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException(detail);
        }

        public static int Main()
        {
            const int denied = unchecked((int)0x80070005), shared = 0x0889000D;
            var targets = new HashSet<int> { 0, -1, 75, 87 };
            Check(VoiceMeter.IsTarget(targets, 0, 87), "matching single owner");
            Check(!VoiceMeter.IsTarget(targets, 0, 88), "different process");
            Check(!VoiceMeter.IsTarget(targets, 0, 0) && !VoiceMeter.IsTarget(targets, 0, -1), "invalid PID");
            Check(!VoiceMeter.IsTarget(targets, shared, 75), "shared session is ambiguous");
            Check(!VoiceMeter.IsTarget(targets, denied, 75), "failed process query");
            Check(VoiceMeter.IsRunning(0, 1), "running capture");
            Check(!VoiceMeter.IsRunning(0, 0) && !VoiceMeter.IsRunning(0, 2), "inactive and expired");
            Check(!VoiceMeter.IsRunning(denied, 1) && !VoiceMeter.IsRunning(1, 1), "failed state query");
            Check(!VoiceMeter.HasActiveCapture(null) && !VoiceMeter.HasActiveCapture(new int[0]), "no target");

            var gate = new CaptureGate();
            Check(gate.Observe(true, false) == null, "process alone");
            Check(gate.Observe(true, true) == null && gate.Observe(true, false) == null, "one spurious hit");
            Check(gate.Observe(true, true) == null && gate.Observe(true, true) == true, "confirmed start");
            Check(gate.Observe(true, true) == null, "no duplicate start");
            Check(gate.Observe(true, false) == null && gate.Observe(true, true) == null, "brief loss");
            Check(gate.Observe(true, false) == null && gate.Observe(true, false) == false, "confirmed stop");
            Check(gate.Observe(true, false) == null, "no duplicate stop");
            Check(gate.Observe(true, true) == null && gate.Observe(false, false) == null, "restart while pending");
            Check(gate.Observe(true, true) == null && gate.Observe(true, true) == true, "fresh session");
            Check(gate.Observe(false, false) == false && gate.Observe(false, false) == null, "immediate process exit");
            Console.WriteLine("PASS CaptureTest: process ownership, activity, failures, debounce and reset.");
            return 0;
        }
    }
}
