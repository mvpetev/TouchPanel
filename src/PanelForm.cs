using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace TouchPanel;

// A full-screen window on the touchscreen that never takes focus: touching it doesn't pull a game
// or any other app out of the foreground. The UI is a web page (www\index.html) fed with JSON.
sealed partial class PanelForm : Form
{
    readonly Config config;
    readonly string configPath;
    readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
    readonly System.Windows.Forms.Timer tick = new() { Interval = 1000 };
    readonly NotifyIcon tray = new();
    readonly SystemStats stats = new();
    readonly MediaControl media = new();
    readonly UsageTracker usage;
    readonly EliteMonitor elite = new();
    TouchCursor touchCursor;
    WindowGuard windowGuard;
    AutoGaming auto;
    Health health;
    GameSessions sessions;
    NetLatency latency;
    bool mixerOpen;
    static readonly string AutoOffFlag = Path.Combine(Program.DataDir, "autogaming-off.flag");
    Profiles profiles;
    FpsMonitor fps;

    bool ready, userHidden, mediaBusy;
    int tickCount;
    object mediaState;
    object devices;
    bool gamingMode;
    string lastFpsStatus;
    // The game seen last; kept while its process runs, so its screen stays up during alt-tab.
    // certain = a game profile or an exe in a game folder; "fullscreen" alone only switches the screen, it isn't logged as a session
    (int pid, string name, string desc, string profile, DateTime started, bool certain)? game;
    // Fullscreen programs that are never games (capture overlays, photo and video viewers, slideshows).
    static readonly HashSet<string> NeverGames = new(StringComparer.OrdinalIgnoreCase)
        { "SnippingTool", "ScreenSketch", "Microsoft.Photos", "Photos", "Video.UI", "Microsoft.Media.Player", "POWERPNT", "PowerPoint", "mspaint", "Clipchamp" };
    Profiles.Profile current;                    // profile of the app in front (null: none)
    IntPtr foregroundWindow;
    int foregroundPid;
    readonly Dictionary<string, string> descriptions = new(StringComparer.OrdinalIgnoreCase);

