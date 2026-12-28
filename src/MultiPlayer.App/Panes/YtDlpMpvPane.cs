using Microsoft.UI.Dispatching;
using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Models;
using MultiPlayer.Engine.YouTube;

namespace MultiPlayer.App.Panes;

public sealed class YtDlpMpvPane : LocalMpvPane
{
    private readonly YtDlpService _ytDlpService;
    private readonly Func<int> _getActiveCellCount;
    private CancellationTokenSource? _loadCts;

    public YtDlpMpvPane(
        DispatcherQueue dispatcher,
        IAppLogger logger,
        ILocalizationService localization,
        YtDlpService ytDlpService,
        Func<int> getActiveCellCount,
        AudioOutputMode initialAudioMode = AudioOutputMode.WasapiShared)
        : base(dispatcher, logger, localization, initialAudioMode)
    {
        _ytDlpService = ytDlpService;
        _getActiveCellCount = getActiveCellCount;
    }

    public override PaneKind Kind => PaneKind.YtDlpMpv;

    public event EventHandler<string>? AutoFallbackToWebRequested;

    public override async Task LoadAsync(MediaSource source, MediaLoadOptions? options = null, CancellationToken ct = default)
    {
        CancelPendingLoad();
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var linkedCt = _loadCts.Token;

        Source = source;
        Title = source.EffectiveTitle;
        LastErrorMessage = null;
        SetState(PanePlaybackState.Loading);
        ShowLoadingOverlay(true);

        if (options?.Quality is not null)
        {
            Engine.ApplyVideoQuality(options.Quality);
        }

        int activeCells = Math.Max(1, _getActiveCellCount());
        var qualityCap = options?.Quality?.MaxResolutionCap ?? VideoQualityCap.Original;

        try
        {
            var result = await _ytDlpService.ExtractAsync(source.Location, activeCells, qualityCap, linkedCt);
            if (linkedCt.IsCancellationRequested)
                return;

            if (!result.Success || string.IsNullOrWhiteSpace(result.VideoStreamUrl))
            {
                if (result.ShouldFallbackToWebView)
                {
                    // Trigger automatic official WebView2 embed fallback for this cell only.
                    AutoFallbackToWebRequested?.Invoke(this, result.ErrorMessage ?? result.FailureKind.ToString());
                    return;
                }

                HandlePaneError(
                    $"YouTube 추출 실패: {result.ErrorMessage ?? result.FailureKind.ToString()}",
                    result.ErrorMessage,
                    canFallbackToWeb: true);
                return;
            }

            if (!string.IsNullOrWhiteSpace(result.Title))
            {
                Title = result.Title;
            }

            Engine.LoadFile(
                result.VideoStreamUrl,
                result.AudioStreamUrl,
                result.IsLive ? null : options?.StartPosition,
                options?.AutoPlay ?? true,
                result.UserAgent,
                result.Referer);
        }
        catch (OperationCanceledException)
        {
            // Cancelled due to reload, close, or cell disposal.
        }
        catch (Exception ex)
        {
            HandlePaneError($"YouTube 재생 오류: {ex.Message}", ex.ToString(), canFallbackToWeb: true);
        }
    }

    private void CancelPendingLoad()
    {
        if (_loadCts is not null)
        {
            try { _loadCts.Cancel(); } catch { }
            _loadCts.Dispose();
            _loadCts = null;
        }
    }

    public override void Dispose()
    {
        CancelPendingLoad();
        base.Dispose();
    }
}
