
using Windows.Media.Control;

namespace TaskbarStatus.Services;

/// <summary>One snapshot of what is playing. Title == null means no media.</summary>
public sealed record MediaReadings
{
    public string? Title, Artist, AppId;
    public bool IsPlaying, CanPrevious, CanPlayPause, CanNext;
}

public sealed class MediaSessionService
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;

    public MediaReadings Latest { get; private set; } = new();

    public void Start(TimeSpan interval)
    {
        Task.Run(async () =>
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            while (true)
            {
                try { Latest = await ReadSessionAsync(); }
                catch { Latest = new(); }   // the player closed while we were reading it
                await Task.Delay(interval);
            }
        });
    }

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
        
        return new MediaReadings
        {
            Title = song.Title,
            Artist = song.Artist,
            
            AppId = session.SourceAppUserModelId,
            
            IsPlaying = _isplaying,
            CanPrevious = playback.Controls.IsPreviousEnabled,
            CanPlayPause = playback.Controls.IsPlayPauseToggleEnabled,
            CanNext = playback.Controls.IsNextEnabled,
        };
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