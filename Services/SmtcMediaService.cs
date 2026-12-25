using System.Drawing;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using global::Windows.Media.Control;

namespace LuminaIsland.Services;

public sealed record SmtcSnapshot(
    string Title,
    string Artist,
    string Album,
    string SourceApp,
    bool HasSession,
    bool IsPlaying,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset LastUpdatedUtc,
    bool CanSeek,
    BitmapSource? Thumbnail,
    System.Windows.Media.Color AccentColor);

public sealed class SmtcMediaService : IDisposable
{
    private static readonly System.Windows.Media.Color DefaultAccent = System.Windows.Media.Color.FromRgb(228, 228, 231);

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private bool _disposed;
    private string _lastArtworkKey = "";

    public SmtcSnapshot Current { get; private set; } = new(
        "Nothing Playing",
        "Play media on Spotify, Chrome, or Edge",
        "",
        "STANDBY",
        false,
        false,
        TimeSpan.Zero,
        TimeSpan.Zero,
        DateTimeOffset.UtcNow,
        false,
        null,
        DefaultAccent);

    public event Action<SmtcSnapshot>? MediaChanged;

    public async Task InitializeAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_disposed) return;

            _manager.CurrentSessionChanged += Manager_CurrentSessionChanged;
            AttachSession(_manager.GetCurrentSession());
            await RefreshAsync();
        }
        catch
        {
            // Keep standby snapshot if WinRT SMTC is unavailable
        }
    }

    private void Manager_CurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        AttachSession(sender.GetCurrentSession());
        _ = RefreshAsync();
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_currentSession != null)
        {
            _currentSession.MediaPropertiesChanged -= Session_Changed;
            _currentSession.PlaybackInfoChanged -= Session_Changed;
            _currentSession.TimelinePropertiesChanged -= Session_Changed;
        }

        _currentSession = session;
        _lastArtworkKey = "";

        if (_currentSession != null)
        {
            _currentSession.MediaPropertiesChanged += Session_Changed;
            _currentSession.PlaybackInfoChanged += Session_Changed;
            _currentSession.TimelinePropertiesChanged += Session_Changed;
        }
    }

    private void Session_Changed(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_disposed) return;
        if (!await _updateLock.WaitAsync(0)) return;

        try
        {
            var session = _currentSession ?? _manager?.GetCurrentSession();
            if (session == null)
            {
                Current = new SmtcSnapshot(
                    "Nothing Playing",
                    "Play media on Spotify, Chrome, or Edge",
                    "",
                    "STANDBY",
                    false,
                    false,
                    TimeSpan.Zero,
                    TimeSpan.Zero,
                    DateTimeOffset.UtcNow,
                    false,
                    null,
                    DefaultAccent);
                MediaChanged?.Invoke(Current);
                return;
            }

            GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
            try { props = await session.TryGetMediaPropertiesAsync(); } catch { }

            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();

            string source = MapSourceName(session.SourceAppUserModelId);
            string title = string.IsNullOrWhiteSpace(props?.Title) ? source : props.Title.Trim();
            string artist = string.IsNullOrWhiteSpace(props?.Artist)
                ? (string.IsNullOrWhiteSpace(props?.AlbumArtist) ? source : props.AlbumArtist.Trim())
                : props.Artist.Trim();
            string album = props?.AlbumTitle?.Trim() ?? "";

            bool isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            bool canSeek = playback?.Controls?.IsPlaybackPositionEnabled ?? false;

            TimeSpan start = timeline?.StartTime ?? TimeSpan.Zero;
            TimeSpan end = timeline?.EndTime ?? TimeSpan.Zero;
            TimeSpan duration = end > start ? end - start : TimeSpan.Zero;
            TimeSpan position = timeline != null && timeline.Position >= start
                ? timeline.Position - start
                : TimeSpan.Zero;
            if (duration > TimeSpan.Zero && position > duration) position = duration;

            DateTimeOffset updatedUtc = timeline?.LastUpdatedTime ?? DateTimeOffset.UtcNow;
            if (updatedUtc == DateTimeOffset.MinValue || updatedUtc > DateTimeOffset.UtcNow.AddMinutes(5))
                updatedUtc = DateTimeOffset.UtcNow;

            string artworkKey = $"{session.SourceAppUserModelId}|{title}|{artist}|{album}";
            BitmapSource? thumb = Current.Thumbnail;
            System.Windows.Media.Color accent = Current.AccentColor;

            if (artworkKey != _lastArtworkKey || thumb == null)
            {
                _lastArtworkKey = artworkKey;
                var loaded = await LoadThumbnailAndAccentAsync(props?.Thumbnail);
                thumb = loaded.Bitmap;
                accent = loaded.Accent;
            }

            Current = new SmtcSnapshot(
                title,
                artist,
                album,
                source,
                true,
                isPlaying,
                position,
                duration,
                updatedUtc,
                canSeek && duration.TotalSeconds > 1,
                thumb,
                accent);

            MediaChanged?.Invoke(Current);
        }
        catch
        {
            // Ignore transient session teardown exceptions
        }
        finally
        {
            _updateLock.Release();
        }
    }

    public TimeSpan GetInterpolatedPosition()
    {
        var snap = Current;
        if (!snap.HasSession) return TimeSpan.Zero;
        if (!snap.IsPlaying) return snap.Position;

        var elapsed = DateTimeOffset.UtcNow - snap.LastUpdatedUtc;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;

        var interpolated = snap.Position + elapsed;
        return snap.Duration > TimeSpan.Zero && interpolated > snap.Duration
            ? snap.Duration
            : interpolated;
    }

    public async Task TogglePlayPauseAsync()
    {
        try
        {
            if (_currentSession != null)
            {
                await _currentSession.TryTogglePlayPauseAsync();
                await Task.Delay(120);
                await RefreshAsync();
                return;
            }
        }
        catch { }
        NativeInterop.SendPlayPause();
    }

    public async Task NextAsync()
    {
        try
        {
            if (_currentSession != null)
            {
                await _currentSession.TrySkipNextAsync();
                await Task.Delay(180);
                await RefreshAsync();
                return;
            }
        }
        catch { }
        NativeInterop.SendNextTrack();
    }

    public async Task PreviousAsync()
    {
        try
        {
            if (_currentSession != null)
            {
                await _currentSession.TrySkipPreviousAsync();
                await Task.Delay(180);
                await RefreshAsync();
                return;
            }
        }
        catch { }
        NativeInterop.SendPrevTrack();
    }

    public async Task SeekAsync(TimeSpan target)
    {
        try
        {
            if (_currentSession != null)
            {
                var timeline = _currentSession.GetTimelineProperties();
                var start = timeline?.StartTime ?? TimeSpan.Zero;
                long ticks = (start + target).Ticks;
                await _currentSession.TryChangePlaybackPositionAsync(ticks);
                await Task.Delay(80);
                await RefreshAsync();
            }
        }
        catch { }
    }

    private static async Task<(BitmapSource? Bitmap, System.Windows.Media.Color Accent)> LoadThumbnailAndAccentAsync(
        global::Windows.Storage.Streams.IRandomAccessStreamReference? thumbRef)
    {
        if (thumbRef == null) return (null, DefaultAccent);

        try
        {
            using var randStream = await thumbRef.OpenReadAsync();
            using var netStream = randStream.AsStreamForRead();
            using var ms = new MemoryStream();
            await netStream.CopyToAsync(ms);
            byte[] bytes = ms.ToArray();
            if (bytes.Length == 0) return (null, DefaultAccent);

            // Build frozen WPF BitmapImage
            var bitmap = new BitmapImage();
            using (var imgStream = new MemoryStream(bytes))
            {
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 180;
                bitmap.StreamSource = imgStream;
                bitmap.EndInit();
                bitmap.Freeze();
            }

            // Extract balanced dominant album accent color
            var accent = ExtractDominantAccent(bytes);
            return (bitmap, accent);
        }
        catch
        {
            return (null, DefaultAccent);
        }
    }

    private static System.Windows.Media.Color ExtractDominantAccent(byte[] imageBytes)
    {
        try
        {
            using var ms = new MemoryStream(imageBytes);
            using var original = new Bitmap(ms);
            using var sample = new Bitmap(original, new System.Drawing.Size(24, 24));

            double sumR = 0, sumG = 0, sumB = 0, totalWeight = 0;

            for (int y = 0; y < sample.Height; y++)
            {
                for (int x = 0; x < sample.Width; x++)
                {
                    var px = sample.GetPixel(x, y);
                    if (px.A < 180) continue;

                    float max = Math.Max(px.R, Math.Max(px.G, px.B)) / 255f;
                    float min = Math.Min(px.R, Math.Min(px.G, px.B)) / 255f;
                    float lum = (max + min) * 0.5f;
                    float sat = (max - min) < 0.001f ? 0f : (max - min) / (1f - Math.Abs(2f * lum - 1f));

                    // Favor vibrant mid-tones; skip pure black/white backgrounds
                    if (lum < 0.14f || lum > 0.90f) continue;

                    double weight = 0.15 + sat * sat * 2.2;
                    sumR += px.R * weight;
                    sumG += px.G * weight;
                    sumB += px.B * weight;
                    totalWeight += weight;
                }
            }

            if (totalWeight <= 0.1) return DefaultAccent;

            double r = sumR / totalWeight;
            double g = sumG / totalWeight;
            double b = sumB / totalWeight;

            // Lift dark muddy tints gently so seekbar & subtle ambient wash stay crisp on obsidian
            double brightness = 0.299 * r + 0.587 * g + 0.114 * b;
            if (brightness < 115)
            {
                double boost = 115.0 / Math.Max(1.0, brightness);
                r = Math.Min(235, r * boost);
                g = Math.Min(235, g * boost);
                b = Math.Min(235, b * boost);
            }

            return System.Windows.Media.Color.FromRgb((byte)r, (byte)g, (byte)b);
        }
        catch
        {
            return DefaultAccent;
        }
    }

    private static string MapSourceName(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return "MEDIA";
        string id = aumid.ToLowerInvariant();
        if (id.Contains("spotify")) return "SPOTIFY";
        if (id.Contains("applemusic") || id.Contains("itunes")) return "APPLE MUSIC";
        if (id.Contains("chrome")) return "CHROME";
        if (id.Contains("msedge") || id.Contains("edge")) return "EDGE";
        if (id.Contains("brave")) return "BRAVE";
        if (id.Contains("firefox")) return "FIREFOX";
        if (id.Contains("opera")) return "OPERA";
        if (id.Contains("vlc")) return "VLC";
        if (id.Contains("zunemusic") || id.Contains("mediaplayer")) return "MEDIA PLAYER";
        if (id.Contains("netflix")) return "NETFLIX";
        if (id.Contains("tidal")) return "TIDAL";
        if (id.Contains("soundcloud")) return "SOUNDCLOUD";

        string shortName = aumid.Split('!').LastOrDefault() ?? aumid;
        shortName = shortName.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
        return shortName.Length > 14 ? shortName[..14].ToUpperInvariant() : shortName.ToUpperInvariant();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AttachSession(null);
        if (_manager != null)
        {
            _manager.CurrentSessionChanged -= Manager_CurrentSessionChanged;
            _manager = null;
        }
        _updateLock.Dispose();
    }
}
