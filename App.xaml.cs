using System.Windows;
using System.Windows.Media;

namespace LuminaIsland;

public partial class App : System.Windows.Application
{
    private MainWindow? _mainWindow;
    private Services.TrayIconService? _trayService;

    protected override void OnStartup(StartupEventArgs e)
    {
        Services.NativeInterop.EnablePerMonitorV2Dpi();
        base.OnStartup(e);

        // High-quality rendering for crisp typography and smooth animations
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.Default;

        _mainWindow = new MainWindow();
        _mainWindow.Show();

        _trayService = new Services.TrayIconService(_mainWindow);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _trayService?.Dispose();
        base.OnExit(e);
    }
}
