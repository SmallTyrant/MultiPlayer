using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Layout;
using MultiPlayer.Core.Models;
using MultiPlayer.Core.Services;
using Xunit;

namespace MultiPlayer.Core.Tests;

internal sealed class FakeMediaPane : IMediaPane
{
    public FakeMediaPane(PaneKind kind = PaneKind.EmptySlot, MediaSource? source = null)
    {
        Kind = kind;
        Source = source;
        Title = source?.EffectiveTitle ?? "Empty";
    }

    public Guid PaneId { get; } = Guid.NewGuid();
    public PaneKind Kind { get; }
    public PanePlaybackState State { get; private set; } = PanePlaybackState.Idle;
    public MediaSource? Source { get; private set; }
    public string Title { get; private set; }
    public bool IsWebFallback => Kind == PaneKind.WebView2Embed;
    public TimeSpan Position { get; private set; }
    public TimeSpan Duration { get; private set; }
    public bool IsSeekable => true;
    public double PlaybackSpeed { get; private set; } = 1.0;
    public (TimeSpan? A, TimeSpan? B) AbLoop { get; private set; }
    public IReadOnlyList<MediaTrackInfo> AudioTracks => [];
    public IReadOnlyList<MediaTrackInfo> SubtitleTracks => [];
    public AudioPaneState AudioState { get; set; } = new();
    public string? LastErrorMessage => null;

    public event EventHandler<PanePlaybackState>? StateChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
#pragma warning disable CS0067
    public event EventHandler<TimeSpan>? DurationChanged;
    public event EventHandler? TracksChanged;
    public event EventHandler<PaneErrorEventArgs>? ErrorOccurred;
    public event EventHandler? EndOfFileReached;
#pragma warning restore CS0067

    public Task LoadAsync(MediaSource source, MediaLoadOptions? options = null, CancellationToken ct = default)
    {
        Source = source;
        Title = source.EffectiveTitle;
        State = PanePlaybackState.Playing;
        StateChanged?.Invoke(this, State);
        return Task.CompletedTask;
    }

