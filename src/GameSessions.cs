using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TouchPanel;

// One record per game session: how long, average FPS and 1% low, the highest CPU / GPU / GPU hot spot / RAM
// temperatures and power, and anything that went wrong: hardware errors (WHEA), GPU driver resets, the game itself
// crashing, or the whole PC going down mid-game. Kept in %LOCALAPPDATA%\TouchPanel\sessions.csv.
// While a game runs, the session is also saved to session-open.json every 30 s: if the panel starts and finds that
// file after Windows restarted, the PC went down during the game, and the session is recorded that way.
sealed class GameSessions
{
    public sealed class Session
    {
        public string Game { get; set; }
        public string Exe { get; set; }
        public int Pid { get; set; }
        public DateTime Start { get; set; }
        public DateTime LastSeen { get; set; }
        public double FpsSum { get; set; }
        public int FpsN { get; set; }
        public double LowSum { get; set; }
        public int LowN { get; set; }
        public double? CpuT { get; set; }
        public double? GpuT { get; set; }
        public double? Hotspot { get; set; }
        public double? GpuMem { get; set; }
        public double? Ram { get; set; }
        public double? CpuW { get; set; }
        public double? GpuW { get; set; }
        public int Whea { get; set; }
        public int GpuResets { get; set; }
        public string Result { get; set; }
        public double Minutes => (LastSeen - Start).TotalMinutes;
        public double? FpsAvg => FpsN > 0 ? FpsSum / FpsN : null;
        public double? LowAvg => LowN > 0 ? LowSum / LowN : null;
        public bool Ok => Result == "ok";
    }

    const string Header = "start,end,game,exe,minutes,fps_avg,low1_avg,cpu_max_c,gpu_max_c,gpu_hotspot_max_c,gpu_mem_max_c,ram_max_c,cpu_w_max,gpu_w_max,whea,gpu_resets,result";
    readonly string csvPath = Path.Combine(Program.DataDir, "sessions.csv");
    readonly string openPath = Path.Combine(Program.DataDir, "session-open.json");
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    Session cur;
    DateTime savedAt = DateTime.MinValue;
    public readonly List<Session> Recent = new();       // newest first

    public GameSessions()
    {
        LoadRecent();
        RecoverOpen();
    }

    /// <summary>Each tick: the running game (pid 0 = none), its FPS numbers, and HWiNFO's values.</summary>
    public void Tick(int pid, string exe, string game, (double fps, double low1)? fps, IReadOnlyDictionary<string, double> hw)
    {
        var now = DateTime.Now;
        if (cur != null && cur.Pid != pid) Close();
        if (cur == null && pid != 0)
            cur = new Session { Game = game, Exe = exe, Pid = pid, Start = now, LastSeen = now };
        if (cur == null) return;

        cur.LastSeen = now;
        if (fps is { } f && f.fps > 0) { cur.FpsSum += f.fps; cur.FpsN++; if (f.low1 > 0) { cur.LowSum += f.low1; cur.LowN++; } }
        cur.CpuT = Max(cur.CpuT, Hw(hw, "CPU (Tctl/Tdie)"));
        cur.GpuT = Max(cur.GpuT, Hw(hw, "GPU Temperature"));
        cur.Hotspot = Max(cur.Hotspot, Hw(hw, "GPU Hot Spot Temperature"));
        cur.GpuMem = Max(cur.GpuMem, Hw(hw, "GPU Memory Junction Temperature"));
        cur.Ram = Max(cur.Ram, Hw(hw, "SPD Hub Temperature"));
        cur.CpuW = Max(cur.CpuW, Hw(hw, "CPU Package Power") ?? Hw(hw, "CPU PPT"));
        cur.GpuW = Max(cur.GpuW, Hw(hw, "Total Board Power (TBP)"));
        if ((now - savedAt).TotalSeconds >= 30) { savedAt = now; SaveOpen(); }
    }

    public object Current() => cur == null ? null : View(cur);

    public object RecentView(int n) => Recent.Take(n).Select(View).ToList();

    object View(Session s) => new
    {
        game = s.Game,
        when = s.Start.Date == DateTime.Today ? "Today " + s.Start.ToString("HH:mm") : s.Start.ToString("ddd d MMM HH:mm"),
        minutes = Math.Round(s.Minutes, 1),
        endedHoursAgo = Math.Round((DateTime.Now - s.LastSeen).TotalHours, 1),
        fpsAvg = s.FpsAvg is double a ? Math.Round(a) : (double?)null,
        low1Avg = s.LowAvg is double l ? Math.Round(l) : (double?)null,
        cpuMax = R(s.CpuT), gpuMax = R(s.GpuT), hotspotMax = R(s.Hotspot), gpuMemMax = R(s.GpuMem), ramMax = R(s.Ram),
        cpuWMax = R(s.CpuW), gpuWMax = R(s.GpuW),
        s.Whea, s.GpuResets,
        result = s.Result ?? "running",
        ok = s.Result == null || s.Ok,
    };

