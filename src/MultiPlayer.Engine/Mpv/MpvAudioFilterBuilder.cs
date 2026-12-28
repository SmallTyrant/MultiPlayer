using System.Globalization;
using MultiPlayer.Core.Models;

namespace MultiPlayer.Engine.Mpv;

public static class MpvAudioFilterBuilder
{
    /// <summary>
    /// Builds an mpv audio filter chain (`af`) supporting Soft Limiter (anti-clipping for multi-view)
    /// and optional stereo panning (e.g., left/right separation in 2-pane mode).
    /// </summary>
    public static string BuildFilterGraph(AudioMixDirective directive)
    {
        var filters = new List<string>(2);

        if (directive.EnableSoftLimiter)
        {
            // Clean +4.5 dB loudness boost (level_in=1.68) into FFmpeg alimiter prevents quiet YouTube streams
            // while eliminating digital clipping when multiple streams are mixed in WASAPI Shared mode.
            filters.Add("lavfi=[alimiter=level_in=1.68:limit=0.98:attack=5:release=50:level=disabled]");
        }

        if (Math.Abs(directive.StereoPan) > 0.01)
        {
            double clamped = Math.Clamp(directive.StereoPan, -1.0, 1.0);
            // Map pan [-1..+1] to left/right channel gain [0..1]
            double leftGain = clamped <= 0 ? 1.0 : Math.Clamp(1.0 - clamped, 0.0, 1.0);
            double rightGain = clamped >= 0 ? 1.0 : Math.Clamp(1.0 + clamped, 0.0, 1.0);
            string l = leftGain.ToString("0.00", CultureInfo.InvariantCulture);
            string r = rightGain.ToString("0.00", CultureInfo.InvariantCulture);
            filters.Add($"lavfi=[pan=stereo|c0={l}*c0|c1={r}*c1]");
        }

        return string.Join(",", filters);
    }
}
