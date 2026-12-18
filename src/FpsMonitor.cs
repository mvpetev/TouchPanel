using System.Diagnostics;
using System.Globalization;

namespace TouchPanel;

// Frame rate of every process that draws frames, from Intel PresentMon (reads Windows' own frame events
// through ETW, nothing is injected into the game). One PresentMon process runs while the panel runs.
sealed class FpsMonitor : IDisposable
{
    record Frame(long At, double Ms);

    readonly string exe;
    readonly object gate = new();
    readonly Dictionary<int, Queue<Frame>> frames = new();
    Process proc;
    public string Status { get; private set; } = "off";

    public FpsMonitor(string presentMonExe) { exe = presentMonExe; }

    const string Session = "TouchPanel";

    // Killing PresentMon leaves its Windows trace session running, so a leftover session is ended
    // explicitly before starting and after stopping (otherwise sessions pile up and the next start stalls).
    void EndSession()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, $"--session_name {Session} --terminate_existing_session")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            if (p != null && !p.WaitForExit(5000)) p.Kill();
        }
        catch (Exception e) { Program.Log("PresentMon stop: " + e.Message); }
    }

    public void Start()
    {
        if (!File.Exists(exe)) { Status = "PresentMon not found"; return; }
        EndSession();
        var psi = new ProcessStartInfo(exe,
            $"--output_stdout --no_console_stats --session_name {Session} " +
            "--no_track_input --no_track_gpu --exclude dwm.exe --exclude TouchPanel.exe --exclude msedgewebview2.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        try
        {
            proc = Process.Start(psi);
            Status = "starting";
            new Thread(ReadLoop) { IsBackground = true, Name = "PresentMon reader" }.Start();
            // PresentMon's messages go to the log; they only become the status while it hasn't started yet.
            proc.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                Program.Log("PresentMon: " + e.Data.Trim());
                if (Status != "on") Status = "PresentMon: " + e.Data.Trim();
            };
            proc.BeginErrorReadLine();
        }
        catch (Exception e) { Status = "PresentMon failed: " + e.Message; }
    }

    void ReadLoop()
    {
        var r = proc.StandardOutput;
        string header = r.ReadLine();
        if (header == null) { Status = "PresentMon exited"; return; }
        var cols = header.Split(',');
        int iPid = Array.IndexOf(cols, "ProcessID");
        int iMs = Array.IndexOf(cols, "MsBetweenPresents");
        if (iMs < 0) iMs = Array.IndexOf(cols, "FrameTime");
        if (iPid < 0 || iMs < 0) { Status = "PresentMon: unknown columns"; return; }
        Status = "on";
        string line;
        while ((line = r.ReadLine()) != null)
        {
            var c = line.Split(',');
            if (c.Length <= Math.Max(iPid, iMs)) continue;
            if (!int.TryParse(c[iPid], out int pid)) continue;
            if (!double.TryParse(c[iMs], NumberStyles.Float, CultureInfo.InvariantCulture, out double ms) || ms <= 0 || ms > 5000) continue;
            long now = Environment.TickCount64;
            lock (gate)
            {
                if (!frames.TryGetValue(pid, out var q)) frames[pid] = q = new Queue<Frame>();
                q.Enqueue(new Frame(now, ms));
                while (q.Count > 0 && now - q.Peek().At > 10_000) q.Dequeue();
            }
        }
        Status = "PresentMon exited";
    }

    /// <summary>FPS over the last second, 1% low over the last 10 s, and recent frame times (ms) for a graph.</summary>
    public object For(int pid)
    {
        lock (gate)
        {
            if (!frames.TryGetValue(pid, out var q) || q.Count == 0) return null;
            long now = Environment.TickCount64;
            while (q.Count > 0 && now - q.Peek().At > 10_000) q.Dequeue();
            if (q.Count == 0) return null;
            var all = q.ToArray();
            var lastSec = all.Where(f => now - f.At <= 1000).Select(f => f.Ms).ToArray();
            if (lastSec.Length == 0) return null;
            double fps = 1000.0 * lastSec.Length / lastSec.Sum();
            var sorted = all.Select(f => f.Ms).OrderByDescending(m => m).ToArray();
            double p99 = sorted[Math.Min(sorted.Length - 1, sorted.Length / 100)];
            var graph = all.Skip(Math.Max(0, all.Length - 240)).Select(f => Math.Round(f.Ms, 2)).ToArray();
            return new { fps = Math.Round(fps), low1 = Math.Round(1000.0 / p99), frameMs = Math.Round(lastSec.Average(), 2), graph };
        }
    }

    /// <summary>FPS over the last second and 1% low over the last 10 s, as numbers (for the session record).</summary>
    public (double fps, double low1)? Numbers(int pid)
    {
        lock (gate)
        {
            if (!frames.TryGetValue(pid, out var q) || q.Count == 0) return null;
            long now = Environment.TickCount64;
            var all = q.Where(f => now - f.At <= 10_000).Select(f => (f.At, f.Ms)).ToArray();
            var lastSec = all.Where(f => now - f.At <= 1000).Select(f => f.Ms).ToArray();
            if (lastSec.Length == 0) return null;
            var sorted = all.Select(f => f.Ms).OrderByDescending(m => m).ToArray();
            double p99 = sorted[Math.Min(sorted.Length - 1, sorted.Length / 100)];
            return (1000.0 * lastSec.Length / lastSec.Sum(), 1000.0 / p99);
        }
    }

    /// <summary>For the log: the processes drawing the most frames right now, with their FPS.</summary>
    public string Summary()
    {
        int[] pids; lock (gate) pids = frames.Keys.ToArray();
        var parts = new List<string>();
        foreach (int pid in pids)
        {
            dynamic f = For(pid);
            if (f == null) continue;
            string name; try { name = Process.GetProcessById(pid).ProcessName; } catch { name = pid.ToString(); }
            parts.Add($"{name} {f.fps} fps (1% low {f.low1})");
        }
        return parts.Count == 0 ? "no frames" : string.Join(", ", parts);
    }

    public void Dispose()
    {
        try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
        // Ending the trace session needs one more PresentMon run; not while Windows shuts down (it can't start
        // programs then, and the trace session ends with Windows anyway).
        if (!Program.ShuttingDown) EndSession();
    }

    /// <summary>PresentMon's process (to leave it out of the busiest-apps list).</summary>
    public int ProcessId { get { try { return proc != null && !proc.HasExited ? proc.Id : 0; } catch { return 0; } } }
}