    void Close()
    {
        var s = cur; cur = null;
        TryDelete(openPath);
        (s.Whea, s.GpuResets) = Health.CountSince(s.Start);
        bool crashed = Health.AppCrashed(s.Exe, 90);
        s.Result = crashed ? "the game crashed" : s.Whea > 0 ? "hardware errors (WHEA)" : s.GpuResets > 0 ? "GPU driver reset" : "ok";
        if (s.Minutes < 2 && s.Ok) return;           // a short start (launcher, quick check): not a session
        Record(s);
    }

    void Record(Session s)
    {
        Recent.Insert(0, s);
        if (Recent.Count > 30) Recent.RemoveAt(Recent.Count - 1);
        try
        {
            Directory.CreateDirectory(Program.DataDir);
            if (!File.Exists(csvPath)) File.WriteAllText(csvPath, Header + Environment.NewLine, Encoding.UTF8);
            File.AppendAllText(csvPath, ToCsv(s) + Environment.NewLine, Encoding.UTF8);
        }
        catch (Exception ex) { Program.Log("sessions.csv: " + ex.Message); }
        Program.Log($"game session: {s.Game} {s.Minutes:F0} min, {s.Result}");
    }

    // ---------- a session left open: the panel (or the PC) stopped while the game ran ----------
    void RecoverOpen()
    {
        if (!File.Exists(openPath)) return;
        try
        {
            var s = JsonSerializer.Deserialize<Session>(File.ReadAllText(openPath));
            TryDelete(openPath);
            if (s == null) return;
            if (Health.BootTime > s.LastSeen)
            {
                // Windows started again after the session was last saved: the PC went down during the game.
                bool unexpected = Health.UnexpectedRestartsSince(s.LastSeen).Count > 0;
                (s.Whea, s.GpuResets) = (0, 0);
                s.Result = unexpected ? "PC crashed or froze (unexpected restart)" : "PC restarted during the game";
                Record(s);
            }
            else if (Alive(s.Pid, s.Exe)) { cur = s; }   // only the panel restarted: carry on with the same session
            else { s.Result = "ok"; if (s.Minutes >= 2) Record(s); }
        }
        catch (Exception ex) { Program.Log("session-open.json: " + ex.Message); }
    }

    void SaveOpen()
    {
        try { Directory.CreateDirectory(Program.DataDir); File.WriteAllText(openPath, JsonSerializer.Serialize(cur)); }
        catch { }
    }

    void LoadRecent()
    {
        try
        {
            if (!File.Exists(csvPath)) return;
            foreach (var line in File.ReadAllLines(csvPath).Skip(1).Reverse().Take(30))
            {
                var c = SplitCsv(line);
                if (c.Count < 17) continue;
                Recent.Add(new Session
                {
                    Start = DateTime.Parse(c[0], Inv), LastSeen = DateTime.Parse(c[1], Inv), Game = c[2], Exe = c[3],
                    FpsSum = D(c[5]) ?? 0, FpsN = D(c[5]) != null ? 1 : 0, LowSum = D(c[6]) ?? 0, LowN = D(c[6]) != null ? 1 : 0,
                    CpuT = D(c[7]), GpuT = D(c[8]), Hotspot = D(c[9]), GpuMem = D(c[10]), Ram = D(c[11]), CpuW = D(c[12]), GpuW = D(c[13]),
                    Whea = (int)(D(c[14]) ?? 0), GpuResets = (int)(D(c[15]) ?? 0), Result = c[16],
                });
            }
        }
        catch (Exception ex) { Program.Log("sessions.csv read: " + ex.Message); }
    }

    static string ToCsv(Session s) => string.Join(",", new[]
    {
        s.Start.ToString("yyyy-MM-dd HH:mm:ss", Inv), s.LastSeen.ToString("yyyy-MM-dd HH:mm:ss", Inv), Q(s.Game), Q(s.Exe),
        s.Minutes.ToString("F1", Inv), F(s.FpsAvg), F(s.LowAvg), F(s.CpuT), F(s.GpuT), F(s.Hotspot), F(s.GpuMem), F(s.Ram), F(s.CpuW), F(s.GpuW),
        s.Whea.ToString(Inv), s.GpuResets.ToString(Inv), Q(s.Result),
    });

    static string F(double? v) => v is double d ? d.ToString("F1", Inv) : "";
    static string Q(string v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
    static double? D(string v) => double.TryParse(v, NumberStyles.Float, Inv, out var d) ? d : null;
    static double? R(double? v) => v is double d ? Math.Round(d) : null;
    static double? Max(double? a, double? b) => b is not double y ? a : a is not double x ? y : Math.Max(x, y);
    static double? Hw(IReadOnlyDictionary<string, double> hw, string label) => hw != null && hw.TryGetValue(label, out var v) ? v : null;
    static void TryDelete(string p) { try { File.Delete(p); } catch { } }

    static bool Alive(int pid, string exe)
    {
        try { var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited && p.ProcessName.Equals(exe, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    static List<string> SplitCsv(string line)
    {
        var res = new List<string>(); var sb = new StringBuilder(); bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (q) { if (ch == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else q = false; } else sb.Append(ch); }
            else if (ch == '"') q = true;
            else if (ch == ',') { res.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        res.Add(sb.ToString());
        return res;
    }
}
