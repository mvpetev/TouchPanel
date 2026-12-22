using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace TouchPanel;

// Things you'd otherwise look for in Windows' menus: keep awake, screens off, lock, sleep, always on top, and
// PowerToys' colour picker. PowerToys' hotkeys are read from its own settings, so changed ones keep working.
static class PcControls
{
    static readonly string PowerToys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "PowerToys");

    public static bool Awake { get; private set; }

    /// <summary>Keeps the PC from going to sleep (downloads, renders). The screens still switch off as usual, which is
    /// what an OLED monitor wants. Call on the UI thread: Windows ties the request to the calling thread.</summary>
    public static void SetAwake(bool on) { Awake = on; SetThreadExecutionState(0x80000000 | (on ? 0x1u : 0)); }

    public static void Lock() => LockWorkStation();
    public static void Sleep() => Application.SetSuspendState(PowerState.Suspend, false, false);
    /// <summary>All screens off until the next key press, mouse move or touch.</summary>
    public static void ScreensOff(IntPtr window) => SendMessage(window, 0x0112 /* WM_SYSCOMMAND */, 0xF170 /* SC_MONITORPOWER */, 2);

    static bool Running(string process) { var p = Process.GetProcessesByName(process); foreach (var x in p) x.Dispose(); return p.Length > 0; }

    /// <summary>The colour picker's hotkey, or null if PowerToys' colour picker isn't running.</summary>
    public static string ColorPickerKeys() => Running("PowerToys.ColorPickerUI") ? Hotkey("ColorPicker", "ActivationShortcut") : null;
    static string OnTopKeys() => Running("PowerToys.AlwaysOnTop") ? Hotkey("AlwaysOnTop", "hotkey") : null;

    public static bool IsOnTop(IntPtr h) => h != IntPtr.Zero && ((long)GetWindowLongPtr(h, -20) & Native.WS_EX_TOPMOST) != 0;

    /// <summary>Pins the window in front above the others, or unpins it: through PowerToys if it runs (it draws its
    /// frame and remembers the window), else directly.</summary>
    public static void ToggleOnTop(IntPtr h, IntPtr layout)
    {
        if (h == IntPtr.Zero) return;
        if (OnTopKeys() is string keys && KeySender.Send(keys, 30, layout)) return;
        SetWindowPos(h, IsOnTop(h) ? -2 : -1, 0, 0, 0, 0, 0x0013 /* NOSIZE | NOMOVE | NOACTIVATE */);
    }

    static string Hotkey(string module, string property)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(PowerToys, module, "settings.json")));
            var k = doc.RootElement.GetProperty("properties").GetProperty(property);
            if (k.TryGetProperty("value", out var inner)) k = inner;
            int code = k.GetProperty("code").GetInt32();
            string key = code is >= '0' and <= '9' or >= 'A' and <= 'Z' ? ((char)code).ToString() : code is >= 0x70 and <= 0x7B ? "F" + (code - 0x6F) : null;
            if (key == null) return null;
            string mods = "";
            foreach (var (name, text) in new[] { ("win", "Win+"), ("ctrl", "Ctrl+"), ("alt", "Alt+"), ("shift", "Shift+") })
                if (k.GetProperty(name).GetBoolean()) mods += text;
            return mods.Length == 0 ? null : mods + key;
        }
        catch { return null; }
    }

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    [DllImport("user32.dll")] static extern bool LockWorkStation();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint msg, nint w, nint l);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, nint after, int x, int y, int cx, int cy, uint flags);
}
