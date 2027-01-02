using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace LuminaIsland.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly MainWindow _window;
    private readonly Icon _trayIcon;

    public TrayIconService(MainWindow window)
    {
        _window = window;
        _trayIcon = LoadUnifiedBrandIcon();

        var menu = new ContextMenuStrip();

        var toggleItem = new ToolStripMenuItem("Toggle Island  (Alt+Shift+D)");
        toggleItem.Click += (_, _) => _window.Dispatcher.Invoke(() => _window.ToggleExpandFromExternal());
        menu.Items.Add(toggleItem);

        var pinItem = new ToolStripMenuItem("Pin Open") { CheckOnClick = true };
        pinItem.Click += (_, _) => _window.Dispatcher.Invoke(() => _window.SetPinned(pinItem.Checked));
        menu.Items.Add(pinItem);

        var fullscreenItem = new ToolStripMenuItem("Auto-hide in Fullscreen") { Checked = true, CheckOnClick = true };
        fullscreenItem.Click += (_, _) => _window.Dispatcher.Invoke(() => _window.AutoHideFullscreen = fullscreenItem.Checked);
        menu.Items.Add(fullscreenItem);

        var startupItem = new ToolStripMenuItem("Start with Windows")
        {
            Checked = StartupRegistryService.IsEnabled(),
            CheckOnClick = true
        };
        startupItem.Click += (_, _) =>
        {
            bool ok = StartupRegistryService.SetEnabled(startupItem.Checked);
            if (!ok) startupItem.Checked = StartupRegistryService.IsEnabled();
            _window.Dispatcher.Invoke(() => _window.SyncStartupToggleFromExternal());
        };
        menu.Items.Add(startupItem);

        menu.Opening += (_, _) =>
        {
            startupItem.Checked = StartupRegistryService.IsEnabled();
        };

        menu.Items.Add(new ToolStripSeparator());

        if (Screen.AllScreens.Length > 1)
        {
            var nextMonitorItem = new ToolStripMenuItem("Move to Next Monitor");
            nextMonitorItem.Click += (_, _) => _window.Dispatcher.Invoke(() => _window.CycleMonitor());
            menu.Items.Add(nextMonitorItem);
        }

        var recenterItem = new ToolStripMenuItem("Reset to Top Center");
        recenterItem.Click += (_, _) => _window.Dispatcher.Invoke(() => _window.PositionOnCurrentScreen());
        menu.Items.Add(recenterItem);

        menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Exit Lumina Island");
        exitItem.Click += (_, _) =>
        {
            if (_notifyIcon != null) _notifyIcon.Visible = false;
            System.Windows.Application.Current.Shutdown();
        };
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "Lumina Island — Dynamic Island for Windows",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                _window.Dispatcher.Invoke(() => _window.ToggleExpandFromExternal());
            }
        };
    }

    private static Icon LoadUnifiedBrandIcon()
    {
        try
        {
            // Load crisp multi-size LuminaIsland.ico directly from embedded assembly resource
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("LuminaIsland.ico");
            if (stream != null)
            {
                return new Icon(stream, new Size(32, 32));
            }
        }
        catch { }

        try
        {
            if (!string.IsNullOrEmpty(Environment.ProcessPath))
            {
                var assoc = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
                if (assoc != null) return assoc;
            }
        }
        catch { }

        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
