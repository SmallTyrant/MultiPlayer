using MultiPlayer.Core.Models;

namespace MultiPlayer.Core.Models;

public sealed class AppSettings
{
    public string Language { get; set; } = "ko-KR";
    public HwDecodeMode HwDecodeMode { get; set; } = HwDecodeMode.Auto;
    public VideoScalerPreset ScalerPreset { get; set; } = VideoScalerPreset.Spline36;
    public HdrOutputMode HdrOutputMode { get; set; } = HdrOutputMode.AutoToneMap;
    public AudioOutputMode SingleModeAudioOutput { get; set; } = AudioOutputMode.WasapiShared;
    public string PreferredAudioDevice { get; set; } = "auto";
    public bool EnableAudioBitstreamPassthrough { get; set; } = false;
    public bool EnableSoftLimiter { get; set; } = true;
    public bool EnableAutoGainInMultiView { get; set; } = true;
    public bool EnableTwoPaneStereoPan { get; set; } = false;
    public bool EnableVolumeBoostUpTo150 { get; set; } = true;
    public int SeekStepSeconds { get; set; } = 5;
    public int LargeSeekStepSeconds { get; set; } = 30;
    public bool ResumePlayback { get; set; } = true;
    public bool AutoLoadFolderPlaylist { get; set; } = true;
    public bool AllowMultipleInstances { get; set; } = false;
    public bool AlwaysOnTop { get; set; } = false;
    public bool PreferOfficialEmbedDefault { get; set; } = false;
    public int MaxConcurrentYtDlpExtractions { get; set; } = 3;
    public VideoQualityCap ManualYouTubeQualityOverride { get; set; } = VideoQualityCap.Original;
    public string ScreenshotDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "MultiPlayer");
    public double DefaultVolumePercent { get; set; } = 100.0;
    public SubtitleStyleOptions SubtitleStyle { get; set; } = SubtitleStyleOptions.Default;
    public string HolodexApiKey { get; set; } = string.Empty;
    public string HolodexPreferredOrg { get; set; } = "Hololive";
    public bool HolodexShowOnStartup { get; set; } = true;
    public List<HiddenHolodexChannel> HiddenHolodexChannels { get; set; } = [];
    public List<HiddenHolodexVideo> HiddenHolodexVideos { get; set; } = [];
    public bool CheckUpdatesOnStartup { get; set; } = true;
    public string SkippedUpdateTag { get; set; } = string.Empty;
}

public sealed record HiddenHolodexChannel(string ChannelId, string ChannelName, DateTimeOffset HiddenAtUtc);

public sealed record HiddenHolodexVideo(string VideoId, string Title, DateTimeOffset HiddenAtUtc);

public sealed record ResumeHistoryEntry(
    string Key,
    MediaSourceKind Kind,
    string DisplayTitle,
    double PositionSeconds,
    double DurationSeconds,
    DateTimeOffset UpdatedAtUtc);
