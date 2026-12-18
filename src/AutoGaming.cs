using System.Diagnostics;
using System.Text.RegularExpressions;

namespace TouchPanel;

// Automatic gaming mode: when a game's process starts, GamingMode.ps1 -Mode On (4K screen off, 5.1 audio);
// 15 s after the last game has closed, -Mode Off, but only if it was switched on here.
// It reacts to the game's process starting, not to the game reaching the front: games pick their audio device
// while they load, so the switch has to be done by then (and the screen change happens before the game goes fullscreen).
// Hands off while the PC streams (e.g. Apollo / Sunshine with Playnite to a TV): the streaming host sets up screens and audio itself.
// The user always wins: switching gaming mode by hand while a game runs stops the automatic switching until it closes.
sealed class AutoGaming
{
    const int MinAliveMs = 2000;          // a process must live this long (installers, crash handlers and checks don't)
    const int OffGraceMs = 15000;         // games that restart themselves or hand over from a launcher keep gaming mode
    const int OwnActionQuietMs = 25000;   // the script needs a few seconds: changes within this time are our own

    readonly Config config;
    readonly Profiles profiles;
    readonly Dictionary<int, Proc> procs = new();
    sealed class Proc { public string Name, Path; public bool Game; public long Seen; }

    static readonly string[] SkipFolders = { @"\Steamworks Shared\", @"\_CommonRedist\", @"\CommonRedist\", @"\Redist\", @"\Steam Controller Configs\", @"\__Installer\", @"\Installers\" };
    static readonly Regex SkipNames = new(@"(?i)setup|install|unins|redist|dxsetup|prereq|crash|report|easyanticheat|battleye|beservice|helper|updater|launcher|patcher|webview", RegexOptions.Compiled);

    public bool Enabled;
    public bool AutoOn { get; private set; }      // gaming mode is on because a game started
    public string Game { get; private set; }      // the game that switched it on
    public string Streaming { get; private set; } // why it stays hands off (null: not streaming)
    bool suppressed;                               // the user switched by hand during this game
    long noGameSince = -1, lastAction = -100_000;
    bool? lastMode;

    public AutoGaming(Config config, Profiles profiles)
    {
        this.config = config; this.profiles = profiles;
        Enabled = config.AutoGamingMode;
    }

    /// <summary>Every ~2 s with the current state (gaming mode = the 4K screen is off).</summary>
    public void Tick(bool gamingMode)
    {
        long now = Environment.TickCount64;
        Scan(now);
        var games = procs.Values.Where(p => p.Game && now - p.Seen >= MinAliveMs).ToList();
        Streaming = StreamingReason();
        if (Streaming != null) { lastMode = gamingMode; return; }      // Apollo is in charge of screens and audio

        // Changed without us (the desktop .bat, Win+P, Apollo putting the screens back): that choice wins.
        if (lastMode != null && gamingMode != lastMode && now - lastAction > OwnActionQuietMs)
        {
            if (AutoOn) Program.Log("auto gaming mode: gaming mode was switched " + (gamingMode ? "on" : "off") + " outside the panel; leaving it alone until the game closes");
            AutoOn = false; suppressed = games.Count > 0;
        }
        lastMode = gamingMode;

        if (games.Count > 0)
        {
            noGameSince = -1;
            if (Enabled && !gamingMode && !AutoOn && !suppressed && now - lastAction > 10_000)
            {
                var g = games.OrderBy(p => p.Seen).First();
                Game = Pretty(g);
                Program.Log($"auto gaming mode ON: {g.Name} started ({g.Path})");
                Run("On"); AutoOn = true; lastAction = now;
            }
        }
        else
        {
            if (noGameSince < 0) noGameSince = now;
            if (now - noGameSince >= OffGraceMs)
            {
                suppressed = false;
                if (AutoOn)
                {
                    Program.Log("auto gaming mode OFF: no game running for 15 s");
                    if (gamingMode) Run("Off");
                    AutoOn = false; lastAction = now;
                }
                Game = null;
            }
        }
    }

    /// <summary>The user tapped Gaming mode on the panel: their choice holds until the running games close.</summary>
    public void UserToggled()
    {
        if (AutoOn) Program.Log("auto gaming mode: switched by hand; no automatic switching until the game closes");
        AutoOn = false; lastAction = Environment.TickCount64;
        suppressed = procs.Values.Any(p => p.Game);
    }

    void Scan(long now)
    {
        var seen = new HashSet<int>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                int pid = p.Id;
                if (pid <= 4) continue;
                seen.Add(pid);
                string name;
                try { name = p.ProcessName; } catch { continue; }
                if (procs.TryGetValue(pid, out var known) && known.Name == name) continue;
                string path = Native.ProcessPath((uint)pid);
                procs[pid] = new Proc { Name = name, Path = path, Game = IsGame(name, path), Seen = now };
            }
        }
        foreach (int pid in procs.Keys.Where(k => !seen.Contains(k)).ToList()) procs.Remove(pid);
    }

    bool IsGame(string name, string path)
    {
        if (path == null) return false;
        if (config.NotGames.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase))) return false;
        if (config.AutoGamingModeIgnore.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase))) return false;
        if (config.StreamingApps.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase))) return false;
        if (SkipFolders.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase)) || SkipNames.IsMatch(name)) return false;
        var prof = profiles.Match(name, path);
        if (prof != null) return prof.Kind == "game";
        return config.GameFolders.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase));
    }

    string StreamingReason()
    {
        // Apollo creates a virtual display (SudoMaker, EDID maker "SMK") for every stream and removes it afterwards.
        if (Native.ActiveMonitors().Any(m => m.path.Contains("#SMK", StringComparison.OrdinalIgnoreCase))) return "Apollo stream";
        foreach (var p in procs.Values)
            if (config.StreamingApps.Any(n => n.Equals(p.Name, StringComparison.OrdinalIgnoreCase)))
                return p.Name.StartsWith("Playnite", StringComparison.OrdinalIgnoreCase) ? "Playnite fullscreen" : "Apollo running";
        return null;
    }

    string Pretty(Proc p)
    {
        var prof = profiles.Match(p.Name, p.Path);
        if (prof != null) return prof.Name;
        try { var d = FileVersionInfo.GetVersionInfo(p.Path).FileDescription; if (!string.IsNullOrWhiteSpace(d)) return d.Trim(); } catch { }
        return p.Name;
    }

    void Run(string mode)
    {
        if (Program.ShuttingDown) return;      // Windows can't start programs while it shuts down
        try
        {
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{Config.Resolve(config.GamingModeScript)}\" -Mode {mode}")
            { UseShellExecute = false, CreateNoWindow = true };
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) { Program.Log("auto gaming mode: could not run GamingMode.ps1: " + ex.Message); }
    }
}
