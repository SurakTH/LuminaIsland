using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LuminaIsland.Helpers;
using LuminaIsland.Models;
using LuminaIsland.Services;
using LuminaIsland.Windows;
using Microsoft.Win32;

namespace LuminaIsland;

public partial class MainWindow : Window
{
    private const int HotkeyId = 9001;

    private static readonly Geometry PlayIconGeo = Geometry.Parse("M8,5.14V19.14L19,12.14L8,5.14Z");
    private static readonly Geometry PauseIconGeo = Geometry.Parse("M14,19H18V5H14M6,19H10V5H6V19Z");
    private static readonly string[] ThemeModes = ["Album", "Midnight", "Rose", "Ocean", "Sage"];

    private readonly CoreAudioService _audio = new();
    private readonly SmtcMediaService _smtc = new();
    private readonly SystemMonitorService _sysMonitor = new();
    private readonly ClipboardHistoryService _clipboard = new();
    private readonly ScratchpadStorageService _storage = new();
    private readonly DisplayLayoutService _displayLayout = new();

    private readonly IslandSettings _settings;
    private readonly ObservableCollection<ShelfFileItem> _shelfItems = [];
    private readonly ObservableCollection<PickedColorItem> _swatches = [];

    private readonly SpringAnimator _spring;
    private readonly DispatcherTimer _visualTimer;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly DispatcherTimer _focusTimer;
    private readonly DispatcherTimer _hoverExpandDelay;
    private readonly DispatcherTimer _leaveCollapseDelay;
    private readonly DispatcherTimer _scratchSaveDebounce;

    private readonly Border[] _miniEqBars;
    private readonly double[] _barSmoothed = new double[4];
    private double _animPhase;

    private bool _isExpanded;
    private bool _isPinned;
    private bool _isDraggingOver;
    private bool _suppressVolumeEvent;
    private bool _isUserSeeking;
    private bool _isAudioActive;
    private bool _isInitializingScratch = true;
    private bool _centerSettlePending;

    private TimeSpan _focusDuration = TimeSpan.FromMinutes(25);
    private TimeSpan _focusRemaining = TimeSpan.FromMinutes(25);
    private bool _focusRunning;
    private int _completedSessions;
    private DateTime _calViewMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    private System.Windows.Point _dragStartPoint;
    private ShelfFileItem? _dragCandidate;
    private HwndSource? _hwndSource;
    private IntPtr _hwnd;

    public bool AutoHideFullscreen { get; set; } = true;

    public MainWindow()
    {
        InitializeComponent();

        _settings = _displayLayout.LoadSettings();
        _miniEqBars = [MiniEq0, MiniEq1, MiniEq2, MiniEq3];

        _spring = new SpringAnimator(388, 40, 20, (w, h, r) =>
        {
            IslandShell.Width = w;
            IslandShell.Height = h;
            IslandShell.CornerRadius = new CornerRadius(r);
            double innerR = Math.Max(0, r - 1);
            ShellClipGeo.Rect = new Rect(0, 0, Math.Max(1, w - 2), Math.Max(1, h - 2));
            ShellClipGeo.RadiusX = innerR;
            ShellClipGeo.RadiusY = innerR;
        });

        ShelfItemsControl.ItemsSource = _shelfItems;
        ClipboardItemsControl.ItemsSource = _clipboard.Items;
        ((INotifyCollectionChanged)_clipboard.Items).CollectionChanged += (_, _) => UpdateClipboardEmptyState();
        SwatchItemsControl.ItemsSource = _swatches;

        _visualTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _visualTimer.Tick += VisualTimer_Tick;

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _telemetryTimer.Tick += TelemetryTimer_Tick;

        _focusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _focusTimer.Tick += FocusTimer_Tick;

        _hoverExpandDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _hoverExpandDelay.Tick += (_, _) =>
        {
            _hoverExpandDelay.Stop();
            if (!_isExpanded && IslandShell.IsMouseOver) SetExpanded(true);
        };

        _leaveCollapseDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _leaveCollapseDelay.Tick += (_, _) =>
        {
            _leaveCollapseDelay.Stop();
            if (_isExpanded && !_isPinned && !_isDraggingOver && !IslandShell.IsMouseOver) SetExpanded(false);
        };

        _scratchSaveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _scratchSaveDebounce.Tick += (_, _) =>
        {
            _scratchSaveDebounce.Stop();
            _storage.SaveScratchpad(ScratchpadBox.Text);
        };

        LoadPersistedState();
        ApplyTheme(_settings.ThemeMode, _smtc.Current.AccentColor);
        RenderCalendar();
        UpdateFocusTimerUI();
    }

