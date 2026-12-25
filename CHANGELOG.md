# Changelog

All notable changes to **Lumina Island** are documented in this file.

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
