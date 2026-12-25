using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LuminaIsland.Services;

namespace LuminaIsland.Windows;

public partial class ColorPickerOverlayWindow : Window
{
    private const int PatchSize = 11;
    private readonly DispatcherTimer _sampleTimer;
    private System.Windows.Media.Color _currentColor = System.Windows.Media.Colors.White;

    public System.Windows.Media.Color? PickedColor { get; private set; }

    public ColorPickerOverlayWindow()
    {
        InitializeComponent();

        // Span across ALL monitors seamlessly (handles negative left/top coordinates)
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        _sampleTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _sampleTimer.Tick += (_, _) => UpdateSample();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Activate();
        Focus();
        UpdateSample();
        _sampleTimer.Start();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _sampleTimer.Stop();
    }

    private void UpdateSample()
    {
        if (!NativeInterop.GetCursorPos(out var pt)) return;

        var patch = NativeInterop.CaptureScreenPatch(pt.X, pt.Y, PatchSize, out var centerColor);
        if (patch != null)
        {
            ZoomImage.Source = patch;
            _currentColor = System.Windows.Media.Color.FromRgb(centerColor.R, centerColor.G, centerColor.B);
            SwatchDot.Background = new SolidColorBrush(_currentColor);
            HexText.Text = $"#{_currentColor.R:X2}{_currentColor.G:X2}{_currentColor.B:X2}";
            RgbText.Text = $"{_currentColor.R}, {_currentColor.G}, {_currentColor.B}";
        }

        // Convert physical pixel cursor position to WPF canvas coordinates
        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;

        double localX = pt.X * dpiX - Left;
        double localY = pt.Y * dpiY - Top;

        double loupeW = 126;
        double loupeH = 160;
        double targetX = localX + 24;
        double targetY = localY + 24;

        if (targetX + loupeW > Width) targetX = localX - loupeW - 14;
        if (targetY + loupeH > Height) targetY = localY - loupeH - 14;

        Canvas.SetLeft(LoupeContainer, targetX);
        Canvas.SetTop(LoupeContainer, targetY);
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        PickedColor = _currentColor;
        DialogResult = true;
        Close();
    }

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
        }
    }
}
