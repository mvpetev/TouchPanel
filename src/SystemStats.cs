using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TouchPanel;

// CPU, RAM and GPU readings from Windows' own performance counters (no driver needed),
// plus whatever sensors HWiNFO reports to the registry ("Report value in Gadget").
sealed class SystemStats : IDisposable
{
    readonly PerformanceCounter cpuUtil, cpuPerf, cpuBaseMhz;
    readonly List<PerformanceCounter> threadUtil = new();
    readonly Dictionary<string, CounterSample> gpuPrev = new();
    readonly PerformanceCounterCategory gpuEngines, gpuMemory, network;
    readonly Dictionary<string, CounterSample> netPrev = new();
    Dictionary<int, (TimeSpan cpu, string name)> procPrev = new();
    DateTime lastGpu = DateTime.MinValue, procAt = DateTime.UtcNow;
    double gpuLoad, vramUsedGB, netDownMBs, netUpMBs;
    List<object> topApps = new();

    /// <summary>Processes to leave out of "busiest apps" (the panel's own), set by the panel.</summary>
    public HashSet<int> OwnPids = new();
    static readonly HashSet<string> NotApps = new(StringComparer.OrdinalIgnoreCase) { "Idle", "System", "Registry", "Memory Compression", "conhost" };

    public SystemStats()
    {
        cpuUtil = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total");
        cpuPerf = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total");
        cpuBaseMhz = new PerformanceCounter("Processor Information", "Processor Frequency", "_Total");
        var cat = new PerformanceCounterCategory("Processor Information");
        foreach (var name in cat.GetInstanceNames().Where(n => !n.Contains("_Total")).OrderBy(n => int.Parse(n.Split(',')[1])))
            threadUtil.Add(new PerformanceCounter("Processor Information", "% Processor Utility", name));
        try { gpuEngines = new PerformanceCounterCategory("GPU Engine"); gpuMemory = new PerformanceCounterCategory("GPU Adapter Memory"); } catch { }
        try { network = new PerformanceCounterCategory("Network Interface"); } catch { }
        // First reads only prime the rate counters.
        cpuUtil.NextValue(); cpuPerf.NextValue(); foreach (var c in threadUtil) c.NextValue();
    }

    public object Read()
    {
        double util = Math.Min(100, cpuUtil.NextValue());
        double perf = cpuPerf.NextValue();
        double baseMhz = cpuBaseMhz.NextValue();
        var threads = threadUtil.Select(c => Math.Round(Math.Min(100, c.NextValue()))).ToArray();

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref mem);

        if ((DateTime.Now - lastGpu).TotalSeconds >= 2) { ReadGpu(); ReadNetwork(); ReadProcesses(); lastGpu = DateTime.Now; }

