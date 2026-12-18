using System.Runtime.InteropServices;
using System.Text.Json;

namespace TouchPanel;

// "Screen time": how long each app was in front today. Time doesn't count after 2 minutes without
// keyboard/mouse input, except in games (often played with a controller, which Windows doesn't see as input).
// Kept per day in %LOCALAPPDATA%\TouchPanel\usage\yyyy-MM-dd.json.
sealed class UsageTracker
{
    sealed class Entry { public string Name { get; set; } public double Seconds { get; set; } }

    readonly string dir = Path.Combine(Program.DataDir, "usage");
    Dictionary<string, Entry> today = new(StringComparer.OrdinalIgnoreCase);
    DateTime day = DateTime.Today, lastTick = DateTime.Now, lastSave = DateTime.Now;

    // Windows' own shell parts that come to the front but aren't apps you use: the lock screen (counted while the PC
    // is locked), Start, search, notifications, the touch keyboard, UAC and sign-in prompts, "Open with" ...
    static readonly string[] ShellParts =
    {
        "LockApp", "LogonUI", "SearchHost", "SearchApp", "SearchUI", "StartMenuExperienceHost", "ShellExperienceHost", "ShellHost",
        "TextInputHost", "ScreenClippingHost", "PickerHost", "consent", "CredentialUIBroker", "OpenWith", "rundll32", "dllhost",
        "dwm", "csrss", "sihost", "ctfmon", "SplashWindow", "TouchPanel", "msedgewebview2", "SystemSettingsAdminFlows",
    };
    // Installers and uninstallers (by their file description).
    static readonly System.Text.RegularExpressions.Regex Installer = new(@"(?i)^\s*(setup|uninstall|setup/uninstall|installer)\b");
    readonly HashSet<string> ignore;

    public UsageTracker(IEnumerable<string> extraIgnore)
    {
        ignore = new HashSet<string>(ShellParts.Concat(extraIgnore ?? Enumerable.Empty<string>()), StringComparer.OrdinalIgnoreCase);
        Load();
    }

    /// <summary>A part of Windows' own shell (lock screen, Start, search ...): never an app, never a game.</summary>
    public static bool IsShellPart(string exe) => exe != null && ShellParts.Contains(exe, StringComparer.OrdinalIgnoreCase);

    bool Ignored(string exe, string friendly) => ignore.Contains(exe) || (friendly != null && Installer.IsMatch(friendly));

    string FileFor(DateTime d) => Path.Combine(dir, d.ToString("yyyy-MM-dd") + ".json");

    void Load()
    {
        try
        {
            var f = FileFor(day);
            if (File.Exists(f))
                today = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(f)) is { } d
                    ? new Dictionary<string, Entry>(d, StringComparer.OrdinalIgnoreCase) : today;
        }
        catch { }
    }

    public void Save()
    {
        try { Directory.CreateDirectory(dir); File.WriteAllText(FileFor(day), JsonSerializer.Serialize(today)); }
        catch (Exception e) { Program.Log("usage save: " + e.Message); }
        lastSave = DateTime.Now;
    }

    public void Tick(string exe, string friendly, bool isGame)
    {
        var now = DateTime.Now;
        double dt = Math.Min(5, (now - lastTick).TotalSeconds);
        lastTick = now;
        if (now.Date != day) { Save(); day = now.Date; today = new(StringComparer.OrdinalIgnoreCase); }
        if (string.IsNullOrEmpty(exe) || Ignored(exe, friendly) || (!isGame && IdleSeconds() > 120)) return;
        if (!today.TryGetValue(exe, out var e)) today[exe] = e = new Entry();
        e.Name = friendly; e.Seconds += dt;
        if ((now - lastSave).TotalSeconds > 60) Save();
    }

    // Listening time per music source today (counted while something is playing, whatever is in front).
    DateTime lastListen = DateTime.Now;
    public void Listen(string source, bool playing)
    {
        var now = DateTime.Now;
        double dt = Math.Min(5, (now - lastListen).TotalSeconds);
        lastListen = now;
        if (!playing || string.IsNullOrEmpty(source)) return;
        string k = "listen:" + source;
        if (!today.TryGetValue(k, out var e)) today[k] = e = new Entry { Name = source };
        e.Seconds += dt;
    }
    public double ListenedToday(string source) => source != null && today.TryGetValue("listen:" + source, out var e) ? e.Seconds : 0;

    public double SecondsFor(string exe) => exe != null && today.TryGetValue(exe, out var e) ? e.Seconds : 0;

    // Apps only: not listening time, and not shell parts recorded before they were ignored.
    IEnumerable<KeyValuePair<string, Entry>> Apps => today.Where(kv => !kv.Key.StartsWith("listen:") && !Ignored(kv.Key, kv.Value.Name));

    public object Top(int n) => new
    {
        total = Math.Round(Apps.Sum(kv => kv.Value.Seconds)),
        apps = Apps.OrderByDescending(kv => kv.Value.Seconds).Take(n)
            .Select(kv => new { exe = kv.Key, name = kv.Value.Name, seconds = Math.Round(kv.Value.Seconds) }).ToList(),
    };

    public static double IdleSeconds()
    {
        var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref li) ? (Environment.TickCount - (int)li.dwTime) / 1000.0 : 0;
    }

    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO li);
}
