using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MultiPlayer.Core.Models;

public sealed record HolodexChannelInfo
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("english_name")]
    public string? EnglishName { get; init; }

    [JsonPropertyName("org")]
    public string? Org { get; init; }

    [JsonPropertyName("photo")]
    public string? Photo { get; init; }

    public string DisplayName =>
        !string.IsNullOrWhiteSpace(EnglishName) ? EnglishName : Name;
}

public sealed record HolodexVideoItem
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = "stream";

    [JsonPropertyName("topic_id")]
    public string? TopicId { get; init; }

    [JsonPropertyName("status")]
    public string Status { get; init; } = "live";

    [JsonPropertyName("start_scheduled")]
    public DateTimeOffset? StartScheduled { get; init; }

    [JsonPropertyName("start_actual")]
    public DateTimeOffset? StartActual { get; init; }

    [JsonPropertyName("duration")]
    public long DurationSeconds { get; init; }

    [JsonPropertyName("live_viewers")]
    public int? LiveViewers { get; init; }

    [JsonPropertyName("channel")]
    public HolodexChannelInfo? Channel { get; init; }

    public string YouTubeWatchUrl => $"https://www.youtube.com/watch?v={Id}";
    public string ThumbnailUrl => $"https://i.ytimg.com/vi/{Id}/mqdefault.jpg";
    public bool IsLive => string.Equals(Status, "live", StringComparison.OrdinalIgnoreCase);
    public bool IsUpcoming => string.Equals(Status, "upcoming", StringComparison.OrdinalIgnoreCase);

    public string StatusBadgeText
    {
        get
        {
            if (IsLive)
                return LiveViewers is > 0 ? $"LIVE · {LiveViewers:N0}" : "LIVE";
            if (IsUpcoming && StartScheduled is { } sched)
                return $"예정 · {sched.ToLocalTime():MM/dd HH:mm}";
            if (DurationSeconds > 0)
            {
                var ts = TimeSpan.FromSeconds(DurationSeconds);
                return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes:00}:{ts.Seconds:00}";
            }

            return Status.ToUpperInvariant();
        }
    }
}

public static partial class HolodexUrlHelper
{
    [GeneratedRegex(@"^(?:https?://)?(?:www\.)?holodex\.net/watch/(?<id>[A-Za-z0-9_-]{11})(?:[/?#].*)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex HolodexWatchRegex();

    [GeneratedRegex(@"^/watch/(?<id>[A-Za-z0-9_-]{11})(?:[/?#].*)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex HolodexRelativeWatchRegex();

    public static bool TryExtractVideoId(string? urlOrPath, out string? videoId)
    {
        videoId = null;
        if (string.IsNullOrWhiteSpace(urlOrPath)) return false;

        string trimmed = urlOrPath.Trim();
        var m = HolodexWatchRegex().Match(trimmed);
        if (m.Success)
        {
            videoId = m.Groups["id"].Value;
            return true;
        }

        var rel = HolodexRelativeWatchRegex().Match(trimmed);
        if (rel.Success)
        {
            videoId = rel.Groups["id"].Value;
            return true;
        }

        if (Services.YouTubeUrlParser.TryParse(trimmed, out var yt) && yt is not null)
        {
            videoId = yt.VideoId;
            return true;
        }

        return false;
    }
}
