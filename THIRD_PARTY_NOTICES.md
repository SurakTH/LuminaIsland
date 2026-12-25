# Third-Party Notices & Attributions

**Lumina Island** is built with **zero third-party NuGet packages** and bundles no proprietary fonts, audio samples, or copyrighted artwork. Below are the open-source specifications and standard system runtimes referenced by the project:

---

### 1. Material Design Icons (SVG Path Geometry)
- **Source**: [Pictogrammers Material Design Icons](https://pictogrammers.com/library/mdi/) / Google Material Design Icons
- **License**: Apache License 2.0 (`Apache-2.0`)
- **Usage**: Minimalist vector path geometry (`<Path Data="..." />`) used for standard UI controls (play, pause, next, previous, volume, pin, monitor, chevron).

### 2. .NET 8 Runtime & WPF / Windows Forms
- **Source**: [dotnet/runtime](https://github.com/dotnet/runtime) & [dotnet/wpf](https://github.com/dotnet/wpf) (Microsoft Corporation)
- **License**: MIT License

### 3. Windows SDK / WinRT Projections
- **Source**: Microsoft Windows SDK (`Microsoft.Windows.SDK.NET.Ref`)
- **Usage**: Native Windows System Media Transport Controls (SMTC), Core Audio COM APIs, and Per-Monitor DPI v2 Win32 interop.

### 4. System Typography
- **Fonts Referenced**: `Segoe UI Variable Display`, `Segoe UI`, `Consolas`
- **Note**: Referenced strictly by system font family name; no font files are redistributed in this repository.
