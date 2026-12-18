# TouchPanel

A context-aware dashboard and control deck for a secondary touchscreen on Windows. It fills the touchscreen, never takes
focus (touching it doesn't pull a game out of the foreground), and shows what's useful for the app or game in front.

## Features

- **Screens that follow the app in front**: shortcut decks for Photoshop, Illustrator, Premiere Pro, After Effects,
  Lightroom, browsers and Explorer; a big mic button for calls; game screens with the game's Steam art, session length,
  total hours and FPS / 1% low / frame-time graph; an Elite Dangerous cockpit companion; a music screen (any player that
  shows up in Windows' media controls, e.g. TIDAL, Spotify, browsers) with cover, seek bar and recently played.
- **System panel**: CPU / GPU load, clock, temperatures, VRAM, ping / jitter / packet loss (with a one-minute graph),
  CPU + GPU power, memory, and load per core.
- **Status chip**: stable / hardware errors (WHEA) / GPU driver resets / unexpected restarts, with a status sheet:
  uptime, Windows Update pause, recent game sessions.
- **Game session log**: every session's length, average FPS and 1% low, highest temperatures, and what went wrong (game
  crash, hardware errors, GPU driver reset, or the PC going down mid-game), in `%LOCALAPPDATA%\TouchPanel\sessions.csv`.
- **Gaming mode**: one button (or automatically when a game starts) turns a second monitor off and switches the audio
  device; it stays out of the way while the PC streams with Apollo / Sunshine.
- **Mixer**: volume and mute per app. **Dock**: output device, volume, mute, mic mute.
- **Instrument-panel look**: technical grid, circuit traces in the app's colour, segmented meters; no running
  animations, so it stays well under 1 % CPU.
- The mouse stays off the touchscreen; touching it puts the cursor back where the mouse left it.

## Requirements

- Windows 10 (2004) or 11 and a second screen (ideally a touchscreen).
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) to run it; the .NET 10 SDK to build it.
- Microsoft Edge WebView2 Runtime (built into Windows 11).
- Optional: [HWiNFO](https://www.hwinfo.com/) (the free version is fine) for temperatures and power,
  [PresentMon](https://github.com/GameTechDev/PresentMon) (MIT) for FPS, Steam for game art and playtime.

## Get it

Download the zip from [Releases](https://github.com/mvpetev/TouchPanel/releases), unpack it anywhere, adjust
`config.json`, and run `TouchPanel.exe`. Or build it yourself:

```
git clone https://github.com/mvpetev/TouchPanel
cd TouchPanel
dotnet build -c Release -o app        # or .\build.ps1 for a publish folder + zip
app\TouchPanel.exe
```

## Setup

1. **Settings**: copy `config.example.json` to `config.json` and rebuild (or edit `config.json` next to `TouchPanel.exe`
   in a release). Set `panelMonitorName` to part of your touchscreen's name; left empty, the smallest secondary screen is used.
2. **Temperatures and power (HWiNFO)**: in HWiNFO's sensors window, *Configure Sensors* (gear) > *HWiNFO Gadget* tab >
   tick *Enable reporting to Gadget*, then *Report value in Gadget* for: CPU (Tctl/Tdie) (or your CPU temperature),
   CPU Package Power, GPU Temperature, and Total Board Power (TBP) (or your GPU's power). HWiNFO has to be running.
   Tip: HWiNFO can't be started directly by Task Scheduler (its manifest asks for UI access); start it at logon through
   `powershell -WindowStyle Hidden -Command "Start-Process '<path>\HWiNFO64.EXE'"`.
3. **FPS**: put `PresentMon-*.exe` in a `tools\PresentMon` folder next to the app (or set `presentMonExe`).
4. **Gaming mode**: set the monitor to switch off and the audio device at the top of `scripts\GamingMode.ps1`
   (`scripts\GamingMode.ps1 -Mode Status` lists the names), and the same monitor in `secondMonitorName`.
   Then switch on `autoGamingMode` if you want it to follow your games.
5. **Start with Windows**: put a shortcut to `TouchPanel.exe` in `shell:startup`.

Tray icon: show / hide, keep the mouse off the touchscreen, automatic gaming mode, reload, open config.json, exit.
`TouchPanel.exe --exit` closes it cleanly (it puts the taskbar back); `--check` checks profiles and key bindings.
Buttons and apps live in `profiles.json` (the format is explained at its top).

## Privacy

Everything stays on your PC. The only network traffic is a ping every 2 s to `pingTarget` (default 1.1.1.1) and to your
router; set `pingTarget` to something else if you prefer. No telemetry, no accounts.

## Licence

TouchPanel is free for personal and other noncommercial use under the
[PolyForm Noncommercial License 1.0.0](LICENSE.md): you may use, change and share it, as long as you keep the
`Required Notice` line (credit to the author) and don't use it for commercial purposes. It is source-available, not
"open source" in the OSI sense, because commercial use is reserved.

**Commercial use** needs a separate licence: open an [issue](https://github.com/mvpetev/TouchPanel/issues) or contact
[@mvpetev](https://github.com/mvpetev).

Not included and not covered by this licence: HWiNFO, PresentMon, Steam and game artwork (shown from your own Steam
library cache), and the WebView2 runtime; they have their own licences.
