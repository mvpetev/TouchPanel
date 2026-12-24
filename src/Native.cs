using System.Runtime.InteropServices;
using System.Text;

namespace TouchPanel;

// Win32 calls: window styles, the foreground window, and monitor names from the display configuration.
static class Native
{
    public const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080, WS_EX_TOPMOST = 0x00000008;
    public const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
    public const int WM_POINTERACTIVATE = 0x024B, PA_NOACTIVATE = 3;

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    [DllImport("user32.dll")] static extern bool ClipCursor(ref RECT r);
    [DllImport("user32.dll", EntryPoint = "ClipCursor")] static extern bool ClipCursorNull(IntPtr r);
    [DllImport("user32.dll")] static extern bool GetClipCursor(out RECT r);

    public static Rectangle CurrentClip() =>
        GetClipCursor(out var r) ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : Rectangle.Empty;
    public static void Clip(Rectangle a) { var r = new RECT { Left = a.Left, Top = a.Top, Right = a.Right, Bottom = a.Bottom }; ClipCursor(ref r); }
    public static void Unclip() => ClipCursorNull(IntPtr.Zero);

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    public const int SW_HIDE = 0, SW_SHOWNA = 8;

    /// <summary>Top-level windows of one class (e.g. the taskbars on secondary screens).</summary>
    public static List<IntPtr> WindowsOfClass(string cls)
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { if (ClassName(h) == cls) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    public static string WindowText(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity); return sb.ToString(); }
    public static string ClassName(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, sb.Capacity); return sb.ToString(); }
    public static IntPtr RootOwner(IntPtr h) => GetAncestor(h, 3);

    public static Rectangle WindowRect(IntPtr h) =>
        GetWindowRect(h, out var r) ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : Rectangle.Empty;

    public static string ProcessPath(uint pid)
    {
        IntPtr h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try { var sb = new StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null; }
        finally { CloseHandle(h); }
    }

    // ---------- display configuration: friendly monitor name per GDI device (\\.\DISPLAY1 ...) ----------
    [StructLayout(LayoutKind.Sequential)] struct LUID { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] struct PathSource { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }
    [StructLayout(LayoutKind.Sequential)] struct Rational { public uint Num; public uint Den; }
    [StructLayout(LayoutKind.Sequential)] struct PathTarget { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation; public uint scaling; public Rational refreshRate; public uint scanLineOrdering; public int targetAvailable; public uint statusFlags; }
    [StructLayout(LayoutKind.Sequential)] struct PathInfo { public PathSource source; public PathTarget target; public uint flags; }
    [StructLayout(LayoutKind.Sequential, Size = 64)] struct ModeInfo { public uint infoType; public uint id; public LUID adapterId; }
    [StructLayout(LayoutKind.Sequential)] struct InfoHeader { public uint type; public uint size; public LUID adapterId; public uint id; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct TargetName { public InfoHeader header; public uint flags; public uint outputTechnology; public ushort edidManufactureId; public ushort edidProductCodeId; public uint connectorInstance; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string friendlyName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string devicePath; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SourceName { public InfoHeader header; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string gdiName; }

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PathInfo[] paths, ref uint numModes, [Out] ModeInfo[] modes, IntPtr topologyId);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] static extern int GetTargetName(ref TargetName info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] static extern int GetSourceName(ref SourceName info);

    /// <summary>Active monitors: GDI device name (\\.\DISPLAYn) -> monitor name (e.g. "ANMITE").</summary>
    // ---------- start a program on the main screen ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellExecuteInfo
    {
        public int cbSize; public uint fMask; public IntPtr hwnd;
        public string lpVerb, lpFile, lpParameters, lpDirectory;
        public int nShow; public IntPtr hInstApp, lpIDList; public string lpClass;
        public IntPtr hkeyClass; public uint dwHotKey; public IntPtr hIconOrMonitor, hProcess;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ShellExecuteExW(ref ShellExecuteInfo info);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point pt, uint flags);

    /// <summary>Opens a program, file or link like Explorer does, with the main screen as its monitor hint,
    /// so it opens there and not on the touchscreen where the tap was. False if it couldn't be started.</summary>
    public static bool ShellExecuteOnMainScreen(string file, string args)
    {
        const uint SEE_MASK_NOASYNC = 0x100, SEE_MASK_FLAG_NO_UI = 0x400, SEE_MASK_HMONITOR = 0x200000;
        var info = new ShellExecuteInfo
        {
            cbSize = Marshal.SizeOf<ShellExecuteInfo>(), fMask = SEE_MASK_HMONITOR | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI,
            lpFile = file, lpParameters = args, nShow = 1 /* SW_SHOWNORMAL */,
            hIconOrMonitor = MonitorFromPoint(Point.Empty, 1 /* MONITOR_DEFAULTTOPRIMARY */),
        };
        return ShellExecuteExW(ref info);
    }

    /// <summary>Hovering a taskbar preview turns every other window to glass ("Peek"); this window stays as it is.</summary>
    public static void StayDuringPeek(IntPtr h) { int on = 1; DwmSetWindowAttribute(h, 12 /* DWMWA_EXCLUDED_FROM_PEEK */, ref on, sizeof(int)); }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);

    // ---------- HDR: brightness of normal (SDR) content ----------
    // Monitors ignore their own brightness setting while they show HDR. Windows then has its own level, the "SDR content
    // brightness" slider: 0-100 there is 80-480 nits. Reading it is documented; setting it isn't (type 0xFFFFFFEE), but it
    // is what the Settings slider and the common brightness tools use.
    [StructLayout(LayoutKind.Sequential)] struct ColorInfo2 { public InfoHeader header; public uint value, colorEncoding, bitsPerChannel, activeMode; }
    [StructLayout(LayoutKind.Sequential)] struct ColorInfo { public InfoHeader header; public uint value, colorEncoding, bitsPerChannel; }
    [StructLayout(LayoutKind.Sequential)] struct WhiteLevel { public InfoHeader header; public uint level; }
    [StructLayout(LayoutKind.Sequential)] struct SetWhiteLevel { public InfoHeader header; public uint level; public byte final; }
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] static extern int GetColorInfo2(ref ColorInfo2 info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] static extern int GetColorInfo(ref ColorInfo info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] static extern int GetWhiteLevel(ref WhiteLevel info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigSetDeviceInfo")] static extern int SetWhiteLevelInfo(ref SetWhiteLevel info);

    static InfoHeader? HdrTarget(string gdi)
    {
        if (GetDisplayConfigBufferSizes(2, out uint np, out uint nm) != 0) return null;
        var paths = new PathInfo[np]; var modes = new ModeInfo[nm];
        if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return null;
        for (int i = 0; i < np; i++)
        {
            var s = new SourceName(); s.header = new InfoHeader { type = 1, size = (uint)Marshal.SizeOf<SourceName>(), adapterId = paths[i].source.adapterId, id = paths[i].source.id };
            if (GetSourceName(ref s) != 0 || s.gdiName != gdi) continue;
            var h = new InfoHeader { adapterId = paths[i].target.adapterId, id = paths[i].target.id };
            var c2 = new ColorInfo2 { header = h with { type = 15, size = (uint)Marshal.SizeOf<ColorInfo2>() } };      // Windows 11 24H2 and newer
            if (GetColorInfo2(ref c2) == 0) return c2.activeMode == 2 ? h : null;
            var c = new ColorInfo { header = h with { type = 9, size = (uint)Marshal.SizeOf<ColorInfo>() } };
            return GetColorInfo(ref c) == 0 && (c.value & 2) != 0 ? h : null;
        }
        return null;
    }

    /// <summary>"SDR content brightness" of a screen in HDR mode, 0-100; null when it isn't in HDR.</summary>
    public static int? HdrSdrBrightness(string gdi)
    {
        if (HdrTarget(gdi) is not InfoHeader h) return null;
        var w = new WhiteLevel { header = h with { type = 11, size = (uint)Marshal.SizeOf<WhiteLevel>() } };
        return GetWhiteLevel(ref w) == 0 ? Math.Clamp((int)Math.Round((w.level * 80 / 1000.0 - 80) / 4), 0, 100) : null;
    }

    public static bool SetHdrSdrBrightness(string gdi, int percent)
    {
        if (HdrTarget(gdi) is not InfoHeader h) return false;
        var w = new SetWhiteLevel { header = h with { type = 0xFFFFFFEE, size = (uint)Marshal.SizeOf<SetWhiteLevel>() }, level = (uint)((80 + 4 * percent) * 1000 / 80), final = 1 };
        return SetWhiteLevelInfo(ref w) == 0;
    }

    public static Dictionary<string, string> ActiveMonitorNames() =>
        ActiveMonitors().ToDictionary(m => m.gdi, m => m.name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Active monitors with their device path (\\?\DISPLAY#SAM0F96#...): the path holds the EDID maker code,
    /// e.g. "SMK" for Apollo's SudoMaker virtual display, which exists only while a stream runs.</summary>
    public static List<(string gdi, string name, string path)> ActiveMonitors()
    {
        var result = new List<(string, string, string)>();
        if (GetDisplayConfigBufferSizes(2, out uint np, out uint nm) != 0) return result;
        var paths = new PathInfo[np]; var modes = new ModeInfo[nm];
        if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return result;
        for (int i = 0; i < np; i++)
        {
            var t = new TargetName(); t.header.type = 2; t.header.size = (uint)Marshal.SizeOf<TargetName>();
            t.header.adapterId = paths[i].target.adapterId; t.header.id = paths[i].target.id;
            var s = new SourceName(); s.header.type = 1; s.header.size = (uint)Marshal.SizeOf<SourceName>();
            s.header.adapterId = paths[i].source.adapterId; s.header.id = paths[i].source.id;
            if (GetTargetName(ref t) == 0 && GetSourceName(ref s) == 0 && !result.Any(r => r.Item1 == s.gdiName))
                result.Add((s.gdiName, t.friendlyName, t.devicePath ?? ""));
        }
        return result;
    }
}