    public Task PlayAsync(CancellationToken ct = default) { State = PanePlaybackState.Playing; return Task.CompletedTask; }
    public Task PauseAsync(CancellationToken ct = default) { State = PanePlaybackState.Paused; return Task.CompletedTask; }
    public Task TogglePlayPauseAsync(CancellationToken ct = default) => State == PanePlaybackState.Playing ? PauseAsync(ct) : PlayAsync(ct);
    public Task StopAsync(CancellationToken ct = default) { State = PanePlaybackState.Idle; return Task.CompletedTask; }
    public Task SeekAsync(TimeSpan target, SeekMode mode = SeekMode.Absolute, CancellationToken ct = default) { Position = target; PositionChanged?.Invoke(this, Position); return Task.CompletedTask; }
    public Task StepFrameAsync(int deltaFrames, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetSpeedAsync(double speed, CancellationToken ct = default) { PlaybackSpeed = speed; return Task.CompletedTask; }
    public Task SetAbLoopAsync(TimeSpan? pointA, TimeSpan? pointB, CancellationToken ct = default) { AbLoop = (pointA, pointB); return Task.CompletedTask; }
    public Task SetVideoTransformAsync(VideoTransformOptions options, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetVideoQualityAsync(VideoQualityOptions options, CancellationToken ct = default) => Task.CompletedTask;
    public Task CaptureScreenshotAsync(string outputPngPath, CancellationToken ct = default) => Task.CompletedTask;
    public Task SelectAudioTrackAsync(int? trackId, CancellationToken ct = default) => Task.CompletedTask;
    public Task SelectSubtitleTrackAsync(int? trackId, CancellationToken ct = default) => Task.CompletedTask;
    public Task AddExternalSubtitleAsync(string filePath, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetSubtitleStyleAsync(SubtitleStyleOptions style, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetSubtitleDelayAsync(TimeSpan delay, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetAudioDelayAsync(TimeSpan delay, CancellationToken ct = default) => Task.CompletedTask;
    public Task ApplyAudioDirectiveAsync(AudioMixDirective directive, CancellationToken ct = default) => Task.CompletedTask;
    public Task<PlaybackStatsSnapshot> GetStatsAsync(CancellationToken ct = default) => Task.FromResult(PlaybackStatsSnapshot.Empty);
    public void Dispose() { State = PanePlaybackState.Disposed; }
    public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}

public sealed class LayoutGridModelTests
{
    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(3, 1, true)]
    [InlineData(1, 3, true)]
    [InlineData(2, 2, true)]
    [InlineData(3, 3, true)]
    [InlineData(9, 1, true)]
    [InlineData(1, 9, true)]
    [InlineData(4, 2, true)]
    [InlineData(4, 3, false)]
    [InlineData(4, 4, false)]
    [InlineData(3, 4, false)]
    [InlineData(0, 1, false)]
    [InlineData(10, 1, false)]
    public void IsValidDimensions_EnforcesMaxNineCells(int cols, int rows, bool expected)
    {
        Assert.Equal(expected, LayoutGridModel.IsValidDimensions(cols, rows));
    }

    [Fact]
    public void ApplyDimensions_PreservesCellZeroContinuously_AndSwitchesToMultiView()
    {
        var originalPane = new FakeMediaPane(PaneKind.LocalMpv, new MediaSource(MediaSourceKind.LocalFile, @"C:\video.mkv"));
        var layout = new LayoutGridModel(originalPane);

        Assert.Equal(ViewMode.Single, layout.Mode);

        var transition = layout.ApplyDimensions(2, 2, () => new FakeMediaPane());

        Assert.Equal(ViewMode.Single, transition.PreviousMode);
        Assert.Equal(ViewMode.MultiView, transition.CurrentMode);
        Assert.True(transition.AudioModeSwitchedToShared);
        Assert.Equal(4, layout.TotalCells);
        Assert.Same(originalPane, layout.Cells[0].Pane);
        Assert.All(layout.Cells.Skip(1), slot => Assert.Equal(PaneKind.EmptySlot, slot.Pane.Kind));
    }

    [Fact]
    public void ApplyDimensions_ReturnTo1x1_RestoresSingleModeAndReturnsRemovedPanes()
    {
        var p0 = new FakeMediaPane(PaneKind.LocalMpv);
        var layout = new LayoutGridModel(p0);
        layout.ApplyDimensions(3, 1, () => new FakeMediaPane());

        var transition = layout.ApplyDimensions(1, 1, () => new FakeMediaPane());

        Assert.Equal(ViewMode.MultiView, transition.PreviousMode);
        Assert.Equal(ViewMode.Single, transition.CurrentMode);
        Assert.Equal(2, transition.RemovedPanes.Count);
        Assert.Same(p0, layout.Cells[0].Pane);
    }

    [Fact]
    public void CloseCell_WhenTwoCellsRemain_ReturnsAutomaticallyToSingleMode()
    {
        var p0 = new FakeMediaPane(PaneKind.LocalMpv);
        var p1 = new FakeMediaPane(PaneKind.YtDlpMpv);
        var layout = new LayoutGridModel(p0);
        layout.ApplyDimensions(2, 1, () => p1);

        var result = layout.CloseCell(0, compactGrid: true, () => new FakeMediaPane());

        Assert.Equal(ViewMode.Single, result.CurrentMode);
        Assert.Single(layout.Cells);
        Assert.Same(p1, layout.Cells[0].Pane);
        Assert.Single(result.RemovedPanes);
        Assert.Same(p0, result.RemovedPanes[0]);
    }

    [Fact]
    public void SwapCells_SwapsPanesAndFollowsFocusWithoutInterruption()
    {
        var p0 = new FakeMediaPane(PaneKind.LocalMpv);
        var p1 = new FakeMediaPane(PaneKind.YtDlpMpv);
        var p2 = new FakeMediaPane(PaneKind.EmptySlot);
        var p3 = new FakeMediaPane(PaneKind.WebView2Embed);
        var q = new Queue<IMediaPane>([p1, p2, p3]);

        var layout = new LayoutGridModel(p0);
        layout.ApplyDimensions(2, 2, () => q.Dequeue());
        layout.SetFocus(1);

        Assert.True(layout.SwapCells(1, 3));
        Assert.Same(p3, layout.Cells[1].Pane);
        Assert.Same(p1, layout.Cells[3].Pane);
        Assert.Equal(3, layout.FocusedCellIndex);
        Assert.False(layout.SwapCells(2, 2));
    }

    [Theory]
    [InlineData("https://holodex.net/watch/AbCdEf12345", "AbCdEf12345")]
    [InlineData("/watch/AbCdEf12345?t=30", "AbCdEf12345")]
    [InlineData("https://www.youtube.com/watch?v=AbCdEf12345", "AbCdEf12345")]
    public void HolodexUrlHelper_ExtractsVideoId(string input, string expectedId)
    {
        Assert.True(HolodexUrlHelper.TryExtractVideoId(input, out var id));
        Assert.Equal(expectedId, id);
    }

    [Fact]
    public void HolodexApiClient_ParsesLiveJsonResponse()
    {
        const string json = """
        [
          {
            "id": "AbCdEf12345",
            "title": "Test VTuber Live",
            "type": "stream",
            "status": "live",
            "live_viewers": 12345,
            "channel": { "id": "UC123", "name": "TestCh", "english_name": "Test Channel", "org": "Hololive" }
          }
        ]
        """;

        var items = HolodexApiClient.ParseVideoListJson(json);
        Assert.Single(items);
        Assert.Equal("AbCdEf12345", items[0].Id);
        Assert.Equal("https://www.youtube.com/watch?v=AbCdEf12345", items[0].YouTubeWatchUrl);
        Assert.True(items[0].IsLive);
        Assert.Contains("12,345", items[0].StatusBadgeText);
    }

    [Fact]
    public void GitHubUpdateService_ParsesReleaseAndComparesSemVer()
    {
        const string releaseJson = """
        {
          "tag_name": "v1.2.0",
          "name": "MultiPlayer v1.2.0",
          "body": "- New features\n- Bug fixes",
          "html_url": "https://github.com/SmallTyrant/MultiPlayer/releases/tag/v1.2.0",
          "draft": false,
          "prerelease": false,
          "published_at": "2026-12-29T00:00:00Z",
          "assets": [
            {
              "name": "MultiPlayer-v1.2.0-win-x64-portable.zip",
              "browser_download_url": "https://github.com/SmallTyrant/MultiPlayer/releases/download/v1.2.0/MultiPlayer-v1.2.0-win-x64-portable.zip"
            }
          ]
        }
        """;

        var rel = GitHubUpdateService.ParseLatestReleaseJson(releaseJson);
        Assert.NotNull(rel);
        Assert.Equal("v1.2.0", rel!.TagName);
        Assert.Equal(new Version(1, 2, 0), rel.ParsedVersion);
        Assert.EndsWith(".zip", rel.PortableZipDownloadUrl);

        var current = GitHubUpdateService.ParseVersion("1.0.1+abc1234");
        Assert.NotNull(current);
        Assert.True(rel.ParsedVersion > current);
        Assert.False(GitHubUpdateService.ParseVersion("v1.2.0")! > rel.ParsedVersion);
    }

    [Fact]
    public void SubtitleLoaderService_ConvertsSamiAndLrcAndFindsMatchingSubtitles()
    {
        const string sami = """
        <SAMI>
        <BODY>
        <SYNC Start=1000><P Class=KRCC>안녕하세요<br>첫 번째 자막
        <SYNC Start=3500><P Class=KRCC>&nbsp;
        <SYNC Start=5000><P Class=KRCC>두 번째 자막
        </BODY>
        </SAMI>
        """;

        string srtFromSami = SubtitleLoaderService.ConvertSamiToSrt(sami);
        Assert.Contains("00:00:01,000 --> 00:00:03,500", srtFromSami);
        Assert.Contains("안녕하세요", srtFromSami);
        Assert.Contains("첫 번째 자막", srtFromSami);
        Assert.Contains("두 번째 자막", srtFromSami);

        const string lrc = """
        [00:02.50]첫 번째 가사
        [00:06.25][00:12.00]반복 가사
        """;
        string srtFromLrc = SubtitleLoaderService.ConvertLrcToSrt(lrc);
        Assert.Contains("00:00:02,500 --> 00:00:06,250", srtFromLrc);
        Assert.Contains("첫 번째 가사", srtFromLrc);
        Assert.Contains("00:00:12,000 -->", srtFromLrc);

        string tempDir = Path.Combine(Path.GetTempPath(), "multiplayer-sub-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            string videoPath = Path.Combine(tempDir, "Episode01.mkv");
            string smiPath = Path.Combine(tempDir, "Episode01.smi");
            string lrcPath = Path.Combine(tempDir, "Episode01.lrc");
            File.WriteAllText(videoPath, "");
            File.WriteAllText(smiPath, sami);
            File.WriteAllText(lrcPath, lrc);

            var matches = SubtitleLoaderService.FindMatchingSubtitles(videoPath);
            Assert.Equal(2, matches.Count);
            Assert.Equal(smiPath, matches[0]);
            Assert.Equal(lrcPath, matches[1]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SubtitleLoaderService_MatchesFuzzyReleaseTagsAndSequentialEpisodeNumbers()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "multiplayer-sub-fuzzy-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);

            // Case 1: Slight release-group typo ([Leopard-Raws] vs [Leopard-Raw]) + must NOT match Episode 02!
            string vid01 = Path.Combine(tempDir, "[Leopard-Raws] Sample Anime - 01 RAW (MX 1280x720 x264 AAC).mp4");
            string sub01 = Path.Combine(tempDir, "[Leopard-Raw] Sample Anime - 01 RAW (MX 1280x720 x264 AAC).SMI");
            string sub02 = Path.Combine(tempDir, "[Leopard-Raws] Sample Anime - 02 RAW (MX 1280x720 x264 AAC).SMI");
            File.WriteAllText(vid01, "");
            File.WriteAllText(sub01, "<SAMI><BODY><SYNC Start=1000><P>EP1</BODY></SAMI>");
            File.WriteAllText(sub02, "<SAMI><BODY><SYNC Start=1000><P>EP2</BODY></SAMI>");

            var fuzzyMatches = SubtitleLoaderService.FindMatchingSubtitles(vid01);
            Assert.Single(fuzzyMatches);
            Assert.Equal(sub01, fuzzyMatches[0]);

            // Case 2: Different filenames matched by episode number / sequential order in a separate folder
            string seqDir = Path.Combine(tempDir, "seq");
            Directory.CreateDirectory(seqDir);
            string v1 = Path.Combine(seqDir, "Movie_Part_01.mkv");
            string v2 = Path.Combine(seqDir, "Movie_Part_02.mkv");
            string s1 = Path.Combine(seqDir, "KoreanSub_1.srt");
            string s2 = Path.Combine(seqDir, "KoreanSub_2.srt");
            File.WriteAllText(v1, "");
            File.WriteAllText(v2, "");
            File.WriteAllText(s1, "1\n00:00:01,000 --> 00:00:02,000\nOne");
            File.WriteAllText(s2, "1\n00:00:01,000 --> 00:00:02,000\nTwo");

            var m1 = SubtitleLoaderService.FindMatchingSubtitles(v1);
            var m2 = SubtitleLoaderService.FindMatchingSubtitles(v2);
            Assert.Equal(s1, m1[0]);
            Assert.Equal(s2, m2[0]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}

public sealed class AudioMixerPolicyTests
{
    [Fact]
    public void ExclusiveMode_DowngradesToSharedInMultiView_AndAppliesSoftLimiter()
    {
        var policy = new AudioMixerPolicy
        {
            PreferredSingleModeOutput = AudioOutputMode.WasapiExclusive,
            EnableSoftLimiter = true,
            EnableAutoGainInMultiView = true
        };

        Assert.Equal(AudioOutputMode.WasapiExclusive, policy.ResolveEffectiveOutputMode(1));
        Assert.Equal(AudioOutputMode.WasapiShared, policy.ResolveEffectiveOutputMode(2));

        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var directives = policy.ComputeDirectives(2, [
            (id1, new AudioPaneState(100, false, false), true),
            (id2, new AudioPaneState(100, false, false), true)
        ]);

        Assert.Equal(AudioOutputMode.WasapiShared, directives[id1].OutputMode);
        Assert.True(directives[id1].EnableSoftLimiter);
        Assert.False(directives[id1].EffectiveMute);
        Assert.False(directives[id2].EffectiveMute);
        Assert.True(directives[id1].AutoGainScale < 1.0);
    }

    [Fact]
    public void SoloMode_MutesOtherPanes_AndTwoPanePanSeparatesLeftRight()
    {
        var policy = new AudioMixerPolicy
        {
            EnableTwoPaneStereoPan = true
        };

        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var directives = policy.ComputeDirectives(2, [
            (id1, new AudioPaneState(100, false, true), true),
            (id2, new AudioPaneState(100, false, false), true)
        ]);

        Assert.False(directives[id1].EffectiveMute);
        Assert.True(directives[id2].EffectiveMute);
        Assert.Equal(-1.0, directives[id1].StereoPan);
        Assert.Equal(1.0, directives[id2].StereoPan);
    }
}

public sealed class YouTubeAndStoreTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=1m30s", "dQw4w9WgXcQ", 90)]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?t=45", "dQw4w9WgXcQ", 45)]
    [InlineData("https://www.youtube.com/shorts/dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    [InlineData("https://www.youtube.com/live/dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    public void YouTubeUrlParser_ParsesAllFormats(string url, string expectedId, int? expectedStart)
    {
        Assert.True(YouTubeUrlParser.TryParse(url, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal(expectedId, parsed!.VideoId);
        Assert.Equal(expectedStart, parsed.StartSeconds);
        Assert.Contains($"embed/{expectedId}", parsed.OfficialEmbedUrl);
    }

    [Fact]
    public void AdaptiveQualityCap_DefaultsToHighestResolutionAcrossAllSplitCounts()
    {
        Assert.Equal(0, YouTubeUrlParser.DetermineAdaptiveQualityCap(1, VideoQualityCap.Original));
        Assert.Equal(0, YouTubeUrlParser.DetermineAdaptiveQualityCap(4, VideoQualityCap.Original));
        Assert.Equal(0, YouTubeUrlParser.DetermineAdaptiveQualityCap(6, VideoQualityCap.Original));
        Assert.Equal(0, YouTubeUrlParser.DetermineAdaptiveQualityCap(9, VideoQualityCap.Original));
        Assert.Equal(1080, YouTubeUrlParser.DetermineAdaptiveQualityCap(9, VideoQualityCap.Max1080p));
        Assert.Equal(720, YouTubeUrlParser.DetermineAdaptiveQualityCap(4, VideoQualityCap.Max720p));
    }

    [Fact]
    public async Task PresetAndLocalization_RoundTripWorks()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "multiplayer-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonSettingsStore(tempDir);
            var p0 = new FakeMediaPane(PaneKind.YtDlpMpv, new MediaSource(MediaSourceKind.YouTubeUrl, "https://youtu.be/dQw4w9WgXcQ", "Test YT"));
            var layout = new LayoutGridModel(p0);
            layout.ApplyDimensions(2, 1, () => new FakeMediaPane());
            var preset = layout.ExportPreset("WorkSpace");

            await store.SavePresetAsync(preset);
            var loaded = await store.LoadPresetsAsync();

            Assert.Single(loaded);
            Assert.Equal("WorkSpace", loaded[0].Name);
            Assert.Equal(2, loaded[0].Columns);
            Assert.Equal("https://youtu.be/dQw4w9WgXcQ", loaded[0].Cells[0].Location);

            var i18n = new EmbeddedLocalizationService("ko-KR");
            Assert.Equal("화면 분할", i18n.Get("MenuSplitScreen"));
            i18n.SetCulture("en-US");
            Assert.Equal("Split Screen", i18n.Get("MenuSplitScreen"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SamiConverter_PreservesFontColorsAndInlineFormatting_AndAutoClosesUnclosedTags()
    {
        const string coloredSami = """
        <SAMI>
        <BODY>
        <SYNC Start=1000><P Class=KRCC><font color=ffcc00><b>노란 굵은 대사</b></font><br><font color="#80DEEA">하늘색 미닫힘 대사
        <SYNC Start=4000><P Class=KRCC>&nbsp;
        <SYNC Start=5000><P Class=KRCC><FONT COLOR='yellow'><i>두 번째 컬러 대사</i></FONT>
        </BODY>
        </SAMI>
        """;

        string srt = SubtitleLoaderService.ConvertSamiToSrt(coloredSami);
        Assert.Contains("<font color=\"#ffcc00\"><b>노란 굵은 대사</b></font>", srt);
        Assert.Contains("<font color=\"#80DEEA\">하늘색 미닫힘 대사</font>", srt);
        Assert.Contains("<font color=\"yellow\"><i>두 번째 컬러 대사</i></font>", srt);
        Assert.DoesNotContain("&nbsp;", srt);
    }

    [Fact]
    public void SubtitleLoaderService_PreservesHtmlEncodedAngleBracketDialogueInSami()
    {
        const string sami = """
        <SAMI>
        <BODY>
        <SYNC Start=1000><P Class=KRCC>&lt;전화벨 소리&gt;
        <SYNC Start=3000><P Class=KRCC>&nbsp;
        <SYNC Start=4000><P Class=KRCC><font color="#80DEEA">&lt;BGM: 오프닝&gt;</font>
        </BODY>
        </SAMI>
        """;

        string srt = SubtitleLoaderService.ConvertSamiToSrt(sami);
        Assert.Contains("<전화벨 소리>", srt);
        Assert.Contains("<font color=\"#80DEEA\"><BGM: 오프닝></font>", srt);
    }

    [Fact]
    public void BuildFolderPlaylist_SortsEpisodesInNaturalNumericOrder()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "multiplayer-playlist-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            string ep1 = Path.Combine(tempDir, "Show_Ep1.mkv");
            string ep2 = Path.Combine(tempDir, "Show_Ep2.mkv");
            string ep10 = Path.Combine(tempDir, "Show_Ep10.mkv");
            string sub = Path.Combine(tempDir, "Show_Ep1.srt");
            File.WriteAllText(ep10, "");
            File.WriteAllText(ep1, "");
            File.WriteAllText(ep2, "");
            File.WriteAllText(sub, "");

            var playlist = SubtitleLoaderService.BuildFolderPlaylist(ep2);
            Assert.Equal(3, playlist.Count);
            Assert.Equal(ep1, playlist[0]);
            Assert.Equal(ep2, playlist[1]);
            Assert.Equal(ep10, playlist[2]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GeneralPlayerSettings_AndConcurrentPresetSaves_PersistAtomically()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "multiplayer-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonSettingsStore(tempDir);
            var settings = new AppSettings
            {
                HolodexShowOnStartup = false,
                AllowMultipleInstances = false,
                AutoLoadFolderPlaylist = true,
                PreferredAudioDevice = "wasapi/{1234-5678}",
                EnableAudioBitstreamPassthrough = true
            };
            await store.SaveSettingsAsync(settings);

            var reloaded = await store.LoadSettingsAsync();
            Assert.False(reloaded.HolodexShowOnStartup);
            Assert.False(reloaded.AllowMultipleInstances);
            Assert.True(reloaded.AutoLoadFolderPlaylist);
            Assert.Equal("wasapi/{1234-5678}", reloaded.PreferredAudioDevice);
            Assert.True(reloaded.EnableAudioBitstreamPassthrough);

            // Concurrent SavePresetAsync calls must not lose updates
            var tasks = Enumerable.Range(1, 8).Select(i =>
            {
                var layout = new LayoutGridModel(new FakeMediaPane());
                return store.SavePresetAsync(layout.ExportPreset($"Preset_{i}"));
            });
            await Task.WhenAll(tasks);

            var presets = await store.LoadPresetsAsync();
            Assert.Equal(8, presets.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
