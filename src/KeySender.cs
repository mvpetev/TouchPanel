using System.Runtime.InteropServices;

namespace TouchPanel;

// Presses keys in the app in front (the panel never takes focus, so that app keeps receiving input).
// Keys go in as hardware scan codes, so games that read raw input / DirectInput see them too.
// Format: "Ctrl+Shift+Z", "Alt+[", "F9", "NumpadAdd", "Space"; a sequence is several of these separated by " then ".
static class KeySender
{
    public static bool Valid(string spec) => Parse(spec, IntPtr.Zero) != null;

    // Everything goes through one worker thread, so two quick taps can never mix their Ctrl / Shift.
    static readonly System.Collections.Concurrent.BlockingCollection<Action> Queue = new();
    static KeySender() => new Thread(() => { foreach (var job in Queue.GetConsumingEnumerable()) try { job(); } catch { } }) { IsBackground = true, Name = "keys" }.Start();

    /// <summary>Sends the keys on a background thread. Returns false if the text can't be understood.</summary>
    public static bool Send(string spec, int holdMs, IntPtr layout)
    {
        var combos = Parse(spec, layout);
        if (combos == null) return false;
        Queue.Add(() => { foreach (var c in combos) Press(c, holdMs, 40); });
        return true;
    }

    static void Press(Combo c, int holdMs, int gapMs)
    {
        foreach (var m in c.Modifiers) Key(m, false);
        Key(c.Main, false);
        Thread.Sleep(holdMs);
        Key(c.Main, true);
        foreach (var m in c.Modifiers.AsEnumerable().Reverse()) Key(m, true);
        Thread.Sleep(gapMs);
    }

    // ---------- jog strip: many small steps ----------
    static int jogPending;          // frames still to go: + forward, - back
    static int jogBusy;

    /// <summary>Moves by a number of frames with the app's own step keys, using its bigger step where it can. Drags add
    /// up while keys go out; at most 40 frames wait, so the picture stops when the finger does.</summary>
    public static void Jog(int frames, string back, string forward, string backBig, string forwardBig, int bigStep, IntPtr window)
    {
        jogPending = Math.Clamp(jogPending + frames, -40, 40);
        if (Interlocked.Exchange(ref jogBusy, 1) == 1) return;
        var layout = LayoutOf(window);
        var keys = new[] { back, forward, backBig, forwardBig }.Select(k => Parse(k, layout)?[0]).ToArray();
        Queue.Add(() =>
        {
            try
            {
                while (jogPending != 0 && Native.GetForegroundWindow() == window)
                {
                    bool fwd = jogPending > 0, big = bigStep > 1 && Math.Abs(jogPending) >= bigStep && keys[fwd ? 3 : 2] != null;
                    var k = keys[(big ? 2 : 0) + (fwd ? 1 : 0)];
                    if (k == null) break;
                    Interlocked.Add(ref jogPending, (fwd ? -1 : 1) * (big ? bigStep : 1));
                    Press(k, 8, 10);
                }
            }
            finally { jogPending = 0; Interlocked.Exchange(ref jogBusy, 0); }
        });
    }

    /// <summary>Types text as characters (any language, whatever the keyboard layout). Stops if another window comes to the front.</summary>
    public static void Type(string text, IntPtr window) => Queue.Add(() =>
    {
        foreach (char ch in text)
        {
            if (Native.GetForegroundWindow() != window) return;
            for (int up = 0; up < 2; up++)
            {
                var input = new INPUT { type = 1 };
                input.ki.wScan = ch; input.ki.dwFlags = 0x0004 | (up == 1 ? 0x0002u : 0);     // KEYEVENTF_UNICODE
                SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
            }
            Thread.Sleep(4);
        }
    });

    record struct Sc(ushort Code, bool Extended);
    record Combo(List<Sc> Modifiers, Sc Main);

    static List<Combo> Parse(string spec, IntPtr layout)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        var list = new List<Combo>();
        foreach (var part in spec.Split(" then ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // "Ctrl+Shift+Z"; a '+' key itself is written as the last token, e.g. "Ctrl++".
            string main;
            string[] modNames;
            if (part == "+") { main = "+"; modNames = Array.Empty<string>(); }
            else if (part.EndsWith("++")) { main = "+"; modNames = part[..^2].Split('+', StringSplitOptions.TrimEntries); }
            else
            {
                var all = part.Split('+', StringSplitOptions.TrimEntries);
                main = all[^1]; modNames = all[..^1];
            }
            if (main.Length == 0) return null;

            var mods = new List<Sc>();
            foreach (var t in modNames)
            {
                switch (t.ToLowerInvariant())
                {
                    case "ctrl": case "control": mods.Add(new Sc(0x1D, false)); break;
                    case "shift": mods.Add(new Sc(0x2A, false)); break;
                    case "alt": mods.Add(new Sc(0x38, false)); break;
                    case "win": mods.Add(new Sc(0x5B, true)); break;
                    default: return null;
                }
            }
            var sc = MainKey(main, layout, out bool needsShift);
            if (sc == null) return null;
            if (needsShift && !mods.Any(m => m.Code == 0x2A)) mods.Add(new Sc(0x2A, false));
            list.Add(new Combo(mods, sc.Value));
        }
        return list;
    }

