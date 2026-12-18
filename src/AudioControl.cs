using System.Runtime.InteropServices;

namespace TouchPanel;

// Windows Core Audio: default speaker volume/mute, microphone mute, list and switch playback devices.
static class AudioControl
{
    public record Device(string Id, string Name);

    const int eRender = 0, eCapture = 1, eConsole = 0, eMultimedia = 1, eCommunications = 2, DEVICE_STATE_ACTIVE = 1, CLSCTX_ALL = 23;
    static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    static PROPERTYKEY PKEY_FriendlyName = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };

    static IMMDeviceEnumerator Enumerator() => (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();

    static IMMDevice Default(int flow, int role)
    {
        return Enumerator().GetDefaultAudioEndpoint(flow, role, out var dev) == 0 ? dev : null;
    }

    static IAudioEndpointVolume Volume(IMMDevice dev)
    {
        if (dev == null) return null;
        var iid = IID_IAudioEndpointVolume;
        return dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o) == 0 ? (IAudioEndpointVolume)o : null;
    }

    static string Name(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(0, out var store) != 0) return "?";
        var key = PKEY_FriendlyName;
        if (store.GetValue(ref key, out var pv) != 0) return "?";
        try { return pv.vt == 31 ? Marshal.PtrToStringUni(pv.p) : "?"; } finally { PropVariantClear(ref pv); }
    }

    static string Id(IMMDevice dev) => dev.GetId(out string id) == 0 ? id : null;

    public static List<Device> PlaybackDevices()
    {
        var list = new List<Device>();
        if (Enumerator().EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out var col) != 0) return list;
        col.GetCount(out int n);
        for (int i = 0; i < n; i++) if (col.Item(i, out var d) == 0) list.Add(new Device(Id(d), Name(d)));
        return list;
    }

    public static Device DefaultPlayback() { var d = Default(eRender, eMultimedia); return d == null ? null : new Device(Id(d), Name(d)); }

    /// <summary>Same roles as GamingMode.ps1: console + multimedia. Communications (calls) is left alone.</summary>
    public static void SetDefaultPlayback(string id)
    {
        var pc = (IPolicyConfig)new CPolicyConfigClient();
        pc.SetDefaultEndpoint(id, eConsole);
        pc.SetDefaultEndpoint(id, eMultimedia);
    }

    public static (float level, bool muted) SpeakerState()
    {
        var v = Volume(Default(eRender, eMultimedia));
        if (v == null) return (0, true);
        v.GetMasterVolumeLevelScalar(out float level); v.GetMute(out bool m);
        return (level, m);
    }

    public static void SetSpeakerVolume(float level)
    {
        var v = Volume(Default(eRender, eMultimedia)); if (v == null) return;
        var g = Guid.Empty; v.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref g);
        if (level > 0) v.SetMute(false, ref g);
    }

    public static void ToggleSpeakerMute()
    {
        var v = Volume(Default(eRender, eMultimedia)); if (v == null) return;
        var g = Guid.Empty; v.GetMute(out bool m); v.SetMute(!m, ref g);
    }

    /// <summary>The microphone used for calls (communications role). Null if there is none.</summary>
    public static bool? MicMuted()
    {
        var v = Volume(Default(eCapture, eCommunications)); if (v == null) return null;
        v.GetMute(out bool m); return m;
    }

    public static void ToggleMicMute()
    {
        // Mute both the call microphone and the default one, so it holds whatever app is listening.
        var g = Guid.Empty;
        var comm = Volume(Default(eCapture, eCommunications)); if (comm == null) return;
        comm.GetMute(out bool m);
        comm.SetMute(!m, ref g);
        Volume(Default(eCapture, eConsole))?.SetMute(!m, ref g);
    }

    // ---------------- volume per app (the Windows volume mixer) ----------------
    public record AppAudio(string Key, string Name, int Volume, bool Muted, bool Playing);
    static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    // Audio sessions live in the multi-threaded COM apartment, and ISimpleAudioVolume has no proxy into the panel's
    // single-threaded UI thread (QueryInterface there fails with E_NOINTERFACE). So all mixer work runs on a pool (MTA) thread.
    static readonly HashSet<string> logged = new();
    static void LogOnce(string m) { lock (logged) if (logged.Add(m)) Program.Log(m); }
    static T OnMta<T>(Func<T> f) => Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA ? f() : Task.Run(f).GetAwaiter().GetResult();

    /// <summary>Programs with an audio session on any active playback device, one entry per program
    /// (all its sessions together). Key = process name ("system" for Windows' own sounds).</summary>
    public static List<AppAudio> AppSessions(Func<int, string> friendlyName) => OnMta(() =>
    {
        var groups = new Dictionary<string, (string name, float vol, bool allMuted, bool playing)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (ctl, key, pid) in Sessions())
        {
            try
            {
                if (!TryGetLevel(ctl, out float level, out bool m)) { LogOnce("mixer: no volume control on the session of " + key); continue; }
                if (savedLevels.ContainsKey(key)) m = true;            // muted here (channel volumes at 0)
                ctl.GetState(out int st);
                string name = key == "system" ? "System sounds" : friendlyName(pid);
                groups[key] = groups.TryGetValue(key, out var g)
                    ? (g.name, Math.Max(g.vol, level), g.allMuted && m, g.playing || st == 1)
                    : (name, level, m, st == 1);
            }
            catch (Exception ex) { LogOnce("mixer session: " + ex.Message); }   // one odd session must not hide the others
        }
        return groups.Select(kv => new AppAudio(kv.Key, kv.Value.name, (int)Math.Round((kv.Value.allMuted && savedLevels.TryGetValue(kv.Key, out var sv) ? sv : kv.Value.vol) * 100), kv.Value.allMuted, kv.Value.playing))
            .OrderByDescending(a => a.Playing).ThenBy(a => a.Key == "system").ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    });

    public static void SetAppVolume(string key, float level) => OnMta(() =>
    {
        level = Math.Clamp(level, 0f, 1f);
        savedLevels.Remove(key);
        foreach (var (ctl, k, _) in Sessions())
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase)) { try { SetLevel(ctl, level, level == 0 ? null : false); } catch { } }
        return 0;
    });

    public static void ToggleAppMute(string key) => OnMta(() =>
    {
        var list = Sessions().Where(s => s.key.Equals(key, StringComparison.OrdinalIgnoreCase)).Select(s => s.ctl).ToList();
        if (list.Count == 0) return 0;
        if (savedLevels.TryGetValue(key, out float back))
        {
            savedLevels.Remove(key);                                   // unmute: the level from before the mute
            foreach (var c in list) { try { SetLevel(c, back, false); } catch { } }
            return 0;
        }
        if (list[0] is ISimpleAudioVolume)                             // Windows with the usual session volume: real mute
        {
            bool allMuted = list.All(c => c is ISimpleAudioVolume v && v.GetMute(out bool m) == 0 && m);
            var g = Guid.Empty;
            foreach (var c in list) { try { ((ISimpleAudioVolume)c).SetMute(!allMuted, ref g); } catch { } }
            return 0;
        }
        float cur = list.Select(c => TryGetLevel(c, out float l, out _) ? l : 0).DefaultIfEmpty(0).Max();
        savedLevels[key] = cur > 0 ? cur : 1f;                         // mute: channel volumes to 0, remember the level
        foreach (var c in list) { try { SetLevel(c, 0, null); } catch { } }
        return 0;
    });

    // Session volume: ISimpleAudioVolume where Windows offers it on other programs' sessions; some Windows 11 builds
    // (seen on 26300) only offer IChannelAudioVolume there, so then the channel volumes are used and the panel does mute.
    static readonly Dictionary<string, float> savedLevels = new(StringComparer.OrdinalIgnoreCase);

    static bool TryGetLevel(IAudioSessionControl2 ctl, out float level, out bool muted)
    {
        level = 0; muted = false;
        if (ctl is ISimpleAudioVolume v && v.GetMasterVolume(out level) == 0) { v.GetMute(out muted); return true; }
        if (ctl is IChannelAudioVolume c && c.GetChannelCount(out uint n) == 0 && n > 0)
        {
            var a = new float[n];
            if (c.GetAllVolumes(n, a) != 0) return false;
            level = a.Max(); return true;
        }
        return false;
    }

    static void SetLevel(IAudioSessionControl2 ctl, float level, bool? mute)
    {
        var g = Guid.Empty;
        if (ctl is ISimpleAudioVolume v) { v.SetMasterVolume(level, ref g); if (mute is bool m) v.SetMute(m, ref g); return; }
        if (ctl is IChannelAudioVolume c && c.GetChannelCount(out uint n) == 0 && n > 0)
            c.SetAllVolumes(n, Enumerable.Repeat(level, (int)n).ToArray(), ref g);
    }

    // Every non-expired session on every active playback device, with its program's key and process id.
    static List<(IAudioSessionControl2 ctl, string key, int pid)> Sessions()
    {
        var list = new List<(IAudioSessionControl2, string, int)>();
        if (Enumerator().EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out var col) != 0) return list;
        col.GetCount(out int n);
        for (int i = 0; i < n; i++)
        {
            if (col.Item(i, out var dev) != 0) continue;
            var iid = IID_IAudioSessionManager2;
            if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o) != 0) continue;
            if (((IAudioSessionManager2)o).GetSessionEnumerator(out var en) != 0) continue;
            en.GetCount(out int sc);
            for (int j = 0; j < sc; j++)
            {
                try
                {
                    if (en.GetSession(j, out var ctl) != 0) continue;
                    ctl.GetState(out int st); if (st == 2) continue;                   // expired
                    ctl.GetProcessId(out uint pid);
                    if (ctl.IsSystemSoundsSession() == 0) { list.Add((ctl, "system", 0)); continue; }
                    string key;
                    try { key = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { continue; }   // program gone
                    list.Add((ctl, key, (int)pid));
                }
                catch (Exception ex) { LogOnce("mixer enumerate: " + ex.Message); }
            }
        }
        return list;
    }

    // ---------------- COM interfaces ----------------
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr groupingParam, int flags, out IntPtr sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr groupingParam, int flags, out IntPtr audioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
        [PreserveSig] int RegisterSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
        [PreserveSig] int RegisterDuckNotification(IntPtr sessionId, IntPtr notification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr notification);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    // IAudioSessionControl's methods first (same vtable), then IAudioSessionControl2's.
    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid ctx);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid ctx);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid groupingParam, ref Guid ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notification);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("1C158861-B533-4B30-B1CF-E853E51C59B8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IChannelAudioVolume
    {
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetChannelVolume(uint index, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolume(uint index, out float level);
        [PreserveSig] int SetAllVolumes(uint count, [MarshalAs(UnmanagedType.LPArray)] float[] levels, ref Guid ctx);
        [PreserveSig] int GetAllVolumes(uint count, [MarshalAs(UnmanagedType.LPArray), Out] float[] levels);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6F38D30BDF5B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);
    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class CPolicyConfigClient { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDB, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float levelDB, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float levelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string id, IntPtr format);
        [PreserveSig] int GetDeviceFormat(string id, int def, IntPtr format);
        [PreserveSig] int ResetDeviceFormat(string id);
        [PreserveSig] int SetDeviceFormat(string id, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod(string id, int def, IntPtr defPeriod, IntPtr minPeriod);
        [PreserveSig] int SetProcessingPeriod(string id, IntPtr period);
        [PreserveSig] int GetShareMode(string id, IntPtr mode);
        [PreserveSig] int SetShareMode(string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue(string id, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue(string id, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility(string id, int visible);
    }
}
