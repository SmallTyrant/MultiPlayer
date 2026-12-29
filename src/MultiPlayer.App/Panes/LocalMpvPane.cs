using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MultiPlayer.App.Interop;
using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Models;
using MultiPlayer.Core.Services;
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
    private volatile IReadOnlyList<MediaTrackInfo> _audioTracks = [];
    private volatile IReadOnlyList<MediaTrackInfo> _subtitleTracks = [];
    private int? _secondarySubtitleTrackId;
    private (TimeSpan? A, TimeSpan? B) _abLoop;
    private MediaLoadOptions? _lastLoadOptions;
    private SubtitleStyleOptions _activeSubtitleStyle = SubtitleStyleOptions.Default;
    private long _loadGeneration;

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
            CornerRadius = new CornerRadius(14),
            IsTabStop = false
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
            Visibility = Visibility.Collapsed,
            IsTabStop = false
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
        Engine.AudioExclusiveFallbackOccurred += OnAudioExclusiveFallbackOccurred;

        Engine.Initialize(1280, 720, initialAudioMode);
    }

    public event EventHandler? FallbackToWebRequested;
    public event EventHandler<string>? AudioExclusiveFallbackOccurred;
    public event EventHandler<string>? AutoSubtitleAttached;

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
    public int? SecondarySubtitleTrackId => _secondarySubtitleTrackId;
    public AudioPaneState AudioState { get; protected set; } = new();
    public string? LastErrorMessage { get; protected set; }

    public event EventHandler<PanePlaybackState>? StateChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler<TimeSpan>? DurationChanged;
    public event EventHandler? TracksChanged;
    public event EventHandler<PaneErrorEventArgs>? ErrorOccurred;
    public event EventHandler? EndOfFileReached;

    public IReadOnlyList<AudioDeviceInfo> GetAudioDevices() =>
        _disposed ? [new AudioDeviceInfo("auto", "시스템 기본 출력 장치 (자동)")] : Engine.GetAudioDevices();

    public void ConfigureAudioHardware(string? preferredDeviceId, bool enableBitstreamPassthrough)
    {
        if (_disposed) return;
        Engine.SetAudioDevice(preferredDeviceId);
        Engine.SetAudioBitstreamPassthrough(enableBitstreamPassthrough);
    }

    public virtual Task LoadAsync(MediaSource source, MediaLoadOptions? options = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();

        Interlocked.Increment(ref _loadGeneration);
        Source = source;
        _lastLoadOptions = options;
        _abLoop = (null, null);
        _secondarySubtitleTrackId = null;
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
        if (!_disposed)
        {
            Engine.SelectSubtitleTrack(trackId);
            _secondarySubtitleTrackId = Engine.GetSecondarySubtitleTrackId();
            RefreshTracksSnapshot();
        }
        return Task.CompletedTask;
    }

    public virtual Task SelectSecondarySubtitleTrackAsync(int? trackId, CancellationToken ct = default)
    {
        if (!_disposed)
        {
            Engine.SelectSecondarySubtitleTrack(trackId);
            _secondarySubtitleTrackId = Engine.GetSecondarySubtitleTrackId();
            RefreshTracksSnapshot();
        }
        return Task.CompletedTask;
    }

    public virtual async Task AddExternalSubtitleAsync(string filePath, CancellationToken ct = default)
    {
        if (_disposed) return;
        string prepared = await Task.Run(() => SubtitleLoaderService.PrepareSubtitleForPlayback(filePath), ct).ConfigureAwait(false);
        if (_disposed) return;
        Engine.AddExternalSubtitle(prepared, selectImmediately: true, alreadyPrepared: true);
        RefreshTracksSnapshot();
    }

    public virtual Task SetSubtitleStyleAsync(SubtitleStyleOptions style, CancellationToken ct = default)
    {
        _activeSubtitleStyle = style;
        if (!_disposed) Engine.ApplySubtitleStyle(style);
        return Task.CompletedTask;
    }

    public virtual Task SetSubtitleDelayAsync(TimeSpan delay, CancellationToken ct = default)
    {
        _activeSubtitleStyle = _activeSubtitleStyle with { Delay = delay };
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
        if (_dispatcher.HasThreadAccess)
        {
            if (State == next) return;
            State = next;
            StateChanged?.Invoke(this, next);
        }
        else
        {
            _dispatcher.TryEnqueue(() =>
            {
                if (_disposed && next != PanePlaybackState.Disposed) return;
                if (State == next) return;
                State = next;
                StateChanged?.Invoke(this, next);
            });
        }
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
    private void OnAudioExclusiveFallbackOccurred(object? sender, string msg) => AudioExclusiveFallbackOccurred?.Invoke(this, msg);

    private void OnMediaTitleChanged(object? sender, string title)
    {
        if (Kind == PaneKind.YtDlpMpv &&
            !string.IsNullOrWhiteSpace(Title) &&
            (title.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
             title.StartsWith("videoplayback", StringComparison.OrdinalIgnoreCase) ||
             title.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             title.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _dispatcher.TryEnqueue(() =>
        {
            if (!_disposed) Title = title;
        });
    }

    private void OnFileLoaded(object? sender, EventArgs e)
    {
        ShowLoadingOverlay(false);
        SetState(Engine.IsPaused ? PanePlaybackState.Paused : PanePlaybackState.Playing);
        if (Engine.CurrentSwapChain != nint.Zero && _boundSwapChain != Engine.CurrentSwapChain)
        {
            OnSwapChainChanged(this, Engine.CurrentSwapChain);
        }

        // Deterministic event-driven external subtitle attachment on FileLoaded (replaces racy Task.Delay(350)!)
        var currentSource = Source;
        long generation = Interlocked.Read(ref _loadGeneration);
        if (Kind == PaneKind.LocalMpv && currentSource?.Kind == MediaSourceKind.LocalFile)
        {
            _ = AttachMatchedExternalSubtitlesOnFileLoadedAsync(currentSource.Location, generation);
        }
    }

    private async Task AttachMatchedExternalSubtitlesOnFileLoadedAsync(string videoPath, long expectedGeneration)
    {
        try
        {
            var matched = await Task.Run(() =>
            {
                var found = SubtitleLoaderService.FindMatchingSubtitles(videoPath);
                var prepared = new List<(string Original, string Prepared)>(found.Count);
                foreach (string sub in found.Take(8))
                {
                    prepared.Add((sub, SubtitleLoaderService.PrepareSubtitleForPlayback(sub)));
                }
                return prepared;
            }).ConfigureAwait(false);

            if (_disposed || Interlocked.Read(ref _loadGeneration) != expectedGeneration || matched.Count == 0)
                return;

            for (int i = 0; i < matched.Count; i++)
            {
                // Select the #1 highest-ranked match as primary; register additional matches so user can pick them as Primary or Secondary (Dual) subtitle!
                Engine.AddExternalSubtitle(matched[i].Prepared, selectImmediately: i == 0, alreadyPrepared: true);
            }

            Engine.ApplySubtitleStyle(_activeSubtitleStyle with { Delay = TimeSpan.Zero });
            RefreshTracksSnapshot();

            string primaryName = Path.GetFileName(matched[0].Original);
            _dispatcher.TryEnqueue(() =>
            {
                if (!_disposed) AutoSubtitleAttached?.Invoke(this, primaryName);
            });
        }
        catch (Exception ex)
        {
            _logger.Warn("Subtitles", $"Failed to attach external subtitles on FileLoaded: {ex.Message}");
        }
    }

    private void RefreshTracksSnapshot()
    {
        var (audio, sub) = Engine.GetTrackList();
        int? secId = Engine.GetSecondarySubtitleTrackId();
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed) return;
            _audioTracks = audio;
            _subtitleTracks = sub;
            _secondarySubtitleTrackId = secId;
            TracksChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void OnTracksChanged(object? sender, EventArgs e) => RefreshTracksSnapshot();

    private void OnEndFile(object? sender, (MpvEndFileReason Reason, string? ErrorMessage) info)
    {
        if (info.Reason == MpvEndFileReason.Error)
        {
            HandlePaneError(info.ErrorMessage ?? "Playback error", info.ErrorMessage, canFallbackToWeb: Kind == PaneKind.YtDlpMpv);
        }
        else if (info.Reason == MpvEndFileReason.Eof)
        {
            _dispatcher.TryEnqueue(() =>
            {
                if (!_disposed) EndOfFileReached?.Invoke(this, EventArgs.Empty);
            });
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

        DetachEngineEvents();
        Engine.Dispose();
    }

    public async ValueTask DisposeAsync()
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

        DetachEngineEvents();
        await Task.Run(() => Engine.Dispose()).ConfigureAwait(false);
    }

    private void DetachEngineEvents()
    {
        Engine.SwapChainChanged -= OnSwapChainChanged;
        Engine.PauseChanged -= OnPauseChanged;
        Engine.BufferingChanged -= OnBufferingChanged;
        Engine.PositionChanged -= OnPositionChanged;
        Engine.DurationChanged -= OnDurationChanged;
        Engine.MediaTitleChanged -= OnMediaTitleChanged;
        Engine.FileLoaded -= OnFileLoaded;
        Engine.TracksChanged -= OnTracksChanged;
        Engine.EndFile -= OnEndFile;
        Engine.AudioExclusiveFallbackOccurred -= OnAudioExclusiveFallbackOccurred;
    }
}
