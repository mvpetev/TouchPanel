using System.Text.Json;

namespace TouchPanel;

// The Controls sheet (brightness, PC actions, timer, snippets and clipboard, Home Assistant, weather, notifications), the
// video screen's transport and the jog strip. The page says which tab is open, and only that tab's data is read and sent.
sealed partial class PanelForm
{
    static readonly string[] Tabs = { "pc", "timer", "paste", "home", "weather", "notif" };

    Brightness brightness;
    Clips clips;
    HomeAssistant home;
    Weather weather;
    Notifications notifications;
    readonly Timers timers = new();
    string tab;                     // the open tab, null while the sheet is closed
    string colorPickerKeys;

    void InitControls()
    {
        brightness = new Brightness();
        clips = new Clips(config.ClipboardHistory);
        home = new HomeAssistant(config.HomeAssistantEntities);
        weather = new Weather(config.WeatherPlace);
        notifications = new Notifications(config.Notifications);
    }

    void TickControls()
    {
        timers.Tick();
        _ = weather.Tick();
        if (notifications.Enabled && tickCount % 4 == 0) _ = notifications.Refresh();
        if (tab == "notif") notifications.MarkSeen();
        if (tab == "home" && tickCount % 3 == 0) _ = home.Refresh();
    }

    object ControlsState() => new
    {
        awake = PcControls.Awake,
        timer = timers.State(),
        weather = weather.Now,
        notif = notifications.Enabled ? notifications.New : (int?)null,
        weatherOn = weather.Enabled,
        tab,
        pc = tab != "pc" ? null : new { brightness = brightness.State(), picker = colorPickerKeys != null, onTop = PcControls.IsOnTop(foregroundWindow), front = InputTarget(out _) },
        paste = tab != "paste" ? null : new { front = InputTarget(out string why), why, history = clips.History, items = clips.State() },
        home = tab != "home" ? null : home.State(),
        forecast = tab != "weather" ? null : weather.Detail,
        notifs = tab != "notif" ? null : notifications.State(),
    };

    /// <summary>The app that would get text or a hotkey now. Never a game: some have anti-cheat, and none wants text.</summary>
    string InputTarget(out string why)
    {
        why = null;
        if (foregroundWindow == IntPtr.Zero || foregroundWindow != Native.GetForegroundWindow()) { why = "No app in front"; return null; }
        if (current?.Kind == "game" || current?.AntiCheat == true || (game != null && game.Value.pid == foregroundPid)) { why = "Not while a game is in front"; return null; }
        return current?.Name ?? Describe(Native.ProcessPath((uint)foregroundPid), "the app in front");
    }

    void OpenTab(string name)
    {
        tab = Tabs.Contains(name) ? name : null;
        if (tab == "pc") { brightness.Refresh(); colorPickerKeys = PcControls.ColorPickerKeys(); }
        if (tab == "home") _ = home.Refresh();
        if (tab == "notif") _ = notifications.Refresh();
    }

    void After(int ms, Action act)
    {
        var t = new System.Windows.Forms.Timer { Interval = ms };
        t.Tick += (_, _) => { t.Dispose(); act(); };
        t.Start();
    }

    /// <summary>Commands from the Controls sheet; "do" says which one.</summary>
    void OnControls(JsonElement r)
    {
        int Int(string name) => r.GetProperty(name).GetInt32();
        string Str(string name) => r.GetProperty(name).GetString();
        switch (Str("do"))
        {
            case "tab": OpenTab(r.TryGetProperty("tab", out var t) ? t.GetString() : null); break;

            case "brightness": brightness.Set(Str("id"), Int("value")); break;
            case "preset": brightness.ApplyPreset(Str("name") == "day" ? "day" : "night"); break;
            case "savePreset": brightness.SavePreset(Str("name") == "day" ? "day" : "night"); break;
            case "awake": PcControls.SetAwake(!PcControls.Awake); break;
            // a moment later: lifting the finger would wake the screens again at once
            case "screensOff": After(1500, () => PcControls.ScreensOff(Handle)); break;
            case "lock": PcControls.Lock(); break;
            case "sleep": After(800, PcControls.Sleep); break;
            case "snip": Shell("ms-screenclip:", null); break;
            case "picker": if (InputTarget(out _) != null && colorPickerKeys != null) KeySender.Send(colorPickerKeys, 30, KeySender.LayoutOf(foregroundWindow)); break;
            case "onTop": if (InputTarget(out _) != null) PcControls.ToggleOnTop(foregroundWindow, KeySender.LayoutOf(foregroundWindow)); break;

            case "timer": timers.Start(Int("sec")); break;
            case "timerAdd": timers.Add(Int("sec")); break;
            case "timerPause": timers.PauseOrResume(); break;
            case "timerCancel": timers.Cancel(); break;
            case "watch": timers.WatchToggle(); break;
            case "watchReset": timers.WatchReset(); break;

            case "snippet":
                int i = Int("index");
                if (InputTarget(out _) != null && i >= 0 && i < config.Snippets.Count) clips.Insert(config.Snippets[i].Text ?? "", foregroundWindow);
                break;
            case "clip": if (InputTarget(out _) != null) clips.PasteItem(Int("id"), foregroundWindow); break;
            case "clipRemove": clips.Remove(Int("id")); break;
            case "clipClear": clips.Clear(); break;

            case "homeTap": _ = home.Tap(Str("id")); break;
            case "homeSetup": home.ShowSettings(); break;

            case "notifDismiss": notifications.Dismiss(r.GetProperty("id").GetUInt32()); break;
            case "notifClear": _ = ClearNotifications(r.GetProperty("ids").EnumerateArray().Select(x => x.GetUInt32()).ToHashSet()); break;
        }
    }

    async Task ClearNotifications(HashSet<uint> ids)
    {
        int left = await notifications.Clear(ids);
        if (left > 0) Program.Log($"notifications: {left} of {ids.Count} not cleared");
        Post(new { t = "notifCleared", left });
    }

    /// <summary>Video screen: through Windows' media controls where the player offers them, else with the player's own
    /// keys (which need it in front).</summary>
    void OnVideo(string action)
    {
        var p = current;
        if (p == null || p.Kind != "video") return;
        bool viaWindows = media.IsFront && (action == "play" || media.CanSeek);
        if (viaWindows)
        {
            _ = (action switch { "play" => media.CommandAsync("playpause"), "back" => media.CommandAsync("skip", -10), _ => media.CommandAsync("skip", 10) })
                .ContinueWith(_ => { try { BeginInvoke(() => _ = RefreshMedia()); } catch { } });
            return;
        }
        if (KeysAllowed(p, out _) && p.Video.TryGetValue(action, out var keys)) KeySender.Send(keys, 25, KeySender.LayoutOf(foregroundWindow));
    }

    void OnJog(string profile, int frames)
    {
        var p = profiles.ById(profile);
        if (p?.Jog == null || !KeysAllowed(p, out _)) return;
        KeySender.Jog(Math.Clamp(frames, -40, 40), p.Jog.Back, p.Jog.Forward, p.Jog.BackBig, p.Jog.ForwardBig, p.Jog.BigStep, foregroundWindow);
    }
}