    static readonly Dictionary<string, Sc> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = new(0x39, false), ["Enter"] = new(0x1C, false), ["Return"] = new(0x1C, false), ["Tab"] = new(0x0F, false),
        ["Esc"] = new(0x01, false), ["Escape"] = new(0x01, false), ["Backspace"] = new(0x0E, false),
        ["Delete"] = new(0x53, true), ["Del"] = new(0x53, true), ["Insert"] = new(0x52, true), ["Ins"] = new(0x52, true),
        ["Home"] = new(0x47, true), ["End"] = new(0x4F, true), ["PageUp"] = new(0x49, true), ["PgUp"] = new(0x49, true),
        ["PageDown"] = new(0x51, true), ["PgDn"] = new(0x51, true),
        ["Up"] = new(0x48, true), ["Down"] = new(0x50, true), ["Left"] = new(0x4B, true), ["Right"] = new(0x4D, true),
        ["Numpad0"] = new(0x52, false), ["Numpad1"] = new(0x4F, false), ["Numpad2"] = new(0x50, false), ["Numpad3"] = new(0x51, false),
        ["Numpad4"] = new(0x4B, false), ["Numpad5"] = new(0x4C, false), ["Numpad6"] = new(0x4D, false), ["Numpad7"] = new(0x47, false),
        ["Numpad8"] = new(0x48, false), ["Numpad9"] = new(0x49, false),
        ["NumpadAdd"] = new(0x4E, false), ["NumpadSubtract"] = new(0x4A, false), ["NumpadMultiply"] = new(0x37, false),
        ["NumpadDivide"] = new(0x35, true), ["NumpadDecimal"] = new(0x53, false), ["NumpadEnter"] = new(0x1C, true),
        ["F1"] = new(0x3B, false), ["F2"] = new(0x3C, false), ["F3"] = new(0x3D, false), ["F4"] = new(0x3E, false),
        ["F5"] = new(0x3F, false), ["F6"] = new(0x40, false), ["F7"] = new(0x41, false), ["F8"] = new(0x42, false),
        ["F9"] = new(0x43, false), ["F10"] = new(0x44, false), ["F11"] = new(0x57, false), ["F12"] = new(0x58, false),
        ["PrintScreen"] = new(0x37, true), ["CapsLock"] = new(0x3A, false),
    };

    static Sc? MainKey(string name, IntPtr layout, out bool needsShift)
    {
        needsShift = false;
        if (Named.TryGetValue(name, out var sc)) return sc;
        // A raw scan code, layout-independent: "SC1E" = A key position, "SCE048" = extended (Up arrow).
        if (name.StartsWith("SC", StringComparison.OrdinalIgnoreCase) && name.Length >= 4 &&
            int.TryParse(name[2..], System.Globalization.NumberStyles.HexNumber, null, out int raw))
            return new Sc((ushort)(raw & 0xFF), (raw & 0xFF00) == 0xE000);
        if (name.Length != 1) return null;
        // A character: find the key that types it on the current keyboard layout.
        short r = layout == IntPtr.Zero ? VkKeyScan(name[0]) : VkKeyScanEx(name[0], layout);
        if (r == -1)
        {
            // The layout can't type it (a Latin letter on a Cyrillic or Greek layout): shortcuts still sit on the US positions.
            int at = "QWERTYUIOP".IndexOf(char.ToUpperInvariant(name[0]));
            if (at >= 0) return new Sc((ushort)(0x10 + at), false);
            at = "ASDFGHJKL".IndexOf(char.ToUpperInvariant(name[0]));
            if (at >= 0) return new Sc((ushort)(0x1E + at), false);
            at = "ZXCVBNM".IndexOf(char.ToUpperInvariant(name[0]));
            if (at >= 0) return new Sc((ushort)(0x2C + at), false);
            return null;
        }
        byte vk = (byte)(r & 0xFF);
        int shiftState = (r >> 8) & 0xFF;
        if ((shiftState & ~1) != 0) return null;            // needs Ctrl/Alt (AltGr) on this layout: not supported
        needsShift = char.IsLetter(name[0]) ? false : (shiftState & 1) != 0;
        uint code = layout == IntPtr.Zero ? MapVirtualKey(vk, 4) : MapVirtualKeyEx(vk, 4, layout);
        if (code == 0) return null;
        return new Sc((ushort)(code & 0xFF), (code & 0xFF00) == 0xE000);
    }

    static void Key(Sc k, bool up)
    {
        var input = new INPUT { type = 1 };
        input.ki.wScan = k.Code;
        input.ki.dwFlags = 0x0008 | (up ? 0x0002u : 0) | (k.Extended ? 0x0001u : 0);
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    public static IntPtr LayoutOf(IntPtr hwnd) => GetKeyboardLayout(GetWindowThreadProcessId(hwnd, IntPtr.Zero));

    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] struct INPUT { [FieldOffset(0)] public int type; [FieldOffset(8)] public KEYBDINPUT ki; }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern short VkKeyScan(char c);
    [DllImport("user32.dll")] static extern short VkKeyScanEx(char c, IntPtr layout);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyEx(uint code, uint type, IntPtr layout);
    [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr pid);
}
