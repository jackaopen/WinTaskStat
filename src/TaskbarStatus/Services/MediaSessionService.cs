
using System.Threading.Channels;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace TaskbarStatus.Services;

/// <summary>One snapshot of what is playing. Title == null means no media.</summary>
public sealed record MediaReadings
{
    public string? Title, Artist, AppId;
    public bool IsPlaying, CanPrevious, CanPlayPause, CanNext;
    /// <summary>Encoded image bytes of the album art; null when the player provides none.</summary>
    public byte[]? Cover;
}

public sealed class MediaSessionService
{
    // Players often publish the new title before the new art, so keep re-reading for a while after a track change.
    private const int CoverReadWindowMs = 3000;

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private (string?, string?, string?) _coverTrack;
    private long _coverReadUntil;
    private byte[]? _cover;

    // Set by the player's events to read right away; holds at most one pending wake-up.
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private GlobalSystemMediaTransportControlsSession? _watched;

    public MediaReadings Latest { get; private set; } = new();

    /// <summary>Latest has new content. Raised on a background thread.</summary>
    public event Action? Changed;

    public void Start(TimeSpan interval)
    {
        Task.Run(async () =>
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => Wake();
            while (true)
            {
                MediaReadings readings;
                try
                {
                    Watch(_manager.GetCurrentSession());
                    readings = await ReadSessionAsync();
                }
                catch { readings = new(); }   // the player closed while we were reading it
                if (readings != Latest)
                {
                    Latest = readings;
                    Changed?.Invoke();
                }

                // the next player event, or the interval in case a player does not send any
                using var timeout = new CancellationTokenSource(interval);
                try { await _wake.Reader.ReadAsync(timeout.Token); }
                catch (OperationCanceledException) { }
            }
        });
    }

    private void Wake() => _wake.Writer.TryWrite(true);

    private void Watch(GlobalSystemMediaTransportControlsSession? session)
    {
        if (ReferenceEquals(session, _watched)) return;
        if (_watched is not null)
        {
            _watched.MediaPropertiesChanged -= OnMediaChanged;
            _watched.PlaybackInfoChanged -= OnPlaybackChanged;
        }
        _watched = session;
        if (session is null) return;
        session.MediaPropertiesChanged += OnMediaChanged;
        session.PlaybackInfoChanged += OnPlaybackChanged;
    }

    private void OnMediaChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => Wake();

    private void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => Wake();

    private async Task<MediaReadings> ReadSessionAsync()
    {
        var session = _manager?.GetCurrentSession();
        if (session is null) return new();

        //media info
        var song = await session.TryGetMediaPropertiesAsync();
        //play controls
        var playback = session.GetPlaybackInfo();

        bool _isplaying = playback.PlaybackStatus ==
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        
        var track = (session.SourceAppUserModelId, song.Title, song.Artist);
        if (track != _coverTrack)
        {
            _coverTrack = track;
            _coverReadUntil = Environment.TickCount64 + CoverReadWindowMs;
            _cover = null;
        }
        if (Environment.TickCount64 < _coverReadUntil)
        {
            var cover = await ReadCoverAsync(song.Thumbnail);
            // keep the same array when nothing changed, so the UI can compare by reference
            if (cover is not null && (_cover is null || !cover.AsSpan().SequenceEqual(_cover))) _cover = cover;
        }

        return new MediaReadings
        {
            Title = song.Title,
            Artist = song.Artist,
            
            AppId = session.SourceAppUserModelId,
            
            Cover = _cover,
            IsPlaying = _isplaying,
            CanPrevious = playback.Controls.IsPreviousEnabled,
            CanPlayPause = playback.Controls.IsPlayPauseToggleEnabled,
            CanNext = playback.Controls.IsNextEnabled,
        };
    }

    private static async Task<byte[]?> ReadCoverAsync(IRandomAccessStreamReference? thumbnail)
    {
        if (thumbnail is null) return null;
        try
        {
            using var stream = await thumbnail.OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.AsStreamForRead().CopyToAsync(buffer);
            return buffer.Length > 0 ? buffer.ToArray() : null;
        }
        catch { return null; } // art is optional; the title must still show
    }

    public async Task PreviousAsync()  
    { 
        var session = _manager?.GetCurrentSession();
        if (session is not null) await session.TrySkipPreviousAsync(); 
    }

    public async Task PlayPauseAsync() 
    { 
        var session = _manager?.GetCurrentSession();
        if (session is not null) await session.TryTogglePlayPauseAsync(); 
    }

    public async Task NextAsync()
    { 
        var session = _manager?.GetCurrentSession();
        if (session is not null) await session.TrySkipNextAsync(); 
    }
}