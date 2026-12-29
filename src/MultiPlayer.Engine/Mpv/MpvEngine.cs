using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Models;
using MultiPlayer.Core.Services;

namespace MultiPlayer.Engine.Mpv;

public sealed class MpvEngine : IDisposable, IAsyncDisposable
{
    private readonly IAppLogger _logger;
    private readonly Lock _stateLock = new();
    private readonly CancellationTokenSource _lifetimeCts = new();

    private MpvSafeHandle? _handle;
    private Task? _eventLoopTask;
    private bool _disposed;
    private nint _lastSwapChain;
    private volatile bool _currentAudioExclusive;
    private string? _currentAudioDevice;
    private bool? _currentBitstreamEnabled;
    private string? _pendingExternalAudioUrl;

    public MpvEngine(IAppLogger logger)
    {
        _logger = logger;
    }

    public bool IsInitialized => _handle is { IsInvalid: false } && !_disposed;
    public nint CurrentSwapChain => _lastSwapChain;
    public bool IsPaused { get; private set; } = true;
    public TimeSpan Position { get; private set; }
    public TimeSpan Duration { get; private set; }
    public bool IsSeekable { get; private set; }
    public double PlaybackSpeed { get; private set; } = 1.0;
    public string? MediaTitle { get; private set; }

    public event EventHandler<nint>? SwapChainChanged;
    public event EventHandler<bool>? PauseChanged;
    public event EventHandler<bool>? BufferingChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler<TimeSpan>? DurationChanged;
    public event EventHandler<string>? MediaTitleChanged;
    public event EventHandler? FileLoaded;
    public event EventHandler? TracksChanged;
    public event EventHandler<(MpvEndFileReason Reason, string? ErrorMessage)>? EndFile;
    public event EventHandler<string>? AudioExclusiveFallbackOccurred;

