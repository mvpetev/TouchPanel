using System.Diagnostics.Eventing.Reader;
using Microsoft.Win32;

namespace TouchPanel;

// The "health" chip and sheet: how long Windows has been up, hardware errors (WHEA) and GPU driver resets since then,
// unexpected restarts (crash, freeze, power loss) in the last 7 days, whether Windows Update is paused, and a burn-in
// test running from C:\BurnIn (its status line). Event log queries run once a minute; the test status every 10 s.
sealed class Health
{
    readonly string runsDir;
    DateTime eventsAt = DateTime.MinValue, testAt = DateTime.MinValue;
    int whea, gpuResets, wheaNew, gpuResetsNew;
    List<DateTime> restarts = new(), restartsNew = new();
    // "Mark as seen" in the status sheet: problems up to this time no longer colour the chip (the history stays).
    readonly string seenFile = Path.Combine(Program.DataDir, "health-seen.txt");
    DateTime? seenAt;
    DateTime? wuPausedUntil;
    string test;

    public Health(string burnInRunsDir)
    {
        runsDir = burnInRunsDir;
        try { if (File.Exists(seenFile) && DateTime.TryParse(File.ReadAllText(seenFile).Trim(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)) seenAt = t; } catch { }
    }

    public void MarkSeen()
    {
        seenAt = DateTime.Now;
        try { Directory.CreateDirectory(Program.DataDir); File.WriteAllText(seenFile, seenAt.Value.ToString("o")); } catch { }
        eventsAt = DateTime.MinValue;                     // recount at the next update
    }

    public static DateTime BootTime => DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>Counts since a given time, for a game session.</summary>
    public static (int whea, int gpuResets) CountSince(DateTime from)
    {
        long ms = Math.Max(1000, (long)(DateTime.Now - from).TotalMilliseconds);
        return (Times("System", $"*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= {ms}]]]").Count,
                Times("System", $"*[System[Provider[@Name='Display'] and EventID=4101 and TimeCreated[timediff(@SystemTime) <= {ms}]]]").Count);
    }

    /// <summary>Kernel-Power 41 events ("rebooted without cleanly shutting down") since a given time.</summary>
    public static List<DateTime> UnexpectedRestartsSince(DateTime from)
    {
        long ms = Math.Max(1000, (long)(DateTime.Now - from).TotalMilliseconds);
        return Times("System", $"*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41 and TimeCreated[timediff(@SystemTime) <= {ms}]]]");
    }

    /// <summary>Did this program crash (Application Error 1000 naming it) in the last few seconds?</summary>
    public static bool AppCrashed(string exeName, int withinSec)
    {
        foreach (var msg in Messages("Application", $"*[System[Provider[@Name='Application Error'] and EventID=1000 and TimeCreated[timediff(@SystemTime) <= {withinSec * 1000}]]]"))
            if (msg.Contains(exeName + ".exe", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public object State()
    {
        var now = DateTime.Now;
        if ((now - eventsAt).TotalSeconds >= 60)
        {
            eventsAt = now;
            (whea, gpuResets) = CountSince(BootTime);
            restarts = UnexpectedRestartsSince(now.AddDays(-7)).OrderByDescending(t => t).ToList();
            // what came after "Mark as seen" (or since Windows started, whichever is later)
            (wheaNew, gpuResetsNew) = seenAt is DateTime s && s > BootTime ? CountSince(s) : (whea, gpuResets);
            restartsNew = restarts.Where(t => seenAt == null || t > seenAt).ToList();
            wuPausedUntil = WindowsUpdatePause();
        }
        if ((now - testAt).TotalSeconds >= 10) { testAt = now; test = BurnInStatus(); }
        return new
        {
            upSec = Math.Round(Environment.TickCount64 / 1000.0),
            boot = BootTime.ToString("ddd HH:mm"),
            whea, gpuResets,
            restarts = restarts.Take(5).Select(t => t.ToString("ddd d MMM HH:mm")).ToList(),
            restartsCount = restarts.Count,
            lastRestartShort = restarts.Count > 0 ? restarts[0].ToString(restarts[0].Date == now.Date ? "HH:mm" : "ddd HH:mm") : null,
            lastRestartHoursAgo = restarts.Count > 0 ? Math.Round((now - restarts[0]).TotalHours, 1) : (double?)null,
            wuPausedUntil = wuPausedUntil?.ToString("ddd d MMM"),
            wuDaysLeft = wuPausedUntil is DateTime d ? Math.Round((d - now).TotalDays, 1) : (double?)null,
            test,
            testConfigured = !string.IsNullOrWhiteSpace(runsDir),
            wheaNew, gpuResetsNew,
            restartsNewCount = restartsNew.Count,
            lastNewRestartHoursAgo = restartsNew.Count > 0 ? Math.Round((now - restartsNew[0]).TotalHours, 1) : (double?)null,
            lastNewRestartShort = restartsNew.Count > 0 ? restartsNew[0].ToString(restartsNew[0].Date == now.Date ? "HH:mm" : "ddd HH:mm") : null,
            seenAt = seenAt?.ToString("ddd d MMM HH:mm"),
        };
    }

    static DateTime? WindowsUpdatePause()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings");
            foreach (var name in new[] { "PauseUpdatesExpiryTime", "PauseQualityUpdatesEndTime", "PauseFeatureUpdatesEndTime" })
                if (k?.GetValue(name) is string s && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t))
                {
                    var local = t.ToLocalTime();
                    if (local > DateTime.Now) return local;
                }
        }
        catch { }
        return null;
    }

    // Start-BurnIn writes "[05:59:57] cinebench   07:14/10:00  Tctl 87.8C  PPT 159.2W ..." to status.txt every 30 s.
    string BurnInStatus()
    {
        try
        {
            if (!Directory.Exists(runsDir)) return null;
            var dir = new DirectoryInfo(runsDir).GetDirectories().OrderByDescending(d => d.LastWriteTime).FirstOrDefault();
            var f = dir == null ? null : new FileInfo(Path.Combine(dir.FullName, "status.txt"));
            if (f == null || !f.Exists || (DateTime.Now - f.LastWriteTime).TotalSeconds > 90) return null;
            var parts = File.ReadAllText(f.FullName).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return null;
            string phase = parts[1], prog = parts[2];
            int ti = Array.FindIndex(parts, p => p == "Tctl");
            string tctl = ti >= 0 && ti + 1 < parts.Length ? parts[ti + 1].TrimEnd('C') : null;
            return $"{phase} {prog}" + (tctl != null ? $" · {tctl} °C" : "");
        }
        catch { return null; }
    }

    static List<DateTime> Times(string log, string xpath)
    {
        var list = new List<DateTime>();
        try
        {
            using var r = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath));
            for (EventRecord e; (e = r.ReadEvent()) != null;) using (e) if (e.TimeCreated is DateTime t) list.Add(t);
        }
        catch { }
        return list;
    }

    static List<string> Messages(string log, string xpath)
    {
        var list = new List<string>();
        try
        {
            using var r = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath));
            for (EventRecord e; (e = r.ReadEvent()) != null;) using (e) { try { list.Add(e.FormatDescription() ?? ""); } catch { } }
        }
        catch { }
        return list;
    }
}
