using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TouchPanel;

/// <summary>Keeps app windows off the touchscreen. A window that opens there (an app remembering its last
/// position, Photos, a dialog), is restored, activated or dropped there, or lands there when a monitor is
/// switched off, is moved to the main screen, keeping its size and maximised state. Menus, tooltips, Windows'
/// shell, capture overlays, the panel itself and the apps in keepWindowsOffAllow are left alone.</summary>
sealed class WindowGuard : IDisposable
{
    /// <summary>The touchscreen's bounds; empty while the panel is hidden (the guard is off then).</summary>
    public Func<Rectangle> PanelScreen = () => Rectangle.Empty;
    /// <summary>The panel's own processes (itself, its WebView2 processes).</summary>
    public Func<HashSet<int>> OwnPids = () => new();
    public bool Enabled { get; set; } = true;

    readonly HashSet<string> allowed;
    readonly WinEventProc proc;                                   // a field: native code calls it
    readonly List<IntPtr> hooks = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 100 };
    readonly Dictionary<IntPtr, int> watch = new();              // window -> ticks since its event
    readonly Dictionary<IntPtr, List<DateTime>> moved = new();   // recent moves per window
    readonly Dictionary<IntPtr, (DateTime at, string device)> settle = new();   // moved: centre again after its DPI change
    readonly HashSet<IntPtr> failed = new();
    int sweepIn = -1;

    // Checked this many 100-ms ticks after its event: apps often place their window only after showing it.
    static readonly int[] CheckAt = { 1, 4, 10, 25 };

    static readonly HashSet<string> SkipProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "LockApp", "LogonUI", "SearchHost", "SearchApp", "SearchUI", "StartMenuExperienceHost", "ShellExperienceHost",
        "ShellHost", "TextInputHost", "ScreenClippingHost", "dwm", "csrss", "sihost", "ctfmon", "TouchPanel",
    };
    static readonly HashSet<string> SkipClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "#32768", "tooltips_class32", "SysShadow",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "ForegroundStaging", "MultitaskingViewFrame",
        "TaskListThumbnailWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland", "Xaml_WindowedPopupClass",
    };

    public WindowGuard(IEnumerable<string> allow)
    {
        allowed = new(allow ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        proc = OnEvent;
        // shown, came to the front, restored from minimised, dropped after a move
        foreach (var ev in new uint[] { EVENT_OBJECT_SHOW, EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_MINIMIZEEND, EVENT_SYSTEM_MOVESIZEEND })
            hooks.Add(SetWinEventHook(ev, ev, IntPtr.Zero, proc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS));
        timer.Tick += (_, _) => Tick();
    }

    /// <summary>Checks every window again in a moment (after a display change, or when the guard starts).</summary>
    public void SweepSoon(int ticks = 20) { sweepIn = ticks; timer.Start(); }

    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!Enabled || hwnd == IntPtr.Zero || idObject != 0 || idChild != 0) return;
        if (GetAncestor(hwnd, GA_ROOT) != hwnd) return;          // child windows: their top-level window counts
        watch[hwnd] = 0;
        timer.Start();
    }

    void Tick()
    {
        var panel = Enabled ? PanelScreen() : Rectangle.Empty;
        if (sweepIn >= 0 && --sweepIn < 0 && !panel.IsEmpty)
            EnumWindows((h, _) => { if (IsWindowVisible(h)) watch.TryAdd(h, CheckAt[0] - 1); return true; }, IntPtr.Zero);
        foreach (var h in watch.Keys.ToList())
        {
            int n = ++watch[h];
            if (!panel.IsEmpty && Array.IndexOf(CheckAt, n) >= 0)
                try { Check(h, panel); } catch (Exception ex) { Program.Log("window guard: " + ex.Message); }
            if (watch.TryGetValue(h, out var now) && now >= CheckAt[^1]) watch.Remove(h);   // a move starts its checks again
        }
        foreach (var h in settle.Keys.ToList())
            if ((DateTime.Now - settle[h].at).TotalSeconds > 3) settle.Remove(h);
        if (watch.Count == 0 && sweepIn < 0 && settle.Count == 0) timer.Stop();
    }

    void Check(IntPtr h, Rectangle panel)
    {
        if (!IsWindow(h) || !IsWindowVisible(h) || IsIconic(h)) return;
        var screen = Screen.FromHandle(h);
        if (settle.TryGetValue(h, out var s) && screen.DeviceName == s.device) { Centre(h, screen); return; }
        if (screen.Bounds != panel) return;
        if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return;   // not really shown (yet)
        long style = GetWindowLongPtr(h, GWL_STYLE).ToInt64(), ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
        bool caption = (style & WS_CAPTION) == WS_CAPTION, appWindow = (ex & WS_EX_APPWINDOW) != 0;
        if ((style & WS_CHILD) != 0 || (ex & WS_EX_NOACTIVATE) != 0) return;
        if ((ex & WS_EX_TOOLWINDOW) != 0 && !appWindow) return;                  // palettes, overlays, notifications
        if (!caption && !appWindow && GetWindow(h, GW_OWNER) != IntPtr.Zero) return;   // menus and popups of a window
        if (!caption && (ex & WS_EX_TOPMOST) != 0) return;                      // capture and game overlays
        var rect = Native.WindowRect(h);
        if (rect.Width < 80 || rect.Height < 60) return;
        if (SkipClasses.Contains(Native.ClassName(h))) return;
        GetWindowThreadProcessId(h, out uint pid);
        if (OwnPids().Contains((int)pid)) return;
        string name; try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { return; }
        if (SkipProcesses.Contains(name) || allowed.Contains(name)) return;

        var target = Screen.AllScreens.Where(x => x.Bounds != panel)
            .OrderByDescending(x => x.Primary).ThenByDescending(x => x.Bounds.Width * x.Bounds.Height).FirstOrDefault();
        if (target == null) return;
        // An app that keeps putting its window back is let be after three tries.
        var times = moved.TryGetValue(h, out var t) ? t : moved[h] = new List<DateTime>();
        times.RemoveAll(x => (DateTime.Now - x).TotalSeconds > 20);
        if (times.Count >= 3) return;
        times.Add(DateTime.Now);

        string title = Native.WindowText(h);
        if (Move(h, rect, caption, screen, target))
        {
            settle[h] = (DateTime.Now, target.DeviceName);
            watch[h] = 0;
            Program.Log($"window guard: moved {name} \"{title}\" from the touchscreen to {target.DeviceName}");
        }
        else if (failed.Add(h))
            Program.Log($"window guard: can't move {name} \"{title}\" (error {Marshal.GetLastWin32Error()}; an app running as administrator can only be moved by hand)");
    }

    static bool Move(IntPtr h, Rectangle rect, bool caption, Screen from, Screen to)
    {
        const uint flags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        if (!caption && rect.Contains(from.Bounds))          // borderless fullscreen (slideshow, video): fill the main screen
            return SetWindowPos(h, IntPtr.Zero, to.Bounds.X, to.Bounds.Y, to.Bounds.Width, to.Bounds.Height, flags);
        bool max = IsZoomed(h);
        if (max) { ShowWindow(h, SW_SHOWNOACTIVATE); rect = Native.WindowRect(h); }   // restore, move, maximise there
        var wa = to.WorkingArea;
        int w = Math.Min(rect.Width, wa.Width), hgt = Math.Min(rect.Height, wa.Height);
        bool ok = SetWindowPos(h, IntPtr.Zero, wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - hgt) / 2, w, hgt, flags);
        if (max) ShowWindow(h, SW_MAXIMIZE);
        return ok;
    }

    // After the move the app rescales itself for the main screen's DPI: centre it again (size unchanged).
    static void Centre(IntPtr h, Screen screen)
    {
        if (IsZoomed(h)) return;
        var r = Native.WindowRect(h); var wa = screen.WorkingArea;
        int x = wa.X + (wa.Width - r.Width) / 2, y = wa.Y + Math.Max(0, (wa.Height - r.Height) / 2);
        if (Math.Abs(r.X - x) > 8 || Math.Abs(r.Y - y) > 8)
            SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    public void Dispose()
    {
        timer.Stop(); timer.Dispose();
        foreach (var hk in hooks) if (hk != IntPtr.Zero) UnhookWinEvent(hk);
        hooks.Clear();
    }

    // ---------- Win32 ----------
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MOVESIZEEND = 0x000B, EVENT_SYSTEM_MINIMIZEEND = 0x0017, EVENT_OBJECT_SHOW = 0x8002;
    const uint WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;
    const uint GA_ROOT = 2, GW_OWNER = 4;
    const int GWL_STYLE = -16, GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14, SW_SHOWNOACTIVATE = 4, SW_MAXIMIZE = 3;
    const long WS_CHILD = 0x40000000, WS_CAPTION = 0x00C00000;
    const long WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x08000000;
    const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;

    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
}