    private void LoadPersistedState()
    {
        foreach (var hex in _storage.LoadSwatches().Take(6))
        {
            var item = PickedColorItem.FromHex(hex);
            if (item != null) _swatches.Add(item);
        }
        if (_swatches.Count > 0) DisplayActiveSwatch(_swatches[0]);

        ScratchpadBox.Text = _storage.LoadScratchpad();
        ScratchPlaceholder.Visibility = string.IsNullOrEmpty(ScratchpadBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        _isInitializingScratch = false;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeInterop.HideFromAltTab(this);
        PositionOnCurrentScreen();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // Only run Phase 2 center-settle after Windows finishes DPI transition
        ScheduleCenterSettle();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        NativeInterop.RegisterHotKey(_hwnd, HotkeyId, NativeInterop.MOD_ALT | NativeInterop.MOD_SHIFT, NativeInterop.VK_D);
        _clipboard.Attach(_hwnd);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        // Guarantee pixel-exact initial centering after WPF layout settles
        ScheduleCenterSettle();

        _smtc.MediaChanged += snap => Dispatcher.Invoke(() => ApplyMediaSnapshot(snap));
        await _smtc.InitializeAsync();

        SyncVolumeFromSystem();
        TelemetryTimer_Tick(this, EventArgs.Empty);
        _visualTimer.Start();
        _telemetryTimer.Start();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _spring.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        if (_hwnd != IntPtr.Zero)
        {
            NativeInterop.UnregisterHotKey(_hwnd, HotkeyId);
            _clipboard.Detach(_hwnd);
        }
        _hwndSource?.RemoveHook(WndProc);
        _visualTimer.Stop();
        _telemetryTimer.Stop();
        _focusTimer.Stop();
        _scratchSaveDebounce.Stop();
        _storage.SaveScratchpad(ScratchpadBox.Text);
        _smtc.Dispose();
        _audio.Dispose();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(PositionOnCurrentScreen);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeInterop.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            ToggleExpandFromExternal();
            handled = true;
        }
        else if (msg == NativeInterop.WM_CLIPBOARDUPDATE)
        {
            _clipboard.OnClipboardUpdate();
        }
        return IntPtr.Zero;
    }

    // =========================================================================
    // 2-PHASE DPI-SAFE PIXEL-EXACT CENTERING (1440p @ 125% ↔ 4K @ 200%)
    // =========================================================================
    private MonitorInfo GetActiveMonitor()
    {
        var monitors = _displayLayout.GetAllMonitors();
        if (monitors.Count == 0)
            return new MonitorInfo("PRIMARY", true, 0, 0, 1920, 1080, 96, 96);

        if (!string.IsNullOrEmpty(_settings.PreferredMonitorDevice))
        {
            var found = monitors.FirstOrDefault(m => string.Equals(m.DeviceName, _settings.PreferredMonitorDevice, StringComparison.OrdinalIgnoreCase));
            if (found != null) return found;
        }

        return monitors[0];
    }

    public void PositionOnCurrentScreen()
    {
        var mon = GetActiveMonitor();
        var rect = DisplayLayoutService.ComputeHostPhysicalRect(mon);
        if (_hwnd != IntPtr.Zero)
        {
            // Phase 1: Jump onto target monitor so WM_DPICHANGED fires if DPI differs
            NativeInterop.SetWindowPos(_hwnd, NativeInterop.HWND_TOPMOST, rect.Left, rect.Top, rect.Width, rect.Height, NativeInterop.SWP_NOACTIVATE);
            // Phase 2: Lock exact dead-center coordinates using post-transition VisualTreeHelper DPI
            ScheduleCenterSettle();
        }
    }