        return new
        {
            cpuLoad = Math.Round(util),
            cpuMhz = Math.Round(baseMhz * perf / 100),
            threads,
            ramUsedGB = Math.Round((mem.ullTotalPhys - mem.ullAvailPhys) / 1073741824.0, 1),
            ramTotalGB = Math.Round(mem.ullTotalPhys / 1073741824.0, 0),
            gpuLoad = Math.Round(gpuLoad),
            vramUsedGB = Math.Round(vramUsedGB, 1),
            netDownMBs = Math.Round(netDownMBs, 2),
            netUpMBs = Math.Round(netUpMBs, 2),
            topApps,
            hwinfo = ReadHwinfoGadget(),
        };
    }

    // GPU load like Task Manager: per engine type, sum over processes; the busiest engine type wins.
    void ReadGpu()
    {
        try
        {
            if (gpuEngines == null) return;
            var data = gpuEngines.ReadCategory()["Utilization Percentage"];
            var perType = new Dictionary<string, double>();
            var seen = new HashSet<string>();
            foreach (InstanceData d in data.Values)
            {
                string inst = d.InstanceName; seen.Add(inst);
                var s = d.Sample;
                if (gpuPrev.TryGetValue(inst, out var prev))
                {
                    double v = CounterSample.Calculate(prev, s);
                    int i = inst.IndexOf("engtype_", StringComparison.Ordinal);
                    string type = i >= 0 ? inst[(i + 8)..] : "?";
                    perType[type] = perType.GetValueOrDefault(type) + v;
                }
                gpuPrev[inst] = s;
            }
            foreach (var k in gpuPrev.Keys.Where(k => !seen.Contains(k)).ToList()) gpuPrev.Remove(k);
            gpuLoad = perType.Count == 0 ? 0 : Math.Min(100, perType.Values.Max());

            double best = 0;
            foreach (InstanceData d in gpuMemory.ReadCategory()["Dedicated Usage"].Values) best = Math.Max(best, d.RawValue);
            vramUsedGB = best / 1073741824.0;
        }
        catch { }
    }

    void ReadNetwork()
    {
        try
        {
            if (network == null) return;
            var all = network.ReadCategory();
            double down = 0, up = 0;
            foreach (var (counter, add) in new (string, Action<double>)[] { ("Bytes Received/sec", v => down += v), ("Bytes Sent/sec", v => up += v) })
            {
                if (!all.Contains(counter)) continue;
                foreach (InstanceData d in all[counter].Values)
                {
                    string k = counter + "|" + d.InstanceName;
                    if (netPrev.TryGetValue(k, out var prev)) add(CounterSample.Calculate(prev, d.Sample));
                    netPrev[k] = d.Sample;
                }
            }
            netDownMBs = down / 1048576; netUpMBs = up / 1048576;
        }
        catch { }
    }

    // The busiest programs right now (all processes of one name together), like Task Manager's CPU column.
    void ReadProcesses()
    {
        var now = DateTime.UtcNow;
        double secs = Math.Max(0.5, (now - procAt).TotalSeconds);
        procAt = now;
        var seen = new Dictionary<int, (TimeSpan, string)>();
        var agg = new Dictionary<string, (double cpu, long mem)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == 0 || p.Id == 4) continue;
                try
                {
                    string name = p.ProcessName;
                    if (OwnPids.Contains(p.Id) || NotApps.Contains(name)) continue;
                    var t = p.TotalProcessorTime;
                    seen[p.Id] = (t, name);
                    double cpu = procPrev.TryGetValue(p.Id, out var prev) && prev.name == name
                        ? (t - prev.cpu).TotalSeconds / secs / Environment.ProcessorCount * 100 : 0;
                    var a = agg.GetValueOrDefault(name);
                    agg[name] = (a.cpu + cpu, a.mem + p.WorkingSet64);
                }
                catch { }   // protected / elevated processes we may not read
            }
        }
        procPrev = seen;
        lastAgg = agg;
        topApps = agg.Where(kv => kv.Key != "Idle")
            .OrderByDescending(kv => kv.Value.cpu).ThenByDescending(kv => kv.Value.mem).Take(5)
            .Select(kv => (object)new { name = kv.Key, cpu = Math.Round(kv.Value.cpu, 1), memGB = Math.Round(kv.Value.mem / 1073741824.0, 1) })
            .ToList();
    }

    Dictionary<string, (double cpu, long mem)> lastAgg = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>CPU % (of the whole CPU) and memory of all processes with this name, from the last 2-second sample.</summary>
    public object App(string processName) =>
        processName != null && lastAgg.TryGetValue(processName, out var a)
            ? new { cpu = Math.Round(a.cpu, 1), memGB = Math.Round(a.mem / 1073741824.0, 1) } : null;

    public bool Busy(string processName, double minCpu) =>
        lastAgg.TryGetValue(processName, out var a) && a.cpu >= minCpu;

    List<object> drives = new();
    DateTime drivesAt = DateTime.MinValue;

    public List<object> Drives()
    {
        if ((DateTime.Now - drivesAt).TotalSeconds < 15) return drives;
        drivesAt = DateTime.Now;
        drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => (object)new
            {
                name = d.Name.TrimEnd('\\'),
                label = d.VolumeLabel,
                freeGB = Math.Round(d.AvailableFreeSpace / 1073741824.0),
                totalGB = Math.Round(d.TotalSize / 1073741824.0),
            }).ToList();
        return drives;
    }

    // HWiNFO: Settings > HWiNFO Gadget > "Enable reporting to Gadget", then tick "Report value in Gadget"
    // for each sensor wanted. Works in the free version; HWiNFO must be running.
    static List<object> ReadHwinfoGadget()
    {
        var list = new List<object>();
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\HWiNFO64\VSB");
        if (key == null) return list;
        // HWiNFO numbers the values by the slot each sensor got: there can be gaps, so stop only after a run of empty slots.
        for (int i = 0, misses = 0; i < 200 && misses < 8; i++)
        {
            if (key.GetValue("Label" + i) is not string label) { misses++; continue; }
            misses = 0;
            list.Add(new
            {
                sensor = key.GetValue("Sensor" + i) as string,
                label,
                value = key.GetValue("Value" + i) as string,
                raw = key.GetValue("ValueRaw" + i) as string,
            });
        }
        return list;
    }

    /// <summary>HWiNFO Gadget values by label (raw numbers). A label reported twice (e.g. one per DIMM) keeps the highest.</summary>
    public static Dictionary<string, double> HwinfoValues()
    {
        var d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\HWiNFO64\VSB");
        if (key == null) return d;
        for (int i = 0, misses = 0; i < 200 && misses < 8; i++)
        {
            if (key.GetValue("Label" + i) is not string label) { misses++; continue; }
            misses = 0;
            if (key.GetValue("ValueRaw" + i) is string raw &&
                double.TryParse(raw.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
                d[label] = d.TryGetValue(label, out var old) ? Math.Max(old, v) : v;
        }
        return d;
    }

    public void Dispose()
    {
        cpuUtil.Dispose(); cpuPerf.Dispose(); cpuBaseMhz.Dispose();
        foreach (var c in threadUtil) c.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
}
