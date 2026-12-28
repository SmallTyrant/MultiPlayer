using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Models;

namespace MultiPlayer.Core.Services;

public sealed class AudioMixerPolicy : IAudioMixerPolicy
{
    public AudioOutputMode PreferredSingleModeOutput { get; set; } = AudioOutputMode.WasapiShared;
    public bool EnableSoftLimiter { get; set; } = true;
    public bool EnableAutoGainInMultiView { get; set; } = true;
    public bool EnableTwoPaneStereoPan { get; set; } = false;

    public AudioOutputMode ResolveEffectiveOutputMode(int totalCellCount) =>
        totalCellCount > 1 ? AudioOutputMode.WasapiShared : PreferredSingleModeOutput;

    public IReadOnlyDictionary<Guid, AudioMixDirective> ComputeDirectives(
        int totalCellCount,
        IReadOnlyList<(Guid PaneId, AudioPaneState State, bool IsActiveMedia)> panes)
    {
        var outputMode = ResolveEffectiveOutputMode(totalCellCount);
        bool isMultiView = totalCellCount > 1;
        bool anySolo = isMultiView && panes.Any(p => p.IsActiveMedia && p.State.IsSolo);

        int audibleCount = panes.Count(p =>
            p.IsActiveMedia &&
            !p.State.IsMuted &&
            (!anySolo || p.State.IsSolo));

        // Gentle perceptual headroom in mpv's cubic volume scale (0.90^3 ≈ -2.7 dB instead of crushing volume).
        double autoGain = 1.0;
        if (isMultiView && EnableAutoGainInMultiView && audibleCount > 1)
        {
            autoGain = Math.Clamp(1.0 - (Math.Log2(audibleCount) * 0.04), 0.88, 0.98);
        }

        // Apply Soft Limiter + loudness boost in WASAPI Shared mode; keep WASAPI Exclusive bit-perfect.
        bool applyLimiter = outputMode == AudioOutputMode.WasapiShared && EnableSoftLimiter;

        var activeList = panes.Where(p => p.IsActiveMedia).ToList();
        var result = new Dictionary<Guid, AudioMixDirective>(panes.Count);

        for (int i = 0; i < panes.Count; i++)
        {
            var (paneId, state, isActive) = panes[i];
            bool effectiveMute = state.IsMuted || (anySolo && !state.IsSolo);

            double pan = state.ClampedPan;
            if (isMultiView && totalCellCount == 2 && EnableTwoPaneStereoPan && activeList.Count == 2 && isActive)
            {
                pan = activeList[0].PaneId == paneId ? -1.0 : 1.0;
            }
            else if (!isMultiView)
            {
                pan = 0.0;
            }

            result[paneId] = new AudioMixDirective(
                OutputMode: outputMode,
                VolumePercent: state.ClampedVolumePercent,
                EffectiveMute: effectiveMute,
                EnableSoftLimiter: applyLimiter,
                AutoGainScale: autoGain,
                StereoPan: pan);
        }

        return result;
    }
}
