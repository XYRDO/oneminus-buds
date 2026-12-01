using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace OneMinusBuds.Audio;

public sealed record AudioAppSessionDto(
    string Key,
    uint ProcessId,
    string ProcessName,
    string DisplayTitle,
    string State,
    string ChannelMode,
    float LeftVolume,
    float RightVolume,
    int ChannelCount,
    int SessionCount);

public sealed record AudioSessionsResponse(
    bool Supported,
    string DeviceName,
    string? Error,
    List<AudioAppSessionDto> Sessions);

/// <summary>
/// Controls per-application Left/Right stereo balance via Windows Core Audio (WASAPI IChannelAudioVolume).
/// Works cleanly across independent desktop processes (e.g., Edge, Chrome, Spotify, VLC, scrcpy).
/// </summary>
public static class PerAppAudioSplitter
{
    private const int ERender = 0;
    private const int EMultimedia = 1;
    private const int ClsCtxAll = 23;
    private static readonly Guid IidIAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    private static readonly Dictionary<string, string> FriendlyProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["msedge"] = "Microsoft Edge",
        ["chrome"] = "Google Chrome",
        ["firefox"] = "Mozilla Firefox",
        ["brave"] = "Brave Browser",
        ["opera"] = "Opera Browser",
        ["spotify"] = "Spotify",
        ["vlc"] = "VLC Media Player",
        ["scrcpy"] = "scrcpy (Phone Audio)",
        ["discord"] = "Discord",
        ["ms-teams"] = "Microsoft Teams",
        ["teams"] = "Microsoft Teams",
        ["zoom"] = "Zoom",
        ["audacity"] = "Audacity",
        ["foobar2000"] = "foobar2000",
        ["musicbee"] = "MusicBee"
    };

    public static AudioSessionsResponse GetActiveSessions()
    {
        try
        {
            return RunOnMta(() => EnumerateSessionsInternal());
        }
        catch (Exception ex)
        {
            return new AudioSessionsResponse(false, "Unavailable", ex.Message, new List<AudioAppSessionDto>());
        }
    }

    public static (bool Ok, string Message, AudioSessionsResponse Snapshot) SetAppChannelMode(
        string? key,
        uint processId,
        string? processName,
        string mode)
    {
        string normMode = (mode ?? "both").Trim().ToLowerInvariant();
        if (normMode is not ("left" or "both" or "right"))
            return (false, $"Invalid channel mode '{mode}'. Expected left, both, or right.", GetActiveSessions());

        try
        {
            int updated = RunOnMta(() => ApplyChannelModeInternal(key, processId, processName, normMode));
            var snap = GetActiveSessions();
            if (updated == 0)
                return (false, "No matching active audio session found. Start audio playback in that app and click Refresh.", snap);

            string label = normMode switch
            {
                "left" => "Left Ear only",
                "right" => "Right Ear only",
                _ => "Both Ears (Stereo)"
            };
            return (true, $"Routed {processName ?? key ?? "app"} to {label}.", snap);
        }
        catch (Exception ex)
        {
            return (false, $"Audio routing error: {ex.Message}", GetActiveSessions());
        }
    }

    public static (bool Ok, string Message, AudioSessionsResponse Snapshot) ResetAllToBoth()
    {
        try
        {
            int updated = RunOnMta(() => ResetAllInternal());
            var snap = GetActiveSessions();
            return (true, $"Restored {updated} audio stream(s) to balanced stereo (Both Ears).", snap);
        }
        catch (Exception ex)
        {
            return (false, $"Reset failed: {ex.Message}", GetActiveSessions());
        }
    }

    private static T RunOnMta<T>(Func<T> fn)
    {
        if (System.Threading.Thread.CurrentThread.GetApartmentState() == System.Threading.ApartmentState.MTA)
            return fn();

        T result = default!;
        Exception? error = null;
        var t = new System.Threading.Thread(() =>
        {
            try { result = fn(); }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(System.Threading.ApartmentState.MTA);
        t.IsBackground = true;
        t.Start();
        t.Join();
        if (error != null) throw new InvalidOperationException(error.Message, error);
        return result;
    }

    private static string ResolveFriendlyEndpointName(IMMDevice? device)
    {
        try
        {
            // PKEY_Device_FriendlyName = {a45c254e-df1c-4efd-8020-67d146a850e0}, 14
            if (device != null && device.OpenPropertyStore(0, out var store) == 0 && store != null)
            {
                try
                {
                    var key = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
                    if (store.GetValue(ref key, out var pv) == 0)
                    {
                        try
                        {
                            string? val = pv.GetString();
                            if (!string.IsNullOrWhiteSpace(val)) return val;
                        }
                        finally
                        {
                            PropVariant.Clear(ref pv);
                        }
                    }
                }
                finally
                {
                    Marshal.FinalReleaseComObject(store);
                }
            }
        }
        catch { }
        return "Default Windows Audio Device";
    }

    private static AudioSessionsResponse EnumerateSessionsInternal()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDevice? device = null;
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessionEnum = null;

        try
        {
            int hr = enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device);
            if (hr != 0 || device == null)
                return new AudioSessionsResponse(false, "No Audio Output Device", $"GetDefaultAudioEndpoint HRESULT 0x{hr:X8}", new List<AudioAppSessionDto>());

            string endpointName = ResolveFriendlyEndpointName(device);
            var iid = IidIAudioSessionManager2;
            hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object mgrObj);
            if (hr != 0 || mgrObj == null)
                return new AudioSessionsResponse(false, endpointName, $"Activate HRESULT 0x{hr:X8}", new List<AudioAppSessionDto>());

            mgr = (IAudioSessionManager2)mgrObj;
            hr = mgr.GetSessionEnumerator(out sessionEnum);
            if (hr != 0 || sessionEnum == null)
                return new AudioSessionsResponse(false, endpointName, $"GetSessionEnumerator HRESULT 0x{hr:X8}", new List<AudioAppSessionDto>());

            sessionEnum.GetCount(out int count);
            var grouped = new Dictionary<string, SessionGroup>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (sessionEnum.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                    ctrl.GetState(out var st);
                    if (st == AudioSessionState.Expired) continue;

                    var ctrl2 = ctrl as IAudioSessionControl2;
                    if (ctrl2 == null) continue;
                    if (ctrl2.IsSystemSoundsSession() == 0) continue; // S_OK (0) = system sounds

                    ctrl2.GetProcessId(out uint pid);
                    if (pid == 0) continue;

                    string procName = ResolveProcessName(pid, ctrl);
                    if (string.IsNullOrWhiteSpace(procName) || procName.Equals("Idle", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string friendlyTitle = FriendlyProcessNames.TryGetValue(procName, out var mapped)
                        ? mapped
                        : procName;

                    float lVol = 1.0f, rVol = 1.0f;
                    int chanCount = 2;
                    if (ctrl is IChannelAudioVolume chanVol && chanVol.GetChannelCount(out uint cc) == 0 && cc >= 2)
                    {
                        chanCount = (int)cc;
                        var vols = new float[cc];
                        if (chanVol.GetAllVolumes(cc, vols) == 0)
                        {
                            lVol = vols[0];
                            rVol = vols[1];
                        }
                    }

                    string groupKey = procName.ToLowerInvariant();
                    if (!grouped.TryGetValue(groupKey, out var g))
                    {
                        g = new SessionGroup(groupKey, pid, procName, friendlyTitle, st, lVol, rVol, chanCount, 1);
                        grouped[groupKey] = g;
                    }
                    else
                    {
                        g.SessionCount++;
                        if (st == AudioSessionState.Active && g.State != AudioSessionState.Active)
                        {
                            g.State = AudioSessionState.Active;
                            g.ProcessId = pid;
                            g.Left = lVol;
                            g.Right = rVol;
                            g.ChannelCount = chanCount;
                        }
                    }
                }
                finally
                {
                    if (ctrl != null) Marshal.ReleaseComObject(ctrl);
                }
            }

            var list = grouped.Values
                .OrderByDescending(g => g.State == AudioSessionState.Active ? 1 : 0)
                .ThenBy(g => g.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                .Select(g => new AudioAppSessionDto(
                    g.Key,
                    g.ProcessId,
                    g.ProcessName,
                    g.DisplayTitle,
                    g.State == AudioSessionState.Active ? "Active" : "Idle",
                    ClassifyChannelMode(g.Left, g.Right),
                    MathF.Round(g.Left, 2),
                    MathF.Round(g.Right, 2),
                    g.ChannelCount,
                    g.SessionCount))
                .ToList();

            return new AudioSessionsResponse(true, endpointName, null, list);
        }
        finally
        {
            if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
            if (mgr != null) Marshal.ReleaseComObject(mgr);
            if (device != null) Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private static int ApplyChannelModeInternal(string? key, uint processId, string? processName, string mode)
    {
        return MutateMatchingSessions(
            match: (pid, procName) =>
                (!string.IsNullOrWhiteSpace(processName) && procName.Equals(processName, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(key) && procName.Equals(key, StringComparison.OrdinalIgnoreCase)) ||
                (processId > 0 && pid == processId),
            mode: mode);
    }

    private static int ResetAllInternal()
    {
        return MutateMatchingSessions((_, _) => true, "both");
    }

    private static int MutateMatchingSessions(Func<uint, string, bool> match, string mode)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDevice? device = null;
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessionEnum = null;
        int changed = 0;

        try
        {
            if (enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device) != 0 || device == null)
                return 0;

            var iid = IidIAudioSessionManager2;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object mgrObj) != 0 || mgrObj == null)
                return 0;

            mgr = (IAudioSessionManager2)mgrObj;
            if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null)
                return 0;

            sessionEnum.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (sessionEnum.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                    ctrl.GetState(out var st);
                    if (st == AudioSessionState.Expired) continue;

                    var ctrl2 = ctrl as IAudioSessionControl2;
                    if (ctrl2 == null || ctrl2.IsSystemSoundsSession() == 0) continue;

                    ctrl2.GetProcessId(out uint pid);
                    if (pid == 0) continue;
                    string procName = ResolveProcessName(pid, ctrl);
                    if (!match(pid, procName)) continue;

                    if (ctrl is IChannelAudioVolume chanVol && chanVol.GetChannelCount(out uint cc) == 0 && cc >= 2)
                    {
                        var vols = new float[cc];
                        for (uint c = 0; c < cc; c++)
                        {
                            if (mode == "both")
                            {
                                vols[c] = 1.0f;
                            }
                            else if (mode == "left")
                            {
                                // Left speaker channels in standard layouts: 0 (FL), 4 (RL), 6 (SL)
                                vols[c] = (c == 0 || c == 4 || c == 6) ? 1.0f : 0.0f;
                            }
                            else // right
                            {
                                // Right speaker channels in standard layouts: 1 (FR), 5 (RR), 7 (SR)
                                vols[c] = (c == 1 || c == 5 || c == 7) ? 1.0f : 0.0f;
                            }
                        }

                        int hr = chanVol.SetAllVolumes(cc, vols, Guid.Empty);
                        if (hr == 0) changed++;
                    }
                }
                finally
                {
                    if (ctrl != null) Marshal.ReleaseComObject(ctrl);
                }
            }
        }
        finally
        {
            if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
            if (mgr != null) Marshal.ReleaseComObject(mgr);
            if (device != null) Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(enumerator);
        }

        return changed;
    }

    private static string ResolveProcessName(uint pid, IAudioSessionControl ctrl)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            if (!string.IsNullOrWhiteSpace(p.ProcessName)) return p.ProcessName;
        }
        catch { }

        try
        {
            if (ctrl.GetDisplayName(out string dn) == 0 && !string.IsNullOrWhiteSpace(dn))
                return dn;
        }
        catch { }

        return $"pid-{pid}";
    }

    private static string ClassifyChannelMode(float left, float right)
    {
        if (left > 0.1f && right <= 0.05f) return "left";
        if (right > 0.1f && left <= 0.05f) return "right";
        return "both";
    }

    private sealed class SessionGroup
    {
        public string Key { get; }
        public uint ProcessId { get; set; }
        public string ProcessName { get; }
        public string DisplayTitle { get; }
        public AudioSessionState State { get; set; }
        public float Left { get; set; }
        public float Right { get; set; }
        public int ChannelCount { get; set; }
        public int SessionCount { get; set; }

        public SessionGroup(string key, uint pid, string procName, string title, AudioSessionState state, float left, float right, int chanCount, int count)
        {
            Key = key;
            ProcessId = pid;
            ProcessName = procName;
            DisplayTitle = title;
            State = state;
            Left = left;
            Right = right;
            ChannelCount = chanCount;
            SessionCount = count;
        }
    }

    // Core Audio COM Interop Definitions
    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
    }

    [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
        public PropertyKey(Guid fmtid, uint pid) { this.fmtid = fmtid; this.pid = pid; }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointerValue;

        public string? GetString() => vt == 31 && pointerValue != IntPtr.Zero ? Marshal.PtrToStringUni(pointerValue) : null;

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant pvar);

        public static void Clear(ref PropVariant pv)
        {
            try { _ = PropVariantClear(ref pv); } catch { }
        }
    }

    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl([MarshalAs(UnmanagedType.LPStruct)] Guid AudioSessionGuid, int StreamFlags, out object SessionControl);
        [PreserveSig] int GetSimpleAudioVolume([MarshalAs(UnmanagedType.LPStruct)] Guid AudioSessionGuid, int StreamFlags, out object AudioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        [PreserveSig] int RegisterSessionNotification(object SessionNotification);
        [PreserveSig] int UnregisterSessionNotification(object SessionNotification);
        [PreserveSig] int RegisterDuckNotification(string SessionID, object DuckNotification);
        [PreserveSig] int UnregisterDuckNotification(object DuckNotification);
    }

    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int SessionCount);
        [PreserveSig] int GetSession(int SessionIndex, out IAudioSessionControl Session);
    }

    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out AudioSessionState pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, [MarshalAs(UnmanagedType.LPStruct)] Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, [MarshalAs(UnmanagedType.LPStruct)] Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam([MarshalAs(UnmanagedType.LPStruct)] Guid Override, [MarshalAs(UnmanagedType.LPStruct)] Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(object NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(object NewNotifications);
    }

    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // Inherited IAudioSessionControl slots 3..11
        [PreserveSig] int GetState(out AudioSessionState pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, [MarshalAs(UnmanagedType.LPStruct)] Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, [MarshalAs(UnmanagedType.LPStruct)] Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam([MarshalAs(UnmanagedType.LPStruct)] Guid Override, [MarshalAs(UnmanagedType.LPStruct)] Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(object NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(object NewNotifications);
        // IAudioSessionControl2 slots 12..16
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [Guid("1C158861-B533-4B30-B1CF-E853E51C59B8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IChannelAudioVolume
    {
        [PreserveSig] int GetChannelCount(out uint channelCount);
        [PreserveSig] int SetChannelVolume(uint channelNumber, float level, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int GetChannelVolume(uint channelNumber, out float level);
        [PreserveSig] int SetAllVolumes(uint channelCount, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] volumes, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int GetAllVolumes(uint channelCount, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] volumes);
    }

    private enum AudioSessionState
    {
        Inactive = 0,
        Active = 1,
        Expired = 2
    }
}
