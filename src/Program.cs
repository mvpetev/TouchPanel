using System.Text.Json;

namespace TouchPanel;

sealed class Config
{
    // Part of the touchscreen's name as Windows reports it (e.g. "ANMITE"). Empty: the smallest secondary screen.
    public string PanelMonitorName { get; set; } = "";
    // Part of the name of the monitor that gaming mode turns off (gaming mode = this monitor is off). Empty: not used.
    public string SecondMonitorName { get; set; } = "";
    // Script run by the Gaming mode button and automatic gaming mode, with "-Mode On|Off". Relative = next to TouchPanel.exe.
    public string GamingModeScript { get; set; } = @"scripts\GamingMode.ps1";
    public bool Topmost { get; set; } = true;
    public bool CoverTaskbar { get; set; } = true;
    public bool KeepMouseOff { get; set; } = true;
    // After a touch on the panel, put the mouse cursor back where the mouse left it (touch moves the cursor).
    public bool RestoreCursorAfterTouch { get; set; } = true;
    // Windows that open on the touchscreen (or land there) are moved to the main screen.
    public bool KeepWindowsOff { get; set; } = true;
    // Programs whose windows may stay on the touchscreen (process names, e.g. "obs64").
    public List<string> KeepWindowsOffAllow { get; set; } = new();
    // Gaming mode on when a game starts, off again after it closes (not while the PC streams: see StreamingApps).
    public bool AutoGamingMode { get; set; } = true;
    // Programs in the game folders that are not games (tools, launchers): they never switch gaming mode on.
    public List<string> AutoGamingModeIgnore { get; set; } = new();
    // While one of these runs, or Apollo's virtual display is active, the PC is streaming: hands off gaming mode.
    public List<string> StreamingApps { get; set; } = new() { "sunshine", "sunshinesvc", "Playnite.FullscreenApp" };
    // Network latency on the system panel: ping to this host (and to the router) every PingIntervalMs.
    public string PingTarget { get; set; } = "1.1.1.1";
    public int PingIntervalMs { get; set; } = 2000;
    // Scheduled task that starts HWiNFO (minimised); the panel runs it again if HWiNFO isn't running. Empty: off.
    public string HwinfoStartTask { get; set; } = "TouchPanel HWiNFO";
    // Apps that never count in "Today" (screen time), on top of Windows' own shell parts (lock screen, Start, search ...).
    public List<string> UsageIgnore { get; set; } = new();
    // Burn-in kit: a run writes status.txt in its folder while it works; the panel shows it.
    public string BurnInRunsDir { get; set; } = "";
    public bool FpsEnabled { get; set; }
    public string PresentMonExe { get; set; }
    public List<string> GameFolders { get; set; } = new();
    public List<string> NotGames { get; set; } = new();
    public List<string> CallApps { get; set; } = new();
    public List<Launcher> Launchers { get; set; } = new();
    public List<Playlist> Playlists { get; set; } = new();
    // Controls sheet. Snippets: text put into the app in front; {date} and {time} are filled in.
    public List<Snippet> Snippets { get; set; } = new();
    // Remember the last copied texts (in memory only) so they can be pasted from the panel.
    public bool ClipboardHistory { get; set; }
    // Show Windows' notifications: the number at the top, their text only in the opened tab.
    public bool Notifications { get; set; }
    // Weather for this place ("London", "Paris, US" or "51.5, -0.12") from open-meteo.com. Empty: off, nothing is sent.
    public string WeatherPlace { get; set; } = "";
    // Home Assistant entities on the panel, in this order. Empty: all lights and scenes. Address and token: tray menu.
    public List<string> HomeAssistantEntities { get; set; } = new();
    public sealed class Snippet { public string Label { get; set; } public string Text { get; set; } }
    public sealed class Playlist { public string Name { get; set; } public string Url { get; set; } }

    public sealed class Launcher { public string Label { get; set; } public string Icon { get; set; } public string Target { get; set; } }

    /// <summary>A path from config.json: relative paths are taken from the folder TouchPanel.exe is in.</summary>
    public static string Resolve(string path) =>
        string.IsNullOrWhiteSpace(path) ? null : Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path));

    /// <summary>presentMonExe if it exists, else the first PresentMon*.exe in a "tools\PresentMon" folder next to the app
    /// or one level up (the project folder when running from app\).</summary>
    public string FindPresentMon()
    {
        var p = Resolve(PresentMonExe);
        if (p != null && File.Exists(p)) return p;
        foreach (var dir in new[] { Path.Combine(AppContext.BaseDirectory, "tools", "PresentMon"), Path.Combine(AppContext.BaseDirectory, "..", "tools", "PresentMon") })
            if (Directory.Exists(dir) && Directory.GetFiles(dir, "PresentMon*.exe").OrderByDescending(f => f).FirstOrDefault() is string f) return Path.GetFullPath(f);
        return null;
    }

    public static Config Load(string path) =>
        JsonSerializer.Deserialize<Config>(File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
}

static class Program
{
    public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TouchPanel");

