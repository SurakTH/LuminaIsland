using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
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
    System.Windows.Media.Color AccentColor,
    double AspectRatio,
    string ThumbnailHash = "",
    bool IsThumbnailStale = false);

public sealed class SmtcMediaService : IDisposable
{
    private static readonly System.Windows.Media.Color DefaultAccent = System.Windows.Media.Color.FromRgb(165, 180, 252);

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private readonly SemaphoreSlim _updateLock = new(1, 1);

    private int _pendingRefresh;
    private int _forceThumbReload;
    private bool _disposed;
    private string _lastTrackKey = "";
    private string _lastAlbum = "";
    private string _lastThumbHash = "";
    private volatile bool _isCurrentThumbStale;

    public SmtcSnapshot Current { get; private set; } = new(
        "Nothing Playing",
        "Standby",
        "",
        "Standby",
        false,
        false,
        TimeSpan.Zero,
        TimeSpan.Zero,
        DateTimeOffset.UtcNow,
        false,
        null,
        DefaultAccent,
        1.0);

    public event Action<SmtcSnapshot>? MediaChanged;

    public async Task InitializeAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_disposed) return;

            _manager.CurrentSessionChanged += Manager_CurrentSessionChanged;
            AttachSession(_manager.GetCurrentSession());
            RequestRefresh(forceThumb: true);
            await ProcessRefreshLoopAsync();
        }
        catch { }
    }

    private void Manager_CurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        AttachSession(sender.GetCurrentSession());
        RequestRefresh(forceThumb: true);
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_currentSession != null)
        {
            _currentSession.MediaPropertiesChanged -= Session_MediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged -= Session_PlaybackOrTimelineChanged;
            _currentSession.TimelinePropertiesChanged -= Session_PlaybackOrTimelineChanged;
        }

        _currentSession = session;
        _lastTrackKey = "";
        _lastAlbum = "";
        _lastThumbHash = "";
        _isCurrentThumbStale = false;

        if (_currentSession != null)
        {
            _currentSession.MediaPropertiesChanged += Session_MediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged += Session_PlaybackOrTimelineChanged;
            _currentSession.TimelinePropertiesChanged += Session_PlaybackOrTimelineChanged;
        }
    }

    private void Session_MediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        => RequestRefresh(forceThumb: true);

    private void Session_PlaybackOrTimelineChanged(GlobalSystemMediaTransportControlsSession sender, object args)
        => RequestRefresh(forceThumb: false);

    public Task RefreshAsync(bool forceThumb = true)
    {
        RequestRefresh(forceThumb);
        return Task.CompletedTask;
    }

    private void RequestRefresh(bool forceThumb)
    {
        if (_disposed) return;
        if (forceThumb) Interlocked.Exchange(ref _forceThumbReload, 1);
        Interlocked.Exchange(ref _pendingRefresh, 1);
        _ = ProcessRefreshLoopAsync();
    }

    private async Task ProcessRefreshLoopAsync()
    {
        if (_disposed) return;
        if (!await _updateLock.WaitAsync(0)) return;

        try
        {
            while (!_disposed && Interlocked.Exchange(ref _pendingRefresh, 0) == 1)
            {
                bool forceThumb = Interlocked.Exchange(ref _forceThumbReload, 0) == 1;
                await RefreshOnceAsync(forceThumb);
            }
        }
        finally
        {
            _updateLock.Release();
            if (!_disposed && Volatile.Read(ref _pendingRefresh) == 1)
                _ = ProcessRefreshLoopAsync();
        }
    }

    private async Task RefreshOnceAsync(bool forceThumb)
    {
        try
        {
            var session = _currentSession ?? _manager?.GetCurrentSession();
            if (session == null)
            {
                _lastTrackKey = "";
                _lastAlbum = "";
                _lastThumbHash = "";
                _isCurrentThumbStale = false;
                Current = new SmtcSnapshot("Nothing Playing", "Standby", "", "Standby", false, false, TimeSpan.Zero, TimeSpan.Zero, DateTimeOffset.UtcNow, false, null, DefaultAccent, 1.0);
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
            TimeSpan position = timeline != null && timeline.Position >= start ? timeline.Position - start : TimeSpan.Zero;
            if (duration > TimeSpan.Zero && position > duration) position = duration;

            DateTimeOffset updatedUtc = timeline?.LastUpdatedTime ?? DateTimeOffset.UtcNow;
            if (updatedUtc == DateTimeOffset.MinValue || updatedUtc > DateTimeOffset.UtcNow.AddMinutes(5))
                updatedUtc = DateTimeOffset.UtcNow;

            string trackKey = $"{session.SourceAppUserModelId}|{title}|{artist}|{album}";
            bool trackChanged = trackKey != _lastTrackKey;
            bool sameNonEmptyAlbum = !string.IsNullOrWhiteSpace(album) &&
                                     string.Equals(album, _lastAlbum, StringComparison.OrdinalIgnoreCase);

            BitmapSource? thumb = Current.Thumbnail;
            System.Windows.Media.Color accent = Current.AccentColor;
            double aspectRatio = Current.AspectRatio;

            if (forceThumb || trackChanged || thumb == null || _isCurrentThumbStale)
            {
                byte[]? bytes = await ReadThumbnailBytesAsync(props?.Thumbnail);
                if (bytes is { Length: > 0 })
                {
                    string hash = Convert.ToHexString(SHA256.HashData(bytes));
                    if (hash != _lastThumbHash || thumb == null)
                    {
                        var decoded = DecodeThumbnailAndAccent(bytes);
                        if (decoded.Bitmap != null)
                        {
                            thumb = decoded.Bitmap;
                            accent = decoded.Accent;
                            aspectRatio = decoded.AspectRatio;
                            _lastThumbHash = hash;
                            _isCurrentThumbStale = false;
                        }
                    }
                    else if (trackChanged)
                    {
                        // Browser/player still returned the previous track's identical thumbnail bytes
                        _isCurrentThumbStale = !sameNonEmptyAlbum;
                    }
                }
                else if (trackChanged)
                {
                    thumb = null;
                    accent = DefaultAccent;
                    aspectRatio = 1.0;
                    _lastThumbHash = "";
                    _isCurrentThumbStale = false;
                }
            }

            if (trackChanged)
            {
                _lastTrackKey = trackKey;
                _lastAlbum = album;
                _ = ScheduleDelayedArtworkRecheckAsync(trackKey);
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
                accent,
                aspectRatio,
                _lastThumbHash,
                _isCurrentThumbStale);

            MediaChanged?.Invoke(Current);
        }
        catch { }
    }

    private async Task ScheduleDelayedArtworkRecheckAsync(string expectedTrackKey)
    {
        try
        {
            // Fast short-circuit probes: +150ms, +400ms, +900ms, +1700ms
            int[] delaysMs = [150, 250, 500, 800];
            foreach (int delay in delaysMs)
            {
                await Task.Delay(delay);
                if (_disposed || _lastTrackKey != expectedTrackKey) return;
                if (!_isCurrentThumbStale && Current.Thumbnail != null && delay > 250) return;
                RequestRefresh(forceThumb: true);
            }
        }
        catch { }
    }

    public TimeSpan GetInterpolatedPosition()
    {
        var snap = Current;
        if (!snap.HasSession) return TimeSpan.Zero;
        if (!snap.IsPlaying) return snap.Position;
        var elapsed = DateTimeOffset.UtcNow - snap.LastUpdatedUtc;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        var interpolated = snap.Position + elapsed;
        return snap.Duration > TimeSpan.Zero && interpolated > snap.Duration ? snap.Duration : interpolated;
    }

    public async Task TogglePlayPauseAsync()
    {
        try
        {
            if (_currentSession != null)
            {
                await _currentSession.TryTogglePlayPauseAsync();
                await Task.Delay(120);
                RequestRefresh(forceThumb: false);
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
                await Task.Delay(200);
                RequestRefresh(forceThumb: true);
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
                await Task.Delay(200);
                RequestRefresh(forceThumb: true);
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
                await _currentSession.TryChangePlaybackPositionAsync((start + target).Ticks);
                await Task.Delay(80);
                RequestRefresh(forceThumb: false);
            }
        }
        catch { }
    }

    private static async Task<byte[]?> ReadThumbnailBytesAsync(
        global::Windows.Storage.Streams.IRandomAccessStreamReference? thumbRef)
    {
        if (thumbRef == null) return null;
        try
        {
            using var randStream = await thumbRef.OpenReadAsync();
            using var netStream = randStream.AsStreamForRead();
            using var ms = new MemoryStream();
            await netStream.CopyToAsync(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    private static (BitmapSource? Bitmap, System.Windows.Media.Color Accent, double AspectRatio) DecodeThumbnailAndAccent(byte[] bytes)
    {
        try
        {
            byte[] finalBytes = bytes;
            int finalW = 1, finalH = 1;

            // Detect & trim symmetric solid-black letterbox bars (e.g. YouTube 480x360 hqdefault)
            try
            {
                using var msSrc = new MemoryStream(bytes);
                using var srcBmp = new Bitmap(msSrc);
                finalW = srcBmp.Width;
                finalH = srcBmp.Height;

                int maxBar = srcBmp.Height / 4;
                int topBar = 0;
                while (topBar < maxBar && IsLetterboxBlackRow(srcBmp, topBar)) topBar++;

                int bottomBar = 0;
                while (bottomBar < maxBar && IsLetterboxBlackRow(srcBmp, srcBmp.Height - 1 - bottomBar)) bottomBar++;

                int croppedH = srcBmp.Height - topBar - bottomBar;
                if (topBar >= 8 && bottomBar >= 8 && croppedH >= srcBmp.Height * 0.45)
                {
                    var rect = new Rectangle(0, topBar, srcBmp.Width, croppedH);
                    using var cropped = new Bitmap(rect.Width, rect.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(cropped))
                    {
                        g.DrawImage(srcBmp, new Rectangle(0, 0, rect.Width, rect.Height), rect, GraphicsUnit.Pixel);
                    }
                    using var pngMs = new MemoryStream();
                    cropped.Save(pngMs, ImageFormat.Png);
                    finalBytes = pngMs.ToArray();
                    finalW = rect.Width;
                    finalH = rect.Height;
                }
            }
            catch { /* keep original bytes if GDI crop fails */ }

            var bitmap = new BitmapImage();
            using (var imgStream = new MemoryStream(finalBytes))
            {
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 360;
                bitmap.StreamSource = imgStream;
                bitmap.EndInit();
                bitmap.Freeze();
            }

            if (finalW <= 1 || finalH <= 1)
            {
                finalW = bitmap.PixelWidth;
                finalH = bitmap.PixelHeight;
            }

            double aspectRatio = Math.Clamp((double)finalW / Math.Max(1, finalH), 0.75, 2.2);
            var accent = ExtractDominantAccent(finalBytes);
            return (bitmap, accent, aspectRatio);
        }
        catch
        {
            return (null, DefaultAccent, 1.0);
        }
    }

    private static bool IsLetterboxBlackRow(Bitmap bmp, int y)
    {
        int samples = 24;
        int dark = 0;
        int step = Math.Max(1, bmp.Width / samples);
        int count = 0;
        for (int x = 0; x < bmp.Width; x += step)
        {
            var px = bmp.GetPixel(x, y);
            if (px.R < 16 && px.G < 16 && px.B < 16) dark++;
            count++;
        }
        return count > 0 && (double)dark / count >= 0.94;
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

            double brightness = 0.299 * r + 0.587 * g + 0.114 * b;
            if (brightness < 120)
            {
                double boost = 120.0 / Math.Max(1.0, brightness);
                r = Math.Min(238, r * boost);
                g = Math.Min(238, g * boost);
                b = Math.Min(238, b * boost);
            }

            return System.Windows.Media.Color.FromRgb((byte)r, (byte)g, (byte)b);
        }
        catch { return DefaultAccent; }
    }

    private static string MapSourceName(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return "Media";
        string id = aumid.ToLowerInvariant();
        if (id.Contains("spotify")) return "Spotify";
        if (id.Contains("applemusic") || id.Contains("itunes")) return "Apple Music";
        if (id.Contains("chrome")) return "Chrome";
        if (id.Contains("msedge") || id.Contains("edge")) return "Edge";
        if (id.Contains("brave")) return "Brave";
        if (id.Contains("firefox")) return "Firefox";
        if (id.Contains("opera")) return "Opera";
        if (id.Contains("vlc")) return "VLC";
        if (id.Contains("zunemusic") || id.Contains("mediaplayer")) return "Media Player";
        if (id.Contains("netflix")) return "Netflix";
        if (id.Contains("tidal")) return "Tidal";
        if (id.Contains("soundcloud")) return "SoundCloud";

        string shortName = aumid.Split('!').LastOrDefault() ?? aumid;
        shortName = shortName.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
        return shortName.Length > 14 ? shortName[..14] : shortName;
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
