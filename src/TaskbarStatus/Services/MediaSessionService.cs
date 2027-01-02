
using TaskbarStatus.Models;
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
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private byte[]? _cover;

    // Released by the player's events, so the loop reads right away.
    private readonly SemaphoreSlim _wake = new(0);
    private GlobalSystemMediaTransportControlsSession? _watched;

    public MediaReadings Latest { get; private set; } = new();

    /// <summary>Latest has new content. Raised on a background thread.</summary>
    public event Action? Changed;

    private TimeSpan RefreshTimeSpan = TimeSpan.FromMilliseconds(1000);

    public void UpdateTimeSpan(UserSettings usersetting)
    {
        RefreshTimeSpan = TimeSpan.FromMilliseconds(usersetting.RefreshMs);
    }

    public void Start()
    {
        Task.Run(async () =>
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += Wake;
            bool playerEvent = true; // the first pass reads everything
            while (true)
            {
                MediaReadings readings;
                try
                {
                    Watch(_manager.GetCurrentSession());
                    readings = await ReadSessionAsync(playerEvent);
                }
                catch { readings = new(); }   // the player closed while we were reading it
                if (readings != Latest)
                {
                    Latest = readings;
                    Changed?.Invoke();
                }

                // the next player event, or the interval in case a player does not send any
                playerEvent = await _wake.WaitAsync(RefreshTimeSpan);
                while (_wake.Wait(0)) { } // several events at once need only one read
            }
        });
    }

    // Handles every player event; which one it was does not matter, the loop reads everything again.
    private void Wake(object sender, object args) => _wake.Release();

    private void Watch(GlobalSystemMediaTransportControlsSession? session)
    {
        if (ReferenceEquals(session, _watched)) return;
        if (_watched is not null)
        {
            _watched.MediaPropertiesChanged -= Wake;
            _watched.PlaybackInfoChanged -= Wake;
        }
        _watched = session;
        if (session is null) return;
        session.MediaPropertiesChanged += Wake;
        session.PlaybackInfoChanged += Wake;
    }

    private async Task<MediaReadings> ReadSessionAsync(bool playerEvent)
    {
        var session = _manager?.GetCurrentSession();
        if (session is null) return new();

        //media info
        var song = await session.TryGetMediaPropertiesAsync();
        //play controls
        var playback = session.GetPlaybackInfo();

        bool _isplaying = playback.PlaybackStatus ==
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        
        // show whatever picture SMTC has now, but covers can be several MB: read it only when it may have changed
        if (playerEvent || _cover is null || song.Title != Latest.Title || song.Artist != Latest.Artist)
        {
            var cover = await ReadCoverAsync(song.Thumbnail);
            // keep the same array when nothing changed, so the UI can compare by reference
            if (cover is null || _cover is null || !cover.AsSpan().SequenceEqual(_cover)) _cover = cover;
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