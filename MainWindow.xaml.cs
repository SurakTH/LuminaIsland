using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LuminaIsland.Helpers;
using LuminaIsland.Models;
using LuminaIsland.Services;
using LuminaIsland.Windows;

namespace LuminaIsland;

public partial class MainWindow : Window
{
    private const int HotkeyId = 9001;
    private const double CollapsedWidth = 316;
    private const double CollapsedWideWidth = 376;
    private const double CollapsedHeight = 36;
    private const double ExpandedWidth = 748;
    private const double ExpandedHeight = 346;

    private static readonly Geometry PlayIconGeo = Geometry.Parse("M8,5.14V19.14L19,12.14L8,5.14Z");
    private static readonly Geometry PauseIconGeo = Geometry.Parse("M14,19H18V5H14M6,19H10V5H6V19Z");

    private readonly CoreAudioService _audio = new();
    private readonly SmtcMediaService _smtc = new();
    private readonly SystemMonitorService _sysMonitor = new();
    private readonly ClipboardHistoryService _clipboard = new();
    private readonly ScratchpadStorageService _storage = new();

    private readonly ObservableCollection<ShelfFileItem> _shelfItems = [];
    private readonly ObservableCollection<PickedColorItem> _swatches = [];

    private readonly DispatcherTimer _visualTimer;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly DispatcherTimer _focusTimer;
    private readonly DispatcherTimer _hoverExpandDelay;
    private readonly DispatcherTimer _leaveCollapseDelay;
    private readonly DispatcherTimer _scratchSaveDebounce;

    private readonly Border[] _visBars;
    private readonly Border[] _miniEqBars;
    private readonly double[] _barSmoothed = new double[5];
    private double _animPhase;

    private bool _isExpanded;
    private bool _isPinned;
    private bool _isDraggingOver;
    private bool _suppressVolumeEvent;
    private bool _isUserSeeking;
    private bool _isAudioActive;
    private int _screenIndex;
    private double _currentCollapsedWidth = CollapsedWidth;

    private TimeSpan _focusDuration = TimeSpan.FromMinutes(25);
    private TimeSpan _focusRemaining = TimeSpan.FromMinutes(25);
    private bool _focusRunning;
    private int _completedSessions;

    private DateTime _calViewMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    private System.Windows.Point _dragStartPoint;
    private ShelfFileItem? _dragCandidate;
    private HwndSource? _hwndSource;
    private bool _isInitializingScratch = true;

    public bool AutoHideFullscreen { get; set; } = true;

    public MainWindow()
    {
        InitializeComponent();

        _visBars = [VisBar0, VisBar1, VisBar2, VisBar3, VisBar4];
        _miniEqBars = [MiniEq0, MiniEq1, MiniEq2, MiniEq3];

        ShelfItemsControl.ItemsSource = _shelfItems;
        ClipboardItemsControl.ItemsSource = _clipboard.Items;
        ClipboardItemsControl.Items.CurrentChanged += (_, _) => UpdateClipboardEmptyState();
        ((System.Collections.Specialized.INotifyCollectionChanged)_clipboard.Items).CollectionChanged += (_, _) => UpdateClipboardEmptyState();
        SwatchItemsControl.ItemsSource = _swatches;

        // 30 FPS smooth visualizer & seekbar interpolation
        _visualTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _visualTimer.Tick += VisualTimer_Tick;

        // 1 Hz telemetry, clock, fullscreen auto-hide, SMTC gentle refresh
        _telemetryTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _telemetryTimer.Tick += TelemetryTimer_Tick;

        // 1 Hz Focus Pomodoro timer
        _focusTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _focusTimer.Tick += FocusTimer_Tick;

        // Smart Hover dwell: 260ms prevents accidental expansion near browser tabs
        _hoverExpandDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _hoverExpandDelay.Tick += (_, _) =>
        {
            _hoverExpandDelay.Stop();
            if (!_isExpanded && IslandShell.IsMouseOver)
                SetExpanded(true);
        };

        _leaveCollapseDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _leaveCollapseDelay.Tick += (_, _) =>
        {
            _leaveCollapseDelay.Stop();
            if (_isExpanded && !_isPinned && !_isDraggingOver && !IslandShell.IsMouseOver)
                SetExpanded(false);
        };

        _scratchSaveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _scratchSaveDebounce.Tick += (_, _) =>
        {
            _scratchSaveDebounce.Stop();
            _storage.SaveScratchpad(ScratchpadBox.Text);
            ScratchSavedText.Text = $"Saved {DateTime.Now:HH:mm}";
        };

        LoadPersistedState();
        RenderCalendar();
        UpdateFocusTimerUI();
    }

