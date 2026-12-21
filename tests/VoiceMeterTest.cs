using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace HereInk
{
    internal static class VoiceMeterTest
    {
        // Make a private, nonpersistent render session in this process. Do not
        // call Start, acquire a render buffer, write samples, or set any volume.
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class DeviceEnumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevices
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IntPtr collection);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr options, out IClient client);
        }
        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IClient
        {
            [PreserveSig] int Initialize(int shareMode, uint flags, long duration, long period, IntPtr format, ref Guid session);
            [PreserveSig] int GetBufferSize(out uint size);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint padding);
            [PreserveSig] int IsFormatSupported(int mode, IntPtr format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
        }

        static IClient OpenIdleSession()
        {
            IDevices devices = (IDevices)new DeviceEnumerator();
            IDevice device = null;
            IClient client = null;
            IntPtr format = IntPtr.Zero;
            try
            {
                Guid iid = typeof(IClient).GUID, session = Guid.NewGuid();
                Marshal.ThrowExceptionForHR(devices.GetDefaultAudioEndpoint(0, 1, out device));
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out client));
                Marshal.ThrowExceptionForHR(client.GetMixFormat(out format));
                Marshal.ThrowExceptionForHR(client.Initialize(0, 0x80000, 0, 0, format, ref session));
                IClient result = client;
                client = null;
                return result;
            }
            finally
            {
                if (client != null) Marshal.ReleaseComObject(client);
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
                if (device != null) Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(devices);
            }
        }

        static void Expect(string test, float actual, float expected)
        {
            if (actual != expected)
                throw new Exception(test + " expected " + expected + ", received " + actual);
            Console.WriteLine("OK " + test + " = " + actual);
        }

        [MTAThread]
        public static int Main()
        {
            int own = Process.GetCurrentProcess().Id;
            int[] self = { own };
            int[] other = { int.MaxValue };
            Console.WriteLine("x64={0}, CLR={1}, apartment={2}", Environment.Is64BitProcess,
                              Environment.Version, Thread.CurrentThread.GetApartmentState());
            using (VoiceMeter meter = new VoiceMeter())
            {
                Expect("null", meter.Peak(null), -1);
                Expect("empty", meter.Peak(new int[0]), -1);
                Expect("system PID excluded", meter.Peak(new[] { 0, -1 }), -1);
                Expect("unrelated PID", meter.Peak(other), -1);
                Expect("no session yet", meter.Peak(self), -1);
                IClient idle = OpenIdleSession();
                try
                {
                    Thread.Sleep(1050);
                    Expect("discovered idle render session", meter.Peak(self), 0);
                    Expect("exclude cached session immediately", meter.Peak(other), -1);
                    Expect("multiple PIDs", meter.Peak(new[] { int.MaxValue, own }), 0);
                    Expect("reordered and duplicate PIDs", meter.Peak(new[] { own, own, int.MaxValue }), 0);
                    int[] mutable = { own };
                    Expect("single PID", meter.Peak(mutable), 0);
                    mutable[0] = int.MaxValue;
                    Expect("mutated PID list", meter.Peak(mutable), -1);
                    Expect("back to test session", meter.Peak(self), 0);
                    Stopwatch watch = Stopwatch.StartNew();
                    for (int i = 0; i < 100; ++i)
                        if (meter.Peak(self) != 0) throw new Exception("cache read failed");
                    Console.WriteLine("100 cached reads in {0:0.00} ms", watch.Elapsed.TotalMilliseconds);
                    Thread.Sleep(1050);
                    Expect("refresh still matches", meter.Peak(self), 0);
                    Expect("empty clears cache", meter.Peak(new int[0]), -1);
                }
                finally { Marshal.ReleaseComObject(idle); }
                Thread.Sleep(1050);
                // The Windows audio engine can keep an inactive session alive
                // after its last client is closed. It must not report sound.
                float afterClose = meter.Peak(self);
                if (afterClose != -1 && afterClose != 0)
                    throw new Exception("unexpected activity after close");
                Console.WriteLine("OK closed client (absent or inactive) = " + afterClose);
                Expect("no longer in target PID list", meter.Peak(other), -1);
                meter.Dispose();
                Expect("disposed", meter.Peak(self), -1);
            }
            return 0;
        }
    }
}
