using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace LuminaIsland.Models;

public sealed class AppAudioItem : INotifyPropertyChanged
{
    private double _volumePercent;
    private bool _isMuted;
    private double _peakLevel;

    public string AppKey { get; }
    public string DisplayName { get; }
    public ImageSource? Icon { get; }
    public string Initials { get; }
    public bool IsDragging { get; set; }

    public double VolumePercent
    {
        get => _volumePercent;
        set
        {
            double clamped = Math.Clamp(Math.Round(value), 0, 100);
            if (Math.Abs(_volumePercent - clamped) > 0.01)
            {
                _volumePercent = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(VolumeLabel));
            }
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_isMuted != value)
            {
                _isMuted = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(VolumeLabel));
                OnPropertyChanged(nameof(MuteOpacity));
            }
        }
    }

    public double PeakLevel
    {
        get => _peakLevel;
        set
        {
            double clamped = Math.Clamp(value, 0, 1);
            if (Math.Abs(_peakLevel - clamped) > 0.01)
            {
                _peakLevel = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PeakBarWidth));
            }
        }
    }

    public string VolumeLabel => IsMuted ? "Mute" : $"{(int)Math.Round(VolumePercent)}%";
    public double MuteOpacity => IsMuted ? 0.38 : 1.0;
    public double PeakBarWidth => Math.Round(PeakLevel * 120.0);

    public AppAudioItem(string appKey, string displayName, ImageSource? icon, double volumePercent, bool isMuted, double peakLevel)
    {
        AppKey = appKey;
        DisplayName = displayName;
        Icon = icon;
        Initials = string.IsNullOrWhiteSpace(displayName) ? "A" : displayName[..1].ToUpperInvariant();
        _volumePercent = Math.Clamp(Math.Round(volumePercent), 0, 100);
        _isMuted = isMuted;
        _peakLevel = Math.Clamp(peakLevel, 0, 1);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
