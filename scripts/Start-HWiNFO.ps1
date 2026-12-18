# Start-HWiNFO.ps1 (part of TouchPanel) - starts HWiNFO64 minimised to the tray. Run at logon by the
# scheduled task the TouchPanel setup creates ("TouchPanel HWiNFO"); HWiNFO keeps reporting to TouchPanel while minimised.
# HWiNFO64.EXE has uiAccess="true" in its manifest, so Task Scheduler can't start it directly (0x800702E4, "elevation
# required"): it is started here through ShellExecute (Start-Process).
param([string]$Exe = '')
if (-not $Exe -or -not (Test-Path $Exe)) {
    $Exe = @("$env:ProgramFiles\HWiNFO64\HWiNFO64.EXE", "${env:ProgramFiles(x86)}\HWiNFO64\HWiNFO64.EXE") | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Exe) { exit 1 }
$exe = $Exe

Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class HwWin {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    // Asks HWiNFO to minimise its visible sensors window itself (the same as its minimise button): HWiNFO then hides it
    // and keeps only its icon in the notification area (tray), so there is no taskbar button. Returns how many.
    public static int MinimiseSensors(uint pid) {
        int n = 0;
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == pid && IsWindowVisible(h) && !IsIconic(h)) {
                var sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity);
                if (sb.ToString().IndexOf("Sensor", StringComparison.OrdinalIgnoreCase) >= 0) { PostMessage(h, 0x0112, (IntPtr)0xF020, IntPtr.Zero); n++; }   // WM_SYSCOMMAND, SC_MINIMIZE
            }
            return true;
        }, IntPtr.Zero);
        return n;
    }
}
'@

if (-not (Get-Process HWiNFO64 -ErrorAction SilentlyContinue)) { Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) }

# Wait (up to 60 s) for the sensors window, minimise it, then keep watching for 15 s more in case HWiNFO shows it
# again when its sensor scan finishes.
$done = $null
for ($i = 0; $i -lt 150; $i++) {
    Start-Sleep -Milliseconds 500
    $p = Get-Process HWiNFO64 -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $p) { continue }
    if ([HwWin]::MinimiseSensors([uint32]$p.Id) -gt 0 -and -not $done) { $done = Get-Date }
    if ($done -and ((Get-Date) - $done).TotalSeconds -ge 15) { break }
}