    public PanelForm(Config config, string configPath)
    {
        this.config = config; this.configPath = configPath;
        usage = new UsageTracker(config.UsageIgnore);
        Text = "TouchPanel";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        Controls.Add(web);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Show / hide panel", null, (_, _) => { userHidden = !userHidden; Place(); });
        mouseFence = config.KeepMouseOff;
        var fenceItem = new ToolStripMenuItem("Keep the mouse off the touchscreen") { Checked = mouseFence, CheckOnClick = true };
        fenceItem.CheckedChanged += (_, _) => { mouseFence = fenceItem.Checked; FenceTick(); };
        menu.Items.Add(fenceItem);
        fenceTimer.Tick += (_, _) => FenceTick();
        fenceTimer.Start();
        if (config.RestoreCursorAfterTouch)
            touchCursor = new TouchCursor { PanelScreen = () => Visible && !userHidden ? panelScreen : Rectangle.Empty };
        windowGuard = new WindowGuard(config.KeepWindowsOffAllow)
        {
            Enabled = config.KeepWindowsOff,
            PanelScreen = () => Visible && !userHidden ? panelScreen : Rectangle.Empty,
            OwnPids = () => stats.OwnPids ?? new HashSet<int> { Environment.ProcessId },
        };
        var guardItem = new ToolStripMenuItem("Keep windows off the touchscreen") { Checked = windowGuard.Enabled, CheckOnClick = true };
        guardItem.CheckedChanged += (_, _) => { windowGuard.Enabled = guardItem.Checked; if (guardItem.Checked) windowGuard.SweepSoon(1); };
        menu.Items.Add(guardItem);
        InitControls();
        menu.Items.Add("Home Assistant…", null, (_, _) => home.ShowSettings());
        menu.Items.Add("Reload page", null, (_, _) => web.CoreWebView2?.Reload());
        menu.Items.Add("Open config.json", null, (_, _) => Shell("notepad.exe", "\"" + configPath + "\""));
        menu.Items.Add("Exit", null, (_, _) => Close());
        try { tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application; } catch { tray.Icon = SystemIcons.Application; } tray.Text = "TouchPanel"; tray.ContextMenuStrip = menu; tray.Visible = true;
        tray.DoubleClick += (_, _) => { userHidden = !userHidden; Place(); };

        // A monitor switched off (gaming mode) sends its windows to the other screens, maybe the touchscreen.
        SystemEvents.DisplaySettingsChanged += (_, _) => BeginInvoke(() => { Place(); windowGuard.SweepSoon(); });
        tick.Tick += (_, _) => OnTick();

        if (config.FpsEnabled)
        {
            var pm = config.FindPresentMon();
            if (pm != null) { fps = new FpsMonitor(pm); fps.Start(); }
            else Program.Log("FPS: PresentMon not found (put PresentMon-*.exe in tools\\PresentMon, or set presentMonExe in config.json)");
        }
        try { profiles = Profiles.Load(Path.Combine(AppContext.BaseDirectory, "profiles.json")); }
        catch (Exception ex) { Program.Log("profiles.json: " + ex.Message); profiles = new Profiles(); }
        elite.LoadBinds();
        Program.Log($"profiles: {profiles.List.Count}, Elite binds: {elite.Binds.Count} from {elite.BindsSource}");

        auto = new AutoGaming(config, profiles);
        if (File.Exists(AutoOffFlag)) auto.Enabled = false;          // switched off on the panel earlier
        health = new Health(config.BurnInRunsDir);
        sessions = new GameSessions();
        latency = new NetLatency(config.PingTarget, config.PingIntervalMs);
        var autoItem = new ToolStripMenuItem("Automatic gaming mode (when a game starts)") { Checked = auto.Enabled, CheckOnClick = true };
        autoItem.CheckedChanged += (_, _) => SetAuto(autoItem.Checked);
        menu.Opening += (_, _) => autoItem.Checked = auto.Enabled;
        menu.Items.Insert(2, autoItem);

        new Thread(() => { Program.ExitSignal.WaitOne(); try { BeginInvoke(Close); } catch { } }) { IsBackground = true }.Start();
        SystemEvents.SessionEnding += (_, _) => { Program.ShuttingDown = true; ReleaseFence(); RestoreTaskbars(); };
    }

