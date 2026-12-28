using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Models;

namespace MultiPlayer.App.Panes;

public sealed class EmptySlotPane : IMediaPaneViewHost
{
    private readonly Grid _root;
    private readonly TextBlock _hintText;

    public EmptySlotPane(
        ILocalizationService localization,
        Action? onOpenHolodex = null,
        Action? onOpenYouTube = null,
        Action? onOpenLocal = null)
    {
        _root = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 13, 15, 20)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 10,
            Padding = new Thickness(8)
        };

        var icon = new FontIcon
        {
            Glyph = "\uE714",
            FontSize = 30,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(135, 200, 210, 230)),
            HorizontalAlignment = HorizontalAlignment.Center
        };

        _hintText = new TextBlock
        {
            Text = localization.Get("EmptySlotTitle"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(170, 220, 226, 238)),
            HorizontalAlignment = HorizontalAlignment.Center
        };

        // 3 compact buttons: 홀로덱스 / 유튜브 링크 / 로컬 (fits cleanly even inside 3x3 cells)
        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 6
        };

        var holodexBtn = new Button
        {
            Content = "방송목록",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 5, 12, 5),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(190, 40, 128, 210)),
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255))
        };
        holodexBtn.Click += (_, _) =>
        {
            onOpenHolodex?.Invoke();
            HolodexRequested?.Invoke(this, EventArgs.Empty);
        };

        var ytBtn = new Button
        {
            Content = "유튜브 링크",
            FontSize = 12,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(11, 5, 11, 5)
        };
        ytBtn.Click += (_, _) =>
        {
            onOpenYouTube?.Invoke();
            YouTubeRequested?.Invoke(this, EventArgs.Empty);
        };

        var localBtn = new Button
        {
            Content = "로컬",
            FontSize = 12,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(11, 5, 11, 5)
        };
        localBtn.Click += (_, _) =>
        {
            onOpenLocal?.Invoke();
            LocalFileRequested?.Invoke(this, EventArgs.Empty);
        };

        btnPanel.Children.Add(holodexBtn);
        btnPanel.Children.Add(ytBtn);
        btnPanel.Children.Add(localBtn);

        stack.Children.Add(icon);
        stack.Children.Add(_hintText);
        stack.Children.Add(btnPanel);
        _root.Children.Add(stack);
    }

    public event EventHandler? HolodexRequested;
    public event EventHandler? YouTubeRequested;
    public event EventHandler? LocalFileRequested;

    public FrameworkElement RootElement => _root;
    public Guid PaneId { get; } = Guid.NewGuid();
    public PaneKind Kind => PaneKind.EmptySlot;
    public PanePlaybackState State { get; private set; } = PanePlaybackState.Idle;
    public MediaSource? Source => null;
    public string Title => _hintText.Text;
    public bool IsWebFallback => false;
    public TimeSpan Position => TimeSpan.Zero;
    public TimeSpan Duration => TimeSpan.Zero;
    public bool IsSeekable => false;
    public double PlaybackSpeed => 1.0;
    public (TimeSpan? A, TimeSpan? B) AbLoop => (null, null);
    public IReadOnlyList<MediaTrackInfo> AudioTracks => [];
    public IReadOnlyList<MediaTrackInfo> SubtitleTracks => [];
    public AudioPaneState AudioState { get; private set; } = new();
    public string? LastErrorMessage => null;

#pragma warning disable CS0067
    public event EventHandler<PanePlaybackState>? StateChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler<TimeSpan>? DurationChanged;
    public event EventHandler? TracksChanged;
    public event EventHandler<PaneErrorEventArgs>? ErrorOccurred;
    public event EventHandler? EndOfFileReached;
#pragma warning restore CS0067

    public Task LoadAsync(MediaSource source, MediaLoadOptions? options = null, CancellationToken ct = default) => Task.CompletedTask;
    public Task PlayAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task TogglePlayPauseAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task SeekAsync(TimeSpan target, SeekMode mode = SeekMode.Absolute, CancellationToken ct = default) => Task.CompletedTask;
    public Task StepFrameAsync(int deltaFrames, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetSpeedAsync(double speed, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetAbLoopAsync(TimeSpan? pointA, TimeSpan? pointB, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetVideoTransformAsync(VideoTransformOptions options, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetVideoQualityAsync(VideoQualityOptions options, CancellationToken ct = default) => Task.CompletedTask;
    public Task CaptureScreenshotAsync(string outputPngPath, CancellationToken ct = default) => Task.CompletedTask;
    public Task SelectAudioTrackAsync(int? trackId, CancellationToken ct = default) => Task.CompletedTask;
    public Task SelectSubtitleTrackAsync(int? trackId, CancellationToken ct = default) => Task.CompletedTask;
    public Task AddExternalSubtitleAsync(string filePath, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetSubtitleStyleAsync(SubtitleStyleOptions style, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetSubtitleDelayAsync(TimeSpan delay, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetAudioDelayAsync(TimeSpan delay, CancellationToken ct = default) => Task.CompletedTask;

    public Task ApplyAudioDirectiveAsync(AudioMixDirective directive, CancellationToken ct = default)
    {
        AudioState = AudioState with { VolumePercent = directive.VolumePercent };
        return Task.CompletedTask;
    }

    public Task<PlaybackStatsSnapshot> GetStatsAsync(CancellationToken ct = default) =>
        Task.FromResult(PlaybackStatsSnapshot.Empty);

    public void Dispose() => State = PanePlaybackState.Disposed;
    public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}
