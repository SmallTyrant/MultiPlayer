namespace MultiPlayer.Core.Models;

public enum MediaSourceKind
{
    LocalFile,
    YouTubeUrl,
    NetworkStream
}

public enum YouTubeEnginePreference
{
    AutoYtDlpFirst,
    ForceWebView2
}

public sealed record MediaSource(
    MediaSourceKind Kind,
    string Location,
    string? DisplayTitle = null,
    YouTubeEnginePreference YouTubePreference = YouTubeEnginePreference.AutoYtDlpFirst)
{
    public string EffectiveTitle =>
        !string.IsNullOrWhiteSpace(DisplayTitle)
            ? DisplayTitle
            : Kind == MediaSourceKind.LocalFile
                ? Path.GetFileName(Location)
                : Location;
}

public enum SeekMode
{
    Absolute,
    Relative
}

public enum HwDecodeMode
{
    Auto,
    D3D11Va,
    Nvdec,
    Disabled
}

public enum VideoScalerPreset
{
    Spline36,
    EwaLanczos,
    Bilinear
}

public enum HdrOutputMode
{
    AutoToneMap,
    Passthrough
}

public enum AspectRatioMode
{
    Auto,
    Ratio16x9,
    Ratio4x3,
    Fill,
    Zoom
}

public enum VideoQualityCap
{
    Original = 0,
    Max1080p = 1080,
    Max720p = 720,
    Max480p = 480
}

public sealed record VideoTransformOptions(
    int RotationDegrees = 0,
    bool FlipHorizontal = false,
    AspectRatioMode AspectRatio = AspectRatioMode.Auto,
    bool Deinterlace = false);

public sealed record AudioDeviceInfo(
    string Id,
    string Description)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Description) ? Id : Description;
}

public sealed record VideoQualityOptions(
    HwDecodeMode HwDecode = HwDecodeMode.Auto,
    VideoScalerPreset Scaler = VideoScalerPreset.Spline36,
    HdrOutputMode HdrMode = HdrOutputMode.AutoToneMap,
    VideoQualityCap MaxResolutionCap = VideoQualityCap.Original);

public sealed record SubtitleStyleOptions(
    TimeSpan Delay,
    double Scale = 1.0,
    int VerticalPositionPercent = 98,
    string? FontFamily = "Malgun Gothic",
    int FontSize = 52,
    bool Bold = true,
    double BorderSizePx = 2.5,
    double ShadowOffsetPx = 1.0,
    string TextColorHex = "#FFFFFF",
    string BorderColorHex = "#000000",
    bool OpaqueBackgroundBox = false,
    bool OverrideAssStyle = false)
{
    public static SubtitleStyleOptions Default => new(
        Delay: TimeSpan.Zero,
        Scale: 1.0,
        VerticalPositionPercent: 98,
        FontFamily: "Malgun Gothic",
        FontSize: 52,
        Bold: true,
        BorderSizePx: 2.5,
        ShadowOffsetPx: 1.0,
        TextColorHex: "#FFFFFF",
        BorderColorHex: "#000000",
        OpaqueBackgroundBox: false,
        OverrideAssStyle: false);
}

public sealed record MediaLoadOptions(
    TimeSpan? StartPosition = null,
    VideoQualityOptions? Quality = null,
    bool AutoPlay = true);

public sealed record MediaTrackInfo(
    int Id,
    string TrackType,
    string? Title,
    string? Language,
    string? Codec,
    bool IsSelected,
    bool IsExternal)
{
    public string DisplayName
    {
        get
        {
            var parts = new List<string> { $"#{Id}" };
            if (!string.IsNullOrWhiteSpace(Title)) parts.Add(Title);
            if (!string.IsNullOrWhiteSpace(Language)) parts.Add($"[{Language}]");
            if (!string.IsNullOrWhiteSpace(Codec)) parts.Add($"({Codec})");
            return string.Join(" ", parts);
        }
    }
}

public sealed record PlaybackStatsSnapshot(
    string VideoCodec,
    string AudioCodec,
    int VideoWidth,
    int VideoHeight,
    double VideoFps,
    double DisplayFps,
    long VideoBitrateBps,
    long AudioBitrateBps,
    long DroppedFrames,
    string HwDecodeActive,
    string AudioOutputDriver,
    bool IsAudioExclusive,
    double CacheDurationSeconds)
{
    public static PlaybackStatsSnapshot Empty => new(
        "-", "-", 0, 0, 0, 0, 0, 0, 0, "none", "-", false, 0);
}
