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
    private readonly AudioOutputDeviceService _outputDevices = new();
    private readonly AudioSessionMixerService _mixer = new();
    private readonly PowerControlService _power = new();
    private readonly SmtcMediaService _smtc = new();
    private readonly SystemMonitorService _sysMonitor = new();
    private readonly ClipboardHistoryService _clipboard = new();
    private readonly ScratchpadStorageService _storage = new();
    private readonly DisplayLayoutService _displayLayout = new();

    private readonly IslandSettings _settings;
    private readonly ObservableCollection<ShelfFileItem> _shelfItems = [];
    private readonly ObservableCollection<PickedColorItem> _swatches = [];
    private readonly ObservableCollection<AppAudioItem> _appAudioItems = [];
    private readonly ObservableCollection<AudioOutputDeviceInfo> _outputDeviceItems = [];

    private readonly SpringAnimator _spring;
    private readonly DispatcherTimer _visualTimer;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly DispatcherTimer _focusTimer;
    private readonly DispatcherTimer _sleepTimer;
    private readonly DispatcherTimer _mixerTimer;
    private readonly DispatcherTimer _hoverExpandDelay;
    private readonly DispatcherTimer _leaveCollapseDelay;
    private readonly DispatcherTimer _scratchSaveDebounce;
    private readonly DispatcherTimer _popInTimer;
    private readonly DispatcherTimer _popInArtWaitTimer;

    private Border[] _miniEqBars = [];
    private double[] _barSmoothed = [];
    private double _animPhase;
    private bool _waveformSettled = true;
    private bool _isVisualTimerIdleMode;
    private int _volPollTickCounter;

    private bool _isExpanded;
    private bool _isPinned;
    private bool _isSettingsOpen;
    private bool _isPopInActive;
    private bool _suppressHoverUntilMouseLeave;
    private bool _isDraggingOver;
    private bool _suppressVolumeEvent;
    private bool _suppressAppSliderEvent;
    private bool _suppressSettingsEvent;
    private bool _isUserSeeking;
    private bool _isAudioActive;
    private bool _isInitializingScratch = true;
    private bool _centerSettlePending;

    // Pop-in HUD & compact metrics cache
    private bool _hasInitialMediaLoaded;
    private string _lastPopInTrackKey = "";
    private string _pendingPopInTrackKey = "";
    private int _lastObservedVolume = -1;
    private bool _lastObservedMuted;
    private string _lastTimeStr = "00:00";
    private int _lastCpuInt;
    private int _lastRamInt;
    private double _lastNetDownBytes;
    private string? _activeQrText;

    // Focus timer
    private TimeSpan _focusDuration = TimeSpan.FromMinutes(25);
    private TimeSpan _focusRemaining = TimeSpan.FromMinutes(25);
    private bool _focusRunning;
    private int _completedSessions;

    // Power timer (Pause / Sleep / Shutdown)
    private TimeSpan _sleepDuration = TimeSpan.FromMinutes(30);
    private TimeSpan _sleepRemaining = TimeSpan.FromMinutes(30);
    private bool _sleepRunning;
    private bool _shutdownWarned;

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
        RebuildWaveformBars(_settings.WaveformBarCount);

        var (initW, initH, initR) = DisplayLayoutService.GetCollapsedPillDipSize(_settings, false);
        IslandShell.Width = initW;
        IslandShell.Height = initH;
        IslandShell.CornerRadius = new CornerRadius(initR);
        ShellClipGeo.Rect = new Rect(0, 0, Math.Max(1, initW - 2), Math.Max(1, initH - 2));
        ShellClipGeo.RadiusX = Math.Max(0, initR - 1);
        ShellClipGeo.RadiusY = Math.Max(0, initR - 1);

        _spring = new SpringAnimator(initW, initH, initR, (w, h, r) =>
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
        MixerItemsControl.ItemsSource = _appAudioItems;
        OutputDevicesItemsControl.ItemsSource = _outputDeviceItems;

        _visualTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(180) };
        _isVisualTimerIdleMode = true;
        _visualTimer.Tick += VisualTimer_Tick;

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _telemetryTimer.Tick += TelemetryTimer_Tick;

        _focusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _focusTimer.Tick += FocusTimer_Tick;

        _sleepTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _sleepTimer.Tick += SleepTimer_Tick;

        _mixerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _mixerTimer.Tick += (_, _) =>
        {
            if (_isExpanded && !_isSettingsOpen && TabAudio.IsChecked == true) RefreshAudioMixer();
        };

        _hoverExpandDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _hoverExpandDelay.Tick += (_, _) =>
        {
            _hoverExpandDelay.Stop();
            if (!_isExpanded && !_suppressHoverUntilMouseLeave && IslandShell.IsMouseOver) SetExpanded(true);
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

        _popInTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
        _popInTimer.Tick += (_, _) => DismissPopInHud(expandingToFull: false);

        _popInArtWaitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _popInArtWaitTimer.Tick += (_, _) =>
        {
            _popInArtWaitTimer.Stop();
            var snap = _smtc.Current;
            if (!_isExpanded && _settings.EnablePopInHud &&
                !string.IsNullOrEmpty(_pendingPopInTrackKey) &&
                _pendingPopInTrackKey == BuildTrackKey(snap))
            {
                _pendingPopInTrackKey = "";
                ShowTrackPopIn(snap);
            }
        };

        LoadPersistedState();
        ApplyTheme(_settings.ThemeMode, _smtc.Current.AccentColor);
        SyncCustomizeUIFromSettings();
        UpdateCompactPillContent();
        RenderCalendar();
        UpdateFocusTimerUI();
        UpdateSleepTimerUI();
        UpdateKeepAwakeUI();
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
        ScheduleCenterSettle();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        NativeInterop.RegisterHotKey(_hwnd, HotkeyId, NativeInterop.MOD_ALT | NativeInterop.MOD_SHIFT, NativeInterop.VK_D);
        _clipboard.Attach(_hwnd);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        ScheduleCenterSettle();

        _smtc.MediaChanged += snap => Dispatcher.Invoke(() => ApplyMediaSnapshot(snap));
        await _smtc.InitializeAsync();
        _hasInitialMediaLoaded = true;
        _lastPopInTrackKey = BuildTrackKey(_smtc.Current);

        SyncVolumeFromSystem(updateBaseline: true);
        RefreshOutputDevices();
        TelemetryTimer_Tick(this, EventArgs.Empty);
        _visualTimer.Start();
        _telemetryTimer.Start();
        _mixerTimer.Start();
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
        _sleepTimer.Stop();
        _mixerTimer.Stop();
        _popInTimer.Stop();
        _popInArtWaitTimer.Stop();
        _scratchSaveDebounce.Stop();
        _storage.SaveScratchpad(ScratchpadBox.Text);
        _power.Dispose();
        _mixer.Dispose();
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
    // 2-PHASE DPI-SAFE PIXEL-EXACT CENTERING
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
            NativeInterop.SetWindowPos(_hwnd, NativeInterop.HWND_TOPMOST, rect.Left, rect.Top, rect.Width, rect.Height, NativeInterop.SWP_NOACTIVATE);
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

            Width = DisplayLayoutService.HostDipWidth;
            Height = DisplayLayoutService.HostDipHeight;

            int exactW = (int)Math.Round(DisplayLayoutService.HostDipWidth * sx);
            int exactH = (int)Math.Round(DisplayLayoutService.HostDipHeight * sy);
            int exactLeft = mon.PhysLeft + (mon.PhysWidth - exactW) / 2;

            NativeInterop.SetWindowPos(_hwnd, NativeInterop.HWND_TOPMOST, exactLeft, mon.PhysTop, exactW, exactH, NativeInterop.SWP_NOACTIVATE);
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
    // ARC 5-THEME SYSTEM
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
            default:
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
            _popInArtWaitTimer.Stop();
            _pendingPopInTrackKey = "";
            if (_isPopInActive) DismissPopInHud(expandingToFull: true);
            SetVisualTimerRate(idleMode: false);

            var (ew, eh, er) = DisplayLayoutService.GetExpandedCardDipSize(GetActiveMonitor());
            _spring.SetTarget(ew, eh, er);

            SyncVolumeFromSystem(updateBaseline: true);
            _ = _smtc.RefreshAsync(forceThumb: true);
            if (!_isSettingsOpen && TabAudio.IsChecked == true)
            {
                RefreshOutputDevices();
                RefreshAudioMixer();
            }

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
            OutputDeviceOverlay.Visibility = Visibility.Collapsed;
            OutputChevronText.Text = "▾";
            ClipboardQrOverlay.Visibility = Visibility.Collapsed;

            var (cw, ch, cr) = GetCurrentCollapsedPillSize();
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

    private (double DipWidth, double DipHeight, double CornerRadius) GetCurrentCollapsedPillSize()
    {
        bool hasExtra = _focusRunning || _sleepRunning || _shelfItems.Count > 0;
        return DisplayLayoutService.GetCollapsedPillDipSize(_settings, hasExtra);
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
    // PER-APP VOLUME MIXER
    // =========================================================================
    private void RefreshAudioMixer()
    {
        var snaps = _mixer.CaptureSessions();
        _suppressAppSliderEvent = true;
        try
        {
            // Remove apps no longer present
            for (int i = _appAudioItems.Count - 1; i >= 0; i--)
            {
                if (!snaps.Any(s => string.Equals(s.AppKey, _appAudioItems[i].AppKey, StringComparison.OrdinalIgnoreCase)))
                    _appAudioItems.RemoveAt(i);
            }

            // Update existing or insert new
            foreach (var snap in snaps)
            {
                var existing = _appAudioItems.FirstOrDefault(x => string.Equals(x.AppKey, snap.AppKey, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    if (!existing.IsDragging)
                    {
                        existing.VolumePercent = snap.VolumePercent;
                        existing.IsMuted = snap.IsMuted;
                    }
                    existing.PeakLevel = snap.PeakLevel;
                }
                else
                {
                    _appAudioItems.Add(new AppAudioItem(snap.AppKey, snap.DisplayName, snap.Icon, snap.VolumePercent, snap.IsMuted, snap.PeakLevel));
                }
            }
        }
        finally
        {
            _suppressAppSliderEvent = false;
        }

        bool hasApps = _appAudioItems.Count > 0;
        MixerEmptyText.Visibility = hasApps ? Visibility.Collapsed : Visibility.Visible;
        MixerScrollViewer.Visibility = hasApps ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MixerRefresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshOutputDevices();
        RefreshAudioMixer();
        ShowToast("Audio refreshed");
    }

    // =========================================================================
    // 1-CLICK AUDIO OUTPUT DEVICE SWITCHER
    // =========================================================================
    private void RefreshOutputDevices()
    {
        var devices = _outputDevices.GetActiveOutputDevices();
        _outputDeviceItems.Clear();
        foreach (var d in devices) _outputDeviceItems.Add(d);

        var active = devices.FirstOrDefault(d => d.IsDefault) ?? devices.FirstOrDefault();
        if (active != null)
        {
            ActiveOutputDeviceText.Text = active.ShortName;
            OutputDevicePickerBtn.ToolTip = $"Active Output: {active.FriendlyName}\nClick to switch";
        }
        else
        {
            ActiveOutputDeviceText.Text = "No output detected";
        }
    }

    private void OutputDevicePicker_Click(object sender, RoutedEventArgs e)
    {
        bool opening = OutputDeviceOverlay.Visibility != Visibility.Visible;
        if (opening) RefreshOutputDevices();
        OutputDeviceOverlay.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        OutputChevronText.Text = opening ? "▴" : "▾";
    }

    private void OutputDeviceOverlayClose_Click(object sender, RoutedEventArgs e)
    {
        OutputDeviceOverlay.Visibility = Visibility.Collapsed;
        OutputChevronText.Text = "▾";
    }

    private void OutputDeviceItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not AudioOutputDeviceInfo dev) return;

        bool ok = _outputDevices.SetDefaultOutputDevice(dev.Id);
        OutputDeviceOverlay.Visibility = Visibility.Collapsed;
        OutputChevronText.Text = "▾";

        if (ok)
        {
            _audio.ForceRefreshEndpoint();
            SyncVolumeFromSystem(updateBaseline: true);
            RefreshOutputDevices();
            RefreshAudioMixer();
            ShowToast($"Output: {dev.ShortName}");
        }
        else
        {
            ShowToast("Unable to switch device");
        }
    }

    private void AppSlider_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AppAudioItem item) item.IsDragging = true;
    }

    private void AppSlider_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AppAudioItem item)
        {
            item.IsDragging = false;
            _mixer.SetAppVolume(item.AppKey, (float)(item.VolumePercent / 100.0));
        }
    }

    private void AppSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressAppSliderEvent) return;
        if (sender is Slider slider && slider.Tag is AppAudioItem item)
        {
            // Prevent initial DataTemplate binding from writing back volume
            if (!slider.IsMouseCaptureWithin && !item.IsDragging && !slider.IsKeyboardFocusWithin)
                return;

            item.IsMuted = false;
            _mixer.SetAppVolume(item.AppKey, (float)(e.NewValue / 100.0));
        }
    }

    private void AppMute_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AppAudioItem item)
        {
            bool newMute = !item.IsMuted;
            item.IsMuted = newMute;
            _mixer.SetAppMute(item.AppKey, newMute);
        }
    }

    // =========================================================================
    // KEEP AWAKE (CAFFEINE) & SLEEP TIMER
    // =========================================================================
    private void KeepAwakeToggle_Click(object sender, RoutedEventArgs e)
    {
        bool active = _power.ToggleKeepAwake();
        UpdateKeepAwakeUI();
        ShowToast(active ? "Keep Awake: On" : "Keep Awake: Off");
    }

    private void UpdateKeepAwakeUI()
    {
        bool on = _power.IsKeepAwakeEnabled;
        var dotBrush = new SolidColorBrush(on
            ? System.Windows.Media.Color.FromRgb(251, 191, 36)
            : System.Windows.Media.Color.FromRgb(113, 113, 122));

        CompactAwakeDot.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        AwakeStatusDot.Fill = dotBrush;
        QuickAwakeDot.Fill = dotBrush;
        AwakeStatusDesc.Text = on ? "Display & PC stay awake" : "Standard Windows sleep";
        KeepAwakeMainBtn.Content = on ? "On" : "Off";
        KeepAwakeMainBtn.Style = (Style)FindResource(on ? "ArcPrimaryButton" : "ArcGhostButton");

        QuickAwakeLabel.Foreground = on
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36))
            : (System.Windows.Media.Brush)FindResource("TextPrimaryBrush");
    }

    private void PowerMode_Changed(object sender, RoutedEventArgs e)
    {
        if (SleepTimerDisplay != null) UpdateSleepTimerUI();
    }

    private void SleepPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out int mins))
        {
            _sleepRunning = false;
            _shutdownWarned = false;
            _sleepTimer.Stop();
            _sleepDuration = TimeSpan.FromMinutes(mins);
            _sleepRemaining = _sleepDuration;
            UpdateSleepTimerUI();
        }
    }

    private void SleepAdjust_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out int deltaMins))
        {
            double newSec = Math.Clamp(_sleepRemaining.TotalSeconds + deltaMins * 60, 60, 360 * 60);
            _sleepRemaining = TimeSpan.FromSeconds(newSec);
            if (!_sleepRunning) _sleepDuration = _sleepRemaining;
            if (_sleepRemaining.TotalSeconds > 65) _shutdownWarned = false;
            UpdateSleepTimerUI();
        }
    }

    private void SleepStartCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_sleepRunning)
        {
            _sleepRunning = false;
            _shutdownWarned = false;
            _sleepTimer.Stop();
            _sleepRemaining = _sleepDuration;
            _power.CancelPendingWindowsShutdown();
            ShowToast("Timer cancelled");
        }
        else
        {
            if (_sleepRemaining <= TimeSpan.Zero) _sleepRemaining = _sleepDuration;
            _shutdownWarned = false;
            _sleepRunning = true;
            _sleepTimer.Start();
            string modeLabel = SleepModeShutdown.IsChecked == true
                ? "Shutdown PC"
                : (SleepModePc.IsChecked == true ? "Sleep PC" : "Pause Media");
            ShowToast($"{modeLabel} in {(int)Math.Ceiling(_sleepRemaining.TotalMinutes)}m");
        }
        UpdateSleepTimerUI();
    }

    private async void SleepTimer_Tick(object? sender, EventArgs e)
    {
        if (_sleepRemaining.TotalSeconds > 1)
        {
            _sleepRemaining = _sleepRemaining.Subtract(TimeSpan.FromSeconds(1));

            // 1-minute pre-shutdown warning: chime + expand so user can easily cancel
            if (SleepModeShutdown.IsChecked == true && !_shutdownWarned && _sleepRemaining.TotalSeconds <= 60)
            {
                _shutdownWarned = true;
                SoundChimeService.PlayGlassChime();
                TabAudio.IsChecked = true;
                SetExpanded(true);
                ShowToast("Shutdown in 1 min — click Cancel to stop");
            }

            UpdateSleepTimerUI();
        }
        else
        {
            _sleepRemaining = TimeSpan.Zero;
            _sleepRunning = false;
            _shutdownWarned = false;
            _sleepTimer.Stop();
            UpdateSleepTimerUI();

            if (_smtc.Current.IsPlaying)
            {
                await _smtc.TogglePlayPauseAsync();
            }

            if (SleepModeShutdown.IsChecked == true)
            {
                _power.ShutdownPc();
            }
            else if (SleepModePc.IsChecked == true)
            {
                _power.SleepPc();
            }
            else
            {
                SoundChimeService.PlayGlassChime();
                ShowToast("Media paused");
            }
        }
    }

    private void UpdateSleepTimerUI()
    {
        SleepTimerDisplay.Text = FormatTimer(_sleepRemaining);
        bool isShutdown = SleepModeShutdown.IsChecked == true;
        bool isSleep = SleepModePc.IsChecked == true;

        if (_sleepRunning)
        {
            SleepTimerSubtext.Text = isShutdown
                ? (_sleepRemaining.TotalSeconds <= 60 ? "Shutting down soon! Click Cancel to stop" : "PC will shut down when timer ends")
                : (isSleep ? "PC will sleep when timer ends" : "Media will pause when timer ends");
            SleepStartCancelBtn.Content = isShutdown ? "Cancel Shutdown" : "Cancel Timer";
            SleepStartCancelBtn.Background = isShutdown
                ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68))
                : new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 250, 252));
            SleepStartCancelBtn.Foreground = isShutdown
                ? System.Windows.Media.Brushes.White
                : new SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 16, 20));
        }
        else
        {
            SleepTimerSubtext.Text = isShutdown
                ? "Shutdown PC (warns at 1 min left)"
                : (isSleep ? "Put PC to sleep when finished" : "Pause media when finished");
            SleepStartCancelBtn.Content = isShutdown ? "Schedule Shutdown" : (isSleep ? "Start Sleep Timer" : "Start Pause Timer");
            SleepStartCancelBtn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 250, 252));
            SleepStartCancelBtn.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 16, 20));
        }

        UpdateCompactFocusBadge();
    }

    // =========================================================================
    // SMTC MEDIA BINDING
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

            CompactArtBorder.Width = Math.Round(Math.Clamp(24.0 * snap.AspectRatio, 24, 42));
            CompactArtBorder.Background = imgBrush;
            CompactArtDot.Visibility = Visibility.Collapsed;

            AmbientAlbumArt.Source = snap.Thumbnail;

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

        // Trigger Live Island Pop-in HUD when track changes automatically while collapsed
        string trackKey = BuildTrackKey(snap);
        if (_hasInitialMediaLoaded && !string.IsNullOrEmpty(trackKey) && trackKey != _lastPopInTrackKey)
        {
            _lastPopInTrackKey = trackKey;
            _popInArtWaitTimer.Stop();
            _pendingPopInTrackKey = "";

            if (!_isExpanded && _settings.EnablePopInHud && snap.HasSession && snap.IsPlaying)
            {
                if (snap.IsThumbnailStale)
                {
                    // Wait briefly (up to 450ms) for browser's fresh cover art before popping open
                    _pendingPopInTrackKey = trackKey;
                    _popInArtWaitTimer.Start();
                }
                else
                {
                    ShowTrackPopIn(snap);
                }
            }
        }
        else if (!snap.HasSession)
        {
            _lastPopInTrackKey = "";
            _pendingPopInTrackKey = "";
            _popInArtWaitTimer.Stop();
        }
        else if (_hasInitialMediaLoaded && !string.IsNullOrEmpty(trackKey) && trackKey == _pendingPopInTrackKey && !snap.IsThumbnailStale)
        {
            // Fresh cover art arrived inside the 450ms gate — pop open immediately with brand-new artwork!
            _popInArtWaitTimer.Stop();
            _pendingPopInTrackKey = "";
            if (!_isExpanded && _settings.EnablePopInHud && snap.HasSession && snap.IsPlaying)
            {
                ShowTrackPopIn(snap);
            }
        }
        else if (_isPopInActive && PopInTrackGrid.Visibility == Visibility.Visible)
        {
            // Pop-in HUD is already visible — live-swap fresh artwork in place immediately!
            UpdatePopInTrackVisuals(snap);
        }
    }

    private static string BuildTrackKey(SmtcSnapshot snap)
        => snap.HasSession ? $"{snap.Title}||{snap.Artist}" : "";

    private static string FormatMediaTime(TimeSpan ts)
    {
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }

    // =========================================================================
    // DYNAMIC WAVEFORM (4 / 10 / 18 BARS) & CPU-0% SILENT IDLE SLEEP/WAKE
    // =========================================================================
    private void RebuildWaveformBars(int requestedCount)
    {
        int count = DisplayLayoutService.NormalizeWaveformBarCount(requestedCount);
        CompactWaveformPanel.Children.Clear();

        _miniEqBars = new Border[count];
        _barSmoothed = new double[count];

        for (int i = 0; i < count; i++)
        {
            var bar = new Border
            {
                Width = 2.4,
                Height = 3.0,
                CornerRadius = new CornerRadius(1.2),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = i < count - 1 ? new Thickness(0, 0, 1.8, 0) : new Thickness(0)
            };
            bar.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            CompactWaveformPanel.Children.Add(bar);
            _miniEqBars[i] = bar;
            _barSmoothed[i] = 3.0;
        }

        CompactWaveformPanel.Opacity = 0.35;
        _waveformSettled = true;
    }

    private void SetVisualTimerRate(bool idleMode)
    {
        if (_isVisualTimerIdleMode == idleMode) return;
        _isVisualTimerIdleMode = idleMode;
        _visualTimer.Interval = idleMode ? TimeSpan.FromMilliseconds(180) : TimeSpan.FromMilliseconds(33);
    }

    private void VisualTimer_Tick(object? sender, EventArgs e)
    {
        float peak = _audio.GetPeakValue();
        _isAudioActive = peak > 0.008f;

        var snap = _smtc.Current;
        bool needSeek = _isExpanded && !_isUserSeeking && snap.HasSession && snap.IsPlaying && snap.Duration.TotalSeconds > 0;

        // Poll external keyboard volume / mute changes (~180ms cadence) when collapsed
        _volPollTickCounter++;
        if (_isVisualTimerIdleMode || (_volPollTickCounter % 6 == 0))
        {
            CheckExternalVolumeChange();
        }

        if (_isAudioActive)
        {
            SetVisualTimerRate(idleMode: false);
            _waveformSettled = false;
            _animPhase += 0.16;

            if (CompactWaveformPanel.Opacity < 1.0)
                CompactWaveformPanel.Opacity = Math.Min(1.0, CompactWaveformPanel.Opacity + 0.16);

            int n = _miniEqBars.Length;
            double energy = Math.Min(1.0, Math.Pow(peak, 0.60) * 1.35);

            for (int i = 0; i < n; i++)
            {
                double centerNorm = n > 1 ? 1.0 - Math.Abs(2.0 * i / (n - 1.0) - 1.0) : 1.0;
                double envelope = 0.44 + 0.56 * Math.Pow(centerNorm, 0.72);
                double freq = 1.15 + (i % 5) * 0.28 + i * 0.05;
                double wave = (Math.Sin(_animPhase * freq + i * 0.92) + 1.0) * 0.5;
                double wave2 = (Math.Cos(_animPhase * (freq * 0.65) - i * 0.55) + 1.0) * 0.5;

                double target = 3.6 + energy * (6.5 + (wave * 0.65 + wave2 * 0.35) * 10.5) * envelope;
                _barSmoothed[i] = _barSmoothed[i] * 0.58 + target * 0.42;
                _miniEqBars[i].Height = Math.Clamp(_barSmoothed[i], 3.0, 16.5);
            }
        }
        else if (!_waveformSettled)
        {
            double maxDelta = 0;
            for (int i = 0; i < _miniEqBars.Length; i++)
            {
                _barSmoothed[i] = _barSmoothed[i] * 0.72 + 3.0 * 0.28;
                double delta = Math.Abs(_barSmoothed[i] - 3.0);
                if (delta > maxDelta) maxDelta = delta;
                _miniEqBars[i].Height = _barSmoothed[i];
            }

            if (CompactWaveformPanel.Opacity > 0.35)
                CompactWaveformPanel.Opacity = Math.Max(0.35, CompactWaveformPanel.Opacity - 0.09);

            if (maxDelta < 0.06 && CompactWaveformPanel.Opacity <= 0.36)
            {
                for (int i = 0; i < _miniEqBars.Length; i++)
                {
                    _barSmoothed[i] = 3.0;
                    _miniEqBars[i].Height = 3.0;
                }
                CompactWaveformPanel.Opacity = 0.35;
                _waveformSettled = true;
            }
        }

        if (needSeek)
        {
            SetVisualTimerRate(idleMode: false);
            var pos = _smtc.GetInterpolatedPosition();
            SeekSlider.Maximum = snap.Duration.TotalSeconds;
            SeekSlider.Value = pos.TotalSeconds;
            MediaPosText.Text = FormatMediaTime(pos);
        }
        else if (!_isAudioActive && _waveformSettled)
        {
            // Pause 30fps loop completely while silent & not scrubbing (~0% CPU)
            SetVisualTimerRate(idleMode: true);
        }
    }

    // =========================================================================
    // LIVE ISLAND POP-IN HUD (~440 x 54, 2.5s SPRING BANNER)
    // =========================================================================
    private void ShowTrackPopIn(SmtcSnapshot snap)
    {
        if (_isExpanded) return;

        UpdatePopInTrackVisuals(snap);

        PopInTrackGrid.Visibility = Visibility.Visible;
        PopInVolumeGrid.Visibility = Visibility.Collapsed;
        EnterPopInHud();
    }

    private void UpdatePopInTrackVisuals(SmtcSnapshot snap)
    {
        PopInTitleText.Text = snap.HasSession ? snap.Title : "Lumina Island";
        PopInArtistText.Text = snap.HasSession
            ? (string.IsNullOrWhiteSpace(snap.Artist) ? snap.SourceApp : $"{snap.Artist}  •  {snap.SourceApp}")
            : "Live Pop-in HUD Preview";
        PopInSourceBadgeText.Text = snap.HasSession ? (snap.IsPlaying ? "Now Playing" : "Paused") : "Preview";

        // Never flash stale cover art from the previous track inside Pop-in HUD
        if (snap.Thumbnail != null && !snap.IsThumbnailStale)
        {
            PopInArtBorder.Width = Math.Round(Math.Clamp(36.0 * snap.AspectRatio, 36, 62));
            PopInArtBorder.Background = MakeRoundedImageBrush(snap.Thumbnail);
            PopInArtPlaceholder.Visibility = Visibility.Collapsed;
        }
        else
        {
            PopInArtBorder.Width = 36;
            PopInArtBorder.SetResourceReference(Border.BackgroundProperty, "BentoCardBrush");
            PopInArtPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private void ShowVolumePopIn(int volPercent, bool muted)
    {
        if (_isExpanded) return;

        PopInVolLabelText.Text = muted ? "Volume Muted" : "Master Volume";
        PopInVolPercentText.Text = muted ? "Mute" : $"{volPercent}%";
        PopInVolIconPath.Opacity = muted || volPercent == 0 ? 0.45 : 1.0;

        double trackW = PopInVolTrackHost.ActualWidth > 20 ? PopInVolTrackHost.ActualWidth : 306;
        PopInVolFillBar.Width = muted ? 0 : Math.Round(trackW * Math.Clamp(volPercent, 0, 100) / 100.0);

        PopInTrackGrid.Visibility = Visibility.Collapsed;
        PopInVolumeGrid.Visibility = Visibility.Visible;
        EnterPopInHud();
    }

    private void EnterPopInHud()
    {
        if (_isExpanded) return;
        _hoverExpandDelay.Stop();

        var (pillW, _, _) = GetCurrentCollapsedPillSize();
        double targetW = Math.Max(440, pillW);
        _spring.SetTarget(targetW, 54, 24);

        if (!_isPopInActive)
        {
            _isPopInActive = true;

            CompactView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(95)));
            CompactView.IsHitTestVisible = false;

            PopInHudView.Visibility = Visibility.Visible;
            PopInHudView.IsHitTestVisible = true;
            PopInHudView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
            {
                BeginTime = TimeSpan.FromMilliseconds(35)
            });
        }

        _popInTimer.Stop();
        _popInTimer.Start();
    }

    private void DismissPopInHud(bool expandingToFull)
    {
        _popInTimer.Stop();
        if (!_isPopInActive) return;
        _isPopInActive = false;

        PopInHudView.IsHitTestVisible = false;
        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(110));
        fadeOut.Completed += (_, _) =>
        {
            if (!_isPopInActive) PopInHudView.Visibility = Visibility.Collapsed;
        };
        PopInHudView.BeginAnimation(OpacityProperty, fadeOut);

        if (!expandingToFull && !_isExpanded)
        {
            var (cw, ch, cr) = GetCurrentCollapsedPillSize();
            _spring.SetTarget(cw, ch, cr);

            CompactView.IsHitTestVisible = true;
            CompactView.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(170))
            {
                BeginTime = TimeSpan.FromMilliseconds(55)
            });
        }
    }

    private void CheckExternalVolumeChange()
    {
        if (_isExpanded || !_settings.EnablePopInHud) return;
        int vol = (int)Math.Round(_audio.GetMasterVolume() * 100);
        bool muted = _audio.GetMute();

        if (_lastObservedVolume < 0)
        {
            _lastObservedVolume = vol;
            _lastObservedMuted = muted;
            return;
        }

        if (vol != _lastObservedVolume || muted != _lastObservedMuted)
        {
            _lastObservedVolume = vol;
            _lastObservedMuted = muted;
            SyncVolumeFromSystem(updateBaseline: true);
            ShowVolumePopIn(vol, muted);
        }
    }

    // =========================================================================
    // 1 HZ SYSTEM TELEMETRY & TRUE-SCALE AREA SPARKLINE
    // =========================================================================
    private void TelemetryTimer_Tick(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        _lastTimeStr = now.ToString("HH:mm");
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
        _lastCpuInt = (int)Math.Round(snap.CpuPercent);
        _lastRamInt = (int)Math.Round(snap.RamPercent);
        _lastNetDownBytes = snap.NetDownBytesPerSec;

        UpdateCompactPillContent();

        BentoCpuValue.Text = $"{_lastCpuInt}%";
        BentoRamPctText.Text = $"RAM {_lastRamInt}%";
        BentoRamGbText.Text = $"{snap.RamUsedGb:0.0} / {snap.RamTotalGb:0}G";
        double ramParentW = Math.Max(40, (BentoRamBar.Parent as FrameworkElement)?.ActualWidth ?? 160);
        BentoRamBar.Width = Math.Max(6, ramParentW * snap.RamPercent / 100.0);

        BentoNetDownText.Text = $"↓ {SystemMonitorService.FormatRate(snap.NetDownBytesPerSec)}";
        BentoNetUpText.Text = $"↑ {SystemMonitorService.FormatRate(snap.NetUpBytesPerSec)}";
        BentoDiskText.Text = snap.DiskTotalGb > 0 ? $"C: {snap.DiskFreeGb:0}G free" : "C: —";
        BentoPowerText.Text = snap.HasBattery
            ? $"{(snap.IsCharging ? "⚡" : "BAT")} {snap.BatteryPercent}%"
            : $"Up {(int)snap.Uptime.TotalHours}h {snap.Uptime.Minutes:00}m";

        // True-scale sparkline (floor ceiling = 40% so calm 9% CPU stays calm near bottom!)
        double maxScale = Math.Max(40.0, snap.CpuHistory.Max());
        const double cw = 92.0;
        const double ch = 28.0;
        var linePts = new PointCollection(snap.CpuHistory.Length);
        var areaPts = new PointCollection(snap.CpuHistory.Length + 2) { new System.Windows.Point(0, ch) };

        for (int i = 0; i < snap.CpuHistory.Length; i++)
        {
            double x = cw * i / Math.Max(1, snap.CpuHistory.Length - 1);
            double norm = Math.Clamp(snap.CpuHistory[i] / maxScale, 0, 1);
            double y = ch - 2.0 - norm * (ch - 5.0);
            var pt = new System.Windows.Point(x, y);
            linePts.Add(pt);
            areaPts.Add(pt);
        }
        areaPts.Add(new System.Windows.Point(cw, ch));

        CpuSparkline.Points = linePts;
        CpuSparkArea.Points = areaPts;

        UpdateCompactFocusBadge();
        if (_isExpanded) SyncVolumeFromSystem(updateBaseline: true);
    }

    private void UpdateCompactPillContent()
    {
        CompactTrackText.Visibility = _settings.ShowPillTrack ? Visibility.Visible : Visibility.Collapsed;
        CompactArtBorder.Margin = _settings.ShowPillTrack ? new Thickness(0, 0, 8, 0) : new Thickness(0);

        CompactClockRun.Text = _settings.ShowPillClock ? _lastTimeStr : "";

        var vitals = new List<string>(3);
        if (_settings.ShowPillCpu) vitals.Add($"C {_lastCpuInt}%");
        if (_settings.ShowPillRam) vitals.Add($"R {_lastRamInt}%");
        if (_settings.ShowPillNet) vitals.Add($"↓ {FormatCompactNetRate(_lastNetDownBytes)}");

        string vitalsStr = string.Join(" • ", vitals);
        CompactVitalsRun.Text = vitalsStr;
        CompactSepRun.Text = (_settings.ShowPillClock && vitalsStr.Length > 0) ? " • " : "";

        bool anyRightText = _settings.ShowPillClock || vitalsStr.Length > 0;
        CompactMetricsText.Visibility = anyRightText ? Visibility.Visible : Visibility.Collapsed;
        CompactMetricsText.Margin = anyRightText ? new Thickness(0, 0, 8, 0) : new Thickness(0);
    }

    private static string FormatCompactNetRate(double bytesPerSec)
    {
        if (bytesPerSec >= 1_048_576) return $"{bytesPerSec / 1_048_576.0:0.0}M";
        if (bytesPerSec >= 1024) return $"{bytesPerSec / 1024.0:0}K";
        return $"{bytesPerSec:0}B";
    }

    private void UpdateCompactFocusBadge()
    {
        bool showBadge = _focusRunning || _sleepRunning || _shelfItems.Count > 0;
        CompactFocusBadge.Visibility = showBadge ? Visibility.Visible : Visibility.Collapsed;

        if (_focusRunning)
            CompactFocusBadgeText.Text = FormatTimer(_focusRemaining);
        else if (_sleepRunning)
            CompactFocusBadgeText.Text = (SleepModeShutdown.IsChecked == true ? "⏻ " : "☾ ") + FormatTimer(_sleepRemaining);
        else if (_shelfItems.Count > 0)
            CompactFocusBadgeText.Text = $"{_shelfItems.Count}f";

        if (!_isExpanded && !_isPopInActive)
        {
            var (cw, ch, cr) = GetCurrentCollapsedPillSize();
            if (Math.Abs(IslandShell.Width - cw) > 2) _spring.SetTarget(cw, ch, cr);
        }
    }

    // =========================================================================
    // INTERACTIONS, QUICK PILL GESTURES & SPACE SWITCHING
    // =========================================================================
    private void IslandShell_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _leaveCollapseDelay.Stop();
        if (!_isExpanded && !_suppressHoverUntilMouseLeave) _hoverExpandDelay.Start();
    }

    private void IslandShell_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _hoverExpandDelay.Stop();
        _suppressHoverUntilMouseLeave = false;
        if (_isExpanded && !_isPinned && !_isDraggingOver) _leaveCollapseDelay.Start();
    }

    private void IslandShell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isExpanded)
        {
            _hoverExpandDelay.Stop();
            _suppressHoverUntilMouseLeave = false;
            SetExpanded(true);
            e.Handled = true;
        }
    }

    private async void IslandShell_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && !_isExpanded && _settings.EnablePillGestures)
        {
            _hoverExpandDelay.Stop();
            _suppressHoverUntilMouseLeave = true;
            await _smtc.TogglePlayPauseAsync();
            e.Handled = true;
        }
    }

    private void IslandShell_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_isExpanded || !_settings.EnablePillGestures) return;

        // Prevent accidental hover-expand while user is scrolling volume on the pill
        _hoverExpandDelay.Stop();
        _suppressHoverUntilMouseLeave = true;

        int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 2 : 4;
        int delta = e.Delta > 0 ? step : -step;
        int current = (int)Math.Round(_audio.GetMasterVolume() * 100);
        int next = Math.Clamp(current + delta, 0, 100);

        if (delta > 0 && _audio.GetMute()) _audio.SetMute(false);
        _audio.SetMasterVolume(next / 100f);

        bool muted = _audio.GetMute();
        _lastObservedVolume = next;
        _lastObservedMuted = muted;
        SyncVolumeFromSystem(updateBaseline: true);

        if (_settings.EnablePopInHud)
        {
            ShowVolumePopIn(next, muted);
        }

        e.Handled = true;
    }

    private void SpaceTab_Checked(object sender, RoutedEventArgs e)
    {
        if (OverviewSpace == null) return;
        SetSettingsOpen(false);
        ApplyVisibleSpace();
    }

    private void SpaceTab_PreviewClick(object sender, MouseButtonEventArgs e)
    {
        if (_isSettingsOpen && sender is System.Windows.Controls.RadioButton rb && rb.IsChecked == true)
        {
            SetSettingsOpen(false);
            ApplyVisibleSpace();
        }
    }

    private void ApplyVisibleSpace()
    {
        OverviewSpace.Visibility = !_isSettingsOpen && TabOverview.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AudioSpace.Visibility = !_isSettingsOpen && TabAudio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ShelfSpace.Visibility = !_isSettingsOpen && TabShelf.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        FocusSpace.Visibility = !_isSettingsOpen && TabFocus.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CustomizeSpace.Visibility = _isSettingsOpen ? Visibility.Visible : Visibility.Collapsed;

        if (!_isSettingsOpen && TabAudio.IsChecked == true)
        {
            RefreshOutputDevices();
            RefreshAudioMixer();
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SetSettingsOpen(!_isSettingsOpen);
        ApplyVisibleSpace();
    }

    private void SetSettingsOpen(bool open)
    {
        _isSettingsOpen = open;
        if (SettingsButton == null) return;
        SettingsIconPath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, open ? "AccentBrush" : "TextSecondaryBrush");
        SettingsButton.SetResourceReference(BackgroundProperty, open ? "AccentSoftBrush" : "BentoCardBrush");
        if (open) SyncCustomizeUIFromSettings();
    }

    // =========================================================================
    // CUSTOMIZE ISLAND & STARTUP SETTINGS
    // =========================================================================
    public void SyncStartupToggleFromExternal()
    {
        if (ToggleStartWithWindows == null) return;
        _suppressSettingsEvent = true;
        try { ToggleStartWithWindows.IsChecked = StartupRegistryService.IsEnabled(); }
        finally { _suppressSettingsEvent = false; }
    }

    private void SyncCustomizeUIFromSettings()
    {
        if (TogglePillTrack == null) return;
        _suppressSettingsEvent = true;
        try
        {
            TogglePillTrack.IsChecked = _settings.ShowPillTrack;
            TogglePillClock.IsChecked = _settings.ShowPillClock;
            TogglePillCpu.IsChecked = _settings.ShowPillCpu;
            TogglePillRam.IsChecked = _settings.ShowPillRam;
            TogglePillNet.IsChecked = _settings.ShowPillNet;
            TogglePopInHud.IsChecked = _settings.EnablePopInHud;
            TogglePillGestures.IsChecked = _settings.EnablePillGestures;
            ToggleStartWithWindows.IsChecked = StartupRegistryService.IsEnabled();

            int bars = DisplayLayoutService.NormalizeWaveformBarCount(_settings.WaveformBarCount);
            WaveBars4.IsChecked = bars == 4;
            WaveBars10.IsChecked = bars == 10;
            WaveBars18.IsChecked = bars == 18;
        }
        finally
        {
            _suppressSettingsEvent = false;
        }
    }

    private void PillSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvent) return;

        _settings.ShowPillTrack = TogglePillTrack.IsChecked == true;
        _settings.ShowPillClock = TogglePillClock.IsChecked == true;
        _settings.ShowPillCpu = TogglePillCpu.IsChecked == true;
        _settings.ShowPillRam = TogglePillRam.IsChecked == true;
        _settings.ShowPillNet = TogglePillNet.IsChecked == true;
        _settings.EnablePopInHud = TogglePopInHud.IsChecked == true;
        _settings.EnablePillGestures = TogglePillGestures.IsChecked == true;

        _displayLayout.SaveSettings(_settings);
        UpdateCompactPillContent();
        ShowToast("Pill updated");
    }

    private void WaveformWidth_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvent) return;
        if (sender is System.Windows.Controls.RadioButton rb && int.TryParse(rb.Tag?.ToString(), out int bars))
        {
            _settings.WaveformBarCount = DisplayLayoutService.NormalizeWaveformBarCount(bars);
            _displayLayout.SaveSettings(_settings);
            RebuildWaveformBars(_settings.WaveformBarCount);
            ShowToast($"Waveform: {_settings.WaveformBarCount} bars");
        }
    }

    private void StartWithWindows_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvent) return;
        bool want = ToggleStartWithWindows.IsChecked == true;
        bool ok = StartupRegistryService.SetEnabled(want);
        if (!ok) SyncStartupToggleFromExternal();
        ShowToast(want && ok ? "Start with Windows: On" : "Start with Windows: Off");
    }

    private void PreviewPopIn_Click(object sender, RoutedEventArgs e)
    {
        if (_isPinned) SetPinned(false);
        SetExpanded(false);

        var snap = _smtc.Current;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
        {
            await Task.Delay(260);
            if (!_isExpanded) ShowTrackPopIn(snap);
        });
    }

    private void ResetPillSettings_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowPillTrack = true;
        _settings.ShowPillClock = true;
        _settings.ShowPillCpu = true;
        _settings.ShowPillRam = true;
        _settings.ShowPillNet = false;
        _settings.WaveformBarCount = 4;
        _settings.EnablePopInHud = true;
        _settings.EnablePillGestures = true;

        _displayLayout.SaveSettings(_settings);
        RebuildWaveformBars(_settings.WaveformBarCount);
        SyncCustomizeUIFromSettings();
        UpdateCompactPillContent();
        ShowToast("Pill settings reset");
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

    private void SyncVolumeFromSystem(bool updateBaseline = false)
    {
        _suppressVolumeEvent = true;
        try
        {
            int vol = (int)Math.Round(_audio.GetMasterVolume() * 100);
            bool muted = _audio.GetMute();
            VolumeSlider.Value = vol;
            VolumePercentText.Text = muted ? "Mute" : $"{vol}%";
            VolumeIconPath.Opacity = muted || vol == 0 ? 0.45 : 1.0;

            if (updateBaseline)
            {
                _lastObservedVolume = vol;
                _lastObservedMuted = muted;
            }
        }
        finally { _suppressVolumeEvent = false; }
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressVolumeEvent || VolumePercentText == null) return;
        int vol = (int)Math.Round(e.NewValue);
        _audio.SetMute(false);
        _audio.SetMasterVolume(vol / 100f);
        _lastObservedVolume = vol;
        _lastObservedMuted = false;
        VolumePercentText.Text = $"{vol}%";
    }

    private void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        _audio.SetMute(!_audio.GetMute());
        SyncVolumeFromSystem(updateBaseline: true);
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

    // =========================================================================
    // DRAG & DROP FILE SHELF & CLIPBOARD
    // =========================================================================
    private void IslandShell_DragEnter(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            _isDraggingOver = true;
            _leaveCollapseDelay.Stop();
            SetSettingsOpen(false);
            TabShelf.IsChecked = true;
            ApplyVisibleSpace();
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

    private void ClipboardQr_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.Tag is not ClipboardEntry entry) return;

        try
        {
            var (bmp, truncated) = QrCodeEncoder.RenderBitmap(entry.FullText, targetPixelSize: 272, quietZoneModules: 3);
            QrCodeImage.Source = bmp;
            _activeQrText = entry.FullText;
            QrPreviewText.Text = truncated ? $"{entry.PreviewText} (trimmed)" : entry.PreviewText;
            ClipboardQrOverlay.Visibility = Visibility.Visible;
        }
        catch
        {
            ShowToast("QR encode failed");
        }
    }

    private void ClipboardQrClose_Click(object sender, RoutedEventArgs e)
    {
        ClipboardQrOverlay.Visibility = Visibility.Collapsed;
    }

    private void ClipboardQrCopy_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_activeQrText))
        {
            _clipboard.CopyItem(_activeQrText);
            ShowToast("Copied");
        }
    }

    private void ClipboardClear_Click(object sender, RoutedEventArgs e)
    {
        ClipboardQrOverlay.Visibility = Visibility.Collapsed;
        _clipboard.Clear();
        UpdateClipboardEmptyState();
    }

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
