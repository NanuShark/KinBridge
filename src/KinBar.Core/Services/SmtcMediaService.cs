using System.IO;
using System.Windows.Media.Imaging;
using KinBar.Core.Models;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace KinBar.Core.Services;

/// <summary>
/// Event-driven Windows native SMTC media controller.
/// Zero polling timers: subscribes directly to session, playback, and media property events.
/// </summary>
public sealed class SmtcMediaService : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private int _refreshGen;
    private bool _disposed;

    public MediaState CurrentState { get; private set; } = MediaState.Empty;
    public event EventHandler<MediaState>? MediaStateChanged;

    public async Task InitializeAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            AttachSession(_manager.GetCurrentSession());
            await RefreshMediaStateAsync();
        }
        catch
        {
            Publish(MediaState.Empty);
        }
    }

    public (double Position, double Duration, bool Seekable)? Timeline()
    {
        try
        {
            var session = _currentSession;
            if (session is null) return null;
            var t = session.GetTimelineProperties();
            var playback = session.GetPlaybackInfo();
            double duration = (t.EndTime - t.StartTime).TotalSeconds;
            if (duration <= 0 || duration > 604800) return null;
            double seconds = (t.Position - t.StartTime).TotalSeconds;
            if (playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing &&
                t.LastUpdatedTime > DateTimeOffset.UnixEpoch)
                seconds += Math.Max(0, (DateTimeOffset.UtcNow - t.LastUpdatedTime).TotalSeconds) * (playback.PlaybackRate ?? 1);
            return (Math.Clamp(seconds, 0, duration), duration, playback.Controls.IsPlaybackPositionEnabled);
        }
        catch { return null; }
    }

    public async Task<bool> SeekAsync(double seconds)
    {
        try
        {
            var session = _currentSession;
            if (session == null || !session.GetPlaybackInfo().Controls.IsPlaybackPositionEnabled) return false;
            var t = session.GetTimelineProperties();
            var target = t.StartTime + TimeSpan.FromSeconds(seconds);
            if (target < t.StartTime || target > t.EndTime) return false;
            return await session.TryChangePlaybackPositionAsync(target.Ticks);
        }
        catch { return false; }
    }

    public async Task TogglePlayPauseAsync()
    {
        var session = _currentSession;
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TryTogglePlayPauseAsync();
        }
        catch
        {
            // Ignore transient SMTC command errors.
        }
    }

    public async Task NextAsync()
    {
        var session = _currentSession;
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TrySkipNextAsync();
        }
        catch
        {
        }
    }

    public async Task PreviousAsync()
    {
        var session = _currentSession;
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TrySkipPreviousAsync();
        }
        catch
        {
        }
    }

    public async Task ToggleShuffleAsync()
    {
        var session = _currentSession;
        if (session is null) return;
        try
        {
            var playback = session.GetPlaybackInfo();
            if (!playback.Controls.IsShuffleEnabled) return;
            bool next = !(playback.IsShuffleActive ?? false);
            await session.TryChangeShuffleActiveAsync(next);
            await RefreshMediaStateAsync();
        }
        catch { }
    }

    public async Task CycleRepeatAsync()
    {
        var session = _currentSession;
        if (session is null) return;
        try
        {
            var playback = session.GetPlaybackInfo();
            if (!playback.Controls.IsRepeatEnabled) return;
            var current = playback.AutoRepeatMode ?? Windows.Media.MediaPlaybackAutoRepeatMode.None;
            var next = current switch
            {
                Windows.Media.MediaPlaybackAutoRepeatMode.None => Windows.Media.MediaPlaybackAutoRepeatMode.List,
                Windows.Media.MediaPlaybackAutoRepeatMode.List => Windows.Media.MediaPlaybackAutoRepeatMode.Track,
                _ => Windows.Media.MediaPlaybackAutoRepeatMode.None
            };
            await session.TryChangeAutoRepeatModeAsync(next);
            await RefreshMediaStateAsync();
        }
        catch { }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        AttachSession(sender.GetCurrentSession());
        _ = RefreshMediaStateAsync();
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
        }

        _currentSession = session;

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        if (!_disposed)
        {
            _ = RefreshMediaStateAsync();
        }
    }

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        if (!_disposed)
        {
            _ = RefreshMediaStateAsync();
        }
    }

    private async Task RefreshMediaStateAsync()
    {
        int gen = Interlocked.Increment(ref _refreshGen);
        var session = _currentSession;
        if (session is null)
        {
            Publish(MediaState.Empty);
            return;
        }

        try
        {
            var playback = session.GetPlaybackInfo();
            if (playback.PlaybackStatus is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed
                or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped)
            {
                if (Volatile.Read(ref _refreshGen) == gen)
                    Publish(MediaState.Empty);
                return;
            }

            bool isPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var props = await session.TryGetMediaPropertiesAsync();
            if (Volatile.Read(ref _refreshGen) != gen) return;

            if (!isPlaying && string.IsNullOrWhiteSpace(props.Title))
            {
                Publish(MediaState.Empty);
                return;
            }

            BitmapSource? thumb = null;
            if (props.Thumbnail is not null)
            {
                thumb = await LoadThumbnailAsync(props.Thumbnail);
                if (Volatile.Read(ref _refreshGen) != gen) return;
            }

            string title = string.IsNullOrWhiteSpace(props.Title) ? "Active media" : props.Title.Trim();
            string artist = string.IsNullOrWhiteSpace(props.Artist) ? CleanSourceName(session.SourceAppUserModelId) : props.Artist.Trim();
            string genres = props.Genres is { Count: > 0 } g ? string.Join(", ", g.Take(2)) : string.Empty;
            string repeatMode = playback.AutoRepeatMode switch
            {
                Windows.Media.MediaPlaybackAutoRepeatMode.List => "List",
                Windows.Media.MediaPlaybackAutoRepeatMode.Track => "Track",
                _ => "None"
            };

            Publish(new MediaState
            {
                HasSession = true,
                IsPlaying = isPlaying,
                Title = title,
                Artist = artist,
                AlbumTitle = props.AlbumTitle?.Trim() ?? string.Empty,
                AlbumArtist = props.AlbumArtist?.Trim() ?? string.Empty,
                Subtitle = props.Subtitle?.Trim() ?? string.Empty,
                TrackNumber = props.TrackNumber,
                AlbumTrackCount = props.AlbumTrackCount,
                Genres = genres,
                CanPrevious = playback.Controls.IsPreviousEnabled,
                CanNext = playback.Controls.IsNextEnabled,
                IsShuffleSupported = playback.Controls.IsShuffleEnabled,
                IsShuffleActive = playback.IsShuffleActive ?? false,
                IsRepeatSupported = playback.Controls.IsRepeatEnabled,
                RepeatMode = repeatMode,
                SourceAppName = CleanSourceName(session.SourceAppUserModelId),
                Thumbnail = thumb
            });
        }
        catch
        {
            if (!_disposed && Volatile.Read(ref _refreshGen) == gen)
                Publish(MediaState.Empty);
        }
    }

    private static async Task<BitmapSource?> LoadThumbnailAsync(IRandomAccessStreamReference reference)
    {
        try
        {
            using IRandomAccessStreamWithContentType stream = await reference.OpenReadAsync();
            using Stream netStream = stream.AsStreamForRead();
            using var ms = new MemoryStream();
            await netStream.CopyToAsync(ms);
            ms.Position = 0;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 64;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string CleanSourceName(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid))
        {
            return "Media";
        }

        int bang = aumid.IndexOf('!');
        string raw = bang > 0 ? aumid[(bang + 1)..] : aumid;
        raw = raw.Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Trim();

        if (bang > 0 && raw is "" or "App" or "Application" or "Main" or "AppId")
        {
            string pkg = aumid[..bang];
            int under = pkg.IndexOf('_');
            if (under > 0) pkg = pkg[..under];
            int dot = pkg.LastIndexOf('.');
            if (dot >= 0 && dot + 1 < pkg.Length) pkg = pkg[(dot + 1)..];
            raw = pkg.Trim();
        }

        return string.IsNullOrWhiteSpace(raw) ? "Media" : raw;
    }

    private void Publish(MediaState state)
    {
        CurrentState = state;
        MediaStateChanged?.Invoke(this, state);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        AttachSession(null);

        if (_manager is not null)
        {
            _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            _manager = null;
        }
    }
}
