# GamingMode.ps1 (part of TouchPanel)
# Gaming mode ON:  turns off a second monitor and switches the default audio to another device (e.g. 5.1 speakers).
# Gaming mode OFF: turns the second monitor back on (same layout as before) and switches the audio back.
#
# The monitor is found by its own name, not by port or display number, so re-cabling doesn't break it.
#
# Usage:
#   GamingMode.ps1                      -> toggle (ON if the Samsung is on, otherwise OFF)
#   GamingMode.ps1 -Mode On | Off       -> force on / off
#   GamingMode.ps1 -Mode Status         -> show monitors and the current audio device
#   GamingMode.ps1 -Only Monitor        -> only the monitor part (or -Only Audio)

param(
    [ValidateSet('Toggle', 'On', 'Off', 'Status')]
    [string]$Mode = 'Toggle',
    [ValidateSet('Both', 'Monitor', 'Audio')]
    [string]$Only = 'Both',
    # ---- settings: set these two for your PC (or pass them as parameters) ----
    [string]$SecondMonitorName = '',  # part of the monitor's name as Windows reports it, e.g. 'U32R59' ("GamingMode.ps1 -Mode Status" lists them)
    [string]$GamingAudioName   = ''   # part of the gaming audio device's name in Sound settings, e.g. 'Realtek'
)

