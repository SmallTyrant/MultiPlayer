using MultiPlayer.Core.Models;

namespace MultiPlayer.Core.Abstractions;

public interface IAppLogger : IDisposable
{
    void Info(string category, string message);
    void Warn(string category, string message);
    void Error(string category, string message, Exception? exception = null);
}

public interface ILocalizationService
{
    string CurrentCulture { get; }
    void SetCulture(string cultureName);
    string Get(string key, params object[] args);
}

public interface IAudioMixerPolicy
{
    AudioOutputMode PreferredSingleModeOutput { get; set; }
    bool EnableSoftLimiter { get; set; }
    bool EnableAutoGainInMultiView { get; set; }
    bool EnableTwoPaneStereoPan { get; set; }

    AudioOutputMode ResolveEffectiveOutputMode(int totalCellCount);
    IReadOnlyDictionary<Guid, AudioMixDirective> ComputeDirectives(
        int totalCellCount,
        IReadOnlyList<(Guid PaneId, AudioPaneState State, bool IsActiveMedia)> panes);
}
