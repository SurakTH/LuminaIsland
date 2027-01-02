# Changelog

All notable changes to **Lumina Island** are documented in this file.

## [1.1.0] — 2027-01-02

### Added
- **Live Island Pop-in HUD (`~440×54px`, 2.5s Spring Banner)**: Automatically expands into a sleek mini banner when tracks change or master volume is adjusted (via mouse wheel or hardware volume keys) while collapsed, then springs smoothly back.
- **Customizable Collapsed Pill & Spectrum Waveform (`Settings` Gear Button)**: Dedicated Customize Bento panel in the top-right header to toggle `Song Title / Brand`, `Clock`, `CPU %`, `RAM %`, and `Network Speed (↓)` independently, plus choose between **`4 Bars`** (Compact), **`10 Mid`**, and **`18 Wide`** reactive audio spectrum widths with automatic spring pill resizing.
- **Quick Pill Mouse Gestures**: Scroll the mouse wheel over the collapsed pill to adjust Windows Master Volume (`±4%`, or `Shift + Wheel` for `±2%` fine steps) without triggering hover auto-expand; middle-click the collapsed pill to toggle Play/Pause instantly.
- **1-Click Audio Output Device Switcher (`Audio` tab)**: Enumerate active Windows playback endpoints (speakers, USB audio, monitors, headsets) and switch the default audio output device in one click via native Windows Core Audio COM (`IMMDeviceEnumerator` + `IPolicyConfig`), with zero third-party dependencies.
- **Clipboard-to-QR Share (`Shelf` tab)**: Pure C#, zero-dependency ISO/IEC 18004 QR Code generator (UTF-8 Byte Mode, ECC Level M, Versions 1–12) built directly into Clipboard History to scan links or text onto your phone in one click.
- **Start with Windows**: Non-admin auto-launch toggle (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`) synced between the Customize Settings panel and the System Tray right-click menu.

### Fixed
- **0.00px Shared Typographic Baseline**: Unified right-side collapsed pill metrics into a single `<Run>`-based `TextBlock` matching the left track title's font size (`11.5px`) and `BlockLineHeight` (`16px`), eliminating vertical jitter and uneven `•` bullet separators, and aligned paired Bento card headers.
- **Idle Audio Waveform Movement & CPU Usage**: Removed fake sine-wave idle animation during silence; waveform bars now settle smoothly to static `3px` dimmed dots (`Opacity = 0.35`) and drop the render timer to a lightweight idle wake check (`~0%` CPU).
- **Stale Previous-Track Cover in Pop-in HUD**: Added SHA-256 artwork freshness tracking (`IsThumbnailStale`), fast short-circuit SMTC artwork rechecks (`+150 / +400 / +900 / +1700ms`), a smart `450ms` Pop-in art-ready gate (preserving genuine same-album covers), and live in-place artwork updates while the Pop-in HUD is open.

## [1.0.0] — 2026-12-26

### Added
- **Floating Dynamic Island UI** with spring physics (`SpringAnimator`), concentric rounded geometry (`CornerRadius 20 ↔ 30`), and 5 live Arc-inspired themes (`Album`, `Midnight`, `Rose`, `Ocean`, `Sage`) with Gaussian-blurred live album cover ambient bloom.
- **Native Windows SMTC Media Controls**: Real song title, artist, source app, album cover art with **adaptive 16:9 / 4:3 / 1:1** aspect ratio, automatic YouTube black letterbox cropping, SHA-256 thumbnail change detection, scrubbable timeline seekbar, and master volume control.
- **Per-App Volume Mixer (`Audio` tab)**: Native Windows Core Audio (`IAudioSessionManager2`) mixer grouped per executable with real app icons, live per-app audio peak meters, individual sliders, and 1-click mute.
- **Keep Awake (Caffeine) & Power Timer**: Prevent display/system sleep in 1 click (`SetThreadExecutionState`), plus a countdown Power Timer supporting **`Pause Media`**, **`Sleep PC`**, and **`Shutdown PC`** with a 1-minute warning chime and instant Cancel.
- **System Vitals**: True-scale CPU area sparkline, RAM usage (`%` + `GB` bar), live Network download/upload throughput, `C:` drive free space, and Battery/Uptime status.
- **UX/UI Color Picker**: Multi-monitor `PerMonitorV2` screen magnifier loupe (`11×11` pixel grid), 6 persistent swatches, 1-click `#HEX` / right-click `rgb(...)` copy, and WCAG 2.1 AA/AAA contrast ratings.
- **Drag & Drop File Shelf & Clipboard History**: Drag files onto the collapsed pill to stash and drag them right back out into any app; native `WM_CLIPBOARDUPDATE` clipboard history with inline `#HEX` / `rgb(...)` color dot previews.
- **Focus Pomodoro, Mini Calendar & Auto-Saved Scratchpad**: Precision countdown ring, presets, custom harmonic glass chime, interactive monthly calendar, and auto-saved local scratchpad.
- **True Per-Monitor DPI v2 & Multi-Monitor Support**: Razor-sharp rendering across mixed-DPI monitors (e.g., `1440p @ 125%` + `4K @ 200%`) with 2-phase pixel-exact centering and monitor switching.
- **Automated GitHub Actions CI & Release Pipeline** producing both Portable ZIP and Self-Contained Single-File EXE with `SHA256SUMS.txt`.
