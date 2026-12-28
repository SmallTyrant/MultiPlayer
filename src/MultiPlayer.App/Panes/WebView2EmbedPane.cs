using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MultiPlayer.App.Interop;
using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Models;
using MultiPlayer.Core.Services;

namespace MultiPlayer.App.Panes;

public sealed class WebView2EmbedPane : IMediaPaneViewHost
{
    private readonly DispatcherQueue _dispatcher;
    private readonly IAppLogger _logger;
    private readonly Grid _root;
    private readonly WebView2 _webView;
    private readonly ProgressRing _loadingRing;
    private readonly Border _webBadge;
    private readonly CancellationTokenSource _lifetimeCts = new();

    private bool _webViewReady;
    private bool _disposed;
    private bool _isPlaying = true;
    private AudioMixDirective? _lastDirective;

    public WebView2EmbedPane(DispatcherQueue dispatcher, IAppLogger logger, ILocalizationService localization)
    {
        _dispatcher = dispatcher;
        _logger = logger;

        _webView = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        _loadingRing = new ProgressRing
        {
            IsActive = false,
            Width = 34,
            Height = 34,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        _webBadge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 10, 10),
            Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(200, 224, 124, 36)),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = localization.Get("BadgeWeb"),
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255))
            }
        };

        _root = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _root.Children.Add(_webView);
        _root.Children.Add(_loadingRing);
        _root.Children.Add(_webBadge);
    }

    public FrameworkElement RootElement => _root;
    public Guid PaneId { get; } = Guid.NewGuid();
    public PaneKind Kind => PaneKind.WebView2Embed;
    public PanePlaybackState State { get; private set; } = PanePlaybackState.Idle;
    public MediaSource? Source { get; private set; }
    public string Title { get; private set; } = "YouTube Web";
    public bool IsWebFallback => true;

    public TimeSpan Position => TimeSpan.Zero;
    public TimeSpan Duration => TimeSpan.Zero;
    public bool IsSeekable => false;
    public double PlaybackSpeed { get; private set; } = 1.0;
    public (TimeSpan? A, TimeSpan? B) AbLoop => (null, null);
    public IReadOnlyList<MediaTrackInfo> AudioTracks => [];
    public IReadOnlyList<MediaTrackInfo> SubtitleTracks => [];
    public AudioPaneState AudioState { get; private set; } = new();
    public string? LastErrorMessage { get; private set; }

#pragma warning disable CS0067
    public event EventHandler<PanePlaybackState>? StateChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler<TimeSpan>? DurationChanged;
    public event EventHandler? TracksChanged;
    public event EventHandler<PaneErrorEventArgs>? ErrorOccurred;
    public event EventHandler? EndOfFileReached;
