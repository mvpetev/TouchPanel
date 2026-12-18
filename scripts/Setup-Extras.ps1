# Setup-Extras.ps1 (part of TouchPanel) - downloads, installs and configures the free tools TouchPanel can use.
# The TouchPanel setup runs it as administrator with the options picked in the wizard. It can also be run by hand,
# from an administrator PowerShell:
#
#   powershell -ExecutionPolicy Bypass -File "C:\Program Files\TouchPanel\scripts\Setup-Extras.ps1" -All
#
#   -WebView2    Microsoft Edge WebView2 Runtime, if it is missing (built into Windows 11; TouchPanel's page runs in it)
#   -HWiNFO      HWiNFO (free, by REALiX) via winget, set up for TouchPanel (sensors-only start, Gadget reporting on),
#                plus a task that starts it in the notification area at sign-in
#   -PresentMon  Intel PresentMon (MIT licence) from its GitHub releases into <TouchPanel>\tools\PresentMon, for FPS
#   -All         all three
#
# Nothing is bundled with TouchPanel: each tool comes from its own publisher, under its own licence.
# Log: %LOCALAPPDATA%\TouchPanel\setup-extras.log
param(
    [switch]$WebView2,
    [switch]$HWiNFO,
    [switch]$PresentMon,
    [switch]$All,
    [string]$AppDir = (Split-Path -Parent $PSScriptRoot),
    [string]$TaskName = 'TouchPanel HWiNFO',
    [string]$User = "$env:USERDOMAIN\$env:USERNAME"     # who signs in and uses TouchPanel (for the HWiNFO start task)
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'            # Invoke-WebRequest is much faster without the progress bar
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
if ($All) { $WebView2 = $HWiNFO = $PresentMon = $true }

$logDir = Join-Path $env:LOCALAPPDATA 'TouchPanel'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$LogFile = Join-Path $logDir 'setup-extras.log'
function Log([string]$m) { $l = '[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m; Add-Content -Path $LogFile -Value $l -Encoding UTF8; Write-Host $l }
$failed = @()

function Get-Download([string]$url, [string]$file) {
    Invoke-WebRequest -Uri $url -OutFile $file -UseBasicParsing -Headers @{ 'User-Agent' = 'TouchPanel-setup' }
    if (-not (Test-Path $file) -or (Get-Item $file).Length -lt 1024) { throw "download failed: $url" }
}

function Test-Signed([string]$file, [string]$publisher) {
    $sig = Get-AuthenticodeSignature -FilePath $file
    return $sig.Status -eq 'Valid' -and $sig.SignerCertificate.Subject -match [regex]::Escape($publisher)
}

# ---------------------------------------------------------------- WebView2 Runtime
if ($WebView2) {
    try {
        $guid = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
        $pv = foreach ($k in "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$guid", "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$guid", "HKCU:\Software\Microsoft\EdgeUpdate\Clients\$guid") {
            (Get-ItemProperty $k -ErrorAction SilentlyContinue).pv }
        if ($pv | Where-Object { $_ -and $_ -ne '0.0.0.0' }) { Log "WebView2 Runtime: already installed ($(@($pv)[0]))" }
        else {
            $f = Join-Path $env:TEMP 'MicrosoftEdgeWebview2Setup.exe'
            Log 'WebView2 Runtime: downloading the installer from Microsoft'
            Get-Download 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' $f
            if (-not (Test-Signed $f 'Microsoft Corporation')) { throw 'the downloaded WebView2 installer is not signed by Microsoft' }
            $p = Start-Process $f -ArgumentList '/silent', '/install' -PassThru -Wait
            Log "WebView2 Runtime: installer finished (exit code $($p.ExitCode))"
        }
    } catch { Log "WebView2 Runtime: FAILED: $($_.Exception.Message)"; $failed += 'WebView2' }
}

# ---------------------------------------------------------------- HWiNFO
function Find-HWiNFO {
    $c = @("$env:ProgramFiles\HWiNFO64\HWiNFO64.EXE", "${env:ProgramFiles(x86)}\HWiNFO64\HWiNFO64.EXE")
    $c += Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -like 'HWiNFO*' -and $_.InstallLocation } | ForEach-Object { Join-Path $_.InstallLocation 'HWiNFO64.EXE' }
    $c | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}

# Sets key=value lines in an INI section, keeping everything else in the file.
function Set-IniValues([string]$file, [string]$section, [hashtable]$values) {
    $lines = if (Test-Path $file) { @(Get-Content $file) } else { @() }
    $out = New-Object System.Collections.Generic.List[string]; $in = $false; $seen = @{}; $hadSection = $false
    foreach ($l in $lines) {
        if ($l -match '^\s*\[(.+)\]\s*$') {
            if ($in) { foreach ($k in $values.Keys) { if (-not $seen[$k]) { $out.Add("$k=$($values[$k])") } } }
            $in = ($Matches[1] -eq $section); if ($in) { $hadSection = $true }
            $out.Add($l); continue
        }
        if ($in -and $l -match '^\s*([^=;]+?)\s*=') { $k = $Matches[1]; if ($values.ContainsKey($k)) { $out.Add("$k=$($values[$k])"); $seen[$k] = $true; continue } }
        $out.Add($l)
    }
    if ($in) { foreach ($k in $values.Keys) { if (-not $seen[$k]) { $out.Add("$k=$($values[$k])") } } }
    if (-not $hadSection) { $out.Add("[$section]"); foreach ($k in $values.Keys) { $out.Add("$k=$($values[$k])") } }
    Set-Content -Path $file -Value $out -Encoding ASCII
}

if ($HWiNFO) {
    try {
        $exe = Find-HWiNFO
        if ($exe) { Log "HWiNFO: already installed ($exe)" }
        else {
            $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
            if (-not $winget) { throw 'winget is not available. Install HWiNFO from https://www.hwinfo.com/download/ and run this again with -HWiNFO.' }
            Log 'HWiNFO: installing with winget (REALiX.HWiNFO)'
            & $winget.Source install --id REALiX.HWiNFO --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity | Out-Null
            $exe = Find-HWiNFO
            if (-not $exe) { throw "winget finished (exit code $LASTEXITCODE) but HWiNFO64.EXE was not found" }
            Log "HWiNFO: installed ($exe)"
        }
        $running = Get-Process HWiNFO64 -ErrorAction SilentlyContinue
        if ($running) { Log 'HWiNFO: closing it to change its settings'; $running | Stop-Process -Force; Start-Sleep 2 }

        # Start straight into the sensors window without the welcome dialog; switch on reporting to Gadget (the
        # registry values TouchPanel reads). Which values are reported is ticked in HWiNFO (see the README).
        Set-IniValues (Join-Path (Split-Path $exe) 'HWiNFO64.INI') 'Settings' ([ordered]@{ SensorsOnly = '1'; ShowWelcomeAndProgress = '0' })
        # Careful: New-Item -Force on an existing registry key REPLACES it (wiping HWiNFO's sensor settings), so the key
        # is only created when it isn't there.
        $sensors = 'HKCU:\Software\HWiNFO64\Sensors'
        if (-not (Test-Path $sensors)) { New-Item -Path $sensors -Force | Out-Null }
        Set-ItemProperty -Path $sensors -Name 'EnableVSB' -Value 1 -Type DWord
        Log 'HWiNFO: sensors-only start and Gadget reporting switched on'

        # Start minimised at sign-in. HWiNFO asks for UI access in its manifest, so Task Scheduler can't start it
        # directly; Start-HWiNFO.ps1 starts it through the shell and sends it to the notification area.
        $script = Join-Path $AppDir 'scripts\Start-HWiNFO.ps1'
        $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$script`" -Exe `"$exe`""
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $User
        $trigger.Delay = 'PT15S'
        $principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Highest
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
        Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings `
            -Description 'Starts HWiNFO in the notification area at sign-in for TouchPanel (temperatures and power).' -Force | Out-Null
        Log "HWiNFO: task '$TaskName' starts it in the notification area at sign-in for $User"
        Start-ScheduledTask -TaskName $TaskName
        Log 'HWiNFO: started'
    } catch { Log "HWiNFO: FAILED: $($_.Exception.Message)"; $failed += 'HWiNFO' }
}

# ---------------------------------------------------------------- PresentMon
if ($PresentMon) {
    try {
        $dir = Join-Path $AppDir 'tools\PresentMon'
        $have = Get-ChildItem $dir -Filter 'PresentMon-*-x64.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
        Log 'PresentMon: looking up the newest release on GitHub (GameTechDev/PresentMon)'
        $releases = Invoke-RestMethod -Uri 'https://api.github.com/repos/GameTechDev/PresentMon/releases?per_page=10' -Headers @{ 'User-Agent' = 'TouchPanel-setup' }
        $asset = $releases | Where-Object { -not $_.prerelease } | ForEach-Object { $_.assets } |
            Where-Object { $_.name -match '^PresentMon-[\d.]+-x64\.exe$' } | Select-Object -First 1
        if (-not $asset) { throw 'no PresentMon console build (PresentMon-<version>-x64.exe) found in the latest releases' }
        if ($have -and $have.Name -eq $asset.name) { Log "PresentMon: $($asset.name) is already there" }
        else {
            New-Item -ItemType Directory -Force -Path $dir | Out-Null
            $tmp = Join-Path $env:TEMP $asset.name
            Log "PresentMon: downloading $($asset.name)"
            Get-Download $asset.browser_download_url $tmp
            if (-not (Test-Signed $tmp 'Intel Corporation')) { Remove-Item $tmp -Force; throw 'the downloaded PresentMon is not signed by Intel; not used' }
            Get-ChildItem $dir -Filter 'PresentMon-*.exe' -ErrorAction SilentlyContinue | Remove-Item -Force
            Move-Item $tmp (Join-Path $dir $asset.name) -Force
            Log "PresentMon: installed in $dir (signed by Intel)"
        }
    } catch { Log "PresentMon: FAILED: $($_.Exception.Message)"; $failed += 'PresentMon' }
}

if ($failed.Count) { Log "Done with problems: $($failed -join ', ')"; exit 1 }
Log 'Done.'