    private void LoadPersistedState()
    {
        // Swatches
        foreach (var hex in _storage.LoadSwatches().Take(6))
        {
            var item = PickedColorItem.FromHex(hex);
            if (item != null) _swatches.Add(item);
        }
        if (_swatches.Count > 0) DisplayActiveSwatch(_swatches[0]);

        // Scratchpad
        ScratchpadBox.Text = _storage.LoadScratchpad();
        ScratchPlaceholder.Visibility = string.IsNullOrEmpty(ScratchpadBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        _isInitializingScratch = false;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        NativeInterop.HideFromAltTab(this);
        PositionOnCurrentScreen();

        var hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
        NativeInterop.RegisterHotKey(hwnd, HotkeyId, NativeInterop.MOD_ALT | NativeInterop.MOD_SHIFT, NativeInterop.VK_D);
        _clipboard.Attach(hwnd);

        _smtc.MediaChanged += snap => Dispatcher.Invoke(() => ApplyMediaSnapshot(snap));
        await _smtc.InitializeAsync();

        SyncVolumeFromSystem();
        TelemetryTimer_Tick(this, EventArgs.Empty);
        _visualTimer.Start();
        _telemetryTimer.Start();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeInterop.UnregisterHotKey(hwnd, HotkeyId);
            _clipboard.Detach(hwnd);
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

    public void PositionOnCurrentScreen()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (screens.Length == 0) return;
        _screenIndex %= screens.Length;
        var screen = screens[_screenIndex];

        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;

        double screenLeft = screen.Bounds.Left * dpiX;
        double screenTop = screen.Bounds.Top * dpiY;
        double screenWidth = screen.Bounds.Width * dpiX;

        // Flush top-bezel anchor (0px gap)
        Left = screenLeft + (screenWidth - Width) / 2.0;
        Top = screenTop;
    }

    public void CycleMonitor()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (screens.Length <= 1) return;
        _screenIndex = (_screenIndex + 1) % screens.Length;
        PositionOnCurrentScreen();
        ShowToast($"Display {_screenIndex + 1}");
    }

    public void ToggleExpandFromExternal()
    {
        if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
        SetExpanded(!_isExpanded);
    }

    public void SetPinned(bool pinned)
    {
        _isPinned = pinned;
        PinIconPath.Fill = new SolidColorBrush(pinned
            ? System.Windows.Media.Color.FromRgb(250, 250, 250)
            : System.Windows.Media.Color.FromRgb(161, 161, 170));
        PinButton.Background = new SolidColorBrush(pinned
            ? System.Windows.Media.Color.FromArgb(40, 255, 255, 255)
            : System.Windows.Media.Color.FromArgb(14, 255, 255, 255));

        if (pinned && !_isExpanded) SetExpanded(true);
    }

    private void SetExpanded(bool expand)
    {
        if (_isExpanded == expand) return;
        _isExpanded = expand;

        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(expand ? 300 : 250);

        double targetW = expand ? ExpandedWidth : _currentCollapsedWidth;
        double targetH = expand ? ExpandedHeight : CollapsedHeight;
        var targetCorner = expand ? new CornerRadius(0, 0, 26, 26) : new CornerRadius(0, 0, 18, 18);

        IslandShell.BeginAnimation(WidthProperty, new DoubleAnimation(targetW, dur) { EasingFunction = ease });
        IslandShell.BeginAnimation(HeightProperty, new DoubleAnimation(targetH, dur) { EasingFunction = ease });
        IslandShell.BeginAnimation(Border.CornerRadiusProperty, new CornerRadiusAnimation
        {
            To = targetCorner,
            Duration = dur,
            EasingFunction = ease
        });

        if (expand)
        {
            SyncVolumeFromSystem();
            _ = _smtc.RefreshAsync();
            CompactView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(110)));
            CompactView.IsHitTestVisible = false;

