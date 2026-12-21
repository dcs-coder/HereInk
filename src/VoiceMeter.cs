using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace HereInk
{
    // Call Peak and Dispose on the same MTA worker. No audio samples are read.
    internal sealed class VoiceMeter : IDisposable
    {
        const int Render = 0, Capture = 1;
        const uint ActiveDevices = 1, ClsctxAll = 23;
        const int Inactive = 0, Active = 1;
        readonly HashSet<int> pids = new HashSet<int>();
        readonly List<ISession2> sessions = new List<ISession2>();
        int refreshed;
        bool disposed;

        // Returns -1 if unavailable, otherwise the loudest matching render session (0..1).
        internal float Peak(int[] skydivePids)
        {
            if (disposed) return -1;
            if (skydivePids == null || skydivePids.Length == 0)
            {
                Reset();
                return -1;
            }
            if (!pids.SetEquals(skydivePids) || unchecked((uint)(Environment.TickCount - refreshed)) >= (sessions.Count == 0 ? 250u : 950u))
            {
                Reset();
                pids.UnionWith(skydivePids);
                if (pids.Count > 0) Discover(Render);
                refreshed = Environment.TickCount;
            }

            float peak = -1;
            for (int i = sessions.Count - 1; i >= 0; --i)
            {
                float value = Read(sessions[i]);
                if (value >= 0) peak = Math.Max(peak, value);
                else
                {
                    Release(sessions[i]);
                    sessions.RemoveAt(i);
                }
            }
            return peak;
        }

        // A fresh snapshot only. Do not open a capture client, query a meter
        // or keep input sessions alive in the render cache.
        internal static bool HasActiveCapture(int[] skydivePids)
        {
            if (skydivePids == null || skydivePids.Length == 0) return false;
            using (var snapshot = new VoiceMeter())
            {
                snapshot.pids.UnionWith(skydivePids);
                return snapshot.Discover(Capture);
            }
        }

        internal static bool IsTarget(HashSet<int> targets, int result, int pid)
        {
            // AUDCLNT_S_NO_SINGLE_PROCESS returns the creator PID even for a
            // shared session. Only accept S_OK, never infer ownership from a name.
            return result == 0 && pid > 0 && targets.Contains(pid);
        }

        internal static bool IsRunning(int result, int state)
        {
            return result == 0 && state == Active;
        }

        bool Matches(ISession2 session)
        {
            int pid;
            return session != null && IsTarget(pids, session.GetProcessId(out pid), pid);
        }

        float Read(ISession2 session)
        {
            try
            {
                int state;
                if (!Matches(session) || session.GetState(out state) != 0) return -1;
                if (state != Inactive && state != Active) return -1; // expired
                // QI on the session only. Never query a meter on an endpoint.
                IMeter meter = session as IMeter;
                float v;
                if (meter != null && meter.GetPeakValue(out v) == 0 && v >= 0 && v <= 1)
                    return state == Active ? v : 0;
            }
            catch (COMException) { }
            catch (InvalidComObjectException) { }
            return -1;
        }

        // Render collects matching controls for peak queries. Capture returns
        // as soon as an actively running, single-owner input session is found.
        bool Discover(int flow)
        {
            IDevices devices = null;
            ICollectionOfDevices endpoints = null;
            try
            {
                devices = (IDevices)new DeviceEnumerator();
                uint count;
                if (devices.EnumAudioEndpoints(flow, ActiveDevices, out endpoints) != 0 ||
                    endpoints == null || endpoints.GetCount(out count) != 0) return false;
                for (uint i = 0; i < count; ++i)
                    if (DiscoverEndpoint(endpoints, i, flow)) return true;
            }
            catch (COMException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidCastException) { }
            catch (InvalidComObjectException) { }
            finally { Release(endpoints); Release(devices); }
            return false;
        }

        bool DiscoverEndpoint(ICollectionOfDevices endpoints, uint index, int flow)
        {
            IDevice device = null;
            IManager manager = null;
            ISessions list = null;
            try
            {
                Guid iid = typeof(IManager).GUID;
                int count;
                if (endpoints.Item(index, out device) != 0 || device == null ||
                    device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out manager) != 0 || manager == null ||
                    manager.GetSessionEnumerator(out list) != 0 || list == null ||
                    list.GetCount(out count) != 0) return false;
                for (int i = 0; i < count; ++i)
                {
                    ISession raw = null;
                    try
                    {
                        if (list.GetSession(i, out raw) != 0) continue;
                        ISession2 control = raw as ISession2;
                        if (!Matches(control)) continue;
                        if (flow == Capture)
                        {
                            int state;
                            if (IsRunning(control.GetState(out state), state)) return true;
                            continue;
                        }
                        sessions.Add(control);
                        // All interface casts share the same RCW. Transfer this
                        // GetSession reference to the cache, and release it once.
                        raw = null;
                    }
                    catch (COMException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (InvalidComObjectException) { }
                    finally { Release(raw); }
                }
            }
            catch (COMException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidCastException) { }
            catch (InvalidComObjectException) { }
            finally { Release(list); Release(manager); Release(device); }
            return false;
        }

        static void Release(object instance)
        {
            if (instance == null) return;
            try { Marshal.ReleaseComObject(instance); }
            catch (InvalidComObjectException) { }
        }

        void Reset()
        {
            foreach (ISession2 session in sessions) Release(session);
            sessions.Clear();
            pids.Clear();
        }

        public void Dispose()
        {
            disposed = true;
            Reset();
        }

        // Vtable prefixes in Windows SDK order (mmdeviceapi.h, audiopolicy.h,
        // endpointvolume.h). No setters or notification callbacks are invoked.
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class DeviceEnumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevices
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out ICollectionOfDevices devices);
        }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICollectionOfDevices
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IDevice device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr options, out IManager manager);
        }
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IManager
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr id, uint flags, out IntPtr control);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr id, uint flags, out IntPtr volume);
            [PreserveSig] int GetSessionEnumerator(out ISessions sessions);
        }
        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISessions
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, out ISession session);
        }
        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISession { }
        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISession2
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName(out IntPtr result);
            [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
            [PreserveSig] int GetIconPath(out IntPtr result);
            [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
            [PreserveSig] int GetGroupingParam(out Guid result);
            [PreserveSig] int SetGroupingParam(ref Guid group, IntPtr context);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr callback);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr callback);
            [PreserveSig] int GetSessionIdentifier(out IntPtr result);
            [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr result);
            [PreserveSig] int GetProcessId(out int pid);
        }
        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMeter
        {
            [PreserveSig] int GetPeakValue(out float value);
        }
    }
}