#pragma warning restore CS0067

    public void UpdateLocalAudioFlags(double? volume = null, bool? isMuted = null, bool? isSolo = null, double? pan = null)
    {
        AudioState = new AudioPaneState(
            volume ?? AudioState.VolumePercent,
            isMuted ?? AudioState.IsMuted,
            isSolo ?? AudioState.IsSolo,
            pan ?? AudioState.StereoPan);
    }

    public async Task LoadAsync(MediaSource source, MediaLoadOptions? options = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetimeCts.Token);

        Source = source;
        Title = source.EffectiveTitle;
        SetState(PanePlaybackState.Loading);
        SetLoading(true);

        string targetUrl = source.Location;
        if (YouTubeUrlParser.TryParse(source.Location, out var parsed) && parsed is not null)
        {
            targetUrl = parsed.OfficialEmbedUrl;
        }

        try
        {
            await EnsureWebViewInitializedAsync(linked.Token);
            if (_disposed || linked.IsCancellationRequested) return;

            _dispatcher.TryEnqueue(() =>
            {
                if (_disposed || _webView.CoreWebView2 is null) return;
                _webView.CoreWebView2.Navigate(targetUrl);
            });
        }
        catch (OperationCanceledException)
        {
            // Cancelled cleanly.
        }
        catch (Exception ex)
        {
            LastErrorMessage = ex.Message;
            SetLoading(false);
            SetState(PanePlaybackState.Error);
            _logger.Error("WebView2EmbedPane", "Failed to initialize WebView2 embed", ex);
            ErrorOccurred?.Invoke(this, new PaneErrorEventArgs
            {
                Message = $"WebView2 임베드 오류: {ex.Message}",
                Details = ex.ToString(),
                CanRetry = true,
                CanFallbackToWebView = false
            });
        }
    }

    private async Task EnsureWebViewInitializedAsync(CancellationToken ct)
    {
        if (_webViewReady) return;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));

        _dispatcher.TryEnqueue(async () =>
        {
            try
            {
                var env = await WebView2ProfileHelper.GetSharedEnvironmentAsync();
                await _webView.EnsureCoreWebView2Async(env);
                if (_disposed || _webView.CoreWebView2 is null)
                {
                    tcs.TrySetCanceled();
                    return;
                }

                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.NavigationCompleted += (sender, args) =>
                {
                    SetLoading(false);
                    if (args.IsSuccess)
                    {
                        _isPlaying = true;
                        SetState(PanePlaybackState.Playing);
                        if (_lastDirective is not null)
                            _ = ApplyAudioDirectiveAsync(_lastDirective);
                    }
                    else
                    {
                        LastErrorMessage = $"Navigation error: {args.WebErrorStatus}";
                        SetState(PanePlaybackState.Error);
                    }
                };
                _webView.CoreWebView2.DocumentTitleChanged += (_, _) =>
                {
                    string docTitle = _webView.CoreWebView2?.DocumentTitle ?? "";
                    if (!string.IsNullOrWhiteSpace(docTitle))
                        Title = docTitle.Replace(" - YouTube", "", StringComparison.OrdinalIgnoreCase);
                };

                _webViewReady = true;
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        await tcs.Task;
    }

    public Task PlayAsync(CancellationToken ct = default)
    {
        _isPlaying = true;
        SetState(PanePlaybackState.Playing);
        return ExecuteYouTubeCommandAsync("playVideo");
    }

    public Task PauseAsync(CancellationToken ct = default)
    {
        _isPlaying = false;
        SetState(PanePlaybackState.Paused);
        return ExecuteYouTubeCommandAsync("pauseVideo");
    }

    public Task TogglePlayPauseAsync(CancellationToken ct = default) =>
        _isPlaying ? PauseAsync(ct) : PlayAsync(ct);

    public Task StopAsync(CancellationToken ct = default)
    {
        _isPlaying = false;
        SetState(PanePlaybackState.Idle);
        return ExecuteYouTubeCommandAsync("stopVideo");
    }

    public Task SeekAsync(TimeSpan target, SeekMode mode = SeekMode.Absolute, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task StepFrameAsync(int deltaFrames, CancellationToken ct = default) => Task.CompletedTask;

    public Task SetSpeedAsync(double speed, CancellationToken ct = default)
    {
        PlaybackSpeed = Math.Clamp(speed, 0.25, 2.0);
        return ExecuteScriptSafeAsync($"document.querySelector('video') && (document.querySelector('video').playbackRate = {PlaybackSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture)});");
    }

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
        _lastDirective = directive;
        AudioState = AudioState with
        {
            VolumePercent = directive.VolumePercent,
            StereoPan = directive.StereoPan
        };

        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed || _webView.CoreWebView2 is null) return;
            _webView.CoreWebView2.IsMuted = directive.EffectiveMute;
        });

        double normalized = Math.Clamp(directive.EffectiveVolumePercent / 100.0, 0.0, 1.0);
        return ExecuteScriptSafeAsync(
            $"var v = document.querySelector('video'); if (v) {{ v.muted = {(directive.EffectiveMute ? "true" : "false")}; v.volume = {normalized.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}; }}");
    }

    public Task<PlaybackStatsSnapshot> GetStatsAsync(CancellationToken ct = default) =>
        Task.FromResult(new PlaybackStatsSnapshot(
            VideoCodec: "WebView2 Embed",
            AudioCodec: "Chromium Audio",
            VideoWidth: 0,
            VideoHeight: 0,
            VideoFps: 0,
            DisplayFps: 0,
            VideoBitrateBps: 0,
            AudioBitrateBps: 0,
            DroppedFrames: 0,
            HwDecodeActive: "WebView2 GPU",
            AudioOutputDriver: "WASAPI Shared (WebView2)",
            IsAudioExclusive: false,
            CacheDurationSeconds: 0));

    private Task ExecuteYouTubeCommandAsync(string func)
    {
        string js = func == "playVideo"
            ? "var v = document.querySelector('video'); if (v) v.play();"
            : "var v = document.querySelector('video'); if (v) v.pause();";
        return ExecuteScriptSafeAsync(js);
    }

    private Task ExecuteScriptSafeAsync(string js)
    {
        if (_disposed || !_webViewReady) return Task.CompletedTask;

        _dispatcher.TryEnqueue(async () =>
        {
            try
            {
                if (!_disposed && _webView.CoreWebView2 is not null)
                {
                    await _webView.CoreWebView2.ExecuteScriptAsync(js);
                }
            }
            catch
            {
                // Best-effort JS bridge for official embed.
            }
        });

        return Task.CompletedTask;
    }

    private void SetLoading(bool show)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed) return;
            _loadingRing.IsActive = show;
            _loadingRing.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    private void SetState(PanePlaybackState next)
    {
        if (State == next) return;
        State = next;
        StateChanged?.Invoke(this, next);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        State = PanePlaybackState.Disposed;
        _lifetimeCts.Cancel();
        _lifetimeCts.Dispose();

        _dispatcher.TryEnqueue(() =>
        {
            try { _webView.Close(); } catch { }
        });
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
