using System;
using System.Diagnostics;
using System.Collections.Generic;

namespace HereInk
{
    internal static class PresenceTest
    {
        static int count;
        static void Expect(bool ok,string label) {
            if(!ok) throw new InvalidOperationException("FAIL "+label);
            ++count;
        }
        public static int Main()
        {
            Expect(SkydiveWatch.MayBeRunning(null),"inaccessible process retains session fallback");
            Expect(SkydiveWatch.MayBeRunning(259),"STILL_ACTIVE");
            Expect(!SkydiveWatch.MayBeRunning(0),"normal exit");
            Expect(!SkydiveWatch.MayBeRunning(1),"nonzero exit");
            Expect(!SkydiveWatch.MayBeRunning(0xffffffff),"exit code -1 remaining in a snapshot");
            Expect(!SkydiveWatch.MayBeRunning(0xc0000005),"exception exit");
            Expect(SkydiveWatch.HasContinuity(new[]{20,42},new[]{20}),"second instance exited");
            Expect(SkydiveWatch.HasContinuity(new[]{20},new[]{20,42}),"second instance started");
            Expect(!SkydiveWatch.HasContinuity(new[]{20,42},new[]{105}),"session replaced");
            Expect(!SkydiveWatch.HasContinuity(new[]{20},new int[0]),"session closed");
            using(var self=Process.GetCurrentProcess())
            {
                Expect(SkydiveWatch.ExitStatus(self.Id)==259,"limited query recognizes running test");
                int[] active=SkydiveWatch.TargetPids(self.SessionId);
                foreach(var target in Process.GetProcessesByName("Skydive"))
                using(target)
                {
                    uint? status=SkydiveWatch.ExitStatus(target.Id);
                    Console.WriteLine("Skydive process {0}: status {1}, followed {2}",
                        target.Id,status.HasValue?unchecked((int)status.Value).ToString():"unknown",Array.IndexOf(active,target.Id)>=0);
                    if(target.SessionId==self.SessionId && status.HasValue && status.Value!=259)
                        Expect(Array.IndexOf(active,target.Id)<0,"ignore actual exiting process");
                }
            }
            Console.WriteLine("PASS {0} presence assertions.",count);
            return 0;
        }
    }
}
