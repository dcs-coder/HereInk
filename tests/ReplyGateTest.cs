// Deterministic unit tests for ReplyGate. Timestamps are virtual milliseconds.
// No real timers, process discovery, audio devices, UI or files are used.
namespace HereInk
{
    using System;

    public static class ReplyGateTest
    {
        private const float Loud = .12f;
        private static int total, failures;

        private static void Expect(bool condition, string name)
        {
            ++total;
            if (!condition) ++failures;
            Console.WriteLine((condition ? "OK   " : "FAIL ") + name);
        }

        private static void Feed(ReplyGate g, long first, int count, float peak, int period = 80)
        {
            for (int i = 0; i < count; ++i) g.Sample(first + i * period, peak);
        }

        private static ReplyGate Ready()
        {
            var g = new ReplyGate();
            Feed(g, 0, 6, 0f); // 0 through 400
            g.NewStroke(420);
            return g;
        }

        private static void NoReply()
        {
            var g = new ReplyGate();
            g.NewStroke(0);
            g.Pin(10);
            Expect(!g.Check(120000), "elapsed time alone never clears a mark");
            g = new ReplyGate();
            g.NewStroke(0);
            g.Pin(10);
            Feed(g, 20, 32, -1f);
            Feed(g, 2580, 12, float.NaN);
            Expect(!g.Check(3500), "missing audio session and NaN do not clear");
            Feed(g, 3540, 128, .0039f);
            Expect(!g.Check(120000), "sub-threshold samples remain silent");
            g = new ReplyGate();
            Feed(g, 0, 7, 0f);
            Feed(g, 560, 14, Loud);
            g.Pin(1660);
            Expect(!g.Check(3000), "no response can be detected before a stroke");
        }

        private static void ExistingSpeech()
        {
            var g = new ReplyGate();
            Feed(g, 0, 7, 0f);
            Feed(g, 560, 8, Loud);
            g.NewStroke(1150);
            g.Pin(1190);
            Feed(g, 1200, 25, Loud);
            Expect(!g.Check(3200), "ongoing speech predating the mark does not clear it");
            Feed(g, 3200, 5, 0f); // 320 ms of measured quiet
            Feed(g, 3599, 10, Loud);
            Expect(!g.Check(4450), "a brief gap in existing speech is not a new reply");
            Feed(g, 4500, 6, 0f);
            Feed(g, 4980, 7, Loud);
            Expect(!g.Check(5880), "a 480 ms breath in an earlier answer is ignored");
            Feed(g, 6000, 11, 0f);
            Feed(g, 6880, 5, Loud);
            Expect(g.Check(7780), "a later distinct reply qualifies");

            g = new ReplyGate();
            Feed(g, 0, 6, 0f);
            g.NewStroke(540);
            g.Pin(560);
            // A queued sample arrives after the UI event but predates it.
            Feed(g, 480, 16, Loud);
            Expect(!g.Check(2600), "a delayed pre-stroke audio sample blocks the old utterance");
        }

        private static void RejectBursts()
        {
            var g = Ready();
            g.Pin(450);
            g.Sample(480, Loud);
            Feed(g, 560, 15, 0f);
            Expect(!g.Check(5000), "isolated click is ignored");
            g = Ready();
            g.Pin(450);
            Feed(g, 480, 6, Loud, 60);
            Expect(!g.Check(5000), "many loud samples shorter than 320 ms are ignored");
            g = Ready();
            g.Pin(450);
            Feed(g, 480, 4, Loud, 120);
            g.Sample(840, Loud);
            g.Sample(830, Loud);
            Expect(!g.Check(5000), "four peaks plus repeated or out-of-order samples do not qualify");
            g = Ready();
            g.Pin(450);
            Feed(g, 480, 3, Loud);
            Feed(g, 886, 3, Loud); // 246 ms after the latest loud sample
            Expect(!g.Check(5000), "widely separated short sounds are not joined");
            g = Ready();
            g.Pin(450);
            Feed(g, 480, 3, Loud);
            g.Sample(720, 0f);
            Feed(g, 800, 2, Loud);
            Expect(g.Check(1400), "a brief dip within a qualifying reply is tolerated");
        }

