<div align="center">

<img src="assets/logo.png" alt="Lumina Island Logo" width="88" />

# Lumina Island

**A lightweight, native Dynamic Island for Windows 11 & Windows 10**

Built with pure C# / WPF (.NET 8) — **zero third-party NuGet dependencies**, true **Per-Monitor DPI v2** sharpness across mixed 1440p/4K monitors, spring-physics animations, **Live Island Pop-in HUD**, customizable collapsed pill & 4/10/18-bar spectrum waveform, real Windows SMTC media controls, Per-App Volume Mixer & 1-click Audio Output Switcher, System Vitals, UX/UI Color Picker, File Drop Shelf, Clipboard-to-QR Share, Focus Pomodoro, and Power Timer.

[![Build CI](https://github.com/SurakTH/LuminaIsland/actions/workflows/ci.yml/badge.svg)](https://github.com/SurakTH/LuminaIsland/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/SurakTH/LuminaIsland?color=818cf8&label=Release)](https://github.com/SurakTH/LuminaIsland/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-34d399.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D4.svg)](#requirements)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4.svg)](#build-from-source)

<br />

<img src="assets/banner.png" alt="Lumina Island Showcase Banner" width="100%" />

</div>

---

## Highlights

- **Spring-Physics Floating Dynamic Island & Live Pop-in HUD** — Tactile 60fps damped harmonic spring expansion (`CornerRadius 20 ↔ 30`), smart hover dwell (`260ms`), and an automatic **Live Pop-in HUD (`~440×54px`)** that briefly pops in on track changes (with artwork freshness sync) and volume adjustments.
- **Customizable Collapsed Pill & 4 / 10 / 18-Bar Audio Spectrum** — Toggle `Song Title`, `Clock`, `CPU %`, `RAM %`, and `Net ↓` independently from the Header gear menu, pick between **4, 10, or 18-bar** reactive waveform widths, and enjoy `~0%` idle CPU when silent.
- **Quick Pill Mouse Gestures** — Scroll the mouse wheel over the collapsed pill to adjust Master Volume (without triggering hover-expand) or middle-click to Play/Pause instantly.
- **Living Blurred Album Glass & 5 Themes** — Real playing album artwork softly blooms behind translucent frosted glass, or switch anytime between **`Album`**, **`Midnight`**, **`Rose`**, **`Ocean`**, and **`Sage`**.
- **Native Windows SMTC Media (Adaptive 16:9 / 4:3 / 1:1)** — Displays real track title, artist, source app, scrubbable seekbar, and high-DPI artwork that automatically adapts to widescreen YouTube (`16:9` with automatic black letterbox trimming), `4:3`, or square Spotify (`1:1`) covers.
- **Per-App Volume Mixer & 1-Click Audio Output Switcher** — Native Windows Core Audio mixer grouped per app with real icons, live peak level meters, individual sliders, mute, and 1-click switching between active speakers, headsets, USB audio, and monitor outputs.
- **Clipboard-to-QR Share (Zero-Dependency Pure C#)** — Convert any link or text in Clipboard History into a crisp scannable ISO/IEC 18004 QR code for instant phone transfer.
- **Keep Awake (Caffeine), Power Timer & Start with Windows** — Keep your display awake in 1 click, schedule **`Pause Media`**, **`Sleep PC`**, or **`Shutdown PC`** with a 1-minute warning chime and instant cancel, and optionally launch silently at Windows login without admin privileges.
- **True Per-Monitor DPI v2 Sharpness & 100% Local Privacy** — Crisp native rendering across mixed-DPI dual monitors (`1440p @ 125%` + `4K @ 200%`), zero telemetry, zero outbound network requests.

---

## Spaces at a Glance

| Space | What's Inside |
|---|---|
| **`Overview`** | **Adaptive Now Playing** (16:9/4:3 hero banner or 1:1 cover, seekbar, transport, volume) • **System Vitals** (true-scale CPU area sparkline, RAM GB bar, live Network ↓/↑, `C:` free) • **Clock & Focus Mini** • **UX/UI Color Picker** (multi-monitor `11×11` pixel loupe, 6 swatches, WCAG 2.1 contrast) • **Quick Actions** (`Snip`, `Awake`, `Lock`, `Display`) |
| **`Audio`** | **1-Click Output Device Switcher** (Speakers, USB Audio, Monitor Audio, Headsets) • **Per-App Volume Mixer** (Chrome, Spotify, Discord, Steam, etc. with live meters & mute) • **Keep Awake** toggle • **Power Timer** (`Pause` / `Sleep` / `Shutdown` + Cancel) |
| **`Shelf`** | **Drag & Drop File Shelf** (drag files onto the collapsed pill to stash, drag cards back out into Figma, Discord, Chrome, or Explorer) • **Clipboard History** (`WM_CLIPBOARDUPDATE` with `#HEX` / `rgb(...)` color dots and **1-Click QR Code Share**) |
| **`Focus`** | **Pomodoro Focus Studio** (`5/15/25/45m`, `±1m`, precision ring, synthesized glass chime) • **Interactive Mini Calendar** • **Auto-Saved Scratchpad** |
| **`Customize` (`⚙`)** | Toggle collapsed pill metrics (`Title`, `Clock`, `CPU`, `RAM`, `Net ↓`), switch **Waveform Width** (`4 / 10 / 18` bars), configure **Live Pop-in HUD** & **Mouse Gestures**, and toggle **Start with Windows** |

<br />

<div align="center">
  <img src="assets/audio-preview.png" alt="Lumina Island Audio Mixer & Power Timer" width="90%" />
  <br />
  <sub><b>Audio &amp; Power Space</b> — Per-App Volume Mixer with live peak meters, Keep Awake toggle, and Pause / Sleep / Shutdown Timer</sub>
</div>

---

## Shortcuts & Controls

| Action | Trigger |
|---|---|
| Toggle Expand / Collapse | Hover pill (`260ms`), Click pill, or press **`Alt + Shift + D`** |
| Quick Master Volume (Collapsed Pill) | **Mouse Wheel** (`±4%`) or **`Shift + Wheel`** (`±2%`) over pill |
| Quick Play / Pause (Collapsed Pill) | **Middle-Click** on the collapsed pill |
| Customize Pill & Waveform | Click the **Gear (`⚙`)** button in the top-right header |
| Stash Files | Drag any file onto the collapsed top pill |
| Share Clipboard Item to Phone | Click the **QR icon** next to any Clipboard History item |
| Copy Swatch as `#HEX` / `rgb(...)` | Left-click swatch (`#HEX`) / Right-click swatch (`rgb(...)`) |
| Cancel Eyedropper | Right-click or press **`Esc`** |
| System Tray Menu | Right-click tray icon to Pin, Fullscreen Auto-Hide, **Start with Windows**, Switch Monitor, Recenter, or Exit |

---

## Installation

### Download Prebuilt Release
Grab the latest release from [**GitHub Releases**](https://github.com/SurakTH/LuminaIsland/releases):

- **`LuminaIsland-win-x64-standalone.exe`** *(Recommended)* — Self-contained single-file executable. Works out of the box on any Windows 10/11 (x64) PC with no extra runtime needed.
- **`LuminaIsland-win-x64-portable.zip`** *(Lightweight)* — Requires the [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0).

> [!NOTE]
> **Windows SmartScreen Notice**: Because Lumina Island is a free, unsigned open-source app, Windows Defender SmartScreen may display *"Windows protected your PC"* on first run. Click **More info → Run anyway**, verify the file against `SHA256SUMS.txt`, or build directly from source below.

---

## Requirements

- **OS**: Windows 11 (recommended) or Windows 10 version 2004+ (Build 19041+)
- **Architecture**: `x64`

---

## Build from Source

```powershell
git clone https://github.com/SurakTH/LuminaIsland.git
cd LuminaIsland
dotnet restore
dotnet build -c Release
```

Launch the compiled executable:

```powershell
.\bin\Release\net8.0-windows10.0.19041.0\LuminaIsland.exe
```

Publish a self-contained single-file executable locally:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

---

## Data Storage & Privacy

Lumina Island runs **100% locally** and never phones home. Only tiny user preferences are stored locally under `%LocalAppData%\LuminaIsland\`:
- `settings.json` — Preferred monitor, theme mode, pill visibility toggles, waveform width, and HUD/gesture preferences
- `swatches.json` — Recent picked color swatches
- `scratchpad.txt` — Auto-saved scratchpad notes

---

## License & Attributions

Distributed under the **[MIT License](LICENSE)** — Copyright © 2026 **SurakTH**.
See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for icon geometry and runtime attributions.
