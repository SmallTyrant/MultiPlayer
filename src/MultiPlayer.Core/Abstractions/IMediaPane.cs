using MultiPlayer.Core.Models;

namespace MultiPlayer.Core.Abstractions;

public enum PaneKind
{
    EmptySlot,
    LocalMpv,
    YtDlpMpv,
    WebView2Embed
}

public enum PanePlaybackState
{
    Idle,
    Loading,
    Playing,
    Paused,
    Buffering,
    Error,
    Disposed
}

public sealed class PaneErrorEventArgs : EventArgs
{
    public required string Message { get; init; }
    public string? Details { get; init; }
    public bool CanRetry { get; init; } = true;
    public bool CanFallbackToWebView { get; init; }
}

public interface IMediaPane : IDisposable, IAsyncDisposable
{
    Guid PaneId { get; }
    PaneKind Kind { get; }
    PanePlaybackState State { get; }
    MediaSource? Source { get; }
    string Title { get; }
    bool IsWebFallback { get; }

    TimeSpan Position { get; }
    TimeSpan Duration { get; }
    bool IsSeekable { get; }
    double PlaybackSpeed { get; }
    (TimeSpan? A, TimeSpan? B) AbLoop { get; }
    IReadOnlyList<MediaTrackInfo> AudioTracks { get; }
    IReadOnlyList<MediaTrackInfo> SubtitleTracks { get; }
    int? SecondarySubtitleTrackId => null;
    AudioPaneState AudioState { get; }
    string? LastErrorMessage { get; }

    Task LoadAsync(MediaSource source, MediaLoadOptions? options = null, CancellationToken ct = default);
    Task PlayAsync(CancellationToken ct = default);
    Task PauseAsync(CancellationToken ct = default);
    Task TogglePlayPauseAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task SeekAsync(TimeSpan target, SeekMode mode = SeekMode.Absolute, CancellationToken ct = default);
    Task StepFrameAsync(int deltaFrames, CancellationToken ct = default);

    Task SetSpeedAsync(double speed, CancellationToken ct = default);
    Task SetAbLoopAsync(TimeSpan? pointA, TimeSpan? pointB, CancellationToken ct = default);
    Task SetVideoTransformAsync(VideoTransformOptions options, CancellationToken ct = default);
    Task SetVideoQualityAsync(VideoQualityOptions options, CancellationToken ct = default);
    Task CaptureScreenshotAsync(string outputPngPath, CancellationToken ct = default);

    Task SelectAudioTrackAsync(int? trackId, CancellationToken ct = default);
    Task SelectSubtitleTrackAsync(int? trackId, CancellationToken ct = default);
    Task SelectSecondarySubtitleTrackAsync(int? trackId, CancellationToken ct = default) => Task.CompletedTask;
    Task AddExternalSubtitleAsync(string filePath, CancellationToken ct = default);
    Task SetSubtitleStyleAsync(SubtitleStyleOptions style, CancellationToken ct = default);
    Task SetSubtitleDelayAsync(TimeSpan delay, CancellationToken ct = default);
    Task SetAudioDelayAsync(TimeSpan delay, CancellationToken ct = default);
    Task ApplyAudioDirectiveAsync(AudioMixDirective directive, CancellationToken ct = default);

    Task<PlaybackStatsSnapshot> GetStatsAsync(CancellationToken ct = default);

    event EventHandler<PanePlaybackState>? StateChanged;
    event EventHandler<TimeSpan>? PositionChanged;
    event EventHandler<TimeSpan>? DurationChanged;
    event EventHandler? TracksChanged;
    event EventHandler<PaneErrorEventArgs>? ErrorOccurred;
    event EventHandler? EndOfFileReached;
}
