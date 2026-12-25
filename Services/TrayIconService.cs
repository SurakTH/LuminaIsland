using System.Drawing;
using System.Drawing.Drawing2D;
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
        _trayIcon = CreateGlassOrbIcon();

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
            Text = "Lumina Island — Glass Dynamic Island",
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

    private static Icon CreateGlassOrbIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // Dark pill background
        using (var path = CreateRoundedRect(2, 8, 28, 16, 8))
        using (var bg = new LinearGradientBrush(new Rectangle(2, 8, 28, 16),
                   Color.FromArgb(245, 22, 26, 38),
                   Color.FromArgb(245, 10, 12, 18),
                   LinearGradientMode.Vertical))
        {
            g.FillPath(bg, path);
            using var pen = new Pen(Color.FromArgb(170, 129, 140, 248), 1.5f);
            g.DrawPath(pen, path);
        }

        // Glowing accent dot
        using (var glow = new SolidBrush(Color.FromArgb(255, 56, 189, 248)))
        {
            g.FillEllipse(glow, 8, 13, 6, 6);
        }
        using (var bar = new SolidBrush(Color.FromArgb(220, 167, 139, 250)))
        {
            g.FillRectangle(bar, 17, 13, 2, 6);
            g.FillRectangle(bar, 21, 11, 2, 10);
        }

        IntPtr hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    private static GraphicsPath CreateRoundedRect(int x, int y, int w, int h, int r)
    {
        var path = new GraphicsPath();
        int d = r * 2;
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