    /// <summary>Windows is signing out or shutting down: start no more programs (a program started now fails with
    /// 0xc0000142 "unable to start correctly", and Windows shows that as an error box).</summary>
    public static volatile bool ShuttingDown;

    /// <summary>Settings. A portable or self-built copy (its folder is writable) uses config.json next to TouchPanel.exe.
    /// An installed copy (Program Files, not writable) uses %LOCALAPPDATA%\TouchPanel\config.json, copied from the
    /// installed defaults on first start, so it can be edited and survives updates.</summary>
    static string ConfigPath()
    {
        string user = Path.Combine(DataDir, "config.json"), app = Path.Combine(AppContext.BaseDirectory, "config.json");
        bool writable;
        try { var probe = Path.Combine(AppContext.BaseDirectory, ".write-test"); File.WriteAllText(probe, ""); File.Delete(probe); writable = true; }
        catch { writable = false; }
        if (writable && File.Exists(app)) return app;
        if (File.Exists(user) || !File.Exists(app)) return user;
        try { Directory.CreateDirectory(DataDir); File.Copy(app, user); return user; } catch { return app; }
    }

    public static void Log(string msg)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.AppendAllText(Path.Combine(DataDir, "log.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}");
        }
        catch { }
    }

    public static readonly EventWaitHandle ExitSignal = new(false, EventResetMode.AutoReset, "TouchPanel.Exit");

    /// <summary>"TouchPanel.exe --check": reads profiles.json and Elite's bindings, writes check.txt; presses nothing.</summary>
    static void Check()
    {
        var o = new System.Text.StringBuilder();
        try
        {
            var raw = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "profiles.json")),
                documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            int n = 0, bad = 0;
            foreach (var p in raw["profiles"].AsArray())
            {
                foreach (var keys in new[] { "video", "jog" }.SelectMany(k => p[k]?.AsObject().Where(kv => kv.Value.GetValueKind() == JsonValueKind.String) ?? []))
                    if (!KeySender.Valid((string)keys.Value)) { bad++; o.AppendLine($"NOT UNDERSTOOD  {p["id"]} / {keys.Key}: {keys.Value}"); }
                foreach (var s in p["sections"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
                    foreach (var b in s["buttons"].AsArray())
                    {
                        n++;
                        string keys = (string)b["keys"];
                        if (!KeySender.Valid(keys)) { bad++; o.AppendLine($"NOT UNDERSTOOD  {p["id"]} / {b["label"]}: {keys}"); }
                    }
            }
            o.AppendLine($"profiles: {raw["profiles"].AsArray().Count}, buttons: {n}, not understood: {bad}");
        }
        catch (Exception e) { o.AppendLine("profiles.json: " + e.Message); }
        var elite = new EliteMonitor(); elite.LoadBinds();
        o.AppendLine($"Elite bindings: {elite.Binds.Count} from {elite.BindsSource}");
        foreach (var kv in elite.Binds.Where(kv => kv.Key is "LandingGearToggle" or "ToggleCargoScoop" or "DeployHardpointToggle" or "UseBoostJuice" or "IncreaseEnginesPower" or "ExplorationFSSEnter" or "PhotoCameraToggle"))
            o.AppendLine($"  {kv.Key} = {kv.Value}  valid={KeySender.Valid(kv.Value)}");
        foreach (int id in new[] { 359320, 281990, 1085660, 8930 })
            o.AppendLine($"Steam {id}: playtime {Steam.PlaytimeMinutes(id)} min, art {System.Text.Json.JsonSerializer.Serialize(Steam.Art(id))}");
        File.WriteAllText(Path.Combine(DataDir, "check.txt"), o.ToString());
    }

    [STAThread]
    static void Main(string[] args)
    {
        // "TouchPanel.exe --exit" closes the running panel cleanly (it puts the taskbar back), e.g. before a rebuild.
        if (args.Contains("--exit")) { ExitSignal.Set(); return; }
        if (args.Contains("--check")) { Check(); return; }
        // "TouchPanel.exe --send <keys>": test of the key path; presses the keys in the window in front.
        int si = Array.IndexOf(args, "--send");
        if (si >= 0 && si + 1 < args.Length)
        {
            var fg = Native.GetForegroundWindow();
            bool ok = KeySender.Send(args[si + 1], 30, KeySender.LayoutOf(fg));
            Thread.Sleep(3000);   // the keys go out on a background thread
            File.WriteAllText(Path.Combine(DataDir, "send.txt"), $"{(ok ? "sent" : "not understood")} to '{Native.WindowText(fg)}'");
            return;
        }

        using var single = new Mutex(true, "TouchPanel.SingleInstance", out bool first);
        if (!first) return;

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => Log("UI error: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("Fatal: " + e.ExceptionObject);

        string configPath = ConfigPath();
        Config config;
        try { config = Config.Load(configPath); }
        catch (Exception e) { MessageBox.Show("config.json could not be read:\n" + e.Message, "TouchPanel"); return; }

        Log("started");
        Application.Run(new PanelForm(config, configPath));
    }
}
