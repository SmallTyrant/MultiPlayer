using Microsoft.UI.Dispatching;
using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Models;
using MultiPlayer.Engine.YouTube;

namespace MultiPlayer.App.Panes;

public sealed class MediaPaneFactory
{
    private readonly DispatcherQueue _dispatcher;
    private readonly IAppLogger _logger;
    private readonly ILocalizationService _localization;
    private readonly YtDlpService _ytDlpService;
    private readonly Func<int> _getActiveCellCount;
    private readonly IAudioMixerPolicy _audioPolicy;

    public MediaPaneFactory(
        DispatcherQueue dispatcher,
        IAppLogger logger,
        ILocalizationService localization,
        YtDlpService ytDlpService,
        Func<int> getActiveCellCount,
        IAudioMixerPolicy audioPolicy)
    {
        _dispatcher = dispatcher;
        _logger = logger;
        _localization = localization;
        _ytDlpService = ytDlpService;
        _getActiveCellCount = getActiveCellCount;
        _audioPolicy = audioPolicy;
    }

    public EmptySlotPane CreateEmptySlot() => new(_localization);

    public LocalMpvPane CreateLocalMpv()
    {
        var mode = _audioPolicy.ResolveEffectiveOutputMode(Math.Max(1, _getActiveCellCount()));
        return new LocalMpvPane(_dispatcher, _logger, _localization, mode);
    }

    public YtDlpMpvPane CreateYtDlpMpv()
    {
        var mode = _audioPolicy.ResolveEffectiveOutputMode(Math.Max(1, _getActiveCellCount()));
        return new YtDlpMpvPane(_dispatcher, _logger, _localization, _ytDlpService, _getActiveCellCount, mode);
    }

    public WebView2EmbedPane CreateWebView2Embed() => new(_dispatcher, _logger, _localization);
}