    public void Initialize(int initialWidth = 1280, int initialHeight = 720, AudioOutputMode initialAudioMode = AudioOutputMode.WasapiShared)
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_handle is not null)
                return;

            nint raw = MpvNative.mpv_create();
            if (raw == nint.Zero)
                throw new InvalidOperationException("Failed to create libmpv instance. Ensure libmpv-2.dll is present.");

            var handle = new MpvSafeHandle(raw);
            try
            {
                int w = Math.Max(2, initialWidth);
                int h = Math.Max(2, initialHeight);

                // D3D11 composition backend for WinUI 3 SwapChainPanel (zero airspace issues, full HW decode & HDR).
                SetOption(handle, "vo", "gpu-next");
                SetOption(handle, "gpu-api", "d3d11");
                SetOption(handle, "gpu-context", "d3d11");
                SetOption(handle, "d3d11-output-mode", "composition");
                SetOption(handle, "d3d11-composition-size", $"{w}x{h}");

                // Core playback stability and behavior
                SetOption(handle, "idle", "yes");
                SetOption(handle, "keep-open", "yes");
                SetOption(handle, "force-window", "yes");
                SetOption(handle, "osd-level", "0");
                SetOption(handle, "osc", "no");
                SetOption(handle, "input-default-bindings", "no");
                SetOption(handle, "input-vo-keyboard", "no");
                SetOption(handle, "ytdl", "no");
                SetOption(handle, "config", "no");
                SetOption(handle, "load-scripts", "no");
                // External subtitles are discovered & converted (SAMI/LRC/CP949 -> UTF-8) by SubtitleLoaderService on FileLoaded,
                // avoiding duplicate garbled-CP949 + UTF-8 tracks from mpv's raw fuzzy auto-loader.
                SetOption(handle, "sub-auto", "no");
                SetOption(handle, "sub-codepage", "utf8:cp949");
                SetOption(handle, "secondary-sub-pos", "8");
                SetOption(handle, "sub-font", "Malgun Gothic");
                SetOption(handle, "sub-font-size", "52");
                SetOption(handle, "sub-bold", "yes");
                SetOption(handle, "sub-border-size", "2.5");
                SetOption(handle, "sub-shadow-offset", "1.0");
                SetOption(handle, "sub-pos", "98");
                SetOption(handle, "audio-pitch-correction", "yes");
                SetOption(handle, "volume-max", "250");
                SetOption(handle, "ao", "wasapi");
                _currentAudioExclusive = initialAudioMode == AudioOutputMode.WasapiExclusive;
                SetOption(handle, "audio-exclusive", _currentAudioExclusive ? "yes" : "no");
                SetOption(handle, "hwdec", "auto-safe");
                SetOption(handle, "scale", "spline36");
                SetOption(handle, "cscale", "spline36");
                SetOption(handle, "dscale", "mitchell");
                SetOption(handle, "tone-mapping", "bt.2446a");
                SetOption(handle, "hdr-compute-peak", "yes");
                SetOption(handle, "screenshot-format", "png");
                SetOption(handle, "screenshot-png-compression", "7");
                SetOption(handle, "screenshot-high-bit-depth", "yes");
                SetOption(handle, "cache", "yes");
                SetOption(handle, "demuxer-max-bytes", "128MiB");
                SetOption(handle, "demuxer-max-back-bytes", "32MiB");

                MpvNative.mpv_request_log_messages(handle, "warn");

                int err = MpvNative.mpv_initialize(handle);
                if (err < 0)
                    throw new InvalidOperationException($"mpv_initialize failed: {MpvNative.GetErrorString(err)}");

                MpvNative.mpv_observe_property(handle, 1, "display-swapchain", MpvFormat.Int64);
                MpvNative.mpv_observe_property(handle, 2, "time-pos", MpvFormat.Double);
                MpvNative.mpv_observe_property(handle, 3, "duration", MpvFormat.Double);
                MpvNative.mpv_observe_property(handle, 4, "pause", MpvFormat.Flag);
                MpvNative.mpv_observe_property(handle, 5, "paused-for-cache", MpvFormat.Flag);
                MpvNative.mpv_observe_property(handle, 6, "seekable", MpvFormat.Flag);
                MpvNative.mpv_observe_property(handle, 7, "media-title", MpvFormat.String);
                MpvNative.mpv_observe_property(handle, 8, "track-list/count", MpvFormat.Int64);

                _handle = handle;
                CheckSwapChainPointer(handle);
                _eventLoopTask = Task.Factory.StartNew(
                    () => RunEventLoop(handle, _lifetimeCts.Token),
                    _lifetimeCts.Token,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
    }

    public void ResizeComposition(int pixelWidth, int pixelHeight)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        int w = Math.Max(2, pixelWidth);
        int h = Math.Max(2, pixelHeight);
        MpvNative.mpv_set_property_string(handle, "d3d11-composition-size", $"{w}x{h}");
    }

    public void LoadFile(
        string uriOrPath,
        string? externalAudioUrl = null,
        TimeSpan? startPosition = null,
        bool autoPlay = true,
        string? userAgent = null,
        string? referer = null)
    {
        var handle = GetValidHandle();
        if (handle is null) return;

        if (!string.IsNullOrWhiteSpace(userAgent))
            MpvNative.mpv_set_property_string(handle, "user-agent", userAgent);
        if (!string.IsNullOrWhiteSpace(referer))
            MpvNative.mpv_set_property_string(handle, "referrer", referer);

        // Pass split YouTube audio stream cleanly via MPV_FORMAT_NODE_ARRAY on "audio-files"
        // (avoids all delimiter/escaping breakage from '=', '%', ',' in YouTube URLs).
        _pendingExternalAudioUrl = string.IsNullOrWhiteSpace(externalAudioUrl) ? null : externalAudioUrl;
        int audioArrErr = MpvNative.SetPropertyStringArray(
            handle,
            "audio-files",
            _pendingExternalAudioUrl is not null ? [_pendingExternalAudioUrl] : []);
        if (audioArrErr < 0)
        {
            _logger.Warn("MpvEngine", $"SetPropertyStringArray('audio-files') returned {MpvNative.GetErrorString(audioArrErr)}");
        }

        MpvNative.mpv_set_property_string(handle, "aid", "auto");
        // Reset per-file transient sync & A-B loop state so offsets from a previous video never pollute the next video.
        MpvNative.SetPropertyDouble(handle, "sub-delay", 0.0);
        MpvNative.SetPropertyDouble(handle, "audio-delay", 0.0);
        MpvNative.mpv_set_property_string(handle, "ab-loop-a", "no");
        MpvNative.mpv_set_property_string(handle, "ab-loop-b", "no");
        MpvNative.mpv_set_property_string(handle, "secondary-sid", "no");
        MpvNative.SetPropertyFlag(handle, "pause", !autoPlay);

        int err;
        if (startPosition is { TotalSeconds: > 0.5 } start)
        {
            string startOpt = $"start={start.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}";
            err = MpvNative.Command(handle, "loadfile", uriOrPath, "replace", "-1", startOpt);
        }
        else
        {
            err = MpvNative.Command(handle, "loadfile", uriOrPath, "replace");
        }

        if (err < 0)
        {
            _logger.Error("MpvEngine", $"loadfile failed ({err}): {MpvNative.GetErrorString(err)}");
            throw new InvalidOperationException($"Failed to load media: {MpvNative.GetErrorString(err)}");
        }
    }

    public void SetPaused(bool paused)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        MpvNative.SetPropertyFlag(handle, "pause", paused);
    }

    public void Stop()
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        MpvNative.Command(handle, "stop");
    }

    public void Seek(TimeSpan target, SeekMode mode)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        string sec = target.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        string modeArg = mode == SeekMode.Absolute ? "absolute" : "relative";
        MpvNative.Command(handle, "seek", sec, modeArg);
    }

    public void StepFrame(int deltaFrames)
    {
        var handle = GetValidHandle();
        if (handle is null || deltaFrames == 0) return;
        string cmd = deltaFrames > 0 ? "frame-step" : "frame-back-step";
        int count = Math.Min(Math.Abs(deltaFrames), 10);
        for (int i = 0; i < count; i++)
        {
            MpvNative.Command(handle, cmd);
        }
    }

    public void SetSpeed(double speed)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        double clamped = Math.Clamp(speed, 0.25, 4.0);
        PlaybackSpeed = clamped;
        MpvNative.SetPropertyDouble(handle, "speed", clamped);
    }

    public void SetAbLoop(TimeSpan? pointA, TimeSpan? pointB)
    {
        var handle = GetValidHandle();
        if (handle is null) return;

        if (pointA is { } a)
            MpvNative.SetPropertyDouble(handle, "ab-loop-a", a.TotalSeconds);
        else
            MpvNative.mpv_set_property_string(handle, "ab-loop-a", "no");

        if (pointB is { } b)
            MpvNative.SetPropertyDouble(handle, "ab-loop-b", b.TotalSeconds);
        else
            MpvNative.mpv_set_property_string(handle, "ab-loop-b", "no");
    }

    public void ApplyVideoTransform(VideoTransformOptions options)
    {
        var handle = GetValidHandle();
        if (handle is null) return;

        int rot = ((options.RotationDegrees % 360) + 360) % 360;
        MpvNative.SetPropertyInt64(handle, "video-rotate", rot);
        MpvNative.SetPropertyFlag(handle, "deinterlace", options.Deinterlace);

        // Horizontal flip via lavfi hflip filter
        MpvNative.mpv_set_property_string(handle, "vf", options.FlipHorizontal ? "hflip" : string.Empty);

        switch (options.AspectRatio)
        {
            case AspectRatioMode.Auto:
                MpvNative.mpv_set_property_string(handle, "video-aspect-override", "-1");
                MpvNative.SetPropertyDouble(handle, "panscan", 0.0);
                MpvNative.SetPropertyDouble(handle, "video-zoom", 0.0);
                break;
            case AspectRatioMode.Ratio16x9:
                MpvNative.mpv_set_property_string(handle, "video-aspect-override", "16:9");
                MpvNative.SetPropertyDouble(handle, "panscan", 0.0);
                MpvNative.SetPropertyDouble(handle, "video-zoom", 0.0);
                break;
            case AspectRatioMode.Ratio4x3:
                MpvNative.mpv_set_property_string(handle, "video-aspect-override", "4:3");
                MpvNative.SetPropertyDouble(handle, "panscan", 0.0);
                MpvNative.SetPropertyDouble(handle, "video-zoom", 0.0);
                break;
            case AspectRatioMode.Fill:
                MpvNative.mpv_set_property_string(handle, "video-aspect-override", "-1");
                MpvNative.SetPropertyDouble(handle, "panscan", 1.0);
                MpvNative.SetPropertyDouble(handle, "video-zoom", 0.0);
                break;
            case AspectRatioMode.Zoom:
                MpvNative.mpv_set_property_string(handle, "video-aspect-override", "-1");
                MpvNative.SetPropertyDouble(handle, "panscan", 0.0);
                MpvNative.SetPropertyDouble(handle, "video-zoom", 0.25);
                break;
        }
    }

    public void ApplyVideoQuality(VideoQualityOptions options)
    {
        var handle = GetValidHandle();
        if (handle is null) return;

        string hwdec = options.HwDecode switch
        {
            HwDecodeMode.D3D11Va => "d3d11va",
            HwDecodeMode.Nvdec => "nvdec",
            HwDecodeMode.Disabled => "no",
            _ => "auto-safe"
        };
        MpvNative.mpv_set_property_string(handle, "hwdec", hwdec);

        string scaler = options.Scaler switch
        {
            VideoScalerPreset.EwaLanczos => "ewa_lanczos",
            VideoScalerPreset.Bilinear => "bilinear",
            _ => "spline36"
        };
        MpvNative.mpv_set_property_string(handle, "scale", scaler);
        MpvNative.mpv_set_property_string(handle, "cscale", scaler);

        if (options.HdrMode == HdrOutputMode.Passthrough)
        {
            MpvNative.mpv_set_property_string(handle, "target-colorspace-hint", "yes");
            MpvNative.mpv_set_property_string(handle, "tone-mapping", "clip");
        }
        else
        {
            MpvNative.mpv_set_property_string(handle, "target-colorspace-hint", "no");
            MpvNative.mpv_set_property_string(handle, "tone-mapping", "bt.2446a");
        }
    }

    public void CaptureScreenshot(string outputPngPath)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        string? dir = Path.GetDirectoryName(outputPngPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        int err = MpvNative.Command(handle, "screenshot-to-file", outputPngPath, "subtitles");
        if (err < 0)
            throw new InvalidOperationException($"Screenshot failed: {MpvNative.GetErrorString(err)}");
    }

    public void SelectAudioTrack(int? trackId)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        MpvNative.mpv_set_property_string(handle, "aid", trackId is { } id ? id.ToString(CultureInfo.InvariantCulture) : "no");
    }

    public void SelectSubtitleTrack(int? trackId)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        if (trackId is { } id)
        {
            // mpv cannot assign the same track ID to both primary sid and secondary-sid simultaneously.
            if (GetSecondarySubtitleTrackId() == id)
                MpvNative.mpv_set_property_string(handle, "secondary-sid", "no");
            MpvNative.mpv_set_property_string(handle, "sid", id.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            MpvNative.mpv_set_property_string(handle, "sid", "no");
        }
    }

    public int? GetSecondarySubtitleTrackId()
    {
        var handle = GetValidHandle();
        if (handle is null) return null;
        string? raw = MpvNative.GetPropertyString(handle, "secondary-sid");
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && id > 0 ? id : null;
    }

    public void SelectSecondarySubtitleTrack(int? trackId)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        if (trackId is { } id)
        {
            string? primaryRaw = MpvNative.GetPropertyString(handle, "sid");
            if (int.TryParse(primaryRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int primaryId) && primaryId == id)
            {
                // Avoid conflict if user picks the already-active primary track as secondary
                return;
            }
            MpvNative.mpv_set_property_string(handle, "secondary-sid", id.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            MpvNative.mpv_set_property_string(handle, "secondary-sid", "no");
        }
    }

    public void AddExternalSubtitle(string filePath, bool selectImmediately = true, bool alreadyPrepared = false)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        string prepared = alreadyPrepared ? filePath : SubtitleLoaderService.PrepareSubtitleForPlayback(filePath);
        MpvNative.Command(handle, "sub-add", prepared, selectImmediately ? "select" : "auto");
    }

    public static IReadOnlyList<AudioDeviceInfo> ProbeAudioDevices(IAppLogger logger)
    {
        nint raw = MpvNative.mpv_create();
        if (raw == nint.Zero)
            return [new AudioDeviceInfo("auto", "시스템 기본 출력 장치 (자동)")];

        using var handle = new MpvSafeHandle(raw);
        try
        {
            MpvNative.mpv_set_option_string(handle, "vo", "null");
            MpvNative.mpv_set_option_string(handle, "ao", "wasapi");
            MpvNative.mpv_set_option_string(handle, "config", "no");
            MpvNative.mpv_set_option_string(handle, "load-scripts", "no");
            MpvNative.mpv_set_option_string(handle, "ytdl", "no");
            if (MpvNative.mpv_initialize(handle) < 0)
                return [new AudioDeviceInfo("auto", "시스템 기본 출력 장치 (자동)")];

            return ParseAudioDeviceList(MpvNative.GetPropertyString(handle, "audio-device-list"), logger);
        }
        catch (Exception ex)
        {
            logger.Warn("MpvEngine", $"Failed to probe audio devices: {ex.Message}");
            return [new AudioDeviceInfo("auto", "시스템 기본 출력 장치 (자동)")];
        }
    }

    public IReadOnlyList<AudioDeviceInfo> GetAudioDevices()
    {
        var handle = GetValidHandle();
        if (handle is null)
            return [new AudioDeviceInfo("auto", "시스템 기본 출력 장치 (자동)")];

        return ParseAudioDeviceList(MpvNative.GetPropertyString(handle, "audio-device-list"), _logger);
    }

    private static IReadOnlyList<AudioDeviceInfo> ParseAudioDeviceList(string? json, IAppLogger logger)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [new AudioDeviceInfo("auto", "시스템 기본 출력 장치 (자동)")];

        var list = new List<AudioDeviceInfo>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    string name = el.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "";
                    string desc = el.TryGetProperty("description", out var dp) ? dp.GetString() ?? name : name;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    if (string.Equals(name, "auto", StringComparison.OrdinalIgnoreCase))
                    {
                        list.Add(new AudioDeviceInfo("auto", "시스템 기본 출력 장치 (자동)"));
                    }
                    else if (name.StartsWith("wasapi/", StringComparison.OrdinalIgnoreCase))
                    {
                        list.Add(new AudioDeviceInfo(name, desc));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.Warn("MpvEngine", $"Failed to parse audio-device-list: {ex.Message}");
        }

        if (list.Count == 0)
            list.Add(new AudioDeviceInfo("auto", "시스템 기본 출력 장치 (자동)"));

        return list;
    }

    public void SetAudioDevice(string? deviceId)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        string target = string.IsNullOrWhiteSpace(deviceId) ? "auto" : deviceId.Trim();
        if (string.Equals(_currentAudioDevice, target, StringComparison.OrdinalIgnoreCase))
            return;
        _currentAudioDevice = target;
        MpvNative.mpv_set_property_string(handle, "audio-device", target);
    }

    public void SetAudioBitstreamPassthrough(bool enabled)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        if (_currentBitstreamEnabled == enabled)
            return;
        _currentBitstreamEnabled = enabled;
        MpvNative.mpv_set_property_string(handle, "audio-spdif", enabled ? "ac3,eac3,dts,dts-hd,truehd" : string.Empty);
    }

    public void ApplySubtitleStyle(SubtitleStyleOptions style)
    {
        var handle = GetValidHandle();
        if (handle is null) return;

        MpvNative.SetPropertyDouble(handle, "sub-delay", style.Delay.TotalSeconds);
        MpvNative.SetPropertyDouble(handle, "sub-scale", Math.Clamp(style.Scale, 0.3, 3.0));
        MpvNative.SetPropertyInt64(handle, "sub-font-size", Math.Clamp(style.FontSize, 16, 140));
        MpvNative.SetPropertyFlag(handle, "sub-bold", style.Bold);
        MpvNative.SetPropertyDouble(handle, "sub-border-size", Math.Clamp(style.BorderSizePx, 0.0, 12.0));
        MpvNative.SetPropertyDouble(handle, "sub-shadow-offset", Math.Clamp(style.ShadowOffsetPx, 0.0, 10.0));
        MpvNative.SetPropertyInt64(handle, "sub-pos", Math.Clamp(style.VerticalPositionPercent, 10, 100));

        if (!string.IsNullOrWhiteSpace(style.FontFamily))
            MpvNative.mpv_set_property_string(handle, "sub-font", style.FontFamily);

        if (!string.IsNullOrWhiteSpace(style.TextColorHex))
            MpvNative.mpv_set_property_string(handle, "sub-color", style.TextColorHex);

        if (!string.IsNullOrWhiteSpace(style.BorderColorHex))
            MpvNative.mpv_set_property_string(handle, "sub-border-color", style.BorderColorHex);

        MpvNative.mpv_set_property_string(handle, "sub-back-color", style.OpaqueBackgroundBox ? "#99000000" : "#00000000");
        MpvNative.mpv_set_property_string(handle, "sub-ass-override", style.OverrideAssStyle ? "force" : "scale");
    }

    public void SetSubtitleDelay(TimeSpan delay)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        MpvNative.SetPropertyDouble(handle, "sub-delay", delay.TotalSeconds);
    }

    public void SetAudioDelay(TimeSpan delay)
    {
        var handle = GetValidHandle();
        if (handle is null) return;
        MpvNative.SetPropertyDouble(handle, "audio-delay", delay.TotalSeconds);
    }

    public void ApplyAudioDirective(AudioMixDirective directive)
    {
        var handle = GetValidHandle();
        if (handle is null) return;

        bool wantExclusive = directive.OutputMode == AudioOutputMode.WasapiExclusive;
        if (wantExclusive != _currentAudioExclusive)
        {
            _currentAudioExclusive = wantExclusive;
            MpvNative.mpv_set_property_string(handle, "audio-exclusive", wantExclusive ? "yes" : "no");
            // Reload audio output so WASAPI Exclusive/Shared change takes effect immediately.
            MpvNative.Command(handle, "ao-reload");
        }

        MpvNative.SetPropertyFlag(handle, "mute", directive.EffectiveMute);
        MpvNative.SetPropertyDouble(handle, "volume", directive.EffectiveVolumePercent);

        string af = MpvAudioFilterBuilder.BuildFilterGraph(directive);
        MpvNative.mpv_set_property_string(handle, "af", af);
    }

    public (IReadOnlyList<MediaTrackInfo> Audio, IReadOnlyList<MediaTrackInfo> Subtitle) GetTrackList()
    {
        var handle = GetValidHandle();
        if (handle is null)
            return ([], []);

        string? json = MpvNative.GetPropertyString(handle, "track-list");
        if (string.IsNullOrWhiteSpace(json))
            return ([], []);

        var audio = new List<MediaTrackInfo>();
        var subtitle = new List<MediaTrackInfo>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return ([], []);

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                string type = item.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "";
                if (type is not ("audio" or "sub"))
                    continue;

                int id = item.TryGetProperty("id", out var idp) && idp.TryGetInt32(out int v) ? v : 0;
                string? title = item.TryGetProperty("title", out var t) ? t.GetString() : null;
                string? lang = item.TryGetProperty("lang", out var l) ? l.GetString() : null;
                string? codec = item.TryGetProperty("codec", out var c) ? c.GetString() : null;
                bool selected = item.TryGetProperty("selected", out var sel) && sel.ValueKind == JsonValueKind.True;
                bool external = item.TryGetProperty("external", out var ext) && ext.ValueKind == JsonValueKind.True;

                var info = new MediaTrackInfo(id, type, title, lang, codec, selected, external);
                if (type == "audio") audio.Add(info);
                else subtitle.Add(info);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("MpvEngine", $"Failed to parse track-list JSON: {ex.Message}");
        }

        return (audio, subtitle);
    }

    public PlaybackStatsSnapshot GetStats()
    {
        var handle = GetValidHandle();
        if (handle is null)
            return PlaybackStatsSnapshot.Empty;

        string vCodec = MpvNative.GetPropertyString(handle, "video-codec") ?? "-";
        string aCodec = MpvNative.GetPropertyString(handle, "audio-codec-name") ?? "-";
        MpvNative.TryGetPropertyInt64(handle, "width", out long w);
        MpvNative.TryGetPropertyInt64(handle, "height", out long h);
        MpvNative.TryGetPropertyDouble(handle, "estimated-vf-fps", out double vFps);
        MpvNative.TryGetPropertyDouble(handle, "display-fps", out double dFps);
        MpvNative.TryGetPropertyDouble(handle, "video-bitrate", out double vBitrate);
        MpvNative.TryGetPropertyDouble(handle, "audio-bitrate", out double aBitrate);
        MpvNative.TryGetPropertyInt64(handle, "frame-drop-count", out long dropped);
        string hwActive = MpvNative.GetPropertyString(handle, "hwdec-current") ?? "no";
        string aoDriver = MpvNative.GetPropertyString(handle, "current-ao") ?? "wasapi";
        MpvNative.TryGetPropertyDouble(handle, "demuxer-cache-duration", out double cacheDur);

        return new PlaybackStatsSnapshot(
            VideoCodec: vCodec,
            AudioCodec: aCodec,
            VideoWidth: (int)w,
            VideoHeight: (int)h,
            VideoFps: vFps,
            DisplayFps: dFps,
            VideoBitrateBps: (long)vBitrate,
            AudioBitrateBps: (long)aBitrate,
            DroppedFrames: dropped,
            HwDecodeActive: string.IsNullOrWhiteSpace(hwActive) ? "no" : hwActive,
            AudioOutputDriver: aoDriver,
            IsAudioExclusive: _currentAudioExclusive,
            CacheDurationSeconds: cacheDur);
    }

    private void RunEventLoop(MpvSafeHandle handle, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !handle.IsInvalid)
        {
            nint eventPtr = MpvNative.mpv_wait_event(handle, 0.25);
            if (eventPtr == nint.Zero)
                continue;

            var ev = Marshal.PtrToStructure<MpvEvent>(eventPtr);
            if (ev.EventId == MpvEventId.None)
                continue;

            if (ev.EventId == MpvEventId.Shutdown)
                break;

            try
            {
                HandleEvent(handle, ev);
            }
            catch (Exception ex)
            {
                _logger.Error("MpvEngine", $"Unhandled error in mpv event {ev.EventId}", ex);
            }
        }
    }

    private void HandleEvent(MpvSafeHandle handle, MpvEvent ev)
    {
        switch (ev.EventId)
        {
            case MpvEventId.LogMessage when ev.Data != nint.Zero:
                var log = Marshal.PtrToStructure<MpvEventLogMessage>(ev.Data);
                string prefix = Marshal.PtrToStringUTF8(log.Prefix) ?? "mpv";
                string text = (Marshal.PtrToStringUTF8(log.Text) ?? "").Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    if (log.LogLevel <= 20) _logger.Error($"mpv:{prefix}", text);
                    else _logger.Warn($"mpv:{prefix}", text);

                    // Automatic WASAPI Exclusive -> Shared recovery if exclusive device lock fails
                    if (_currentAudioExclusive &&
                        log.LogLevel <= 30 &&
                        prefix.Contains("wasapi", StringComparison.OrdinalIgnoreCase) &&
                        (text.Contains("exclusive", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("Could not", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("failed", StringComparison.OrdinalIgnoreCase)))
                    {
                        FallbackWasapiExclusiveToShared(handle, text);
                    }
                }
                break;

            case MpvEventId.VideoReconfig:
                CheckSwapChainPointer(handle);
                break;

            case MpvEventId.FileLoaded:
                CheckSwapChainPointer(handle);
                EnsureExternalAudioAttached(handle);
                VerifyAudioOutputAfterLoad(handle);
                FileLoaded?.Invoke(this, EventArgs.Empty);
                TracksChanged?.Invoke(this, EventArgs.Empty);
                break;

            case MpvEventId.EndFile when ev.Data != nint.Zero:
                var end = Marshal.PtrToStructure<MpvEventEndFile>(ev.Data);
                string? errMsg = end.Reason == MpvEndFileReason.Error
                    ? MpvNative.GetErrorString(end.Error)
                    : null;
                EndFile?.Invoke(this, (end.Reason, errMsg));
                break;

            case MpvEventId.PropertyChange when ev.Data != nint.Zero:
                var prop = Marshal.PtrToStructure<MpvEventProperty>(ev.Data);
                HandlePropertyChange(prop);
                break;
        }
    }

    private void HandlePropertyChange(MpvEventProperty prop)
    {
        string? name = Marshal.PtrToStringUTF8(prop.Name);
        if (string.IsNullOrEmpty(name) || prop.Data == nint.Zero)
            return;

        switch (name)
        {
            case "display-swapchain" when prop.Format == MpvFormat.Int64:
                long ptrVal = Marshal.ReadInt64(prop.Data);
                NotifySwapChain((nint)ptrVal);
                break;

            case "time-pos" when prop.Format == MpvFormat.Double:
                double pos = ReadDouble(prop.Data);
                if (!double.IsNaN(pos) && pos >= 0)
                {
                    Position = TimeSpan.FromSeconds(pos);
                    PositionChanged?.Invoke(this, Position);
                }
                break;

            case "duration" when prop.Format == MpvFormat.Double:
                double dur = ReadDouble(prop.Data);
                if (!double.IsNaN(dur) && dur >= 0)
                {
                    Duration = TimeSpan.FromSeconds(dur);
                    DurationChanged?.Invoke(this, Duration);
                }
                break;

            case "pause" when prop.Format == MpvFormat.Flag:
                bool paused = Marshal.ReadInt32(prop.Data) != 0;
                IsPaused = paused;
                PauseChanged?.Invoke(this, paused);
                break;

            case "paused-for-cache" when prop.Format == MpvFormat.Flag:
                bool buffering = Marshal.ReadInt32(prop.Data) != 0;
                BufferingChanged?.Invoke(this, buffering);
                break;

            case "seekable" when prop.Format == MpvFormat.Flag:
                IsSeekable = Marshal.ReadInt32(prop.Data) != 0;
                break;

            case "media-title" when prop.Format == MpvFormat.String:
                nint strPtr = Marshal.ReadIntPtr(prop.Data);
                string? title = strPtr != nint.Zero ? Marshal.PtrToStringUTF8(strPtr) : null;
                if (!string.IsNullOrWhiteSpace(title))
                {
                    MediaTitle = title;
                    MediaTitleChanged?.Invoke(this, title);
                }
                break;

            case "track-list/count":
                TracksChanged?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private void EnsureExternalAudioAttached(MpvSafeHandle handle)
    {
        string? pendingUrl = _pendingExternalAudioUrl;
        if (string.IsNullOrWhiteSpace(pendingUrl)) return;

        string? aid = MpvNative.GetPropertyString(handle, "aid");
        if (string.IsNullOrWhiteSpace(aid) || string.Equals(aid, "no", StringComparison.OrdinalIgnoreCase))
        {
            _pendingExternalAudioUrl = null;
            int err = MpvNative.Command(handle, "audio-add", pendingUrl, "select");
            if (err < 0)
            {
                _logger.Warn("MpvEngine", $"Fallback audio-add failed: {MpvNative.GetErrorString(err)}");
            }
        }
        else
        {
            _pendingExternalAudioUrl = null;
        }
    }

    private void VerifyAudioOutputAfterLoad(MpvSafeHandle handle)
    {
        if (!_currentAudioExclusive) return;
        string? aid = MpvNative.GetPropertyString(handle, "aid");
        if (string.IsNullOrWhiteSpace(aid) || string.Equals(aid, "no", StringComparison.OrdinalIgnoreCase))
            return;

        string? currentAo = MpvNative.GetPropertyString(handle, "current-ao");
        if (string.IsNullOrWhiteSpace(currentAo))
        {
            FallbackWasapiExclusiveToShared(handle, "current-ao unavailable in exclusive mode");
        }
    }

    private void FallbackWasapiExclusiveToShared(MpvSafeHandle handle, string reason)
    {
        if (!_currentAudioExclusive) return;
        _currentAudioExclusive = false;
        _logger.Warn("MpvEngine", $"WASAPI Exclusive failed ({reason}); falling back to WASAPI Shared.");
        MpvNative.mpv_set_property_string(handle, "audio-exclusive", "no");
        MpvNative.Command(handle, "ao-reload");
        AudioExclusiveFallbackOccurred?.Invoke(this, "오디오 장치 독점(WASAPI Exclusive) 실패 — Shared 모드로 자동 전환됨");
    }

    private void CheckSwapChainPointer(MpvSafeHandle handle)
    {
        if (MpvNative.TryGetPropertyInt64(handle, "display-swapchain", out long rawPtr) && rawPtr != 0)
        {
            NotifySwapChain((nint)rawPtr);
        }
    }

    private void NotifySwapChain(nint swapChainPtr)
    {
        if (swapChainPtr == nint.Zero || swapChainPtr == _lastSwapChain)
            return;

        _lastSwapChain = swapChainPtr;
        SwapChainChanged?.Invoke(this, swapChainPtr);
    }

    private static unsafe double ReadDouble(nint ptr) => *(double*)ptr;

    private void SetOption(MpvSafeHandle handle, string name, string value)
    {
        int err = MpvNative.mpv_set_option_string(handle, name, value);
        if (err < 0)
        {
            _logger.Warn("MpvEngine", $"mpv_set_option_string('{name}', '{value}') -> {MpvNative.GetErrorString(err)}");
        }
    }

    private MpvSafeHandle? GetValidHandle()
    {
        lock (_stateLock)
        {
            if (_disposed || _handle is null || _handle.IsInvalid)
                return null;
            return _handle;
        }
    }

    public void Dispose()
    {
        MpvSafeHandle? handleToDispose;
        Task? loopTask;

        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            handleToDispose = _handle;
            _handle = null;
            loopTask = _eventLoopTask;
            _eventLoopTask = null;
        }

        _lifetimeCts.Cancel();
        if (handleToDispose is { IsInvalid: false })
        {
            try { MpvNative.Command(handleToDispose, "stop"); } catch { }
            try { MpvNative.Command(handleToDispose, "quit"); } catch { }
            try { MpvNative.mpv_wakeup(handleToDispose); } catch { }
        }

        try { loopTask?.Wait(TimeSpan.FromMilliseconds(800)); } catch { }

        handleToDispose?.Dispose();
        _lifetimeCts.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
