namespace MultiPlayer.Core.Models;

public enum AudioOutputMode
{
    WasapiShared,
    WasapiExclusive
}

public sealed record AudioPaneState(
    double VolumePercent = 100.0,
    bool IsMuted = false,
    bool IsSolo = false,
    double StereoPan = 0.0)
{
    public double ClampedVolumePercent => Math.Clamp(VolumePercent, 0.0, 200.0);
    public double ClampedPan => Math.Clamp(StereoPan, -1.0, 1.0);
}

public sealed record AudioMixDirective(
    AudioOutputMode OutputMode,
    double VolumePercent,
    bool EffectiveMute,
    bool EnableSoftLimiter,
    double AutoGainScale,
    double StereoPan)
{
    public double EffectiveVolumePercent => Math.Clamp(VolumePercent * AutoGainScale, 0.0, 200.0);
}
