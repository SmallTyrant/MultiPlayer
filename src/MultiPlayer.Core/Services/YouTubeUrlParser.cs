using System.Text.RegularExpressions;

namespace MultiPlayer.Core.Services;

public sealed record ParsedYouTubeUrl(
    string OriginalUrl,
    string VideoId,
    string? PlaylistId,
    int? StartSeconds,
    bool IsShorts,
    bool IsLive)
{
    public string CanonicalWatchUrl => $"https://www.youtube.com/watch?v={VideoId}";

    public string OfficialEmbedUrl
    {
        get
        {
            var query = new List<string>
            {
                "autoplay=1",
                "enablejsapi=1",
                "rel=0",
                "modestbranding=1",
                "playsinline=1"
            };
            if (StartSeconds is > 0)
            {
                query.Add($"start={StartSeconds.Value}");
            }

            return $"https://www.youtube-nocookie.com/embed/{VideoId}?{string.Join("&", query)}";
        }
    }
}

public static partial class YouTubeUrlParser
{
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "youtube.com",
        "www.youtube.com",
        "m.youtube.com",
        "music.youtube.com",
        "youtu.be",
        "www.youtu.be",
        "youtube-nocookie.com",
        "www.youtube-nocookie.com"
    };

    [GeneratedRegex(@"^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled)]
    private static partial Regex VideoIdRegex();

    [GeneratedRegex(@"(?:(?<h>\d+)h)?(?:(?<m>\d+)m)?(?:(?<s>\d+)s?)?", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex TimestampRegex();

    public static bool IsYouTubeUrl(string? text) => TryParse(text, out _);

    public static bool TryParse(string? input, out ParsedYouTubeUrl? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        string trimmed = input.Trim();
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (trimmed.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = "https://" + trimmed;
            }
            else
            {
                return false;
            }
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return false;

        if (!AllowedHosts.Contains(uri.Host))
            return false;

        var query = ParseQueryString(uri.Query);
        string? videoId = null;
        bool isShorts = false;
        bool isLive = false;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (uri.Host.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
        {
            if (segments.Length >= 1)
                videoId = segments[0];
        }
        else if (segments.Length >= 1 && segments[0].Equals("watch", StringComparison.OrdinalIgnoreCase))
        {
            query.TryGetValue("v", out videoId);
        }
        else if (segments.Length >= 2 && segments[0].Equals("shorts", StringComparison.OrdinalIgnoreCase))
        {
            videoId = segments[1];
            isShorts = true;
        }
        else if (segments.Length >= 2 && segments[0].Equals("live", StringComparison.OrdinalIgnoreCase))
        {
            videoId = segments[1];
            isLive = true;
        }
        else if (segments.Length >= 2 && segments[0].Equals("embed", StringComparison.OrdinalIgnoreCase))
        {
            videoId = segments[1];
        }

        if (string.IsNullOrWhiteSpace(videoId) || !VideoIdRegex().IsMatch(videoId))
            return false;

        query.TryGetValue("list", out var playlistId);
        int? startSeconds = null;
        if (query.TryGetValue("t", out var tVal) || query.TryGetValue("start", out tVal))
        {
            startSeconds = ParseStartSeconds(tVal);
        }

        parsed = new ParsedYouTubeUrl(trimmed, videoId, playlistId, startSeconds, isShorts, isLive);
        return true;
    }

    public static string? ExtractFirstYouTubeUrlFromText(string? clipboardText)
    {
        if (string.IsNullOrWhiteSpace(clipboardText))
            return null;

        foreach (var token in clipboardText.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var clean = token.Trim('"', '\'', '<', '>', '(', ')');
            if (TryParse(clean, out var parsed) && parsed is not null)
            {
                return parsed.OriginalUrl;
            }
        }

        return null;
    }

    public static int DetermineAdaptiveQualityCap(int totalCellCount, Models.VideoQualityCap manualOverride)
    {
        if (manualOverride != Models.VideoQualityCap.Original)
            return (int)manualOverride;

        return totalCellCount switch
        {
            <= 1 => 0,     // Best / 4K+
            <= 4 => 1080,  // 2~4 panes -> up to 1080p
            <= 6 => 720,   // 5~6 panes -> up to 720p
            _ => 480       // 7~9 panes -> up to 480p for smooth multi-decode
        };
    }

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query))
            return dict;

        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            string key = Uri.UnescapeDataString(pair[..eq]);
            string val = Uri.UnescapeDataString(pair[(eq + 1)..]);
            dict[key] = val;
        }

        return dict;
    }

    private static int? ParseStartSeconds(string raw)
    {
        if (int.TryParse(raw, out int plain) && plain >= 0)
            return plain;

        var m = TimestampRegex().Match(raw);
        if (!m.Success)
            return null;

        int h = m.Groups["h"].Success ? int.Parse(m.Groups["h"].Value) : 0;
        int min = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value) : 0;
        int s = m.Groups["s"].Success ? int.Parse(m.Groups["s"].Value) : 0;
        int total = h * 3600 + min * 60 + s;
        return total > 0 ? total : null;
    }
}