        private static void ReleaseTiming()
        {
            var g = Ready();
            Feed(g, 480, 5, Loud);
            Expect(!g.Check(2000), "a confirmed reply never clears while drawing");
            g.Pin(2010);
            Expect(!g.Check(2859), "mark remains visible for at least 850 ms after release");
            Expect(g.Check(2860), "mark can clear after the post-release interval");
            g = Ready();
            g.Pin(450);
            Feed(g, 480, 5, .004f);
            Expect(!g.Check(1379), "onset delay of 900 ms is also enforced");
            Expect(g.Check(1380), "five peaks spanning 320 ms meet the detection threshold");
        }

        private static void SessionTransitions()
        {
            var g = new ReplyGate();
            g.NewStroke(0);
            g.Pin(25);
            Feed(g, 0, 9, -1f);
            Feed(g, 720, 5, Loud);
            Expect(g.Check(1620), "first audio session created with speech after a long absence");
            g = new ReplyGate();
            g.NewStroke(0);
            g.Pin(25);
            Feed(g, 0, 8, -1f);
            Feed(g, 640, 10, Loud);
            Expect(!g.Check(2000), "brief absence before first audio does not imply quiet");
            g = Ready();
            g.Pin(450);
            Feed(g, 480, 3, Loud);
            Feed(g, 720, 10, -1f);
            Feed(g, 1520, 8, Loud);
            Expect(!g.Check(2150), "lost session cannot convert resumed speech to a new reply");
            Feed(g, 2160, 6, 0f);
            Feed(g, 2640, 5, Loud);
            Expect(g.Check(3540), "fresh silence restores the gate after session loss");
            g = Ready();
            g.Pin(450);
            Feed(g, 901, 12, Loud);
            Expect(!g.Check(3000), "a sampling pause over 500 ms invalidates prior quiet");
        }

        private static void StrokeReplacement()
        {
            var g = Ready();
            g.Pin(450);
            Feed(g, 480, 4, Loud);
            g.NewStroke(730);
            g.Pin(750);
            Feed(g, 800, 14, Loud);
            Expect(!g.Check(1880), "a new stroke discards incomplete recognition and continued speech");
            Feed(g, 1920, 6, 0f);
            Feed(g, 2400, 5, Loud);
            Expect(g.Check(3300), "next independent reply may clear the replacement mark");
            g = Ready();
            g.Pin(450);
            Feed(g, 480, 5, Loud);
            g.NewStroke(820);
            Expect(!g.Check(2000), "a new stroke cancels the previous pending clear and pin");
            g.Pin(2100);
            Expect(!g.Check(4000), "releasing the new stroke does not reactivate a stale reply");

            // Regression: recognition occurs at 800. Continued audio must be
            // remembered even between a candidate and its delayed clear.
            g = Ready();
            g.Pin(450);
            Feed(g, 480, 10, Loud); // still talking at 1200
            g.NewStroke(1240);
            g.Pin(1260);
            Feed(g, 1280, 16, Loud);
            Expect(!g.Check(2600), "same utterance cannot clear the next stroke 440 ms after recognition");
            Feed(g, 2640, 6, 0f);
            Feed(g, 3120, 5, Loud);
            Expect(g.Check(4020), "the replacement mark still accepts a subsequent reply");
        }

        private static void StateReset()
        {
            var g = Ready();
            g.Pin(450);
            Feed(g, 480, 5, Loud);
            Expect(g.Check(1500), "reset test starts from a confirmed reply");
            g.Reset();
            Expect(!g.Check(1501), "reset revokes a confirmed reply");
            g.NewStroke(0);
            g.Pin(30);
            Feed(g, 80, 18, Loud);
            Expect(!g.Check(2200), "reset removes old quiet and session state");
            g.Reset();
            g.NewStroke(0);
            Feed(g, 0, 9, -1f);
            Feed(g, 720, 5, Loud);
            Expect(!g.Check(1700), "reset does not retain a prior release time");
            g.Pin(1800);
            Expect(g.Check(2650), "gate accepts a fresh virtual timeline after reset");
        }

        public static int Main()
        {
            NoReply();
            ExistingSpeech();
            RejectBursts();
            ReleaseTiming();
            SessionTransitions();
            StrokeReplacement();
            StateReset();
            Console.WriteLine("{0}/{1} assertions passed.", total - failures, total);
            return failures == 0 ? 0 : 1;
        }
    }
}