$StateDir  = Join-Path $env:LOCALAPPDATA 'TouchPanel\gamingmode'
New-Item -ItemType Directory -Force -Path $StateDir | Out-Null
$StateFile = Join-Path $StateDir 'previous-audio-device.txt'
$LogFile   = Join-Path $StateDir 'last-run.txt'

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace GamingMode {
    // ---------- displays (Windows display configuration API) ----------
    [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] public struct PathSource { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }
    [StructLayout(LayoutKind.Sequential)] public struct Rational { public uint Num; public uint Den; }
    [StructLayout(LayoutKind.Sequential)] public struct PathTarget { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation; public uint scaling; public Rational refreshRate; public uint scanLineOrdering; public int targetAvailable; public uint statusFlags; }
    [StructLayout(LayoutKind.Sequential)] public struct PathInfo { public PathSource source; public PathTarget target; public uint flags; }
    [StructLayout(LayoutKind.Explicit, Size = 64)] public struct ModeInfo {
        [FieldOffset(0)] public uint infoType; [FieldOffset(4)] public uint id; [FieldOffset(8)] public LUID adapterId;
        // source-mode view of the union
        [FieldOffset(16)] public uint srcWidth; [FieldOffset(20)] public uint srcHeight; [FieldOffset(24)] public uint srcFormat; [FieldOffset(28)] public int srcX; [FieldOffset(32)] public int srcY;
        // raw cover of the whole union so nothing is lost when the array is passed back
        [FieldOffset(16)] public ulong r0; [FieldOffset(24)] public ulong r1; [FieldOffset(32)] public ulong r2; [FieldOffset(40)] public ulong r3; [FieldOffset(48)] public ulong r4; [FieldOffset(56)] public ulong r5;
    }
    [StructLayout(LayoutKind.Sequential)] public struct InfoHeader { public uint type; public uint size; public LUID adapterId; public uint id; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct TargetName { public InfoHeader header; public uint flags; public uint outputTechnology; public ushort edidManufactureId; public ushort edidProductCodeId; public uint connectorInstance; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string friendlyName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string devicePath; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct SourceName { public InfoHeader header; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string gdiName; }

    public static class Display {
        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PathInfo[] paths, ref uint numModes, [Out] ModeInfo[] modes, IntPtr topologyId);
        [DllImport("user32.dll")] static extern int SetDisplayConfig(uint numPaths, [In] PathInfo[] paths, uint numModes, [In] ModeInfo[] modes, uint flags);
        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] static extern int GetTargetName(ref TargetName info);
        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] static extern int GetSourceName(ref SourceName info);

        const uint QDC_ONLY_ACTIVE_PATHS = 2;
        const uint SDC_TOPOLOGY_EXTEND = 0x4, SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x20, SDC_APPLY = 0x80, SDC_ALLOW_CHANGES = 0x400;
        const uint INVALID = 0xFFFFFFFF;

        public static PathInfo[] Paths = new PathInfo[0];
        public static ModeInfo[] Modes = new ModeInfo[0];

        public static int Query() {
            uint np, nm;
            int r = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out np, out nm); if (r != 0) return r;
            var p = new PathInfo[np]; var m = new ModeInfo[nm];
            r = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, p, ref nm, m, IntPtr.Zero); if (r != 0) return r;
            Array.Resize(ref p, (int)np); Array.Resize(ref m, (int)nm);
            Paths = p; Modes = m; return 0;
        }
        public static string MonitorName(int i) {
            var t = new TargetName(); t.header.type = 2; t.header.size = (uint)Marshal.SizeOf(typeof(TargetName));
            t.header.adapterId = Paths[i].target.adapterId; t.header.id = Paths[i].target.id;
            return GetTargetName(ref t) == 0 ? t.friendlyName : "";
        }
        public static string GdiName(int i) {
            var s = new SourceName(); s.header.type = 1; s.header.size = (uint)Marshal.SizeOf(typeof(SourceName));
            s.header.adapterId = Paths[i].source.adapterId; s.header.id = Paths[i].source.id;
            return GetSourceName(ref s) == 0 ? s.gdiName : "";
        }
        public static string Connection(int i) {
            switch (Paths[i].target.outputTechnology) {
                case 0: return "VGA"; case 4: return "DVI"; case 5: return "HDMI"; case 10: return "DisplayPort"; case 11: return "DisplayPort (embedded)";
                default: return "other (" + Paths[i].target.outputTechnology + ")";
            }
        }
        static int SrcMode(int i) { uint mi = Paths[i].source.modeInfoIdx; return (mi < Modes.Length && Modes[mi].infoType == 1) ? (int)mi : -1; }
        public static string Layout(int i) { int m = SrcMode(i); return m < 0 ? "" : Modes[m].srcWidth + "x" + Modes[m].srcHeight + " at " + Modes[m].srcX + "," + Modes[m].srcY; }
        public static bool IsPrimary(int i) { int m = SrcMode(i); return m >= 0 && Modes[m].srcX == 0 && Modes[m].srcY == 0; }

        // Turns off one display, keeping every other one as it is. If the one that stays alone isn't
        // at 0,0 (i.e. not the main display), it is moved there so it becomes the main display.
        public static int Deactivate(int off) {
            var paths = (PathInfo[])Paths.Clone(); var modes = (ModeInfo[])Modes.Clone();
            paths[off].flags &= ~1u; paths[off].source.modeInfoIdx = INVALID; paths[off].target.modeInfoIdx = INVALID;
            int stay = -1, active = 0;
            for (int i = 0; i < paths.Length; i++) if ((paths[i].flags & 1) != 0) { active++; stay = i; }
            if (active == 0) return 87;
            if (active == 1) { uint mi = paths[stay].source.modeInfoIdx; if (mi < modes.Length && modes[mi].infoType == 1) { modes[mi].srcX = 0; modes[mi].srcY = 0; } }
            return SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES);
        }
        // Back to "Extend": Windows restores the extended layout it remembers for these monitors.
        public static int Extend() { return SetDisplayConfig(0, null, 0, null, SDC_APPLY | SDC_TOPOLOGY_EXTEND); }
    }

    // ---------- audio (default playback device) ----------
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig {
        int GetMixFormat(string id, IntPtr format);
        int GetDeviceFormat(string id, int def, IntPtr format);
        int ResetDeviceFormat(string id);
        int SetDeviceFormat(string id, IntPtr endpointFormat, IntPtr mixFormat);
        int GetProcessingPeriod(string id, int def, IntPtr defPeriod, IntPtr minPeriod);
        int SetProcessingPeriod(string id, IntPtr period);
        int GetShareMode(string id, IntPtr mode);
        int SetShareMode(string id, IntPtr mode);
        int GetPropertyValue(string id, IntPtr key, IntPtr value);
        int SetPropertyValue(string id, IntPtr key, IntPtr value);
        int SetDefaultEndpoint(string id, int role);
        int SetEndpointVisibility(string id, int visible);
    }
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class CPolicyConfigClient { }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice {
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, out IntPtr iface);
        int OpenPropertyStore(int access, out IntPtr store);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        int GetState(out int state);
    }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

    public static class Audio {
        // Roles changed: Console (games, system sounds) and Multimedia (music, video).
        // Communications (Discord/Teams calls) is left alone.
        public static string GetDefault() {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator(); IMMDevice dev;
            Marshal.ThrowExceptionForHR(en.GetDefaultAudioEndpoint(0, 1, out dev));
            string id; Marshal.ThrowExceptionForHR(dev.GetId(out id)); return id;
        }
        public static void SetDefault(string id) {
            var pc = (IPolicyConfig)new CPolicyConfigClient();
            Marshal.ThrowExceptionForHR(pc.SetDefaultEndpoint(id, 0));
            Marshal.ThrowExceptionForHR(pc.SetDefaultEndpoint(id, 1));
        }
    }
}
'@

