using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MultiPlayer.App.Interop;
using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Models;
using MultiPlayer.Engine.Mpv;

namespace MultiPlayer.App.Panes;

public class LocalMpvPane : IMediaPaneViewHost
{
    private readonly DispatcherQueue _dispatcher;
    private readonly IAppLogger _logger;
    private readonly ILocalizationService _localization;
    private readonly Grid _root;
    private readonly SwapChainPanel _swapChainPanel;
    private readonly Border _overlayBorder;
    private readonly ProgressRing _loadingRing;
    private readonly StackPanel _errorPanel;
    private readonly TextBlock _errorText;
    private readonly Button _retryButton;
    private readonly Button _fallbackWebButton;

    protected MpvEngine Engine { get; }
    private bool _disposed;
    private nint _boundSwapChain;
    private IReadOnlyList<MediaTrackInfo> _audioTracks = [];
    private IReadOnlyList<MediaTrackInfo> _subtitleTracks = [];
    private (TimeSpan? A, TimeSpan? B) _abLoop;
    private MediaLoadOptions? _lastLoadOptions;

    public LocalMpvPane(
        DispatcherQueue dispatcher,
        IAppLogger logger,
        ILocalizationService localization,
        AudioOutputMode initialAudioMode = AudioOutputMode.WasapiShared)
    {
        _dispatcher = dispatcher;
        _logger = logger;
        _localization = localization;

        _swapChainPanel = new SwapChainPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _swapChainPanel.SizeChanged += OnPanelMetricsChanged;
        _swapChainPanel.CompositionScaleChanged += OnPanelCompositionScaleChanged;

        _loadingRing = new ProgressRing
        {
            IsActive = false,
            Width = 36,
            Height = 36,
            Visibility = Visibility.Collapsed
        };

        _errorText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 360,
            TextAlignment = TextAlignment.Center,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(240, 245, 220, 220))
        };

        _retryButton = new Button
        {
            Content = localization.Get("Retry"),
            CornerRadius = new CornerRadius(14)
        };
        _retryButton.Click += async (_, _) =>
        {
            if (Source is not null)
            {
                await LoadAsync(Source, _lastLoadOptions);
            }
        };

        _fallbackWebButton = new Button
        {
            Content = localization.Get("FallbackToWeb"),
            CornerRadius = new CornerRadius(14),
            Visibility = Visibility.Collapsed
        };
        _fallbackWebButton.Click += (_, _) => FallbackToWebRequested?.Invoke(this, EventArgs.Empty);

        var errBtnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 8
        };
        errBtnRow.Children.Add(_retryButton);
        errBtnRow.Children.Add(_fallbackWebButton);

        _errorPanel = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        _errorPanel.Children.Add(_errorText);
        _errorPanel.Children.Add(errBtnRow);

        var overlayContent = new Grid();
        overlayContent.Children.Add(_loadingRing);
        overlayContent.Children.Add(_errorPanel);

        _overlayBorder = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(160, 10, 12, 16)),
            Visibility = Visibility.Collapsed,
            Child = overlayContent
        };

        _root = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _root.Children.Add(_swapChainPanel);
        _root.Children.Add(_overlayBorder);

        Engine = new MpvEngine(logger);
        Engine.SwapChainChanged += OnSwapChainChanged;
        Engine.PauseChanged += OnPauseChanged;
        Engine.BufferingChanged += OnBufferingChanged;
        Engine.PositionChanged += OnPositionChanged;
        Engine.DurationChanged += OnDurationChanged;
        Engine.MediaTitleChanged += OnMediaTitleChanged;
        Engine.FileLoaded += OnFileLoaded;
        Engine.TracksChanged += OnTracksChanged;
        Engine.EndFile += OnEndFile;

        Engine.Initialize(1280, 720, initialAudioMode);
    }

    public event EventHandler? FallbackToWebRequested;

    public FrameworkElement RootElement => _root;
    public Guid PaneId { get; } = Guid.NewGuid();
    public virtual PaneKind Kind => PaneKind.LocalMpv;
    public PanePlaybackState State { get; protected set; } = PanePlaybackState.Idle;
    public MediaSource? Source { get; protected set; }
    public string Title { get; protected set; } = string.Empty;
    public virtual bool IsWebFallback => false;

    public TimeSpan Position => Engine.Position;
    public TimeSpan Duration => Engine.Duration;
    public bool IsSeekable => Engine.IsSeekable;
    public double PlaybackSpeed => Engine.PlaybackSpeed;
    public (TimeSpan? A, TimeSpan? B) AbLoop => _abLoop;
    public IReadOnlyList<MediaTrackInfo> AudioTracks => _audioTracks;
    public IReadOnlyList<MediaTrackInfo> SubtitleTracks => _subtitleTracks;
    public AudioPaneState AudioState { get; protected set; } = new();
    public string? LastErrorMessage { get; protected set; }

    public event EventHandler<PanePlaybackState>? StateChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler<TimeSpan>? DurationChanged;
    public event EventHandler? TracksChanged;
    public event EventHandler<PaneErrorEventArgs>? ErrorOccurred;
    public event EventHandler? EndOfFileReached;

    public virtual Task LoadAsync(MediaSource source, MediaLoadOptions? options = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();

        Source = source;
        _lastLoadOptions = options;
        Title = source.EffectiveTitle;
        LastErrorMessage = null;
        SetState(PanePlaybackState.Loading);
        ShowLoadingOverlay(true);

        if (options?.Quality is not null)
        {
            Engine.ApplyVideoQuality(options.Quality);
        }

        try
        {
            Engine.LoadFile(source.Location, null, options?.StartPosition, options?.AutoPlay ?? true);
        }
        catch (Exception ex)
        {
            HandlePaneError(ex.Message, ex.ToString(), canFallbackToWeb: false);
        }

        return Task.CompletedTask;
    }

    public virtual Task PlayAsync(CancellationToken ct = default)
    {
        if (!_disposed) Engine.SetPaused(false);
        return Task.CompletedTask;
    }

    public virtual Task PauseAsync(CancellationToken ct = default)
    {
        if (!_disposed) Engine.SetPaused(true);
        return Task.CompletedTask;
    }

    public virtual Task TogglePlayPauseAsync(CancellationToken ct = default)
    {
        if (!_disposed) Engine.SetPaused(!Engine.IsPaused);
        return Task.CompletedTask;
    }

    public virtual Task StopAsync(CancellationToken ct = default)
    {
        if (!_disposed)
        {
            Engine.Stop();
            SetState(PanePlaybackState.Idle);
        }

        return Task.CompletedTask;
    }

    public virtual Task SeekAsync(TimeSpan target, SeekMode mode = SeekMode.Absolute, CancellationToken ct = default)
    {
        if (!_disposed) Engine.Seek(target, mode);
        return Task.CompletedTask;
    }

    public virtual Task StepFrameAsync(int deltaFrames, CancellationToken ct = default)
    {
        if (!_disposed) Engine.StepFrame(deltaFrames);
        return Task.CompletedTask;
    }

    public virtual Task SetSpeedAsync(double speed, CancellationToken ct = default)
    {
        if (!_disposed) Engine.SetSpeed(speed);
        return Task.CompletedTask;
    }

    public virtual Task SetAbLoopAsync(TimeSpan? pointA, TimeSpan? pointB, CancellationToken ct = default)
    {
        _abLoop = (pointA, pointB);
        if (!_disposed) Engine.SetAbLoop(pointA, pointB);
        return Task.CompletedTask;
    }

    public virtual Task SetVideoTransformAsync(VideoTransformOptions options, CancellationToken ct = default)
    {
        if (!_disposed) Engine.ApplyVideoTransform(options);
        return Task.CompletedTask;
    }

    public virtual Task SetVideoQualityAsync(VideoQualityOptions options, CancellationToken ct = default)
    {
        if (!_disposed) Engine.ApplyVideoQuality(options);
        return Task.CompletedTask;
    }

    public virtual Task CaptureScreenshotAsync(string outputPngPath, CancellationToken ct = default)
    {
        if (!_disposed) Engine.CaptureScreenshot(outputPngPath);
        return Task.CompletedTask;
    }

    public virtual Task SelectAudioTrackAsync(int? trackId, CancellationToken ct = default)
    {
        if (!_disposed) Engine.SelectAudioTrack(trackId);
        return Task.CompletedTask;
    }

    public virtual Task SelectSubtitleTrackAsync(int? trackId, CancellationToken ct = default)
    {
        if (!_disposed) Engine.SelectSubtitleTrack(trackId);
        return Task.CompletedTask;
    }

    public virtual Task AddExternalSubtitleAsync(string filePath, CancellationToken ct = default)
    {
        if (!_disposed) Engine.AddExternalSubtitle(filePath);
        return Task.CompletedTask;
    }

    public virtual Task SetSubtitleStyleAsync(SubtitleStyleOptions style, CancellationToken ct = default)
    {
        if (!_disposed) Engine.ApplySubtitleStyle(style);
        return Task.CompletedTask;
    }

    public virtual Task SetSubtitleDelayAsync(TimeSpan delay, CancellationToken ct = default)
    {
        if (!_disposed) Engine.SetSubtitleDelay(delay);
        return Task.CompletedTask;
    }

    public virtual Task SetAudioDelayAsync(TimeSpan delay, CancellationToken ct = default)
    {
        if (!_disposed) Engine.SetAudioDelay(delay);
        return Task.CompletedTask;
    }

    public virtual Task ApplyAudioDirectiveAsync(AudioMixDirective directive, CancellationToken ct = default)
    {
        AudioState = AudioState with
        {
            VolumePercent = directive.VolumePercent,
            StereoPan = directive.StereoPan
        };

        if (!_disposed)
        {
            Engine.ApplyAudioDirective(directive);
        }

        return Task.CompletedTask;
    }

    public void UpdateLocalAudioFlags(double? volume = null, bool? isMuted = null, bool? isSolo = null, double? pan = null)
    {
        AudioState = new AudioPaneState(
            volume ?? AudioState.VolumePercent,
            isMuted ?? AudioState.IsMuted,
            isSolo ?? AudioState.IsSolo,
            pan ?? AudioState.StereoPan);
    }

    public virtual Task<PlaybackStatsSnapshot> GetStatsAsync(CancellationToken ct = default) =>
        Task.FromResult(_disposed ? PlaybackStatsSnapshot.Empty : Engine.GetStats());

    protected void SetState(PanePlaybackState next)
    {
        if (State == next) return;
        State = next;
        StateChanged?.Invoke(this, next);
    }

    protected void ShowLoadingOverlay(bool show)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed) return;
            _errorPanel.Visibility = Visibility.Collapsed;
            _loadingRing.IsActive = show;
            _loadingRing.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _overlayBorder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    protected void HandlePaneError(string message, string? details, bool canFallbackToWeb)
    {
        LastErrorMessage = message;
        SetState(PanePlaybackState.Error);

        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed) return;
            _loadingRing.IsActive = false;
            _loadingRing.Visibility = Visibility.Collapsed;
            _errorText.Text = message;
            _fallbackWebButton.Visibility = canFallbackToWeb ? Visibility.Visible : Visibility.Collapsed;
            _errorPanel.Visibility = Visibility.Visible;
            _overlayBorder.Visibility = Visibility.Visible;
        });

        ErrorOccurred?.Invoke(this, new PaneErrorEventArgs
        {
            Message = message,
            Details = details,
            CanRetry = true,
            CanFallbackToWebView = canFallbackToWeb
        });
    }

    private void OnSwapChainChanged(object? sender, nint swapChainPtr)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed || swapChainPtr == nint.Zero) return;
            try
            {
                _boundSwapChain = swapChainPtr;
                SwapChainPanelInterop.SetSwapChain(_swapChainPanel, swapChainPtr);
                UpdateCompositionScaleAndSize();
            }
            catch (Exception ex)
            {
                _logger.Error("LocalMpvPane", "Failed to bind DXGI swapchain to SwapChainPanel", ex);
            }
        });
    }

    private void OnPanelMetricsChanged(object sender, SizeChangedEventArgs e) => UpdateCompositionScaleAndSize();
    private void OnPanelCompositionScaleChanged(SwapChainPanel sender, object args) => UpdateCompositionScaleAndSize();

    private void UpdateCompositionScaleAndSize()
    {
        if (_disposed) return;
        double w = _swapChainPanel.ActualWidth;
        double h = _swapChainPanel.ActualHeight;
        if (w < 2 || h < 2) return;

        float sx = _swapChainPanel.CompositionScaleX > 0 ? _swapChainPanel.CompositionScaleX : 1f;
        float sy = _swapChainPanel.CompositionScaleY > 0 ? _swapChainPanel.CompositionScaleY : 1f;

        int pixelW = Math.Max(2, (int)Math.Round(w * sx));
        int pixelH = Math.Max(2, (int)Math.Round(h * sy));

        Engine.ResizeComposition(pixelW, pixelH);
        if (_boundSwapChain != nint.Zero)
        {
            SwapChainPanelInterop.SetInverseCompositionScale(_boundSwapChain, sx, sy);
        }
    }

    private void OnPauseChanged(object? sender, bool paused)
    {
        if (State == PanePlaybackState.Error) return;
        SetState(paused ? PanePlaybackState.Paused : PanePlaybackState.Playing);
    }

    private void OnBufferingChanged(object? sender, bool buffering)
    {
        if (State == PanePlaybackState.Error) return;
        if (buffering)
        {
            SetState(PanePlaybackState.Buffering);
            ShowLoadingOverlay(true);
        }
        else
        {
            ShowLoadingOverlay(false);
            SetState(Engine.IsPaused ? PanePlaybackState.Paused : PanePlaybackState.Playing);
        }
    }

    private void OnPositionChanged(object? sender, TimeSpan pos) => PositionChanged?.Invoke(this, pos);
    private void OnDurationChanged(object? sender, TimeSpan dur) => DurationChanged?.Invoke(this, dur);

    private void OnMediaTitleChanged(object? sender, string title)
    {
        // Keep the clean YouTube title from yt-dlp instead of raw HLS manifest/CDN names like "index.m3u8" or "videoplayback".
        if (Kind == PaneKind.YtDlpMpv &&
            !string.IsNullOrWhiteSpace(Title) &&
            (title.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
             title.StartsWith("videoplayback", StringComparison.OrdinalIgnoreCase) ||
             title.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             title.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        Title = title;
    }

    private void OnFileLoaded(object? sender, EventArgs e)
    {
        ShowLoadingOverlay(false);
        SetState(Engine.IsPaused ? PanePlaybackState.Paused : PanePlaybackState.Playing);
        if (Engine.CurrentSwapChain != nint.Zero && _boundSwapChain != Engine.CurrentSwapChain)
        {
            OnSwapChainChanged(this, Engine.CurrentSwapChain);
        }
    }

    private void OnTracksChanged(object? sender, EventArgs e)
    {
        var (audio, sub) = Engine.GetTrackList();
        _audioTracks = audio;
        _subtitleTracks = sub;
        TracksChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnEndFile(object? sender, (MpvEndFileReason Reason, string? ErrorMessage) info)
    {
        if (info.Reason == MpvEndFileReason.Error)
        {
            HandlePaneError(info.ErrorMessage ?? "Playback error", info.ErrorMessage, canFallbackToWeb: Kind == PaneKind.YtDlpMpv);
        }
        else if (info.Reason == MpvEndFileReason.Eof)
        {
            EndOfFileReached?.Invoke(this, EventArgs.Empty);
        }
    }

    public virtual void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        State = PanePlaybackState.Disposed;

        if (_dispatcher.HasThreadAccess)
        {
            _swapChainPanel.SizeChanged -= OnPanelMetricsChanged;
            _swapChainPanel.CompositionScaleChanged -= OnPanelCompositionScaleChanged;
            try { SwapChainPanelInterop.SetSwapChain(_swapChainPanel, nint.Zero); } catch { }
        }
        else
        {
            _dispatcher.TryEnqueue(() =>
            {
                try
                {
                    _swapChainPanel.SizeChanged -= OnPanelMetricsChanged;
                    _swapChainPanel.CompositionScaleChanged -= OnPanelCompositionScaleChanged;
                    SwapChainPanelInterop.SetSwapChain(_swapChainPanel, nint.Zero);
                }
                catch { }
            });
        }

        Engine.SwapChainChanged -= OnSwapChainChanged;
        Engine.PauseChanged -= OnPauseChanged;
        Engine.BufferingChanged -= OnBufferingChanged;
        Engine.PositionChanged -= OnPositionChanged;
        Engine.DurationChanged -= OnDurationChanged;
        Engine.MediaTitleChanged -= OnMediaTitleChanged;
        Engine.FileLoaded -= OnFileLoaded;
        Engine.TracksChanged -= OnTracksChanged;
        Engine.EndFile -= OnEndFile;

        Engine.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        State = PanePlaybackState.Disposed;

        _swapChainPanel.SizeChanged -= OnPanelMetricsChanged;
        _swapChainPanel.CompositionScaleChanged -= OnPanelCompositionScaleChanged;

        Engine.SwapChainChanged -= OnSwapChainChanged;
        Engine.PauseChanged -= OnPauseChanged;
        Engine.BufferingChanged -= OnBufferingChanged;
        Engine.PositionChanged -= OnPositionChanged;
        Engine.DurationChanged -= OnDurationChanged;
        Engine.MediaTitleChanged -= OnMediaTitleChanged;
        Engine.FileLoaded -= OnFileLoaded;
        Engine.TracksChanged -= OnTracksChanged;
        Engine.EndFile -= OnEndFile;

        if (_dispatcher.HasThreadAccess)
        {
            try { SwapChainPanelInterop.SetSwapChain(_swapChainPanel, nint.Zero); } catch { }
        }
        else
        {
            _dispatcher.TryEnqueue(() =>
            {
                try { SwapChainPanelInterop.SetSwapChain(_swapChainPanel, nint.Zero); } catch { }
            });
        }

        await Task.Run(() => Engine.Dispose()).ConfigureAwait(false);
    }
}
