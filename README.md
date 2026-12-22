<p align="center">
  <img src="assets/TouchPanel-256.png" width="112" alt="TouchPanel icon">
</p>

<h1 align="center">TouchPanel</h1>

<p align="center">
  <b>Turn a spare touchscreen into a command centre for your PC.</b><br>
  It knows what you're doing (gaming, creating, listening, working) and shows the controls and stats that matter right now.
</p>

<p align="center">
  <a href="https://github.com/mvpetev/TouchPanel/releases"><b>Download</b></a> ·
  <a href="#install">Install</a> ·
  <a href="#features">Features</a> ·
  <a href="#example-setup">Example setup</a> ·
  <a href="#credits-and-thanks">Credits</a> ·
  <a href="LICENSE.md">Licence</a>
</p>

![TouchPanel home screen: now playing, last game, screen time, system and network stats](docs/screenshots/home.jpg)

Got a small touchscreen under or next to your monitor, maybe one of those cheap 7–16" portable panels? TouchPanel
turns it into a live dashboard and control deck: FPS and frame times while you play, shortcut buttons for Photoshop or
Premiere, a proper now-playing screen with seek and playlists, per-app volume, temperatures, ping, and a quiet watch on
your PC's stability. It never takes focus, so tapping it never pulls you out of your game.

## Screenshots