$log = New-Object System.Collections.Generic.List[string]
function Say([string]$m) { $log.Add($m); Write-Output $m }

# ---------------- monitor ----------------
function Get-Displays {
    $r = [GamingMode.Display]::Query()
    if ($r -ne 0) { throw "Couldn't read the display setup (Windows error $r)." }
    for ($i = 0; $i -lt [GamingMode.Display]::Paths.Length; $i++) {
        [pscustomobject]@{ Index = $i; Name = [GamingMode.Display]::MonitorName($i); Windows = [GamingMode.Display]::GdiName($i)
                           Primary = [GamingMode.Display]::IsPrimary($i); Connection = [GamingMode.Display]::Connection($i); Layout = [GamingMode.Display]::Layout($i) }
    }
}
function Get-SecondMonitor { @(Get-Displays) | Where-Object { $_.Name -match [regex]::Escape($SecondMonitorName) } | Select-Object -First 1 }

function Set-SecondMonitor([bool]$On) {
    $second = Get-SecondMonitor
    if ($On) {
        if ($second) { Say "Second monitor: already on"; return }
        $r = [GamingMode.Display]::Extend()
        if ($r -ne 0) { throw "Turning the second monitor back on failed (Windows error $r). Press Win+P and pick Extend." }
        Start-Sleep -Milliseconds 1500
        if (Get-SecondMonitor) { Say "Second monitor: on" } else { Say "Second monitor: Extend applied, but '$SecondMonitorName' isn't active. Is it switched on and connected?" }
    } else {
        if (-not $second) { Say "Second monitor: already off (or not connected)"; return }
        if (@(Get-Displays).Count -lt 2) { Say "Second monitor: it's the only active display, leaving it on"; return }
        $r = [GamingMode.Display]::Deactivate($second.Index)
        if ($r -ne 0) { throw "Turning the second monitor off failed (Windows error $r). Press Win+P and pick PC screen only." }
        Start-Sleep -Milliseconds 1500
        if (Get-SecondMonitor) { Say "Second monitor: Windows reported success, but it is still on" } else { Say "Second monitor: off ($($second.Name))" }
    }
}

# ---------------- audio ----------------
function Get-PlaybackDevices {
    Get-PnpDevice -Class AudioEndpoint -PresentOnly |
        Where-Object { $_.Status -eq 'OK' -and $_.InstanceId -match '\{0\.0\.0\.' } |
        ForEach-Object { [pscustomobject]@{ Name = $_.FriendlyName; Id = ($_.InstanceId -replace '^SWD\\MMDEVAPI\\', '') } }
}
function Get-DeviceName($id) { $m = Get-PlaybackDevices | Where-Object { $_.Id -eq $id }; if ($m) { $m.Name } else { $id } }

