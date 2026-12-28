using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiPlayer.Core.Services;

/// <summary>
/// Discovers matching external subtitles (.smi, .sami, .srt, .ssa, .ass, .lrc, .vtt, .sub, .idx, .sup, .pgs)
/// alongside a video file and converts SAMI (.smi) / LRC (.lrc) / legacy CP949-encoded text subtitles
/// into clean UTF-8 SRT files so libmpv renders Korean & international subtitles accurately.
/// </summary>
public static partial class SubtitleLoaderService
{
    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".smi", ".sami", ".ass", ".ssa", ".vtt", ".lrc", ".sub", ".idx", ".sup", ".pgs"
    };

    private static readonly string[] PriorityOrder =
    [
        ".ass", ".ssa", ".srt", ".smi", ".sami", ".vtt", ".lrc", ".sub", ".sup", ".pgs"
    ];

    [GeneratedRegex(@"<SYNC\s+[^>]*Start\s*=\s*['""]?(?<ms>\d+)['""]?[^>]*>(?<body>.*?)(?=<SYNC\s+|$)", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex SamiSyncRegex();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex HtmlBrRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Compiled)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\[(?<m>\d{1,3}):(?<s>\d{1,2})(?:[\.:](?<f>\d{1,3}))?\]", RegexOptions.Compiled)]
    private static partial Regex LrcTimestampRegex();

    [GeneratedRegex(@"[\[\(\{][^\]\)\}]*[\]\)\}]", RegexOptions.Compiled)]
    private static partial Regex BracketGroupRegex();

    [GeneratedRegex(@"\b(?:19\d\d|20\d\d|480p|720p|1080p|1440p|2160p|4k|8k|1280x720|1920x1080|3840x2160|x264|x265|h264|h265|hevc|av1|aac|flac|10bit|8bit|raw)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex TechnicalNoiseRegex();

    [GeneratedRegex(@"(?:s\d{1,2}\s*e|ep\.?\s*|episode\s*|#\s*|-\s*|\b)(?<ep>\d{1,3})(?:\s*화|\s*회|\s*話|\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex EpisodeNumberRegex();

    private static readonly HashSet<string> VideoFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".mov", ".avi", ".webm", ".ts", ".m2ts", ".mts",
        ".flv", ".wmv", ".m4v", ".mpg", ".mpeg", ".3gp", ".ogv"
    };

    public static bool IsSubtitleFile(string? filePath) =>
        !string.IsNullOrWhiteSpace(filePath) && SupportedExtensions.Contains(Path.GetExtension(filePath));

    /// <summary>
    /// Finds external subtitle files matching the video using 4-tier smart matching:
    /// 0) Exact same filename
    /// 1) Prefix match (e.g., movie.ko.srt)
    /// 2) High normalized fuzzy similarity (e.g., [Leopard-Raws] vs [Leopard-Raw]) with episode-number safety
    /// 3) Episode number match or natural-order sequential pairing within the same folder
    /// </summary>
    public static IReadOnlyList<string> FindMatchingSubtitles(string videoFilePath)
    {
        if (string.IsNullOrWhiteSpace(videoFilePath) || !File.Exists(videoFilePath))
            return [];

        string? dir = Path.GetDirectoryName(videoFilePath);
        string videoBase = Path.GetFileNameWithoutExtension(videoFilePath);
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(videoBase))
            return [];

        var searchDirs = new List<string> { dir };
        foreach (string subFolder in new[] { "Subs", "Subtitles", "sub", "subtitle" })
        {
            string candidate = Path.Combine(dir, subFolder);
            if (Directory.Exists(candidate))
                searchDirs.Add(candidate);
        }

        var allSubtitleFiles = new List<string>();
        foreach (string folder in searchDirs)
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder))
                {
                    if (SupportedExtensions.Contains(Path.GetExtension(file)))
                        allSubtitleFiles.Add(file);
                }
            }
            catch { }
        }

        if (allSubtitleFiles.Count == 0)
            return [];

        int? videoEp = ExtractEpisodeNumber(videoBase);
        string normalizedVideo = NormalizeTitleForSimilarity(videoBase);

        var ranked = new List<(string Path, int Tier, double Score, int ExtRank)>();

        foreach (string subFile in allSubtitleFiles)
        {
            string ext = Path.GetExtension(subFile);
            string subBase = Path.GetFileNameWithoutExtension(subFile);
            int extRank = Array.FindIndex(PriorityOrder, p => string.Equals(p, ext, StringComparison.OrdinalIgnoreCase));
            if (extRank < 0) extRank = 99;

            if (string.Equals(subBase, videoBase, StringComparison.OrdinalIgnoreCase))
            {
                ranked.Add((subFile, 0, 1.0, extRank));
                continue;
            }

            if (subBase.StartsWith(videoBase + ".", StringComparison.OrdinalIgnoreCase) ||
                subBase.StartsWith(videoBase + "_", StringComparison.OrdinalIgnoreCase) ||
                subBase.StartsWith(videoBase + " ", StringComparison.OrdinalIgnoreCase))
            {
                ranked.Add((subFile, 1, 0.99, extRank));
                continue;
            }

            int? subEp = ExtractEpisodeNumber(subBase);
            // Critical guard: never pair Episode 01 video with Episode 02 subtitle even if 98% of the string matches!
            if (videoEp.HasValue && subEp.HasValue && videoEp.Value != subEp.Value)
                continue;

            string normalizedSub = NormalizeTitleForSimilarity(subBase);
            double fullSim = ComputeSimilarity(videoBase.ToLowerInvariant(), subBase.ToLowerInvariant());
            double normSim = ComputeSimilarity(normalizedVideo, normalizedSub);
            double bestSim = Math.Max(fullSim, normSim);

            if (bestSim >= 0.72)
            {
                ranked.Add((subFile, 2, bestSim, extRank));
                continue;
            }

            if (videoEp.HasValue && subEp.HasValue && videoEp.Value == subEp.Value)
            {
                ranked.Add((subFile, 3, bestSim, extRank));
            }
        }

        if (ranked.Count > 0)
        {
            return ranked
                .OrderBy(r => r.Tier)
                .ThenByDescending(r => r.Score)
                .ThenBy(r => r.ExtRank)
                .ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
                .Select(r => r.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // Tier 4: Sequential natural-order pairing inside the same folder
        // (e.g., 1st video <-> 1st subtitle, 2nd video <-> 2nd subtitle)
        try
        {
            var sameDirVideos = Directory.EnumerateFiles(dir)
                .Where(f => VideoFileExtensions.Contains(Path.GetExtension(f)))
                .OrderBy(f => f, NaturalStringComparer.Instance)
                .ToList();

            var sameDirSubs = Directory.EnumerateFiles(dir)
                .Where(f => SupportedExtensions.Contains(Path.GetExtension(f)))
                .OrderBy(f => f, NaturalStringComparer.Instance)
                .ToList();

            int videoIdx = sameDirVideos.FindIndex(f => string.Equals(f, videoFilePath, StringComparison.OrdinalIgnoreCase));
            if (videoIdx >= 0 && videoIdx < sameDirSubs.Count)
            {
                return [sameDirSubs[videoIdx]];
            }
        }
        catch { }

        return [];
    }

    public static int? ExtractEpisodeNumber(string filenameWithoutExt)
    {
        if (string.IsNullOrWhiteSpace(filenameWithoutExt))
            return null;

        // Remove bracketed tags like [Leopard-Raws] and (MX 1280x720 x264 AAC) first.
        string stripped = BracketGroupRegex().Replace(filenameWithoutExt, " ");
        stripped = TechnicalNoiseRegex().Replace(stripped, " ");

        var matches = EpisodeNumberRegex().Matches(stripped);
        if (matches.Count > 0)
        {
            // Prefer the last matched episode-like number (e.g., "Show 2 - 01" -> 1)
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                if (int.TryParse(matches[i].Groups["ep"].Value, out int num))
                    return num;
            }
        }

        // Fallback: check inside original filename after removing technical noise (e.g., "[01].smi")
        string cleanedOrig = TechnicalNoiseRegex().Replace(filenameWithoutExt, " ");
        var origMatches = EpisodeNumberRegex().Matches(cleanedOrig);
        if (origMatches.Count > 0 && int.TryParse(origMatches[^1].Groups["ep"].Value, out int fallbackEp))
            return fallbackEp;

        return null;
    }

    private static string NormalizeTitleForSimilarity(string raw)
    {
        string noBrackets = BracketGroupRegex().Replace(raw, " ");
        string noNoise = TechnicalNoiseRegex().Replace(noBrackets, " ");
        var sb = new StringBuilder(noNoise.Length);
        foreach (char c in noNoise.ToLowerInvariant())
        {
            sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }

        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static double ComputeSimilarity(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            return 0.0;
        if (string.Equals(a, b, StringComparison.Ordinal))
            return 1.0;

        int maxLen = Math.Max(a.Length, b.Length);
        int dist = LevenshteinDistance(a, b);
        return 1.0 - ((double)dist / maxLen);
    }

    private static int LevenshteinDistance(string s, string t)
    {
        int n = s.Length;
        int m = t.Length;
        var prev = new int[m + 1];
        var curr = new int[m + 1];

        for (int j = 0; j <= m; j++) prev[j] = j;

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= m; j++)
            {
                int cost = s[i - 1] == t[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }

            (prev, curr) = (curr, prev);
        }

        return prev[m];
    }

    private sealed class NaturalStringComparer : IComparer<string>
    {
        public static readonly NaturalStringComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            int ix = 0, iy = 0;
            while (ix < x.Length && iy < y.Length)
            {
                if (char.IsDigit(x[ix]) && char.IsDigit(y[iy]))
                {
                    long nx = 0, ny = 0;
                    while (ix < x.Length && char.IsDigit(x[ix])) { nx = nx * 10 + (x[ix] - '0'); ix++; }
                    while (iy < y.Length && char.IsDigit(y[iy])) { ny = ny * 10 + (y[iy] - '0'); iy++; }
                    int cmp = nx.CompareTo(ny);
                    if (cmp != 0) return cmp;
                }
                else
                {
                    int cmp = char.ToUpperInvariant(x[ix]).CompareTo(char.ToUpperInvariant(y[iy]));
                    if (cmp != 0) return cmp;
                    ix++;
                    iy++;
                }
            }

            return x.Length.CompareTo(y.Length);
        }
    }

    /// <summary>
    /// Prepares a subtitle file for libmpv: converts .smi/.sami and .lrc to clean UTF-8 .srt,
    /// and ensures non-UTF-8 (e.g., CP949/EUC-KR) text subtitles are decoded cleanly to UTF-8.
    /// Binary bitmap subtitles (.sup/.pgs/.idx/.sub) are returned as-is.
    /// </summary>
    public static string PrepareSubtitleForPlayback(string subtitlePath)
    {
        if (string.IsNullOrWhiteSpace(subtitlePath) || !File.Exists(subtitlePath))
            return subtitlePath;

        string ext = Path.GetExtension(subtitlePath).ToLowerInvariant();
        if (ext is ".sup" or ".pgs" or ".idx" or ".sub")
            return subtitlePath;

        try
        {
            byte[] rawBytes = File.ReadAllBytes(subtitlePath);
            string text = DecodeSubtitleBytes(rawBytes);

            if (ext is ".smi" or ".sami")
            {
                string srt = ConvertSamiToSrt(text);
                if (!string.IsNullOrWhiteSpace(srt))
                    return WriteTempSubtitle(subtitlePath, ".srt", srt);
            }
            else if (ext == ".lrc")
            {
                string srt = ConvertLrcToSrt(text);
                if (!string.IsNullOrWhiteSpace(srt))
                    return WriteTempSubtitle(subtitlePath, ".srt", srt);
            }
            else if (!IsValidUtf8(rawBytes))
            {
                // Re-encode legacy CP949/UTF-16 .srt/.ssa/.ass/.vtt into clean UTF-8 for libmpv.
                return WriteTempSubtitle(subtitlePath, ext, text);
            }
        }
        catch
        {
            // Fall back to original file path so libmpv can still attempt native loading.
        }

        return subtitlePath;
    }

    public static string ConvertSamiToSrt(string samiText)
    {
        if (string.IsNullOrWhiteSpace(samiText)) return string.Empty;

        var cues = new List<(long StartMs, string Text)>();
        foreach (Match m in SamiSyncRegex().Matches(samiText))
        {
            if (!long.TryParse(m.Groups["ms"].Value, out long startMs))
                continue;

            string body = m.Groups["body"].Value;
            body = HtmlBrRegex().Replace(body, "\n");
            body = HtmlTagRegex().Replace(body, string.Empty);
            body = WebUtility.HtmlDecode(body);

            var lines = body
                .Replace("\r\n", "\n")
                .Replace("\r", "\n")
                .Split('\n')
                .Select(l => l.Trim('\u00A0', ' ', '\t'))
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToList();

            string cleaned = string.Join("\n", lines);
            cues.Add((startMs, cleaned));
        }

        if (cues.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        int seq = 1;
        for (int i = 0; i < cues.Count; i++)
        {
            var (startMs, cueText) = cues[i];
            if (string.IsNullOrWhiteSpace(cueText))
                continue;

            long endMs = (i + 1 < cues.Count && cues[i + 1].StartMs > startMs)
                ? Math.Min(cues[i + 1].StartMs, startMs + 10000)
                : startMs + 4000;

            if (endMs <= startMs + 50)
                endMs = startMs + 1500;

            sb.AppendLine(seq.ToString(CultureInfo.InvariantCulture));
            sb.Append(FormatSrtTime(TimeSpan.FromMilliseconds(startMs)));
            sb.Append(" --> ");
            sb.AppendLine(FormatSrtTime(TimeSpan.FromMilliseconds(endMs)));
            sb.AppendLine(cueText);
            sb.AppendLine();
            seq++;
        }

        return sb.ToString();
    }

    public static string ConvertLrcToSrt(string lrcText)
    {
        if (string.IsNullOrWhiteSpace(lrcText)) return string.Empty;

        var entries = new List<(long StartMs, string Text)>();
        foreach (string rawLine in lrcText.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n'))
        {
            var matches = LrcTimestampRegex().Matches(rawLine);
            if (matches.Count == 0) continue;

            string lyric = LrcTimestampRegex().Replace(rawLine, string.Empty).Trim();
            foreach (Match m in matches)
            {
                int mins = int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture);
                int secs = int.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture);
                int ms = 0;
                if (m.Groups["f"].Success)
                {
                    string frac = m.Groups["f"].Value;
                    ms = frac.Length switch
                    {
                        1 => int.Parse(frac, CultureInfo.InvariantCulture) * 100,
                        2 => int.Parse(frac, CultureInfo.InvariantCulture) * 10,
                        _ => int.Parse(frac[..3], CultureInfo.InvariantCulture)
                    };
                }

                long totalMs = ((long)mins * 60 + secs) * 1000 + ms;
                entries.Add((totalMs, lyric));
            }
        }

        if (entries.Count == 0)
            return string.Empty;

        entries.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));

        var sb = new StringBuilder();
        int seq = 1;
        for (int i = 0; i < entries.Count; i++)
        {
            var (startMs, lyric) = entries[i];
            if (string.IsNullOrWhiteSpace(lyric))
                continue;

            long endMs = (i + 1 < entries.Count && entries[i + 1].StartMs > startMs)
                ? Math.Min(entries[i + 1].StartMs, startMs + 8000)
                : startMs + 4000;

            sb.AppendLine(seq.ToString(CultureInfo.InvariantCulture));
            sb.Append(FormatSrtTime(TimeSpan.FromMilliseconds(startMs)));
            sb.Append(" --> ");
            sb.AppendLine(FormatSrtTime(TimeSpan.FromMilliseconds(endMs)));
            sb.AppendLine(lyric);
            sb.AppendLine();
            seq++;
        }

        return sb.ToString();
    }

    private static string DecodeSubtitleBytes(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        if (IsValidUtf8(bytes))
            return Encoding.UTF8.GetString(bytes);

        try
        {
            // CodePagesEncodingProvider is registered at app startup; fallback gracefully if unavailable.
            return Encoding.GetEncoding(949).GetString(bytes);
        }
        catch
        {
            return Encoding.UTF8.GetString(bytes);
        }
    }

    private static bool IsValidUtf8(byte[] bytes)
    {
        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            strictUtf8.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static string WriteTempSubtitle(string originalPath, string targetExt, string utf8Content)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "MultiPlayer", "subs");
        Directory.CreateDirectory(tempDir);

        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(originalPath)))[..12];
        string safeBase = Path.GetFileNameWithoutExtension(originalPath);
        string outPath = Path.Combine(tempDir, $"{safeBase}_{hash}{targetExt}");
        File.WriteAllText(outPath, utf8Content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return outPath;
    }

    private static string FormatSrtTime(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00},{ts.Milliseconds:000}";
    }
}
