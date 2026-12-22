using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace TouchPanel;

// Monitor brightness over DDC/CI (the monitor's own setting, like its on-screen menu), or Windows' "SDR content
// brightness" for a screen in HDR mode, where monitors lock their own setting. A monitor needs 30-60 ms per request, so everything runs on one background thread, and while a slider moves only its newest value is sent.
// Day / night presets are kept per monitor name in %LOCALAPPDATA%\TouchPanel\brightness.json.
sealed class Brightness : IDisposable
{
    sealed record Mon(string Gdi, string Name, int Value, bool Primary);

    static readonly string PresetFile = Path.Combine(Program.DataDir, "brightness.json");
    readonly AutoResetEvent wake = new(false);
    readonly ConcurrentDictionary<string, int> wanted = new();
    volatile bool refresh, stop, read;
    volatile List<Mon> monitors = new();
    Dictionary<string, Dictionary<string, int>> presets = new();

    public Brightness()
    {
        try { if (File.Exists(PresetFile)) presets = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int>>>(File.ReadAllText(PresetFile)) ?? new(); }
        catch (Exception e) { Program.Log("brightness.json: " + e.Message); }
        new Thread(Work) { IsBackground = true, Name = "brightness" }.Start();
    }

    /// <summary>Read all monitors again (when the sheet opens: a monitor may have been switched on or off).</summary>
    public void Refresh() { refresh = true; wake.Set(); }

    public void Set(string gdi, int percent) { wanted[gdi] = Math.Clamp(percent, 0, 100); wake.Set(); }

    public object State() => new
    {
        read,
        monitors = monitors.Select(m => new { id = m.Gdi, name = m.Name, value = m.Value }),
        day = presets.ContainsKey("day"), night = presets.ContainsKey("night"),
    };

    public void SavePreset(string name)
    {
        // merge: a monitor that is off right now keeps the level saved for it earlier
        var p = presets.TryGetValue(name, out var old) ? new Dictionary<string, int>(old) : new();
        foreach (var m in monitors) p[m.Name] = m.Value;
        if (p.Count == 0) return;
        presets[name] = p;
        try { Directory.CreateDirectory(Program.DataDir); File.WriteAllText(PresetFile, JsonSerializer.Serialize(presets)); }
        catch (Exception e) { Program.Log("brightness.json: " + e.Message); }
    }

    public void ApplyPreset(string name)
    {
        if (!presets.TryGetValue(name, out var p)) return;
        foreach (var m in monitors) if (p.TryGetValue(m.Name, out int v)) Set(m.Gdi, v);
    }

    void Work()
    {
        while (true)
        {
            wake.WaitOne();
            if (stop) return;
            try
            {
                while (!stop && (refresh || !wanted.IsEmpty))
                {
                    if (refresh) { refresh = false; ReadAll(); }
                    foreach (var gdi in wanted.Keys.ToList()) if (wanted.TryRemove(gdi, out int v)) Write(gdi, v);
                }
            }
            catch (Exception e) { Program.Log("brightness: " + e.Message); }
        }
    }

    void ReadAll()
    {
        var names = Native.ActiveMonitorNames();
        var list = new List<Mon>();
        ForEach(null, (gdi, primary, h) =>
        {
            string name = names.TryGetValue(gdi, out var known) && known.Length > 0 ? known : gdi.Replace(@"\\.\", "");
            // its own name, because a preset saved in HDR means something else than one saved without
            if (Native.HdrSdrBrightness(gdi) is int sdr) { list.Add(new Mon(gdi, name + " (HDR)", sdr, primary)); return; }
            for (int attempt = 0; attempt < 2; attempt++)          // a busy monitor sometimes misses one request
            {
                if (GetVCPFeatureAndVCPFeatureReply(h, 0x10, IntPtr.Zero, out uint cur, out uint max) && max > 0)
                {
                    list.Add(new Mon(gdi, name, (int)Math.Round(100.0 * cur / max), primary));
                    return;
                }
                Thread.Sleep(80);
            }
        });
        monitors = list.OrderByDescending(m => m.Primary).ThenBy(m => m.Name).ToList();
        read = true;
    }

    void Write(string gdi, int percent)
    {
        if (Native.SetHdrSdrBrightness(gdi, percent)) { Remember(gdi, percent); return; }
        ForEach(gdi, (_, _, h) =>
        {
            if (!GetVCPFeatureAndVCPFeatureReply(h, 0x10, IntPtr.Zero, out _, out uint max) || max == 0) return;
            if (SetVCPFeature(h, 0x10, (uint)Math.Round(percent * max / 100.0))) Remember(gdi, percent);
        });
    }

    void Remember(string gdi, int percent) => monitors = monitors.Select(m => m.Gdi == gdi ? m with { Value = percent } : m).ToList();

    static void ForEach(string onlyGdi, Action<string, bool, IntPtr> act)
    {
        var found = new List<(IntPtr mon, string gdi, bool primary)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr dc, ref RECT r, IntPtr p) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(m, ref mi) && (onlyGdi == null || mi.szDevice == onlyGdi)) found.Add((m, mi.szDevice, (mi.dwFlags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        foreach (var (mon, gdi, primary) in found)
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(mon, out uint n) || n == 0) continue;
            var arr = new PHYSICAL_MONITOR[n];
            if (!GetPhysicalMonitorsFromHMONITOR(mon, n, arr)) continue;
            try { act(gdi, primary, arr[0].h); } finally { DestroyPhysicalMonitors(n, arr); }
        }
    }

    public void Dispose() { stop = true; wake.Set(); }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int l, t, r, b; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct MONITORINFOEX { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }
    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)] struct PHYSICAL_MONITOR { public IntPtr h; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string description; }
    delegate bool MonitorEnumProc(IntPtr mon, IntPtr dc, ref RECT r, IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFOEX mi);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr mon, out uint n);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr mon, uint n, [Out] PHYSICAL_MONITOR[] arr);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint n, PHYSICAL_MONITOR[] arr);
    [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, IntPtr type, out uint cur, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr h, byte code, uint value);
}
