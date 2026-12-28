using Microsoft.UI.Xaml.Controls;
using MultiPlayer.Core.Models;

namespace MultiPlayer.App.Controls;

public sealed partial class StatsOverlayControl : UserControl
{
    public StatsOverlayControl()
    {
        InitializeComponent();
    }

    public void UpdateStats(string paneTitle, PlaybackStatsSnapshot stats, int cellIndex, int totalCells)
    {
        HeaderText.Text = totalCells > 1
            ? $"재생 통계 — 셀 #{cellIndex + 1} ({paneTitle})"
            : $"재생 통계 — {paneTitle}";

        string vBitrate = stats.VideoBitrateBps > 0 ? $"{stats.VideoBitrateBps / 1000.0:0} kbps" : "-";
        string aBitrate = stats.AudioBitrateBps > 0 ? $"{stats.AudioBitrateBps / 1000.0:0} kbps" : "-";
        string res = stats.VideoWidth > 0 ? $"{stats.VideoWidth}×{stats.VideoHeight}" : "-";
        string aoMode = stats.IsAudioExclusive ? "WASAPI Exclusive" : "WASAPI Shared";

        StatsBodyText.Text =
            $"Video   : {stats.VideoCodec} ({res})\n" +
            $"HW Dec  : {stats.HwDecodeActive}\n" +
            $"FPS     : {stats.VideoFps:0.00} / Display {stats.DisplayFps:0.00} Hz\n" +
            $"Dropped : {stats.DroppedFrames}\n" +
            $"V-Rate  : {vBitrate} | A-Rate: {aBitrate}\n" +
            $"Audio   : {stats.AudioCodec} ({stats.AudioOutputDriver} · {aoMode})\n" +
            $"Cache   : {stats.CacheDurationSeconds:0.0} s";
    }
}