function Set-GamingAudio([bool]$On) {
    $devices = Get-PlaybackDevices
    $gaming = $devices | Where-Object { $_.Name -match [regex]::Escape($GamingAudioName) } | Select-Object -First 1
    if (-not $gaming) { throw "Couldn't find a playback device matching '$GamingAudioName'. Is it enabled in Sound settings?" }
    $current = [GamingMode.Audio]::GetDefault()
    if ($On) {
        if ($current -eq $gaming.Id) { Say "Audio: already on $($gaming.Name)"; return }
        Set-Content -Path $StateFile -Value $current -Encoding UTF8
        [GamingMode.Audio]::SetDefault($gaming.Id)
        Say "Audio: $($gaming.Name)"
    } else {
        if ($current -ne $gaming.Id) { Say "Audio: not on 5.1, leaving $(Get-DeviceName $current)"; return }
        $previous = if (Test-Path $StateFile) { (Get-Content $StateFile -Raw).Trim() }
        if (-not $previous -or -not ($devices | Where-Object { $_.Id -eq $previous })) { throw "Audio: don't know which device to switch back to (it may be unplugged). Pick one in Sound settings." }
        [GamingMode.Audio]::SetDefault($previous)
        Say "Audio: back to $(Get-DeviceName $previous)"
    }
}

# ---------------- main ----------------
try {
    if ($Mode -eq 'Status') {
        Get-Displays | Format-Table Name, Windows, Primary, Connection, Layout -AutoSize | Out-String | Write-Output
        Write-Output "Second monitor ('$SecondMonitorName'): $(if (Get-SecondMonitor) { 'on' } else { 'off' })"
        Write-Output "Default audio: $(Get-DeviceName ([GamingMode.Audio]::GetDefault()))"
        return
    }
    if ($Mode -eq 'Toggle') {
        $gamingOn = if ($Only -eq 'Audio') {
            $g = Get-PlaybackDevices | Where-Object { $_.Name -match [regex]::Escape($GamingAudioName) } | Select-Object -First 1
            $g -and ([GamingMode.Audio]::GetDefault() -eq $g.Id)
        } else { -not (Get-SecondMonitor) }
        $Mode = if ($gamingOn) { 'Off' } else { 'On' }
    }
    if ($Only -ne 'Audio' -and -not $SecondMonitorName) { throw "Set `$SecondMonitorName at the top of GamingMode.ps1 (run it with -Mode Status to see your monitors' names)." }
    if ($Only -ne 'Monitor' -and -not $GamingAudioName) { throw "Set `$GamingAudioName at the top of GamingMode.ps1 (the name of your gaming audio device in Sound settings)." }
    $on = ($Mode -eq 'On')
    Say "Gaming mode $($Mode.ToUpper()) ($(Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))"
    $errors = @()
    if ($Only -ne 'Audio')   { try { Set-SecondMonitor (-not $on) } catch { $errors += $_.Exception.Message; Say "ERROR $($_.Exception.Message)" } }
    if ($Only -ne 'Monitor') { try { Set-GamingAudio $on } catch { $errors += $_.Exception.Message; Say "ERROR $($_.Exception.Message)" } }
    if ($errors.Count) { exit 1 }
}
finally {
    # The log is only for reading afterwards: if something holds the file for a moment (virus scan,
    # search indexer, an editor), retry briefly and never fail the switch because of it.
    if ($log.Count) {
        for ($try = 1; $try -le 5; $try++) {
            try { $log | Set-Content -Path $LogFile -Encoding UTF8 -ErrorAction Stop; break } catch { Start-Sleep -Milliseconds 300 }
        }
    }
}