    private void ScheduleCenterSettle()
    {
        if (_centerSettlePending || _hwnd == IntPtr.Zero) return;
        _centerSettlePending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _centerSettlePending = false;
            if (_hwnd == IntPtr.Zero) return;

            var mon = GetActiveMonitor();
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX > 0.1 ? dpi.DpiScaleX : mon.ScaleX;
            double sy = dpi.DpiScaleY > 0.1 ? dpi.DpiScaleY : mon.ScaleY;

            // Keep WPF logical size locked cleanly to HostDipWidth x HostDipHeight
            Width = DisplayLayoutService.HostDipWidth;
            Height = DisplayLayoutService.HostDipHeight;

            int exactW = (int)Math.Round(DisplayLayoutService.HostDipWidth * sx);
            int exactH = (int)Math.Round(DisplayLayoutService.HostDipHeight * sy);
            int exactLeft = mon.PhysLeft + (mon.PhysWidth - exactW) / 2;
            int exactTop = mon.PhysTop;

            NativeInterop.SetWindowPos(_hwnd, NativeInterop.HWND_TOPMOST, exactLeft, exactTop, exactW, exactH, NativeInterop.SWP_NOACTIVATE);
        });
    }

    public void CycleMonitor()
    {
        var monitors = _displayLayout.GetAllMonitors();
        if (monitors.Count <= 1)
        {
            ShowToast("Single display");
            return;
        }

        var current = GetActiveMonitor();
        int idx = monitors.FindIndex(m => m.DeviceName == current.DeviceName);
        int nextIdx = (idx + 1) % monitors.Count;
        var next = monitors[nextIdx];

        _settings.PreferredMonitorDevice = next.DeviceName;
        _displayLayout.SaveSettings(_settings);

        PositionOnCurrentScreen();
        if (_isExpanded)
        {
            var (ew, eh, er) = DisplayLayoutService.GetExpandedCardDipSize(next);
            _spring.SetTarget(ew, eh, er);
        }
        ShowToast($"Display {nextIdx + 1} ({next.PhysWidth}×{next.PhysHeight})");
    }

    // =========================================================================
    // ARC 5-THEME SYSTEM (Richer Frosted Opacity 0xEC + Album Bloom)
    // =========================================================================
    private void ThemeCycle_Click(object sender, RoutedEventArgs e)
    {
        int idx = Array.FindIndex(ThemeModes, m => string.Equals(m, _settings.ThemeMode, StringComparison.OrdinalIgnoreCase));
        string next = ThemeModes[(idx + 1) % ThemeModes.Length];
        _settings.ThemeMode = next;
        _displayLayout.SaveSettings(_settings);
        ApplyTheme(next, _smtc.Current.AccentColor);
        ShowToast($"Theme: {next}");
    }

    private void ApplyTheme(string mode, System.Windows.Media.Color albumAccent)
    {
        var res = System.Windows.Application.Current.Resources;
        ThemeButtonLabel.Text = mode;

        System.Windows.Media.Color shellTint;
        System.Windows.Media.Color accent;
        System.Windows.Media.Color accent2;
        bool useAlbumArtBg = false;

        switch (mode)
        {
            case "Midnight":
                shellTint = System.Windows.Media.Color.FromArgb(0xEC, 0x11, 0x13, 0x22);
                accent = System.Windows.Media.Color.FromRgb(129, 140, 248);
                accent2 = System.Windows.Media.Color.FromRgb(167, 139, 250);
                break;
            case "Rose":
                shellTint = System.Windows.Media.Color.FromArgb(0xEC, 0x1E, 0x11, 0x19);
                accent = System.Windows.Media.Color.FromRgb(251, 113, 133);
                accent2 = System.Windows.Media.Color.FromRgb(244, 114, 182);
                break;
            case "Ocean":
                shellTint = System.Windows.Media.Color.FromArgb(0xEC, 0x0C, 0x1A, 0x22);
                accent = System.Windows.Media.Color.FromRgb(56, 189, 248);
                accent2 = System.Windows.Media.Color.FromRgb(45, 212, 191);
                break;
            case "Sage":
                shellTint = System.Windows.Media.Color.FromArgb(0xEC, 0x10, 0x1B, 0x16);
                accent = System.Windows.Media.Color.FromRgb(52, 211, 153);
                accent2 = System.Windows.Media.Color.FromRgb(134, 239, 172);
                break;
            default: // Album
                shellTint = System.Windows.Media.Color.FromArgb(0xEC, 0x11, 0x13, 0x1A);
                accent = _smtc.Current.HasSession ? albumAccent : System.Windows.Media.Color.FromRgb(165, 180, 252);
                accent2 = accent;
                useAlbumArtBg = _smtc.Current.Thumbnail != null;
                break;
        }

        res["ShellBaseBrush"] = FreezeBrush(shellTint);
        res["AmbientAccentColor"] = accent;
        res["AccentBrush"] = FreezeBrush(accent);
        res["AccentSoftBrush"] = FreezeBrush(System.Windows.Media.Color.FromArgb(0x36, accent.R, accent.G, accent.B));

        ThemeGlowStop1.Color = accent;
        ThemeGlowStop2.Color = accent2;

        AmbientAlbumArt.Visibility = useAlbumArtBg ? Visibility.Visible : Visibility.Collapsed;
        AmbientScrim.Visibility = useAlbumArtBg ? Visibility.Visible : Visibility.Collapsed;
        ThemeGlowLeft.Opacity = useAlbumArtBg ? 0.14 : 0.30;
        ThemeGlowRight.Opacity = useAlbumArtBg ? 0.10 : 0.20;
    }

    private static SolidColorBrush FreezeBrush(System.Windows.Media.Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static ImageBrush MakeRoundedImageBrush(BitmapSource source)
    {
        var brush = new ImageBrush(source) { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        brush.Freeze();
        return brush;
    }

    // =========================================================================
    // SPRING PHYSICS EXPAND / COLLAPSE
    // =========================================================================
    public void ToggleExpandFromExternal()
    {
        if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
        SetExpanded(!_isExpanded);
    }

    public void SetPinned(bool pinned)
    {
        _isPinned = pinned;
        PinIconPath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, pinned ? "AccentBrush" : "TextSecondaryBrush");
        PinButton.SetResourceReference(BackgroundProperty, pinned ? "AccentSoftBrush" : "BentoCardBrush");
        if (pinned && !_isExpanded) SetExpanded(true);
    }

    private void SetExpanded(bool expand)
    {
        if (_isExpanded == expand) return;
        _isExpanded = expand;

        if (expand)
        {
            var (ew, eh, er) = DisplayLayoutService.GetExpandedCardDipSize(GetActiveMonitor());
            _spring.SetTarget(ew, eh, er);

            SyncVolumeFromSystem();
            _ = _smtc.RefreshAsync(forceThumb: true);

            CompactView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(100)));
            CompactView.IsHitTestVisible = false;

            ExpandedView.Visibility = Visibility.Visible;
            ExpandedView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
            {
                BeginTime = TimeSpan.FromMilliseconds(55)
            });
        }
        else
        {
            bool hasExtra = _focusRunning || _shelfItems.Count > 0;
            var (cw, ch, cr) = DisplayLayoutService.GetCollapsedPillDipSize(hasExtra);
            _spring.SetTarget(cw, ch, cr);

            var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(100));
            fadeOut.Completed += (_, _) => { if (!_isExpanded) ExpandedView.Visibility = Visibility.Collapsed; };
            ExpandedView.BeginAnimation(OpacityProperty, fadeOut);

            CompactView.IsHitTestVisible = true;
            CompactView.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(190))
            {
                BeginTime = TimeSpan.FromMilliseconds(75)
            });
        }
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        var fadeIn = new DoubleAnimation(1, TimeSpan.FromMilliseconds(130));
        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(1300) };
        var sb = new Storyboard();
        Storyboard.SetTarget(fadeIn, ToastBadge);
        Storyboard.SetTargetProperty(fadeIn, new PropertyPath(OpacityProperty));
        Storyboard.SetTarget(fadeOut, ToastBadge);
        Storyboard.SetTargetProperty(fadeOut, new PropertyPath(OpacityProperty));
        sb.Children.Add(fadeIn);
        sb.Children.Add(fadeOut);
        sb.Begin();
    }

    // =========================================================================
    // SMTC MEDIA BINDING (Adaptive 16:9 / 4:3 / 1:1 + Silky ImageBrush Corners)
    // =========================================================================
    private void ApplyMediaSnapshot(SmtcSnapshot snap)
    {
        string title = snap.HasSession ? snap.Title : "Nothing Playing";
        string artist = snap.HasSession ? snap.Artist : "Play any audio or video";

        CompactTrackText.Text = snap.HasSession ? snap.Title : "Lumina";
        WideSourceText.Text = snap.SourceApp;
        WideTitleText.Text = title;
        WideArtistText.Text = artist;
        SquareSourceText.Text = snap.SourceApp;
        SquareTitleText.Text = title;
        SquareArtistText.Text = artist;

        if (snap.Thumbnail != null)
        {
            var imgBrush = MakeRoundedImageBrush(snap.Thumbnail);

            // Collapsed pill: true adaptive aspect ratio (24..42 x 24) with silky rounded corners
            CompactArtBorder.Width = Math.Round(Math.Clamp(24.0 * snap.AspectRatio, 24, 42));
            CompactArtBorder.Background = imgBrush;
            CompactArtDot.Visibility = Visibility.Collapsed;

            // Ambient blurred bloom
            AmbientAlbumArt.Source = snap.Thumbnail;

            // Expanded Now Playing: switch between Widescreen Hero Banner (16:9 / 4:3) and 1:1 Square
            if (snap.AspectRatio >= 1.25)
            {
                HeroWideHeader.Visibility = Visibility.Visible;
                HeroSquareHeader.Visibility = Visibility.Collapsed;
                HeroWideArtBorder.Width = Math.Round(Math.Clamp(128.0 * snap.AspectRatio, 160, 248));
                HeroWideArtBorder.Height = 128;
                HeroWideArtBorder.Background = imgBrush;
            }
            else
            {
                HeroWideHeader.Visibility = Visibility.Collapsed;
                HeroSquareHeader.Visibility = Visibility.Visible;
                HeroSquareArtBorder.Background = imgBrush;
                HeroSquarePlaceholder.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            CompactArtBorder.Width = 24;
            CompactArtBorder.SetResourceReference(Border.BackgroundProperty, "BentoCardBrush");
            CompactArtDot.Visibility = Visibility.Visible;

            AmbientAlbumArt.Source = null;

            HeroWideHeader.Visibility = Visibility.Collapsed;
            HeroSquareHeader.Visibility = Visibility.Visible;
            HeroSquareArtBorder.SetResourceReference(Border.BackgroundProperty, "InnerTrackBrush");
            HeroSquarePlaceholder.Visibility = Visibility.Visible;
        }

        if (string.Equals(_settings.ThemeMode, "Album", StringComparison.OrdinalIgnoreCase))
        {
            ApplyTheme("Album", snap.AccentColor);
        }

        PlayPauseIconPath.Data = snap.IsPlaying ? PauseIconGeo : PlayIconGeo;
        PlayPauseIconPath.Margin = snap.IsPlaying ? new Thickness(0) : new Thickness(1.5, 0, 0, 0);

        SeekSlider.IsEnabled = snap.CanSeek || snap.Duration.TotalSeconds > 1;
        MediaDurText.Text = FormatMediaTime(snap.Duration);

        if (!_isUserSeeking && snap.Duration.TotalSeconds > 0)
        {
            var pos = _smtc.GetInterpolatedPosition();
            SeekSlider.Maximum = snap.Duration.TotalSeconds;
            SeekSlider.Value = pos.TotalSeconds;
            MediaPosText.Text = FormatMediaTime(pos);
        }
        else if (snap.Duration.TotalSeconds <= 0)
        {
            SeekSlider.Value = 0;
            MediaPosText.Text = "00:00";
        }
    }

    private static string FormatMediaTime(TimeSpan ts)
    {
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }

    // =========================================================================
    // 30 FPS LIVE WAVEFORM & SEEKBAR INTERPOLATION
    // =========================================================================
    private void VisualTimer_Tick(object? sender, EventArgs e)
    {
        _animPhase += 0.16;
        float peak = _audio.GetPeakValue();
        _isAudioActive = peak > 0.008f;

        double[] profile = [0.58, 1.0, 0.78, 0.52];
        for (int i = 0; i < _miniEqBars.Length; i++)
        {
            double wave = (Math.Sin(_animPhase * (1.25 + i * 0.3) + i * 1.1) + 1.0) * 0.5;
            double target = _isAudioActive
                ? 4.5 + Math.Min(1.0, Math.Pow(peak, 0.62) * 1.3) * (8 + wave * 9) * profile[i]
                : 3.5 + wave * 2.5 * profile[i];
            _barSmoothed[i] = _barSmoothed[i] * 0.60 + target * 0.40;
            _miniEqBars[i].Height = Math.Clamp(_barSmoothed[i], 3, 16);
        }

        var snap = _smtc.Current;
        if (_isExpanded && !_isUserSeeking && snap.HasSession && snap.IsPlaying && snap.Duration.TotalSeconds > 0)
        {
            var pos = _smtc.GetInterpolatedPosition();
            SeekSlider.Maximum = snap.Duration.TotalSeconds;
            SeekSlider.Value = pos.TotalSeconds;
            MediaPosText.Text = FormatMediaTime(pos);
        }
    }

    // =========================================================================
    // 1 HZ SYSTEM TELEMETRY & CLOCK
    // =========================================================================
    private void TelemetryTimer_Tick(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        CompactClockText.Text = now.ToString("HH:mm");
        HeaderDateText.Text = now.ToString("ddd, d MMM • HH:mm");
        BentoClockText.Text = now.ToString("HH:mm:ss");
        BentoDateText.Text = now.ToString("dddd, MMM d");

        if (AutoHideFullscreen && !_isPinned && !_isDraggingOver && _hwnd != IntPtr.Zero)
        {
            bool isFs = NativeInterop.IsForegroundAppFullscreen(_hwnd, GetActiveMonitor());
            Visibility = isFs ? Visibility.Hidden : Visibility.Visible;
        }
        else if (Visibility != Visibility.Visible)
        {
            Visibility = Visibility.Visible;
        }

        var snap = _sysMonitor.Capture();
        int cpuInt = (int)Math.Round(snap.CpuPercent);
        int ramInt = (int)Math.Round(snap.RamPercent);

        CompactVitalsText.Text = $"C {cpuInt}% • R {ramInt}%";
        BentoCpuValue.Text = $"{cpuInt}%";
        BentoRamText.Text = $"RAM {ramInt}% ({snap.RamUsedGb:0.0}/{snap.RamTotalGb:0.0}G)";
        BentoNetDownText.Text = $"↓ {SystemMonitorService.FormatRate(snap.NetDownBytesPerSec)}";
        BentoNetUpText.Text = $"↑ {SystemMonitorService.FormatRate(snap.NetUpBytesPerSec)}";
        BentoDiskText.Text = snap.DiskTotalGb > 0 ? $"C: {snap.DiskFreeGb:0}G free" : "C: —";
        BentoPowerText.Text = snap.HasBattery
            ? $"{(snap.IsCharging ? "⚡" : "BAT")} {snap.BatteryPercent}%"
            : $"Up {(int)snap.Uptime.TotalHours}h {snap.Uptime.Minutes:00}m";

        var pts = new PointCollection(snap.CpuHistory.Length);
        for (int i = 0; i < snap.CpuHistory.Length; i++)
        {
            double x = 80.0 * i / Math.Max(1, snap.CpuHistory.Length - 1);
            double y = 26.0 - (Math.Clamp(snap.CpuHistory[i], 0, 100) / 100.0 * 22.0) - 2.0;
            pts.Add(new System.Windows.Point(x, y));
        }
        CpuSparkline.Points = pts;

        UpdateCompactFocusBadge();
        if (_isExpanded) SyncVolumeFromSystem();
    }

    private void UpdateCompactFocusBadge()
    {
        bool showBadge = _focusRunning || _shelfItems.Count > 0;
        CompactFocusBadge.Visibility = showBadge ? Visibility.Visible : Visibility.Collapsed;
        CompactFocusBadgeText.Text = _focusRunning ? FormatTimer(_focusRemaining) : $"{_shelfItems.Count}f";

        if (!_isExpanded)
        {
            var (cw, ch, cr) = DisplayLayoutService.GetCollapsedPillDipSize(showBadge);
            if (Math.Abs(IslandShell.Width - cw) > 2) _spring.SetTarget(cw, ch, cr);
        }
    }

    // =========================================================================
    // INTERACTIONS & SPACE SWITCHING
    // =========================================================================
    private void IslandShell_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _leaveCollapseDelay.Stop();
        if (!_isExpanded) _hoverExpandDelay.Start();
    }

    private void IslandShell_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _hoverExpandDelay.Stop();
        if (_isExpanded && !_isPinned && !_isDraggingOver) _leaveCollapseDelay.Start();
    }

    private void IslandShell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isExpanded)
        {
            _hoverExpandDelay.Stop();
            SetExpanded(true);
            e.Handled = true;
        }
    }

    private void SpaceTab_Checked(object sender, RoutedEventArgs e)
    {
        if (OverviewSpace == null) return;
        OverviewSpace.Visibility = TabOverview.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ShelfSpace.Visibility = TabShelf.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        FocusSpace.Visibility = TabFocus.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SwitchMonitor_Click(object sender, RoutedEventArgs e) => CycleMonitor();
    private void PinButton_Click(object sender, RoutedEventArgs e) => SetPinned(!_isPinned);
    private void CollapseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isPinned) SetPinned(false);
        SetExpanded(false);
    }

    // =========================================================================
    // MEDIA TRANSPORT & VOLUME
    // =========================================================================
    private async void PrevTrack_Click(object sender, RoutedEventArgs e) => await _smtc.PreviousAsync();
    private async void PlayPause_Click(object sender, RoutedEventArgs e) => await _smtc.TogglePlayPauseAsync();
    private async void NextTrack_Click(object sender, RoutedEventArgs e) => await _smtc.NextAsync();

    private void SeekSlider_PreviewMouseDown(object sender, MouseButtonEventArgs e) => _isUserSeeking = true;
    private async void SeekSlider_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _isUserSeeking = false;
        if (_smtc.Current.Duration.TotalSeconds > 1)
            await _smtc.SeekAsync(TimeSpan.FromSeconds(SeekSlider.Value));
    }
    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUserSeeking && MediaPosText != null)
            MediaPosText.Text = FormatMediaTime(TimeSpan.FromSeconds(e.NewValue));
    }

    private void SyncVolumeFromSystem()
    {
        _suppressVolumeEvent = true;
        try
        {
            int vol = (int)Math.Round(_audio.GetMasterVolume() * 100);
            bool muted = _audio.GetMute();
            VolumeSlider.Value = vol;
            VolumePercentText.Text = muted ? "Mute" : $"{vol}%";
            VolumeIconPath.Opacity = muted || vol == 0 ? 0.45 : 1.0;
        }
        finally { _suppressVolumeEvent = false; }
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressVolumeEvent || VolumePercentText == null) return;
        int vol = (int)Math.Round(e.NewValue);
        _audio.SetMute(false);
        _audio.SetMasterVolume(vol / 100f);
        VolumePercentText.Text = $"{vol}%";
    }

    private void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        _audio.SetMute(!_audio.GetMute());
        SyncVolumeFromSystem();
    }

    // =========================================================================
    // EYEDROPPER & QUICK ACTIONS
    // =========================================================================
    private void PickColor_Click(object sender, RoutedEventArgs e)
    {
        bool wasPinned = _isPinned;
        Hide();
        var picker = new ColorPickerOverlayWindow();
        bool? ok = picker.ShowDialog();
        Show();
        if (wasPinned) SetPinned(true);
        SetExpanded(true);

        if (ok == true && picker.PickedColor.HasValue)
        {
            var item = new PickedColorItem(picker.PickedColor.Value);
            var existing = _swatches.FirstOrDefault(s => s.Hex == item.Hex);
            if (existing != null) _swatches.Remove(existing);
            _swatches.Insert(0, item);
            while (_swatches.Count > 6) _swatches.RemoveAt(_swatches.Count - 1);
            _storage.SaveSwatches(_swatches.Select(s => s.Hex));
            DisplayActiveSwatch(item);
            _clipboard.CopyItem(item.Hex);
            ShowToast($"Copied {item.Hex}");
        }
    }

    private void Swatch_LeftClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is PickedColorItem item)
        {
            DisplayActiveSwatch(item);
            _clipboard.CopyItem(item.Hex);
            ShowToast($"Copied {item.Hex}");
        }
    }

    private void Swatch_RightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is PickedColorItem item)
        {
            DisplayActiveSwatch(item);
            _clipboard.CopyItem(item.RgbDisplay);
            ShowToast("Copied RGB");
        }
    }

    private void DisplayActiveSwatch(PickedColorItem item)
    {
        ActiveHexText.Text = $"{item.Hex}  •  {item.RgbDisplay}";
        ActiveWcagText.Text = item.BestWcagBadge;
    }

    private void QuickSnip_Click(object sender, RoutedEventArgs e)
    {
        SetExpanded(false);
        Task.Run(async () => { await Task.Delay(180); NativeInterop.SendSnipShortcut(); });
    }
    private void QuickLock_Click(object sender, RoutedEventArgs e) => NativeInterop.LockWorkStation();
    private void QuickSettings_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:") { UseShellExecute = true }); } catch { }
    }

    // =========================================================================
    // DRAG & DROP FILE SHELF & CLIPBOARD
    // =========================================================================
    private void IslandShell_DragEnter(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            _isDraggingOver = true;
            _leaveCollapseDelay.Stop();
            TabShelf.IsChecked = true;
            SetExpanded(true);
            e.Effects = System.Windows.DragDropEffects.Copy;
        }
        else e.Effects = System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void IslandShell_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void IslandShell_DragLeave(object sender, System.Windows.DragEventArgs e)
    {
        _isDraggingOver = false;
        if (!_isPinned && !IslandShell.IsMouseOver) _leaveCollapseDelay.Start();
    }

    private void IslandShell_Drop(object sender, System.Windows.DragEventArgs e)
    {
        _isDraggingOver = false;
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) && e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files)
        {
            foreach (var p in files)
            {
                if (!string.IsNullOrWhiteSpace(p) && !_shelfItems.Any(x => string.Equals(x.FullPath, p, StringComparison.OrdinalIgnoreCase)))
                    _shelfItems.Add(new ShelfFileItem(p));
            }
            UpdateShelfUI();
        }
        e.Handled = true;
    }

    private void UpdateShelfUI()
    {
        int count = _shelfItems.Count;
        ShelfEmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShelfScrollViewer.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShelfCountPill.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShelfCountText.Text = count.ToString();
        UpdateCompactFocusBadge();
    }

    private void ShelfAddFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Add files to Shelf", Multiselect = true };
        if (dialog.ShowDialog() == true)
        {
            foreach (var p in dialog.FileNames)
            {
                if (!_shelfItems.Any(x => string.Equals(x.FullPath, p, StringComparison.OrdinalIgnoreCase)))
                    _shelfItems.Add(new ShelfFileItem(p));
            }
            UpdateShelfUI();
        }
    }

    private void ShelfClearAll_Click(object sender, RoutedEventArgs e) { _shelfItems.Clear(); UpdateShelfUI(); }

    private void ShelfRemoveItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is ShelfFileItem item)
        {
            _shelfItems.Remove(item);
            UpdateShelfUI();
        }
        e.Handled = true;
    }

    private void ShelfCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = (sender as FrameworkElement)?.DataContext as ShelfFileItem;
        if (e.ClickCount == 2 && item != null)
        {
            try { Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true }); } catch { }
            e.Handled = true;
            return;
        }
        _dragStartPoint = e.GetPosition(null);
        _dragCandidate = item;
    }

    private void ShelfCard_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate == null) return;
        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(pos.Y - _dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            var item = _dragCandidate;
            _dragCandidate = null;
            DragDrop.DoDragDrop((DependencyObject)sender, new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { item.FullPath }), System.Windows.DragDropEffects.Copy | System.Windows.DragDropEffects.Move);
        }
    }

    private void UpdateClipboardEmptyState()
    {
        bool has = _clipboard.Items.Count > 0;
        ClipboardEmptyText.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        ClipboardScrollViewer.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClipboardItem_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ClipboardEntry entry)
        {
            _clipboard.CopyItem(entry.FullText);
            ShowToast("Copied");
        }
    }

    private void ClipboardClear_Click(object sender, RoutedEventArgs e) { _clipboard.Clear(); UpdateClipboardEmptyState(); }

    // =========================================================================
    // FOCUS TIMER, MINI CALENDAR & SCRATCHPAD
    // =========================================================================
    private void FocusTimer_Tick(object? sender, EventArgs e)
    {
        if (_focusRemaining.TotalSeconds > 1)
        {
            _focusRemaining = _focusRemaining.Subtract(TimeSpan.FromSeconds(1));
            UpdateFocusTimerUI();
        }
        else
        {
            _focusRemaining = TimeSpan.Zero;
            _focusRunning = false;
            _focusTimer.Stop();
            _completedSessions++;
            CompletedSessionsText.Text = $"{_completedSessions} done";
            UpdateFocusTimerUI();
            SoundChimeService.PlayGlassChime();
            TabFocus.IsChecked = true;
            SetExpanded(true);
        }
    }

    private void TimerPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out int mins))
        {
            _focusRunning = false;
            _focusTimer.Stop();
            _focusDuration = TimeSpan.FromMinutes(mins);
            _focusRemaining = _focusDuration;
            UpdateFocusTimerUI();
        }
    }

    private void TimerAdjust_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out int delta))
        {
            double newSec = Math.Clamp(_focusRemaining.TotalSeconds + delta * 60, 60, 180 * 60);
            _focusRemaining = TimeSpan.FromSeconds(newSec);
            if (_focusRemaining > _focusDuration) _focusDuration = _focusRemaining;
            UpdateFocusTimerUI();
        }
    }

    private void TimerStartPause_Click(object sender, RoutedEventArgs e)
    {
        if (_focusRunning)
        {
            _focusRunning = false;
            _focusTimer.Stop();
        }
        else
        {
            if (_focusRemaining <= TimeSpan.Zero) _focusRemaining = _focusDuration;
            _focusRunning = true;
            _focusTimer.Start();
        }
        UpdateFocusTimerUI();
    }

    private void TimerReset_Click(object sender, RoutedEventArgs e)
    {
        _focusRunning = false;
        _focusTimer.Stop();
        _focusRemaining = _focusDuration;
        UpdateFocusTimerUI();
    }

    private void UpdateFocusTimerUI()
    {
        string formatted = FormatTimer(_focusRemaining);
        TimerDisplayText.Text = formatted;
        MiniFocusTimeText.Text = formatted;
        TimerStartPauseButton.Content = _focusRunning ? "Pause" : "Start Focus";
        MiniFocusToggleBtn.Content = _focusRunning ? "Pause" : "Start";
        double ratio = _focusDuration.TotalSeconds > 0 ? Math.Clamp(_focusRemaining.TotalSeconds / _focusDuration.TotalSeconds, 0, 1) : 0;
        TimerArcPath.Data = BuildArcGeometry(54, 54, 51, ratio);
        UpdateCompactFocusBadge();
    }

    private static string FormatTimer(TimeSpan ts) => $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";

    private static Geometry BuildArcGeometry(double cx, double cy, double radius, double fraction)
    {
        if (fraction <= 0.001) return Geometry.Empty;
        if (fraction >= 0.999) fraction = 0.9999;
        double angleRad = fraction * 2.0 * Math.PI - Math.PI / 2.0;
        var fig = new PathFigure { StartPoint = new System.Windows.Point(cx, cy - radius), IsClosed = false };
        fig.Segments.Add(new ArcSegment(new System.Windows.Point(cx + radius * Math.Cos(angleRad), cy + radius * Math.Sin(angleRad)), new System.Windows.Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise, true));
        return new PathGeometry { Figures = { fig } };
    }

    private void RenderCalendar()
    {
        CalMonthText.Text = _calViewMonth.ToString("MMMM yyyy");
        CalDaysGrid.Children.Clear();
        var firstDay = new DateTime(_calViewMonth.Year, _calViewMonth.Month, 1);
        int days = DateTime.DaysInMonth(firstDay.Year, firstDay.Month);
        int offset = ((int)firstDay.DayOfWeek + 6) % 7;
        var today = DateTime.Today;

        for (int i = 0; i < 42; i++)
        {
            int d = i - offset + 1;
            if (d < 1 || d > days) { CalDaysGrid.Children.Add(new Border()); continue; }
            bool isToday = firstDay.Year == today.Year && firstDay.Month == today.Month && d == today.Day;
            var cell = new Border
            {
                Width = 22, Height = 19, CornerRadius = new CornerRadius(6),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (isToday) cell.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            var tb = new TextBlock { Text = d.ToString(), FontSize = 9.5, FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            tb.Foreground = new SolidColorBrush(isToday ? System.Windows.Media.Color.FromRgb(12, 13, 18) : System.Windows.Media.Color.FromRgb(212, 212, 224));
            cell.Child = tb;
            CalDaysGrid.Children.Add(cell);
        }
    }

    private void CalPrevMonth_Click(object sender, RoutedEventArgs e) { _calViewMonth = _calViewMonth.AddMonths(-1); RenderCalendar(); }
    private void CalNextMonth_Click(object sender, RoutedEventArgs e) { _calViewMonth = _calViewMonth.AddMonths(1); RenderCalendar(); }
    private void CalToday_Click(object sender, RoutedEventArgs e) { _calViewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); RenderCalendar(); }

    private void ScratchpadBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ScratchPlaceholder != null)
            ScratchPlaceholder.Visibility = string.IsNullOrEmpty(ScratchpadBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_isInitializingScratch) return;
        _scratchSaveDebounce.Stop();
        _scratchSaveDebounce.Start();
    }
}