            ExpandedView.Visibility = Visibility.Visible;
            ExpandedView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
            {
                BeginTime = TimeSpan.FromMilliseconds(65),
                EasingFunction = ease
            });
        }
        else
        {
            var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(110));
            fadeOut.Completed += (_, _) =>
            {
                if (!_isExpanded) ExpandedView.Visibility = Visibility.Collapsed;
            };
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
        var fadeIn = new DoubleAnimation(1, TimeSpan.FromMilliseconds(140));
        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(280))
        {
            BeginTime = TimeSpan.FromMilliseconds(1350)
        };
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
    // SMTC MEDIA BINDING
    // =========================================================================
    private void ApplyMediaSnapshot(SmtcSnapshot snap)
    {
        MediaSourceText.Text = snap.SourceApp;
        MediaTitleText.Text = snap.Title;
        MediaArtistText.Text = snap.Artist;

        if (snap.Thumbnail != null)
        {
            HeroAlbumArt.Source = snap.Thumbnail;
            HeroAlbumPlaceholder.Visibility = Visibility.Collapsed;
            CompactArtImage.Source = snap.Thumbnail;
            CompactArtBorder.Visibility = Visibility.Visible;
            CompactIdleDot.Visibility = Visibility.Collapsed;
        }
        else
        {
            HeroAlbumArt.Source = null;
            HeroAlbumPlaceholder.Visibility = Visibility.Visible;
            CompactArtImage.Source = null;
            CompactArtBorder.Visibility = Visibility.Collapsed;
            CompactIdleDot.Visibility = Visibility.Visible;
        }

        // Dynamic album tint (subtle ambient wash + seekbar elapsed fill)
        MediaAmbientStop.Color = snap.AccentColor;
        SeekSlider.Foreground = new SolidColorBrush(snap.AccentColor);

        // Dynamic Play / Pause icon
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

        UpdateCompactNotchContent();
    }

    private static string FormatMediaTime(TimeSpan ts)
    {
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}";
        return $"{ts.Minutes:00}:{ts.Seconds:00}";
    }

    // =========================================================================
    // 30 FPS LIVE VISUALIZER & SMOOTH SEEKBAR INTERPOLATION
    // =========================================================================
    private void VisualTimer_Tick(object? sender, EventArgs e)
    {
        _animPhase += 0.16;
        float peak = _audio.GetPeakValue();
        _isAudioActive = peak > 0.008f;

        double[] profile = [0.58, 0.88, 1.0, 0.84, 0.56];
        for (int i = 0; i < _visBars.Length; i++)
        {
            double wave = (Math.Sin(_animPhase * (1.25 + i * 0.25) + i * 1.1) + 1.0) * 0.5;
            double target = _isAudioActive
                ? 5 + Math.Min(1.0, Math.Pow(peak, 0.62) * 1.25) * (10 + wave * 11) * profile[i]
                : 3.5 + wave * 2.5 * profile[i];

            _barSmoothed[i] = _barSmoothed[i] * 0.60 + target * 0.40;
            _visBars[i].Height = Math.Clamp(_barSmoothed[i], 3, 21);
        }

        for (int i = 0; i < _miniEqBars.Length; i++)
        {
            _miniEqBars[i].Height = Math.Clamp(_barSmoothed[i] * 0.65, 3, 13);
        }

        // Smooth seekbar tick while playing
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
    // 1 HZ TELEMETRY, CLOCK & FULLSCREEN AUTO-HIDE
    // =========================================================================
    private void TelemetryTimer_Tick(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        HeaderMetaText.Text = now.ToString("ddd d MMM  •  HH:mm");
        BentoClockText.Text = now.ToString("HH:mm:ss");
        BentoDateText.Text = now.ToString("dddd, MMM d");

        // Fullscreen auto-hide
        if (AutoHideFullscreen && !_isPinned && !_isDraggingOver)
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            if (screens.Length > 0)
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                bool isFs = NativeInterop.IsForegroundAppFullscreen(hwnd, screens[_screenIndex % screens.Length]);
                Visibility = isFs ? Visibility.Hidden : Visibility.Visible;
            }
        }
        else if (Visibility != Visibility.Visible)
        {
            Visibility = Visibility.Visible;
        }

        // Telemetry capture
        var snap = _sysMonitor.Capture();
        int cpuInt = (int)Math.Round(snap.CpuPercent);
        int ramInt = (int)Math.Round(snap.RamPercent);

        CompactCpuText.Text = $"{cpuInt}%";
        CompactIdleDot.Fill = new SolidColorBrush(cpuInt switch
        {
            >= 80 => System.Windows.Media.Color.FromRgb(248, 113, 113),
            >= 50 => System.Windows.Media.Color.FromRgb(251, 191, 36),
            _ => System.Windows.Media.Color.FromRgb(52, 211, 153)
        });

        BentoCpuValue.Text = $"{cpuInt}%";
        BentoRamText.Text = $"{ramInt}%  ({snap.RamUsedGb:0.0} / {snap.RamTotalGb:0.0} GB)";
        BentoNetDownText.Text = $"↓ {SystemMonitorService.FormatRate(snap.NetDownBytesPerSec)}";
        BentoNetUpText.Text = $"↑ {SystemMonitorService.FormatRate(snap.NetUpBytesPerSec)}";
        BentoDiskText.Text = snap.DiskTotalGb > 0 ? $"C: {snap.DiskFreeGb:0}G free" : "C: —";

        // Update 24-point CPU Sparkline
        var pts = new PointCollection(snap.CpuHistory.Length);
        double w = 92.0;
        double h = 24.0;
        for (int i = 0; i < snap.CpuHistory.Length; i++)
        {
            double x = w * i / Math.Max(1, snap.CpuHistory.Length - 1);
            double y = h - (Math.Clamp(snap.CpuHistory[i], 0, 100) / 100.0 * (h - 2)) - 1;
            pts.Add(new System.Windows.Point(x, y));
        }
        CpuSparkline.Points = pts;

        BentoPowerText.Text = snap.HasBattery
            ? $"{(snap.IsCharging ? "⚡" : "BAT")} {snap.BatteryPercent}%"
            : $"UP {(int)snap.Uptime.TotalHours}h {snap.Uptime.Minutes:00}m";

        UpdateCompactNotchContent();

        if (_isExpanded)
        {
            SyncVolumeFromSystem();
        }
    }

    private void UpdateCompactNotchContent()
    {
        var media = _smtc.Current;
        string timeStr = DateTime.Now.ToString("HH:mm");

        bool hasMedia = media.HasSession && !string.IsNullOrWhiteSpace(media.Title);
        CompactPrimaryText.Text = hasMedia ? media.Title : timeStr;

        if (_focusRunning)
        {
            CompactBadge.Visibility = Visibility.Visible;
            CompactBadgeText.Text = FormatTimer(_focusRemaining);
        }
        else if (_shelfItems.Count > 0)
        {
            CompactBadge.Visibility = Visibility.Visible;
            CompactBadgeText.Text = $"{_shelfItems.Count} file{(_shelfItems.Count > 1 ? "s" : "")}";
        }
        else
        {
            CompactBadge.Visibility = Visibility.Collapsed;
        }

        // Gently widen collapsed notch if media title AND badge are both visible
        double desiredWidth = (hasMedia && CompactBadge.Visibility == Visibility.Visible) ? CollapsedWideWidth : CollapsedWidth;
        if (Math.Abs(desiredWidth - _currentCollapsedWidth) > 1)
        {
            _currentCollapsedWidth = desiredWidth;
            if (!_isExpanded)
            {
                IslandShell.BeginAnimation(WidthProperty, new DoubleAnimation(_currentCollapsedWidth, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut }
                });
            }
        }
    }

    // =========================================================================
    // INTERACTION & SPACE SWITCHING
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
    // MEDIA TRANSPORT, SEEKBAR & VOLUME
    // =========================================================================
    private async void PrevTrack_Click(object sender, RoutedEventArgs e) => await _smtc.PreviousAsync();
    private async void PlayPause_Click(object sender, RoutedEventArgs e) => await _smtc.TogglePlayPauseAsync();
    private async void NextTrack_Click(object sender, RoutedEventArgs e) => await _smtc.NextAsync();

    private void SeekSlider_PreviewMouseDown(object sender, MouseButtonEventArgs e) => _isUserSeeking = true;

    private async void SeekSlider_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _isUserSeeking = false;
        if (_smtc.Current.Duration.TotalSeconds > 1)
        {
            await _smtc.SeekAsync(TimeSpan.FromSeconds(SeekSlider.Value));
        }
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUserSeeking && MediaPosText != null)
        {
            MediaPosText.Text = FormatMediaTime(TimeSpan.FromSeconds(e.NewValue));
        }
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
            VolumeIconPath.Fill = new SolidColorBrush(muted || vol == 0
                ? System.Windows.Media.Color.FromRgb(248, 113, 113)
                : System.Windows.Media.Color.FromRgb(212, 212, 216));
        }
        finally
        {
            _suppressVolumeEvent = false;
        }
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
    // UX/UI EYEDROPPER & SWATCHES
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
        ActiveHexText.Text = item.Hex;
        ActiveRgbText.Text = item.RgbDisplay;
        ActiveWcagText.Text = item.BestWcagBadge;
        ActiveWcagText.Foreground = new SolidColorBrush(item.ContrastWhite >= 4.5 || item.ContrastBlack >= 4.5
            ? System.Windows.Media.Color.FromRgb(52, 211, 153)
            : System.Windows.Media.Color.FromRgb(251, 191, 36));
    }

    // =========================================================================
    // QUICK ACTIONS
    // =========================================================================
    private void QuickSnip_Click(object sender, RoutedEventArgs e)
    {
        SetExpanded(false);
        Task.Run(async () =>
        {
            await Task.Delay(180);
            NativeInterop.SendSnipShortcut();
        });
    }

    private void QuickLock_Click(object sender, RoutedEventArgs e) => NativeInterop.LockWorkStation();

    private void QuickSettings_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:") { UseShellExecute = true }); } catch { }
    }

    // =========================================================================
    // DRAG & DROP FILE SHELF & CLIPBOARD HISTORY
    // =========================================================================
    private void IslandShell_DragEnter(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            _isDraggingOver = true;
            _leaveCollapseDelay.Stop();
            TabShelf.IsChecked = true;
            SetExpanded(true);
            ShelfDropZone.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 250, 250));
            ShelfDropZone.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(24, 255, 255, 255));
            e.Effects = System.Windows.DragDropEffects.Copy;
        }
        else
        {
            e.Effects = System.Windows.DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void IslandShell_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void IslandShell_DragLeave(object sender, System.Windows.DragEventArgs e)
    {
        _isDraggingOver = false;
        ShelfDropZone.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(34, 255, 255, 255));
        ShelfDropZone.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(8, 255, 255, 255));
        if (!_isPinned && !IslandShell.IsMouseOver) _leaveCollapseDelay.Start();
    }

    private void IslandShell_Drop(object sender, System.Windows.DragEventArgs e)
    {
        _isDraggingOver = false;
        ShelfDropZone.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(34, 255, 255, 255));
        ShelfDropZone.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(8, 255, 255, 255));

        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) &&
            e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files)
        {
            AddFilesToShelf(files);
        }
        e.Handled = true;
    }

    private void AddFilesToShelf(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (_shelfItems.Any(x => string.Equals(x.FullPath, path, StringComparison.OrdinalIgnoreCase))) continue;
            _shelfItems.Add(new ShelfFileItem(path));
        }
        UpdateShelfUI();
    }

    private void UpdateShelfUI()
    {
        int count = _shelfItems.Count;
        ShelfEmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShelfScrollViewer.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShelfCountPill.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShelfCountText.Text = count.ToString();
        ShelfFooterText.Text = count == 1 ? "1 item stashed" : $"{count} items stashed";
        UpdateCompactNotchContent();
    }

    private void ShelfAddFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Add files to Shelf", Multiselect = true };
        if (dialog.ShowDialog() == true) AddFilesToShelf(dialog.FileNames);
    }

    private void ShelfClearAll_Click(object sender, RoutedEventArgs e)
    {
        _shelfItems.Clear();
        UpdateShelfUI();
    }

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
            var data = new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { item.FullPath });
            DragDrop.DoDragDrop((DependencyObject)sender, data, System.Windows.DragDropEffects.Copy | System.Windows.DragDropEffects.Move);
        }
    }

    private void UpdateClipboardEmptyState()
    {
        bool hasItems = _clipboard.Items.Count > 0;
        ClipboardEmptyText.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        ClipboardScrollViewer.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClipboardItem_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ClipboardEntry entry)
        {
            _clipboard.CopyItem(entry.FullText);
            ShowToast("Copied");
        }
    }

    private void ClipboardClear_Click(object sender, RoutedEventArgs e)
    {
        _clipboard.Clear();
        UpdateClipboardEmptyState();
    }

    // =========================================================================
    // FOCUS POMODORO TIMER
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
            CompletedSessionsText.Text = $"{_completedSessions} completed";
            TimerStatusText.Text = "DONE";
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
            TimerStatusText.Text = "READY";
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
            TimerStatusText.Text = "PAUSED";
        }
        else
        {
            if (_focusRemaining <= TimeSpan.Zero) _focusRemaining = _focusDuration;
            _focusRunning = true;
            _focusTimer.Start();
            TimerStatusText.Text = "FOCUSING";
        }
        UpdateFocusTimerUI();
    }

    private void TimerReset_Click(object sender, RoutedEventArgs e)
    {
        _focusRunning = false;
        _focusTimer.Stop();
        _focusRemaining = _focusDuration;
        TimerStatusText.Text = "READY";
        UpdateFocusTimerUI();
    }

    private void UpdateFocusTimerUI()
    {
        string formatted = FormatTimer(_focusRemaining);
        TimerDisplayText.Text = formatted;
        MiniFocusTimeText.Text = formatted;
        TimerStartPauseButton.Content = _focusRunning ? "Pause" : (_focusRemaining < _focusDuration && _focusRemaining > TimeSpan.Zero ? "Resume" : "Start Focus");
        MiniFocusToggleBtn.Content = _focusRunning ? "Pause" : "Start";
        MiniFocusStateText.Text = _focusRunning ? "Focusing…" : "Focus ready";

        double ratio = _focusDuration.TotalSeconds > 0
            ? Math.Clamp(_focusRemaining.TotalSeconds / _focusDuration.TotalSeconds, 0, 1)
            : 0;
        TimerArcPath.Data = BuildArcGeometry(57, 57, 53.5, ratio);

        UpdateCompactNotchContent();
    }

    private static string FormatTimer(TimeSpan ts) => $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";

    private static Geometry BuildArcGeometry(double cx, double cy, double radius, double fraction)
    {
        if (fraction <= 0.001) return Geometry.Empty;
        if (fraction >= 0.999) fraction = 0.9999;

        double angleRad = fraction * 2.0 * Math.PI - Math.PI / 2.0;
        var startPt = new System.Windows.Point(cx, cy - radius);
        var endPt = new System.Windows.Point(cx + radius * Math.Cos(angleRad), cy + radius * Math.Sin(angleRad));

        var fig = new PathFigure { StartPoint = startPt, IsClosed = false };
        fig.Segments.Add(new ArcSegment(endPt, new System.Windows.Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise, true));

        var geom = new PathGeometry();
        geom.Figures.Add(fig);
        return geom;
    }

    // =========================================================================
    // INTERACTIVE MINI CALENDAR & AUTO-SAVED SCRATCHPAD
    // =========================================================================
    private void RenderCalendar()
    {
        CalMonthText.Text = _calViewMonth.ToString("MMMM yyyy");
        CalDaysGrid.Children.Clear();

        var firstDay = new DateTime(_calViewMonth.Year, _calViewMonth.Month, 1);
        int daysInMonth = DateTime.DaysInMonth(firstDay.Year, firstDay.Month);
        // Monday-first offset (0 = Mon ... 6 = Sun)
        int startOffset = ((int)firstDay.DayOfWeek + 6) % 7;

        var today = DateTime.Today;
        for (int i = 0; i < 42; i++)
        {
            int dayNum = i - startOffset + 1;
            if (dayNum < 1 || dayNum > daysInMonth)
            {
                CalDaysGrid.Children.Add(new Border());
                continue;
            }

            bool isToday = firstDay.Year == today.Year && firstDay.Month == today.Month && dayNum == today.Day;
            var cell = new Border
            {
                Width = 22,
                Height = 20,
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = isToday ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 250, 250)) : System.Windows.Media.Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = dayNum.ToString(),
                    FontSize = 10,
                    FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = new SolidColorBrush(isToday
                        ? System.Windows.Media.Color.FromRgb(9, 9, 11)
                        : System.Windows.Media.Color.FromRgb(212, 212, 216)),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            CalDaysGrid.Children.Add(cell);
        }
    }

    private void CalPrevMonth_Click(object sender, RoutedEventArgs e)
    {
        _calViewMonth = _calViewMonth.AddMonths(-1);
        RenderCalendar();
    }

    private void CalNextMonth_Click(object sender, RoutedEventArgs e)
    {
        _calViewMonth = _calViewMonth.AddMonths(1);
        RenderCalendar();
    }

    private void CalToday_Click(object sender, RoutedEventArgs e)
    {
        _calViewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        RenderCalendar();
    }

    private void ScratchpadBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ScratchPlaceholder != null)
            ScratchPlaceholder.Visibility = string.IsNullOrEmpty(ScratchpadBox.Text) ? Visibility.Visible : Visibility.Collapsed;

        if (_isInitializingScratch) return;
        ScratchSavedText.Text = "Saving…";
        _scratchSaveDebounce.Stop();
        _scratchSaveDebounce.Start();
    }
}