| Gaming | Music |
|---|---|
| ![Game screen: FPS, 1% low, frame-time graph, session, automatic gaming mode](docs/screenshots/game.jpg) | ![Music screen: cover, seek bar, controls, recently played](docs/screenshots/music.jpg) |
| **Creating** | **System status** |
| ![Photoshop shortcut deck with the app's own stats](docs/screenshots/deck-photoshop.jpg) | ![Status sheet: uptime, hardware errors, restarts, recent game sessions](docs/screenshots/status-sheet.jpg) |

| **Video** | **Controls** |
| ![Video screen: seek bar, 10 s jumps, the player's own shortcuts](docs/screenshots/video.jpg) | ![Controls sheet: brightness per monitor, keep awake, lock, sleep, screenshot](docs/screenshots/controls.jpg) |

<p align="center"><img src="docs/screenshots/mixer.jpg" width="49%" alt="Volume per app"></p>

<sub>Screenshots use TouchPanel's demo mode (sample data, generated artwork).</sub>

## Example setup

You don't need anything special: TouchPanel was built on, and runs every day on, a €30 touchscreen.

| | |
|---|---|
| **Touchscreen** | **ANMITE 16" portable touch monitor**, 1920 × 1200, about **€30 on AliExpress** (December 2026). It sits below the main monitor. Windows sees it as a standard touch screen, no driver needed. |
| Main monitor | MSI MAG 272Q X24, 27" 1440p |
| Monitor above | Samsung U32R59, 32" 4K: gaming mode switches it off while a game runs |
| PC | AMD Ryzen 7 9800X3D, Radeon RX 9070 XT, ASRock X670E PG Lightning, Windows 11 |

**Picking a touchscreen**: any screen that Windows recognises as a touch screen works. The layout is designed for a
16:10 screen at about 1280 × 800 after Windows' scaling, such as 1920 × 1200 at 150 %.
A USB-C cable with DisplayPort Alt Mode carries picture and touch in one; otherwise use HDMI for the picture plus a USB
cable for touch. Then, in Windows' *Settings > Display*, place the touchscreen below your main monitor; if touches
land on the wrong screen, run *Calibrate the screen for pen or touch input* > *Setup* once and tap the touchscreen.

## Features

**It follows the app in front**
- **Games**: FPS, 1% low and a live frame-time graph (Intel PresentMon), session length and total hours, the game's art
  from your Steam library, and hotkeys for strategy games. Anti-cheat games (e.g. Destiny 2, Elden Ring) get
  information only: TouchPanel never sends keys to them.
- **Creating**: shortcut decks for Photoshop, Illustrator, Premiere Pro, After Effects and Lightroom (taken from Adobe's
  own default shortcut files), with the app's CPU and memory use, VRAM, temperatures and free disk space.
- **Music**: anything that shows up in Windows' media controls (Spotify, TIDAL, browsers and more): big cover, seek bar,
  shuffle / repeat, recently played, playlist tiles, listening time. The controls take their colour from the cover.
- **Video**: YouTube and Netflix in the browser, PotPlayer, mpv, MPC-HC, Stremio, Media Player: play, jump back and
  forward, seek, plus the player's own keys for full screen, subtitles, audio track and speed.
- **Several players at once?** Tap the one the buttons should control.
- **Desk apps**: decks for Windows Terminal, VS Code, Excel, eM Client, Bambu Studio, Claude, browsers and File Explorer.
- **Jog strip** in Premiere Pro and After Effects: drag to step through frames, faster drags take bigger steps.
- **Calls**: Teams, Zoom, Discord get a big mute button. **Elite Dangerous** gets a full cockpit companion.
- Add your own apps and buttons in `profiles.json`.

**Always there**
- CPU and GPU load, clock, temperatures and power, VRAM, memory, a load bar per core.
- **Network**: ping, jitter and packet loss over the last minute, with a small graph.
- **Status chip**: green when all is well; amber for hardware errors (WHEA) or GPU driver resets; red after a crash or
  freeze. Tap it for the details, Windows Update status and your recent game sessions; *Mark as seen* turns it green
  again until something new happens.
- **Game session log**: every session's length, average FPS and 1% low, highest temperatures, and what went wrong (the
  game crashed, hardware errors, a GPU driver reset, or the PC going down mid-game) in
  `%LOCALAPPDATA%\TouchPanel\sessions.csv`. Great for checking an overclock or a new build.
- **Gaming mode**: one tap (or automatically when a game starts) turns off a second monitor and switches your audio,
  e.g. to 5.1 speakers; it switches back when you're done. It stays out of the way while the PC streams with
  Apollo, Sunshine or Playnite fullscreen.
- **Audio**: output device, volume, mute, mic mute, and **volume per app**.
- **Controls** (button at the bottom right):
  - **PC**: brightness per monitor (also in HDR), day and night presets, keep awake, screens off, lock, sleep,
    screenshot, always on top, and PowerToys' colour picker if you have it.
  - **Timer** and stopwatch; the countdown stays visible at the top.
  - **Paste**: your own text snippets, and optionally the last texts you copied.
  - **Home**: lights and scenes from your own Home Assistant.
  - **Weather** and **Windows notifications**, both optional.
- Quick launchers, screen time today, the busiest apps, an idle clock.

**Well behaved**
- Never takes focus; the mouse stays on your other screens, and a tap puts the cursor back where your mouse left it.
- Keeps other windows off the touchscreen: an app that opens there (or lands there when a monitor switches off) is
  moved to your main screen, and apps started from the panel open on the main screen.
- Fills the touchscreen and hides the taskbar there only.
- About 0.5 % CPU. No telemetry, no account, nothing leaves your PC except a ping (see [Privacy](#privacy)).

## Install

### Setup (recommended)

1. Download **`TouchPanel-Setup-x.y.z.exe`** from [Releases](https://github.com/mvpetev/TouchPanel/releases) and run it.
   Windows SmartScreen may warn about an unknown publisher (the installer isn't code-signed yet):
   *More info* > *Run anyway*.
2. Pick what you want. The setup installs TouchPanel (a single self-contained exe, no .NET needed) and, if you tick them,
   fetches the free tools it uses **from their own publishers**:
   - **HWiNFO** for temperatures and power, installed with `winget`, set up for TouchPanel and started at sign-in
     in the notification area (no window, no taskbar button);
   - **Intel PresentMon** for FPS, the newest release from GitHub, checked for Intel's signature;
   - the **WebView2 Runtime**, only if it's missing (it's part of Windows 11).
3. One minute in HWiNFO for temperatures: in its sensors window, *Configure Sensors* (gear) > *HWiNFO Gadget* tab >
   *Enable reporting to Gadget*, then tick *Report value in Gadget* for **CPU (Tctl/Tdie)** (Intel: *CPU Package*),
   **CPU Package Power**, **GPU Temperature** and **Total Board Power (TBP)** (NVIDIA: *GPU Power*).

That's it: TouchPanel appears on your smallest secondary screen. Settings live in `%LOCALAPPDATA%\TouchPanel\config.json`
(tray icon > *Open config.json*) and survive updates.

### Portable

Download `TouchPanel-x.y.z-portable.zip`, unpack it anywhere and run `TouchPanel.exe`. Settings are in `config.json`
next to it. For temperatures and FPS, run `scripts\Setup-Extras.ps1 -All` once from an administrator PowerShell
(same as the setup's options), or install HWiNFO and PresentMon yourself and follow step 3 of [Setup](#setup-recommended).

### Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```
git clone https://github.com/mvpetev/TouchPanel
cd TouchPanel
dotnet build -c Release -o app      # quick build to app\  (or .\build.ps1 for the exe, zip and installer)
app\TouchPanel.exe
```

Copy `config.example.json` to `config.json` first if you want your own settings in the build.

## First steps

- **Which screen**: TouchPanel uses your smallest secondary screen. To choose, set `panelMonitorName` in config.json to
  part of the monitor's name (as in Windows' display settings) and restart TouchPanel.
- **Gaming mode**: set the monitor to switch off and your gaming audio device at the top of `scripts\GamingMode.ps1`
  (`GamingMode.ps1 -Mode Status` lists the names), the same monitor in `secondMonitorName`, then switch on
  `autoGamingMode` if you want it to follow your games.
- **Start with Windows**: the setup offers it; otherwise put a shortcut to TouchPanel.exe in `shell:startup`.
- **Tray icon**: show / hide, keep the mouse off the touchscreen, automatic gaming mode, reload, open config.json, exit.

### Settings (config.json)

| Setting | What it does |
|---|---|
| `panelMonitorName` | The touchscreen (part of its name). Empty: the smallest secondary screen. |
| `coverTaskbar`, `keepMouseOff`, `restoreCursorAfterTouch` | Fill the screen and hide its taskbar; keep the mouse off it; put the cursor back after a touch. |
| `keepWindowsOff`, `keepWindowsOffAllow` | Move windows that open on the touchscreen to the main screen; programs allowed to stay there. |
| `secondMonitorName`, `gamingModeScript` | Gaming mode: the monitor it turns off, and the script it runs. |
| `autoGamingMode`, `autoGamingModeIgnore`, `streamingApps` | Gaming mode when a game starts; programs that never count as games; programs that mean "streaming, hands off". |
| `fpsEnabled`, `presentMonExe` | FPS counter (PresentMon is found in `tools\PresentMon` automatically). |
| `hwinfoStartTask` | Task that starts HWiNFO; TouchPanel runs it again if HWiNFO isn't running. |
| `pingTarget` | Host for the ping / jitter / loss readout (default 1.1.1.1), plus your router. |
| `gameFolders`, `notGames`, `callApps`, `usageIgnore` | What counts as a game, a call app, or never counts in screen time. |
| `launchers`, `playlists` | Quick-launch buttons; TIDAL playlist tiles on the music screen. |
| `snippets` | Texts for Controls > Paste; `{date}` and `{time}` are filled in. |
| `clipboardHistory` | Keep the last 12 copied texts for pasting (in memory only). Off by default. |
| `notifications` | Windows' notifications: the number at the top, the text only in the opened tab. Off by default. |
| `weatherPlace` | Place for the weather, e.g. `"London"`. Empty: off. |
| `homeAssistantEntities` | Which lights, switches and scenes to show, in your order. Empty: all lights and scenes. |

**Home Assistant**: tray icon > *Home Assistant…*, enter its address and a long-lived access token (in Home Assistant: your
profile > *Security*). The token is encrypted for your Windows account and never stored in config.json.

### Troubleshooting

- **Temperatures show "–"**: HWiNFO isn't running or isn't reporting to Gadget (step 3 above).
- **No FPS**: PresentMon isn't in `tools\PresentMon` (setup option, or download `PresentMon-x.y.z-x64.exe` from its releases).
- **A monitor is missing under Brightness**: switch on DDC/CI in the monitor's own menu. Some docks and adapters block it.
- **Panel on the wrong screen**: set `panelMonitorName`.
- **Something odd**: `%LOCALAPPDATA%\TouchPanel\log.txt`, then [open an issue](https://github.com/mvpetev/TouchPanel/issues).

## Privacy

Everything stays on your PC: screen time, game sessions and settings are files in `%LOCALAPPDATA%\TouchPanel`.
As installed, the only network traffic is a small ping every 2 s to `pingTarget` (default Cloudflare's 1.1.1.1) and to your
router, for the latency readout. No telemetry, no accounts, no update checks. Three things you can switch on yourself:

- **Weather** sends the place you set to open-meteo.com every half hour.
- **Home Assistant** talks only to the address you enter, and only while its tab is open.
- **Copied texts** are kept in memory, never written to disk. What password managers mark as private is skipped, anything
  that looks like a password shows as dots, and a text disappears when its app clears the clipboard.

## Credits and thanks

TouchPanel stands on the shoulders of these projects. They are not bundled with TouchPanel; the setup can fetch them
from their publishers, under their own licences.

| | |
|---|---|
| [**HWiNFO**](https://www.hwinfo.com/) by Martin Malík (REALiX) | Temperatures and power, read through HWiNFO's Gadget reporting. Free for non-commercial use. |
| [**Intel PresentMon**](https://github.com/GameTechDev/PresentMon) | Frame timing for the FPS counter, from Windows' own frame events. MIT licence. |
| [**Microsoft Edge WebView2**](https://developer.microsoft.com/microsoft-edge/webview2/) | Draws the panel's interface. |
| [**.NET**](https://dotnet.microsoft.com/) and Windows Forms | The app itself. MIT licence. |
| [**Inno Setup**](https://jrsoftware.org/isinfo.php) by Jordan Russell and Martijn Laan | The installer. |
| [**winget**](https://github.com/microsoft/winget-cli) | Installs HWiNFO during setup. |
| [**Steam**](https://store.steampowered.com/) (Valve) | Game art and playtime, read from your own Steam installation. |
| [**Elite Dangerous**](https://www.elitedangerous.com/) (Frontier Developments) | The companion screen reads the game's journal, status files and key bindings. |
| [**Apollo**](https://github.com/ClassicOldSong/Apollo), [**Sunshine**](https://github.com/LizardByte/Sunshine), [**Playnite**](https://playnite.link/) | Detected so gaming mode stays out of the way while you stream. |
| [**Open-Meteo**](https://open-meteo.com/) | Weather data (CC BY 4.0) and place search (based on GeoNames), if you switch weather on. |
| [**Home Assistant**](https://www.home-assistant.io/) | Lights and scenes, over your own installation's API. |
| [**Microsoft PowerToys**](https://github.com/microsoft/PowerToys) | Colour picker and always on top, if it's running. |
| Bahnschrift, Segoe UI Variable, Consolas (Microsoft) | Interface fonts, part of Windows (not distributed). |

YouTube, Netflix, Stremio, PotPlayer, Excel, Bambu Studio, eM Client, Claude, Adobe, Photoshop, Illustrator, Premiere
Pro, After Effects, Lightroom, Steam, Elite Dangerous, Destiny, AMD Radeon, Spotify, TIDAL, Discord and other names are
trademarks of their owners. TouchPanel is an independent project and is not affiliated with or endorsed by any of them.

## Licence

TouchPanel is free for personal and other noncommercial use under the
[PolyForm Noncommercial License 1.0.0](LICENSE.md): use it, change it and share it, as long as you keep the
`Required Notice` line that credits the author, and don't use it commercially. (It is source-available rather than
"open source" in the OSI sense, because commercial use is reserved.)

**Commercial use** needs a separate licence: open an [issue](https://github.com/mvpetev/TouchPanel/issues) or contact
[@mvpetev](https://github.com/mvpetev).

Made by **Mihail Petev**. If TouchPanel is useful to you, a star on GitHub helps others find it.