    // ---------- window behaviour ----------
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            // Called once from the base constructor too, before 'config' is set.
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
            if (config?.Topmost ?? true) cp.ExStyle |= Native.WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.StayDuringPeek(Handle); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x031D) After(150, () => clips?.Changed());               // WM_CLIPBOARDUPDATE; the copying app is done by then
        if (m.Msg == 0x0011 || m.Msg == 0x0016) Program.ShuttingDown = true;   // WM_QUERYENDSESSION, WM_ENDSESSION
        // Clicks and touches must not activate the panel (and so not deactivate the game).
        if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = Native.MA_NOACTIVATE; return; }
        if (m.Msg == Native.WM_POINTERACTIVATE) { m.Result = Native.PA_NOACTIVATE; return; }
        base.WndProc(ref m);
    }

    /// <summary>Puts the window on the touchscreen, or hides it. With coverTaskbar it fills the whole screen
    /// and the Windows taskbar on that screen (only that one) is hidden while the panel shows.</summary>
    void Place()
    {
        var names = Native.ActiveMonitorNames();
        var screen = string.IsNullOrWhiteSpace(config.PanelMonitorName)
            ? Screen.AllScreens.Where(s => !s.Primary).OrderBy(s => s.Bounds.Width * s.Bounds.Height).FirstOrDefault()   // the smallest secondary screen
            : Screen.AllScreens.FirstOrDefault(s =>
                names.TryGetValue(s.DeviceName, out var n) && n.Contains(config.PanelMonitorName, StringComparison.OrdinalIgnoreCase));
        if (screen == null || userHidden) { RestoreTaskbars(); if (Visible) Hide(); return; }
        panelScreen = screen.Bounds;
        var target = config.CoverTaskbar && !screen.Primary ? screen.Bounds : screen.WorkingArea;
        if (Bounds != target) Bounds = target;
        if (!Visible) Show();
        HideTaskbarOnPanel();
    }

    Rectangle panelScreen;
    readonly HashSet<IntPtr> hiddenTaskbars = new();

    void HideTaskbarOnPanel()
    {
        if (!config.CoverTaskbar || panelScreen.IsEmpty || !Visible) return;
        foreach (var h in Native.WindowsOfClass("Shell_SecondaryTrayWnd"))
        {
            if (!panelScreen.IntersectsWith(Native.WindowRect(h)) || !Native.IsWindowVisible(h)) continue;
            Native.ShowWindow(h, Native.SW_HIDE);
            hiddenTaskbars.Add(h);
        }
    }

    void RestoreTaskbars()
    {
        foreach (var h in hiddenTaskbars) Native.ShowWindow(h, Native.SW_SHOWNA);
        hiddenTaskbars.Clear();
    }

    // ---------- keep the mouse off the touchscreen ----------
    // The cursor is confined (ClipCursor) to the rectangle around the other screens; touch input isn't affected.
    // Windows drops the confinement on many events, so it is re-applied every 100 ms. When another program
    // confines the cursor itself (a game keeping it in its window), that program's setting is left alone.
    readonly System.Windows.Forms.Timer fenceTimer = new() { Interval = 100 };
    bool mouseFence;
    Rectangle fenceRect;

    void FenceTick()
    {
        if (!mouseFence || !Visible || panelScreen.IsEmpty) { ReleaseFence(); return; }
        var others = Screen.AllScreens.Select(s => s.Bounds).Where(b => b != panelScreen).ToList();
        if (others.Count == 0) { ReleaseFence(); return; }
        var allowed = others.Aggregate(Rectangle.Union);
        if (allowed.IntersectsWith(panelScreen)) { ReleaseFence(); return; }   // layout where a rectangle can't fence it off
        var cur = Native.CurrentClip();
        if (cur == allowed) { fenceRect = allowed; return; }
        if (cur.Contains(SystemInformation.VirtualScreen)) { Native.Clip(allowed); fenceRect = allowed; }
    }

    void ReleaseFence()
    {
        if (!fenceRect.IsEmpty && Native.CurrentClip() == fenceRect) Native.Unclip();
        fenceRect = Rectangle.Empty;
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Place();
        windowGuard.SweepSoon();                       // windows already on the touchscreen
        clips.Listen(Handle);
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Program.DataDir, "WebView2"));
            webEnv = env;
            await web.EnsureCoreWebView2Async(env);
            var cw = web.CoreWebView2;
            cw.Settings.AreDefaultContextMenusEnabled = false;
            cw.Settings.IsZoomControlEnabled = false;
            cw.Settings.IsPinchZoomEnabled = false;
            cw.Settings.IsSwipeNavigationEnabled = false;
            cw.Settings.IsStatusBarEnabled = false;
            cw.Settings.AreBrowserAcceleratorKeysEnabled = false;
            cw.SetVirtualHostNameToFolderMapping("panel.local", Path.Combine(AppContext.BaseDirectory, "www"), CoreWebView2HostResourceAccessKind.Allow);
            if (Directory.Exists(Steam.LibraryCache))
                cw.SetVirtualHostNameToFolderMapping("steam.local", Steam.LibraryCache, CoreWebView2HostResourceAccessKind.Allow);
            cw.WebMessageReceived += (_, a) => OnCommand(a.TryGetWebMessageAsString());
            cw.NavigationCompleted += (_, _) => { ready = true; SendConfig(); };
            cw.Navigate("https://panel.local/index.html");
            tick.Start();
        }
        catch (Exception ex) { Program.Log("WebView2 failed: " + ex); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.WindowsShutDown) Program.ShuttingDown = true;
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        tick.Stop(); fenceTimer.Stop(); touchCursor?.Dispose(); windowGuard?.Dispose(); latency?.Dispose(); brightness?.Dispose(); timers.Cancel(); tray.Visible = false; fps?.Dispose(); stats.Dispose(); usage.Save();
        ReleaseFence();
        RestoreTaskbars();
        base.OnFormClosed(e);
    }

    // ---------- data to the page ----------
    void Post(object o)
    {
        if (!ready || web.CoreWebView2 == null) return;
        try { web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(o)); } catch { }
    }

    void SendConfig()
    {
        if (!ready || web.CoreWebView2 == null) return;
        var msg = new System.Text.Json.Nodes.JsonObject
        {
            ["t"] = "config",
            ["launchers"] = JsonSerializer.SerializeToNode(config.Launchers.Select(l => new { label = l.Label, icon = l.Icon })),
            ["fpsEnabled"] = config.FpsEnabled,
            ["profiles"] = profiles.Raw?["profiles"]?.DeepClone(),
            ["eliteBinds"] = JsonSerializer.SerializeToNode(elite.Binds),
            ["eliteBindsSource"] = elite.BindsSource,
            ["snippets"] = JsonSerializer.SerializeToNode(config.Snippets.Select(s => new { label = s.Label, text = s.Text })),
            ["playlists"] = JsonSerializer.SerializeToNode(config.Playlists.Select(p => new { name = p.Name })),
        };
        tab = null;                              // a reloaded page starts with the sheet closed
        sentThumb = null; sentHistory = -1;      // the page was (re)loaded: send cover and history again
        try { web.CoreWebView2.PostWebMessageAsJson(msg.ToJsonString()); } catch { }
    }

    void OnTick()
    {
        tickCount++;
        try
        {
            // 1 update a second; 2 while a game runs, for the FPS graph.
            if (tickCount % 10 == 1) Place();                      // the monitor may have come back
            if (tickCount % 2 == 1)
            {
                HideTaskbarOnPanel();                               // Explorer brings it back after some changes
                if (fps != null && fps.Status != lastFpsStatus) { lastFpsStatus = fps.Status; Program.Log("FPS: " + fps.Status); }
                if (fps != null && tickCount == 21) Program.Log("FPS check: " + fps.Summary());
                gamingMode = !string.IsNullOrWhiteSpace(config.SecondMonitorName) &&
                    !Native.ActiveMonitorNames().Values.Any(n => n.Contains(config.SecondMonitorName, StringComparison.OrdinalIgnoreCase));
                devices = AudioControl.PlaybackDevices().Select(d => new { id = d.Id, name = d.Name }).ToList();
                try { auto.Tick(gamingMode); } catch (Exception ex) { Program.Log("auto gaming mode: " + ex.Message); }
                WatchHwinfo();
            }
            var app = Foreground();
            media.PreferExe = current?.Kind == "video" ? app?.name : null;
            if (!mediaBusy) _ = RefreshMedia();
            TickControls();
            var (level, muted) = AudioControl.SpeakerState();
            var def = AudioControl.DefaultPlayback();
            RefreshOwnPids();
            var sys = stats.Read();
            var logged = game is { certain: true } ? game : null;
            try { sessions.Tick(logged?.pid ?? 0, logged?.name, logged?.desc, logged != null && fps != null ? fps.Numbers(logged.Value.pid) : null, SystemStats.HwinfoValues()); }
            catch (Exception ex) { Program.Log("sessions: " + ex.Message); }

            // Which screen: the app in front if it has its own profile, else a running game, else the home screen.
            var gameProfile = game?.profile is string gp ? profiles.ById(gp) : null;
            var active = current != null && current.Kind != "game" ? current : (game != null ? gameProfile : current);
            bool gameView = game != null && (current == null || current.Kind == "game" || app?.context == "desktop");
            if (gameView) active = gameProfile;
            usage.Tick(app?.context == "desktop" ? null : app?.name, app?.desc, app?.context == "game");
            usage.Listen(media.Source, media.Playing);
            // Layout preview for testing: %LOCALAPPDATA%\TouchPanel\preview.txt holding a profile id shows that
            // screen for 2 minutes after the file is written (buttons stay locked: the app isn't in front).
            var preview = Preview();
            if (preview != null) { active = preview; gameView = preview.Kind == "game"; if (gameView) gameProfile = preview; }
            bool eliteView = gameView && gameProfile?.Special == "elite";
            if (eliteView) elite.Update();

            Post(new
            {
                t = "state",
                app,
                view = gameView ? (eliteView ? "elite" : "game") : active?.Kind ?? (app?.context == "call" ? "call" : "home"),
                profile = active?.Id,
                keysLive = KeysAllowed(active, out string keysWhy), keysWhy,
                game = game == null && !(preview?.Kind == "game") ? null : new
                {
                    pid = game?.pid ?? 0, name = game?.name ?? preview.Name, desc = game?.desc ?? preview.Name,
                    profile = preview?.Id ?? game.Value.profile,
                    sessionSec = Math.Round((DateTime.Now - (game?.started ?? DateTime.Now.AddMinutes(-62))).TotalSeconds),
                    totalMin = gameProfile?.SteamAppId > 0 ? Steam.PlaytimeMinutes(gameProfile.SteamAppId) : null,
                    art = gameProfile?.SteamAppId > 0 ? Steam.Art(gameProfile.SteamAppId) : null,
                    antiCheat = gameProfile?.AntiCheat ?? false,
                },
                fps = game != null && fps != null ? fps.For(game.Value.pid) : (app != null && fps != null ? fps.For(app.pid) : null),
                fpsStatus = fps?.Status ?? "off",
                sys,
                appStats = active?.Kind == "creative" ? stats.App(app?.name) : null,
                appToday = active != null && app != null ? Math.Round(usage.SecondsFor(app.name)) : 0,
                ame = stats.Busy("Adobe Media Encoder", 3),
                drives = active?.Kind == "creative" || active?.Id == "explorer" ? stats.Drives() : null,
                usage = tickCount % 5 == 1 || lastUsage == null ? (lastUsage = usage.Top(6)) : lastUsage,
                elite = eliteView ? elite.State() : null,
                media = mediaState,
                listened = Math.Round(usage.ListenedToday(media.Source)),
                idleSec = preview != null || demo != null ? 0 : Math.Round(UsageTracker.IdleSeconds()),
                demo,
                audio = new { level = Math.Round(level * 100), muted, mic = AudioControl.MicMuted(), device = def?.Id, devices },
                gamingMode,
                autoGaming = new { enabled = auto.Enabled, on = auto.AutoOn, game = auto.Game, streaming = auto.Streaming },
                health = health.State(),
                net = latency.State(),
                session = sessions.Current(),
                sessions = sessions.RecentView(8),
                mixer = mixerOpen ? Mixer() : null,
                ctl = ControlsState(),
            });
            // Cover and recently played go out only when they change (they are big compared to the rest).
            if (media.ThumbKey != sentThumb) { sentThumb = media.ThumbKey; Post(new { t = "thumb", key = media.ThumbKey, data = media.ThumbData }); }
            if (media.HistoryVersion != sentHistory) { sentHistory = media.HistoryVersion; Post(new { t = "history", items = media.History }); }
            tick.Interval = game != null ? 500 : 1000;
        }
        catch (Exception ex) { Program.Log("tick: " + ex.Message); }
    }

    // HWiNFO feeds the temperatures. If it isn't running for a minute, run its startup task again (Task Scheduler
    // starts it with the rights it needs; a task you registered can be run without elevation). At most every 10 min.
    DateTime hwMissingSince = DateTime.MaxValue, hwStartedAt = DateTime.MinValue;
    void WatchHwinfo()
    {
        if (string.IsNullOrWhiteSpace(config.HwinfoStartTask) || Program.ShuttingDown) return;
        if (Process.GetProcessesByName("HWiNFO64").Length > 0 || Process.GetProcessesByName("HWiNFO32").Length > 0) { hwMissingSince = DateTime.MaxValue; return; }
        var now = DateTime.Now;
        if (hwMissingSince == DateTime.MaxValue) { hwMissingSince = now; return; }
        if ((now - hwMissingSince).TotalSeconds < 60 || (now - hwStartedAt).TotalMinutes < 10) return;
        hwStartedAt = now;
        Program.Log($"HWiNFO is not running: starting it with the task \"{config.HwinfoStartTask}\"");
        Shell("schtasks.exe", $"/run /tn \"{config.HwinfoStartTask}\"", hidden: true);
    }

    // The panel's own processes (itself, its WebView2 processes, PresentMon) are left out of "busiest apps".
    CoreWebView2Environment webEnv;
    DateTime ownPidsAt = DateTime.MinValue;
    void RefreshOwnPids()
    {
        if ((DateTime.Now - ownPidsAt).TotalSeconds < 15) return;
        ownPidsAt = DateTime.Now;
        var set = new HashSet<int> { Environment.ProcessId };
        try { if (webEnv != null) foreach (var pi in webEnv.GetProcessInfos()) set.Add(pi.ProcessId); } catch { }
        if (fps?.ProcessId is int pm && pm != 0) set.Add(pm);
        stats.OwnPids = set;
    }

    async Task RefreshMedia()
    {
        mediaBusy = true;
        try { mediaState = await media.ReadAsync(); } finally { mediaBusy = false; }
    }

    object lastUsage;
    string sentThumb; int sentHistory = -1;

    DateTime sheetPreviewAt;
    string demo;            // "demo:<screen>" in preview.txt: the page shows sample data (for screenshots, no personal data)
    Profiles.Profile Preview()
    {
        demo = null;
        try
        {
            var f = Path.Combine(Program.DataDir, "preview.txt");
            if (!File.Exists(f) || (DateTime.Now - File.GetLastWriteTime(f)).TotalSeconds > 120) return null;
            string id = File.ReadAllText(f).Trim();
            // "demo:home", "demo:game", "demo:music", "demo:status", "demo:mixer", a Controls tab ("demo:pc", "demo:timer" ...)
            // or "demo:<profile id>" (e.g. demo:photoshop)
            if (id.StartsWith("demo:"))
            {
                demo = id[5..];
                var at = File.GetLastWriteTime(f);
                bool isSheet = demo is "status" or "mixer" || Tabs.Contains(demo);
                if (at != sheetPreviewAt) { sheetPreviewAt = at; Post(new { t = "open", sheet = demo == "status" ? "health" : isSheet ? demo : null }); }
                return profiles.ById(demo);
            }
            // "sheet:health" / "sheet:mixer" opens that pop-up once (for screenshots; it can't be clicked from a script).
            if (id.StartsWith("sheet:"))
            {
                var at = File.GetLastWriteTime(f);
                if (at != sheetPreviewAt) { sheetPreviewAt = at; Post(new { t = "open", sheet = id[6..] }); }
                return null;
            }
            return profiles.ById(id);
        }
        catch { return null; }
    }

    /// <summary>Whether the profile's buttons can press keys right now: its app must be in front,
    /// and it must not be a game with anti-cheat.</summary>
    bool KeysAllowed(Profiles.Profile p, out string why)
    {
        why = null;
        if (p == null) return false;
        if (p.AntiCheat) { why = "No key buttons in anti-cheat games"; return false; }
        bool inFront = p.Kind == "game" ? game != null && game.Value.pid == foregroundPid : current?.Id == p.Id;
        if (!inFront) { why = p.Name + " is not in front"; return false; }
        return true;
    }

    record AppInfo(int pid, string name, string desc, string title, bool fullscreen, string context);

    AppInfo Foreground()
    {
        IntPtr h = Native.GetForegroundWindow();
        if (h == IntPtr.Zero || h == Handle) return null;
        Native.GetWindowThreadProcessId(h, out uint pid);
        string path = Native.ProcessPath(pid);
        string name;
        try { name = path != null ? Path.GetFileNameWithoutExtension(path) : Process.GetProcessById((int)pid).ProcessName; }
        catch { name = "?"; }

        string cls = Native.ClassName(h);
        bool desktop = cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
        var rect = Native.WindowRect(h);
        bool fullscreen = !desktop && Screen.FromHandle(h).Bounds is var b && rect.Contains(b);

        string desc = Describe(path, name);
        string title = desktop ? "" : Native.WindowText(h);
        var profile = desktop ? null : profiles.Match(name, path, title);
        // Windows' own parts are never games, even fullscreen (the lock screen is): the shell list, and anything in C:\Windows.
        bool systemPart = UsageTracker.IsShellPart(name) || NeverGames.Contains(name) ||
            (path != null && path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase));
        bool notGame = systemPart || config.NotGames.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) || (profile != null && profile.Kind != "game");
        bool inGameFolder = path != null && config.GameFolders.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase));
        bool isGame = !desktop && !notGame && (profile?.Kind == "game" || inGameFolder || fullscreen);
        foregroundWindow = h; foregroundPid = (int)pid; current = profile;

        if (isGame && game?.pid != (int)pid)
        {
            DateTime started = DateTime.Now;
            try { started = Process.GetProcessById((int)pid).StartTime; } catch { }
            game = ((int)pid, name, profile?.Name ?? desc, profile?.Id, started, profile?.Kind == "game" || inGameFolder);
        }
        if (game != null && !Alive(game.Value.pid)) game = null;

        string context =
            isGame ? "game" :
            config.CallApps.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) ? "call" :
            desktop ? "desktop" : "app";

        return new AppInfo((int)pid, name, desc, title, fullscreen, context);
    }

    string Describe(string path, string name)
    {
        if (path == null) return name;
        if (descriptions.TryGetValue(path, out var d)) return d;
        try { d = FileVersionInfo.GetVersionInfo(path).FileDescription; } catch { }
        if (string.IsNullOrWhiteSpace(d)) d = name;
        descriptions[path] = d;
        return d;
    }

    static bool Alive(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; } catch { return false; }
    }

    // ---------- commands from the page ----------
    void OnCommand(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string cmd = r.GetProperty("cmd").GetString();
            switch (cmd)
            {
                case "media":
                    double v = r.TryGetProperty("value", out var mv) ? mv.GetDouble() : 0;
                    _ = media.CommandAsync(r.GetProperty("action").GetString(), v).ContinueWith(_ => BeginInvoke(() => _ = RefreshMedia()));
                    break;
                case "player": media.Pick(r.GetProperty("app").GetString()); _ = RefreshMedia(); break;
                case "video": OnVideo(r.GetProperty("action").GetString()); break;
                case "jog": OnJog(r.GetProperty("profile").GetString(), r.GetProperty("frames").GetInt32()); break;
                case "ctl": OnControls(r); break;
                case "volume": AudioControl.SetSpeakerVolume((float)(r.GetProperty("value").GetDouble() / 100)); break;
                case "mute": AudioControl.ToggleSpeakerMute(); break;
                case "mic": AudioControl.ToggleMicMute(); break;
                case "device": AudioControl.SetDefaultPlayback(r.GetProperty("id").GetString()); break;
                case "gamingMode":
                    auto.UserToggled();
                    Shell("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{Config.Resolve(config.GamingModeScript)}\"", hidden: true);
                    break;
                case "launch":
                    int i = r.GetProperty("index").GetInt32();
                    if (i >= 0 && i < config.Launchers.Count) Shell(config.Launchers[i].Target, null);
                    break;
                case "keys":
                {
                    var p = profiles.ById(r.GetProperty("profile").GetString());
                    if (!KeysAllowed(p, out _)) break;
                    int hold = r.TryGetProperty("hold", out var h) ? h.GetInt32() : (p.Kind == "game" ? 70 : 25);
                    if (!KeySender.Send(r.GetProperty("keys").GetString(), hold, KeySender.LayoutOf(foregroundWindow)))
                        Program.Log("keys not understood: " + r.GetProperty("keys").GetString());
                    break;
                }
                case "elite":
                {
                    var p = profiles.List.FirstOrDefault(x => x.Special == "elite");
                    if (!KeysAllowed(p, out _)) break;
                    if (elite.Binds.TryGetValue(r.GetProperty("action").GetString(), out var spec))
                        KeySender.Send(spec, 90, KeySender.LayoutOf(foregroundWindow));
                    break;
                }
                case "overlay":
                    // AMD Radeon overlay hotkey (Alt+R by default): for any game without anti-cheat.
                    if (game != null && game.Value.pid == foregroundPid && !(game.Value.profile is string gid && profiles.ById(gid)?.AntiCheat == true))
                        KeySender.Send(r.GetProperty("keys").GetString(), 60, KeySender.LayoutOf(foregroundWindow));
                    break;
                case "playlist":
                {
                    // TIDAL share links (https://tidal.com/browse/playlist/<id>, listen.tidal.com/...) open in the TIDAL app.
                    int pi = r.GetProperty("index").GetInt32();
                    if (pi < 0 || pi >= config.Playlists.Count) break;
                    var mt = System.Text.RegularExpressions.Regex.Match(config.Playlists[pi].Url ?? "", @"tidal\.com/(?:browse/)?(playlist|album|mix|artist|track)/([\w-]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (mt.Success) Shell($"tidal://{mt.Groups[1].Value.ToLowerInvariant()}/{mt.Groups[2].Value}", null);
                    else Program.Log("playlist link not understood: " + config.Playlists[pi].Url);
                    break;
                }
                case "log": Program.Log("page: " + r.GetProperty("msg").GetString()); break;
                case "touch": touchCursor?.PageTouch(r.GetProperty("down").GetBoolean()); break;
                case "autoGaming": SetAuto(!auto.Enabled); break;
                case "healthSeen": health.MarkSeen(); Program.Log("status: warnings marked as seen"); break;
                case "mixer": mixerOpen = r.GetProperty("open").GetBoolean(); break;
                case "appVolume": AudioControl.SetAppVolume(r.GetProperty("key").GetString(), (float)(r.GetProperty("value").GetDouble() / 100)); break;
                case "appMute": AudioControl.ToggleAppMute(r.GetProperty("key").GetString()); break;
            }
        }
        catch (Exception ex) { Program.Log("command " + json + ": " + ex.Message); }
    }

    void SetAuto(bool on)
    {
        if (auto.Enabled == on) return;
        auto.Enabled = on;
        try { if (on) File.Delete(AutoOffFlag); else { Directory.CreateDirectory(Program.DataDir); File.WriteAllText(AutoOffFlag, DateTime.Now.ToString("s")); } } catch { }
        Program.Log("automatic gaming mode " + (on ? "on" : "off"));
    }

    // The mixer must never stop the panel: any failure is logged once and shows as an empty list.
    bool mixerErrorLogged;
    object Mixer()
    {
        try { return AudioControl.AppSessions(FriendlyName).Select(a => new { key = a.Key, name = a.Name, volume = a.Volume, muted = a.Muted, playing = a.Playing }).ToList(); }
        catch (Exception ex) { if (!mixerErrorLogged) { mixerErrorLogged = true; Program.Log("mixer: " + ex.Message); } return new List<object>(); }
    }

    // A program's friendly name for the mixer: its profile name, else the file description ("Discord", "Firefox").
    string FriendlyName(int pid)
    {
        string path = Native.ProcessPath((uint)pid);
        string name = path != null ? Path.GetFileNameWithoutExtension(path) : "?";
        var prof = profiles.Match(name, path);
        return prof?.Name ?? Describe(path, name);
    }

    static void Shell(string file, string args, bool hidden = false)
    {
        if (Program.ShuttingDown) return;
        try
        {
            // Apps started from the panel open on the main screen (Windows would put them where the touch was).
            if (!hidden && Native.ShellExecuteOnMainScreen(file, args)) return;
            var psi = new ProcessStartInfo(file) { UseShellExecute = !hidden, CreateNoWindow = hidden };
            if (args != null) psi.Arguments = args;
            Process.Start(psi);
        }
        catch (Exception ex) { Program.Log("start " + file + ": " + ex.Message); }
    }
}
