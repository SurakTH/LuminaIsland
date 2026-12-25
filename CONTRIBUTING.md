# Contributing to Lumina Island

Contributions, bug reports, and UI/UX polish ideas are always welcome!

## Prerequisites
- **Windows 10 (19041+)** or **Windows 11**
- **.NET 8 SDK** (`8.0.x` with Windows Desktop targeting pack)

## Local Development

```powershell
git clone https://github.com/SurakTH/LuminaIsland.git
cd LuminaIsland
dotnet restore
dotnet build -c Release
```

Run the compiled app:

```powershell
.\bin\Release\net8.0-windows10.0.19041.0\LuminaIsland.exe
```

## Guidelines
- Keep **zero external NuGet dependencies** unless strictly necessary — Lumina Island is designed to stay tiny, fast, and native.
- Ensure every PR builds with **0 Warnings and 0 Errors** in Release configuration.
- Preserve `PerMonitorV2` DPI awareness in `app.manifest` and test UI scaling across multiple DPI factors when modifying XAML layouts.
- Do not commit copyrighted artwork, fonts, or audio assets.
