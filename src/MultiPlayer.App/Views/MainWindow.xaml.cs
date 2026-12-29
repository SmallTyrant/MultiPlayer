using System.Reflection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using MultiPlayer.App.Controls;
using MultiPlayer.App.Interop;
using MultiPlayer.App.Panes;
using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Layout;
using MultiPlayer.Core.Models;
using MultiPlayer.Core.Services;
using MultiPlayer.Engine.SystemIntegration;
using MultiPlayer.Engine.YouTube;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace MultiPlayer.App.Views;

public sealed partial class MainWindow : Window
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".mov", ".avi", ".webm", ".ts", ".m2ts", ".mts", ".flv", ".wmv", ".m4v", ".mpg", ".mpeg", ".3gp", ".ogv",
        ".flac", ".alac", ".wav", ".dsf", ".dff", ".opus", ".aac", ".mp3", ".ogg", ".m4a"
    };

    private static readonly double[] SpeedSteps = [0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0, 4.0];

    private readonly IAppLogger _logger;
    private readonly ILocalizationService _localization;
    private readonly JsonSettingsStore _settingsStore;
    private readonly ResumeHistoryStore _resumeStore;
    private readonly AudioMixerPolicy _audioPolicy = new();
    private readonly YtDlpService _ytDlpService;
    private readonly GitHubUpdateService _updateService = new("SmallTyrant", "MultiPlayer");
    private readonly MediaPaneFactory _paneFactory;
    private readonly CancellationTokenSource _windowLifetimeCts = new();

    private readonly DispatcherTimer _oscHideTimer;
    private readonly DispatcherTimer _statsTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _resumeSaveTimer;

    private readonly List<string> _playlist = [];
    private int _playlistIndex = -1;

    private AppSettings _settings = new();
    private List<MultiViewPreset> _presets = [];
    private readonly List<HolodexPickerWindow> _openHolodexWindows = [];
    private LayoutGridModel _layout = null!;
    private MultiViewHostControl? _multiViewHost;
    private bool _startupHolodexActive;
    private bool _startupHolodexInitialized;
    private string _activeDexOrg = "Hololive";
    private bool _launchedWithInitialFile;
    private bool _canReturnToDexOnBack;
    private bool _displaySleepPrevented;
    private VideoTransformOptions _transform = new();
    private TimeSpan _audioDelay = TimeSpan.Zero;
    private bool _cursorHidden;
    private bool _isPointerOverOsc;
    private Point _lastPointerPosition = new(-1, -1);
    private bool _isChatPanelVisible;
    private bool _wasChatVisibleBeforeFullscreen;
    private bool _userManuallyHidChat;
    private double _chatPanelWidth = 380;
    private bool _isDraggingChatSplitter;
    private double _chatDragStartX;
    private double _chatDragStartWidth;

    public MainWindow()
    {
        InitializeComponent();

        _logger = App.Logger;
        _localization = new EmbeddedLocalizationService("ko-KR");
        _settingsStore = new JsonSettingsStore(App.DataDirectory);
        _resumeStore = new ResumeHistoryStore(App.DataDirectory);
        _ytDlpService = new YtDlpService(_logger, maxConcurrentExtractions: 3);
        _paneFactory = new MediaPaneFactory(
            DispatcherQueue,
            _logger,
            _localization,
            _ytDlpService,
            () => _layout?.TotalCells ?? 1,
            _audioPolicy);

        WindowHelper.ConfigureFramelessWindow(this);
        SetTitleBar(DragRegion);

        _oscHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.0) };
        _oscHideTimer.Tick += (_, _) => HideChrome();

        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _statsTimer.Tick += async (_, _) => await RefreshStatsAsync();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBanner.Opacity = 0;
        };

        _resumeSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _resumeSaveTimer.Tick += async (_, _) => await SaveCurrentResumePositionAsync();

        OscBar.PointerEntered += (_, _) => { _isPointerOverOsc = true; ShowChrome(); };
        OscBar.PointerExited += (_, _) => { _isPointerOverOsc = false; ResetOscHideTimer(); };
        WireOscEvents();
        ChatPanel.CloseRequested += (_, _) => SetChatPanelVisibility(false, userInitiated: true);
        WireStartupHolodexEvents();

        // Catch mouse Back button (XButton1) anywhere in the window even over video SwapChainPanel.
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(RootGrid_PointerPressed), handledEventsToo: true);

        Closed += OnWindowClosed;

        InitializeInitialPane();
        _ = LoadSettingsAsync();
    }

    private void WireStartupHolodexEvents()
    {
        StartupHolodexView.VideoSelected += async (_, video) =>
        {
            HideStartupHolodex();
            _canReturnToDexOnBack = true;
            var pref = _settings.PreferOfficialEmbedDefault
                ? YouTubeEnginePreference.ForceWebView2
                : YouTubeEnginePreference.AutoYtDlpFirst;
            await OpenYouTubeUrlInCellAsync(0, video.YouTubeUrl, pref, video.Title);
        };
        StartupHolodexView.ApiKeyChanged += async (_, key) =>
        {
            _settings.HolodexApiKey = key;
            await _settingsStore.SaveSettingsAsync(_settings);
        };
        StartupHolodexView.OrganizationChanged += async (_, org) =>
        {
            await PersistActiveDexOrgAsync(org);
        };
        StartupHolodexView.HiddenFiltersChanged += async (_, args) =>
        {
            await SaveAndSyncHiddenHolodexFiltersAsync(args, sourceWindow: null);
        };
        StartupHolodexView.OpenSplitPickerRequested += (_, anchor) =>
        {
            var picker = new GridPickerControl();
            picker.InitializeState(_layout.Columns, _layout.Rows, _localization.CurrentCulture.StartsWith("ko"));
            var flyout = new Flyout { Content = picker, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
            picker.DimensionsSelected += async (_, dims) =>
            {
                flyout.Hide();
                await ApplyGridDimensionsAsync(dims.Columns, dims.Rows);
            };
            flyout.ShowAt(anchor);
        };
        StartupHolodexView.OpenYouTubeUrlRequested += async (_, _) =>
        {
            await OpenYouTubePromptForCellAsync(0);
        };
        StartupHolodexView.OpenLocalFileRequested += async (_, _) =>
        {
            await PickAndOpenLocalFileAsync(0);
        };
    }

    private void ShowStartupHolodex()
    {
        _startupHolodexActive = true;
        StartupHolodexView.Visibility = Visibility.Visible;
        OscBar.Visibility = Visibility.Collapsed;
        UpdateBackToHolodexButtonVisibility();
    }

    private void HideStartupHolodex()
    {
        if (!_startupHolodexActive && StartupHolodexView.Visibility == Visibility.Collapsed)
            return;

        _startupHolodexActive = false;
        StartupHolodexView.Visibility = Visibility.Collapsed;
        OscBar.Visibility = Visibility.Visible;
        UpdateBackToHolodexButtonVisibility();
    }

    private void UpdateBackToHolodexButtonVisibility()
    {
        // Keep [파일] + [Holodex] + [Nijidex] consistently accessible in the top-left bar;
        // highlight whichever dex view is currently active.
        var idleBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(34, 255, 255, 255));
        bool isHolodexActive = _startupHolodexActive && !string.Equals(_activeDexOrg, "Nijisanji", StringComparison.OrdinalIgnoreCase);
        bool isNijidexActive = _startupHolodexActive && string.Equals(_activeDexOrg, "Nijisanji", StringComparison.OrdinalIgnoreCase);

        BackToHolodexButton.Visibility = Visibility.Visible;
        NijidexButton.Visibility = Visibility.Visible;

        BackToHolodexButton.Background = isHolodexActive
            ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(150, 40, 128, 210))
            : idleBrush;
        NijidexButton.Background = isNijidexActive
            ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(155, 114, 78, 224))
            : idleBrush;
    }

    private async Task PersistActiveDexOrgAsync(string org)
    {
        if (string.IsNullOrWhiteSpace(org)) return;
        _activeDexOrg = org;
        UpdateBackToHolodexButtonVisibility();

        if (!string.Equals(_settings.HolodexPreferredOrg, org, StringComparison.OrdinalIgnoreCase))
        {
            _settings.HolodexPreferredOrg = org;
            await _settingsStore.SaveSettingsAsync(_settings);
        }
    }

    private async Task ReturnToStartupHolodexAsync(string? targetOrg = null)
    {
        string desiredOrg = !string.IsNullOrWhiteSpace(targetOrg) ? targetOrg : _activeDexOrg;
        string brand = string.Equals(desiredOrg, "Nijisanji", StringComparison.OrdinalIgnoreCase) ? "Nijidex" : "Holodex";
        await PersistActiveDexOrgAsync(desiredOrg);

        // If already on the startup dex view and simply switching between Holodex <-> Nijidex:
        if (_startupHolodexActive)
        {
            if (_startupHolodexInitialized)
            {
                if (!string.Equals(StartupHolodexView.CurrentOrg, desiredOrg, StringComparison.OrdinalIgnoreCase))
                {
                    await StartupHolodexView.SwitchOrganizationAsync(desiredOrg, $"{brand} — 방송 선택", notifyChange: false);
                }
            }
            else
            {
                _startupHolodexInitialized = true;
                await StartupHolodexView.InitializeAsync(
                    _settings.HolodexApiKey,
                    desiredOrg,
                    $"{brand} — 방송 선택",
                    showQuickMediaButtons: true,
                    hiddenChannels: _settings.HiddenHolodexChannels,
                    hiddenVideos: _settings.HiddenHolodexVideos);
            }
            return;
        }

        // If a cell is temporarily maximized in Multi-View, first exit 100% zoom back to the grid.
        if (_layout.Mode == ViewMode.MultiView && _layout.MaximizedCellIndex is int maxIdx)
        {
            ToggleCellMaximize(maxIdx);
            return;
        }

        // Only return to the full dex browser screen from Single Mode.
        if (_layout.Mode != ViewMode.Single) return;

        await SaveCurrentResumePositionAsync();

        // Stop & dispose active single playback cleanly so audio stops immediately.
        var clearResult = _layout.ClearCell(0, () => CreateEmptySlotPane(0));
        foreach (var removed in clearResult.RemovedPanes)
        {
            DetachPaneEvents(removed);
            await removed.DisposeAsync();
        }

        _resumeSaveTimer.Stop();
        SetChatPanelVisibility(false, userInitiated: false);
        RenderCurrentStage();
        ShowStartupHolodex();

        if (!_startupHolodexInitialized)
        {
            _startupHolodexInitialized = true;
            await StartupHolodexView.InitializeAsync(
                _settings.HolodexApiKey,
                desiredOrg,
                $"{brand} — 방송 선택",
                showQuickMediaButtons: true,
                hiddenChannels: _settings.HiddenHolodexChannels,
                hiddenVideos: _settings.HiddenHolodexVideos);
        }
        else if (!string.Equals(StartupHolodexView.CurrentOrg, desiredOrg, StringComparison.OrdinalIgnoreCase))
        {
            await StartupHolodexView.SwitchOrganizationAsync(desiredOrg, $"{brand} — 방송 선택", notifyChange: false);
        }

        ShowToast($"{brand} 화면으로 이동했습니다");
    }

    private async void TopOpenFileButton_Click(object sender, RoutedEventArgs e) =>
        await PickAndOpenLocalFileAsync(_layout.FocusedCellIndex);

    private async void BackToHolodexButton_Click(object sender, RoutedEventArgs e)
    {
        await PersistActiveDexOrgAsync("Hololive");
        if (_layout.Mode == ViewMode.MultiView)
        {
            OpenHolodexPickerWindowForCell(_layout.FocusedCellIndex, "Hololive");
            return;
        }

        await ReturnToStartupHolodexAsync("Hololive");
    }

    private async void NijidexButton_Click(object sender, RoutedEventArgs e)
    {
        await PersistActiveDexOrgAsync("Nijisanji");
        if (_layout.Mode == ViewMode.MultiView)
        {
            OpenHolodexPickerWindowForCell(_layout.FocusedCellIndex, "Nijisanji");
            return;
        }

        await ReturnToStartupHolodexAsync("Nijisanji");
    }

    private IMediaPane FocusedPane => _layout.FocusedCell.Pane;

    private void InitializeInitialPane()
    {
        var initialEmpty = CreateEmptySlotPane(0);
        _layout = new LayoutGridModel(initialEmpty);
        RenderCurrentStage();
        ShowChrome();
    }

    private async Task LoadSettingsAsync()
    {
        _settings = await _settingsStore.LoadSettingsAsync();
        _presets = await _settingsStore.LoadPresetsAsync();
        _localization.SetCulture(_settings.Language);
        _audioPolicy.PreferredSingleModeOutput = _settings.SingleModeAudioOutput;
        _audioPolicy.EnableSoftLimiter = _settings.EnableSoftLimiter;
        _audioPolicy.EnableAutoGainInMultiView = _settings.EnableAutoGainInMultiView;
        _audioPolicy.EnableTwoPaneStereoPan = _settings.EnableTwoPaneStereoPan;
        _activeDexOrg = string.IsNullOrWhiteSpace(_settings.HolodexPreferredOrg) ? "Hololive" : _settings.HolodexPreferredOrg;
        WindowHelper.SetAlwaysOnTop(this, _settings.AlwaysOnTop);
        UpdateAudioBadges();

        // On initial startup in Single Mode with no loaded media, open the remembered Holodex/Nijidex screen automatically.
        if (!_launchedWithInitialFile &&
            _settings.HolodexShowOnStartup &&
            _layout.Mode == ViewMode.Single &&
            _layout.Cells[0].Pane.Kind == PaneKind.EmptySlot)
        {
            string startupBrand = string.Equals(_activeDexOrg, "Nijisanji", StringComparison.OrdinalIgnoreCase)
                ? "Nijidex"
                : "Holodex";
            ShowStartupHolodex();
            _startupHolodexInitialized = true;
            await StartupHolodexView.InitializeAsync(
                _settings.HolodexApiKey,
                _activeDexOrg,
                $"{startupBrand} — 방송 선택",
                showQuickMediaButtons: true,
                hiddenChannels: _settings.HiddenHolodexChannels,
                hiddenVideos: _settings.HiddenHolodexVideos);
        }

        // Keep registered executable path up to date if user already registered associations and moved the portable folder.
        var assocStatus = FileAssociationService.GetStatus();
        if (assocStatus.IsRegistered && !assocStatus.MatchesCurrentExecutable)
        {
            try { FileAssociationService.RegisterAll(); } catch { }
        }

        if (_settings.CheckUpdatesOnStartup)
        {
            _ = CheckForGitHubUpdateAsync(manualTrigger: false);
        }
    }

    private static string GetCurrentAppVersionString()
    {
        var asm = typeof(MainWindow).Assembly;
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
            return infoVer;
        return asm.GetName().Version?.ToString(3) ?? "1.0.0";
    }

    private async Task CheckForGitHubUpdateAsync(bool manualTrigger)
    {
        try
        {
            if (!manualTrigger)
            {
                await Task.Delay(1200, _windowLifetimeCts.Token);
            }

            string currentVer = GetCurrentAppVersionString();
            string? skipped = manualTrigger ? null : _settings.SkippedUpdateTag;
            var result = await _updateService.CheckForUpdateAsync(currentVer, skipped, _windowLifetimeCts.Token);

            if (_windowLifetimeCts.IsCancellationRequested)
                return;

            if (!result.UpdateAvailable || result.LatestRelease is null)
            {
                if (manualTrigger)
                {
                    if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                        ShowToast($"업데이트 확인 실패: {result.ErrorMessage}");
                    else
                        ShowToast($"최신 버전(v{result.CurrentVersion})을 사용 중입니다.");
                }
                return;
            }

            var rel = result.LatestRelease;
            DispatcherQueue.TryEnqueue(async () => await ShowUpdateAvailableDialogAsync(result.CurrentVersion, rel));
        }
        catch (OperationCanceledException)
        {
            // Window closed while checking.
        }
        catch (Exception ex)
        {
            _logger.Warn("UpdateCheck", $"GitHub update check failed: {ex.Message}");
            if (manualTrigger)
                ShowToast($"업데이트 확인 오류: {ex.Message}");
        }
    }

    private async Task ShowUpdateAvailableDialogAsync(Version currentVersion, GitHubReleaseInfo release)
    {
        if (RootGrid.XamlRoot is null) return;

        var contentStack = new StackPanel { Spacing = 10, MinWidth = 430 };
        contentStack.Children.Add(new TextBlock
        {
            Text = $"현재 버전: v{currentVersion}  →  최신 버전: {release.TagName}",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 100, 210, 255))
        });

        if (!string.IsNullOrWhiteSpace(release.ReleaseNotes))
        {
            contentStack.Children.Add(new ScrollViewer
            {
                MaxHeight = 260,
                Content = new TextBlock
                {
                    Text = release.ReleaseNotes.Trim(),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12.5,
                    Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(230, 235, 240, 248))
                }
            });
        }

        if (!string.IsNullOrWhiteSpace(release.PortableZipDownloadUrl))
        {
            var directBtn = new HyperlinkButton
            {
                Content = "포터블 ZIP 바로 다운로드",
                Padding = new Thickness(0, 4, 0, 0)
            };
            directBtn.Click += async (_, _) =>
            {
                if (IsTrustedGitHubHttpsUri(release.PortableZipDownloadUrl, out var dlUri))
                    await Launcher.LaunchUriAsync(dlUri);
            };
            contentStack.Children.Add(directBtn);
        }

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = $"신버전 출시 안내 ({release.TagName})",
            Content = contentStack,
            PrimaryButtonText = "GitHub에서 다운로드",
            SecondaryButtonText = "이 버전 건너뛰기",
            CloseButtonText = "나중에",
            DefaultButton = ContentDialogButton.Primary
        };

        var res = await dialog.ShowAsync();
        if (res == ContentDialogResult.Primary)
        {
            string targetUrl = !string.IsNullOrWhiteSpace(release.HtmlUrl)
                ? release.HtmlUrl
                : release.PortableZipDownloadUrl ?? "https://github.com/SmallTyrant/MultiPlayer/releases";

            if (IsTrustedGitHubHttpsUri(targetUrl, out var uri))
            {
                await Launcher.LaunchUriAsync(uri);
            }
        }
        else if (res == ContentDialogResult.Secondary)
        {
            _settings.SkippedUpdateTag = release.TagName;
            await _settingsStore.SaveSettingsAsync(_settings);
        }
    }

    private static bool IsTrustedGitHubHttpsUri(string? rawUrl, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(rawUrl) || !Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsed))
            return false;

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        bool trustedHost =
            string.Equals(parsed.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            parsed.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

        if (!trustedHost) return false;
        uri = parsed;
        return true;
    }

    private async Task SaveAndSyncHiddenHolodexFiltersAsync(
        HolodexHiddenChangedEventArgs args,
        HolodexPickerWindow? sourceWindow)
    {
        _settings.HiddenHolodexChannels = args.HiddenChannels.ToList();
        _settings.HiddenHolodexVideos = args.HiddenVideos.ToList();
        await _settingsStore.SaveSettingsAsync(_settings);

        if (sourceWindow is not null)
        {
            StartupHolodexView.UpdateHiddenFilters(_settings.HiddenHolodexChannels, _settings.HiddenHolodexVideos);
        }

        foreach (var win in _openHolodexWindows)
        {
            if (!ReferenceEquals(win, sourceWindow))
            {
                win.SyncHiddenFilters(_settings.HiddenHolodexChannels, _settings.HiddenHolodexVideos);
            }
        }

        ShowToast($"Holodex 로컬 숨김 목록 저장됨 (방송인 {_settings.HiddenHolodexChannels.Count}, 방송 {_settings.HiddenHolodexVideos.Count})");
    }

    public async Task OpenInitialFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        _launchedWithInitialFile = true;
        HideStartupHolodex();

        var mediaFiles = paths
            .Where(p => VideoExtensions.Contains(Path.GetExtension(p)))
            .OrderBy(p => Path.GetFileName(p), NaturalStringComparer.Instance)
            .ToList();
        if (mediaFiles.Count > 0)
        {
            _playlist.Clear();
            if (mediaFiles.Count == 1 && _settings.AutoLoadFolderPlaylist)
            {
                var folderList = SubtitleLoaderService.BuildFolderPlaylist(mediaFiles[0], VideoExtensions);
                _playlist.AddRange(folderList);
                _playlistIndex = Math.Max(0, _playlist.FindIndex(p => string.Equals(p, mediaFiles[0], StringComparison.OrdinalIgnoreCase)));
            }
            else
            {
                _playlist.AddRange(mediaFiles);
                _playlistIndex = 0;
            }
            await OpenLocalFileInCellAsync(0, mediaFiles[0]);
        }
        else
        {
            await OpenLocalFileInCellAsync(0, paths[0]);
        }
    }

    private EmptySlotPane CreateEmptySlotPane(int cellIndexHint = -1)
    {
        var pane = _paneFactory.CreateEmptySlot();
        pane.HolodexRequested += (_, _) =>
        {
            int targetIdx = FindCellIndex(pane);
            if (targetIdx < 0) targetIdx = cellIndexHint >= 0 ? cellIndexHint : _layout.FocusedCellIndex;
            OpenHolodexPickerWindowForCell(targetIdx);
        };
        pane.YouTubeRequested += async (_, _) =>
        {
            int targetIdx = FindCellIndex(pane);
            if (targetIdx < 0) targetIdx = cellIndexHint >= 0 ? cellIndexHint : _layout.FocusedCellIndex;
            await OpenYouTubePromptForCellAsync(targetIdx);
        };
        pane.LocalFileRequested += async (_, _) =>
        {
            int targetIdx = FindCellIndex(pane);
            if (targetIdx < 0) targetIdx = cellIndexHint >= 0 ? cellIndexHint : _layout.FocusedCellIndex;
            await PickAndOpenLocalFileAsync(targetIdx);
        };
        return pane;
    }

    private void OpenHolodexPickerWindowForCell(int targetCellIndex, string? orgOverride = null)
    {
        if (targetCellIndex < 0 || targetCellIndex >= _layout.Cells.Count)
            return;

        string org = !string.IsNullOrWhiteSpace(orgOverride) ? orgOverride : _activeDexOrg;

        // Reuse existing picker window if one is already open for this exact cell.
        var existing = _openHolodexWindows.FirstOrDefault(w => w.TargetCellIndex == targetCellIndex);
        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(orgOverride))
                _ = existing.SwitchOrganizationAsync(orgOverride);
            existing.Activate();
            return;
        }

        var pickerWin = new HolodexPickerWindow(
            targetCellIndex,
            _settings.HolodexApiKey,
            org,
            _settings.HiddenHolodexChannels,
            _settings.HiddenHolodexVideos);
        pickerWin.StreamPicked += (_, picked) =>
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (picked.CellIndex < 0 || picked.CellIndex >= _layout.Cells.Count)
                    return;

                HideStartupHolodex();
                if (_layout.Mode == ViewMode.Single && picked.CellIndex == 0)
                    _canReturnToDexOnBack = true;
                _layout.SetFocus(picked.CellIndex);
                var pref = _settings.PreferOfficialEmbedDefault
                    ? YouTubeEnginePreference.ForceWebView2
                    : YouTubeEnginePreference.AutoYtDlpFirst;
                await OpenYouTubeUrlInCellAsync(picked.CellIndex, picked.Video.YouTubeUrl, pref, picked.Video.Title);
            });
        };
        pickerWin.ApiKeyUpdated += async (_, key) =>
        {
            _settings.HolodexApiKey = key;
            StartupHolodexView.UpdateApiKey(key);
            await _settingsStore.SaveSettingsAsync(_settings);
        };
        pickerWin.OrganizationUpdated += async (_, nextOrg) =>
        {
            await PersistActiveDexOrgAsync(nextOrg);
        };
        pickerWin.HiddenFiltersUpdated += async (_, args) =>
        {
            await SaveAndSyncHiddenHolodexFiltersAsync(args, pickerWin);
        };
        pickerWin.Closed += (_, _) => _openHolodexWindows.Remove(pickerWin);

        _openHolodexWindows.Add(pickerWin);
        pickerWin.Activate();
    }

    private int FindCellIndex(IMediaPane pane)
    {
        for (int i = 0; i < _layout.Cells.Count; i++)
        {
            if (ReferenceEquals(_layout.Cells[i].Pane, pane))
                return i;
        }

        return -1;
    }

    private LocalMpvPane CreateLocalMpvPane()
    {
        var pane = _paneFactory.CreateLocalMpv();
        ConfigureMpvPaneCommonEvents(pane);
        AttachPaneEvents(pane);
        return pane;
    }

    private YtDlpMpvPane CreateYtDlpMpvPane()
    {
        var pane = _paneFactory.CreateYtDlpMpv();
        ConfigureMpvPaneCommonEvents(pane);
        AttachPaneEvents(pane);
        pane.AutoFallbackToWebRequested += async (sender, reason) =>
        {
            if (sender is YtDlpMpvPane ytPane && ytPane.Source is not null)
            {
                await FallbackPaneToWebViewAsync(ytPane, reason);
            }
        };
        pane.FallbackToWebRequested += async (sender, _) =>
        {
            if (sender is YtDlpMpvPane ytPane && ytPane.Source is not null)
            {
                await FallbackPaneToWebViewAsync(ytPane, "수동 WebView2 전환");
            }
        };
        return pane;
    }

    private void ConfigureMpvPaneCommonEvents(LocalMpvPane pane)
    {
        pane.ConfigureAudioHardware(
            _settings.PreferredAudioDevice,
            _layout?.Mode == ViewMode.Single && _settings.EnableAudioBitstreamPassthrough);
        pane.AudioExclusiveFallbackOccurred += (_, msg) => ShowToast(msg);
        pane.AutoSubtitleAttached += (_, subName) => ShowToast($"자막 자동 로드됨: {subName}");
    }

    private IReadOnlyList<AudioDeviceInfo> GetAvailableAudioDevices()
    {
        foreach (var cell in _layout.Cells)
        {
            if (cell.Pane is LocalMpvPane mpv)
            {
                return mpv.GetAudioDevices();
            }
        }

        // Query a short-lived engine instance if currently on EmptySlot / Startup Holodex
        try
        {
            using var probe = new MultiPlayer.Engine.Mpv.MpvEngine(_logger);
            probe.Initialize(16, 16, AudioOutputMode.WasapiShared);
            return probe.GetAudioDevices();
        }
        catch
        {
            return [new AudioDeviceInfo("auto", "시스템 기본 출력 장치 (자동)")];
        }
    }

    private WebView2EmbedPane CreateWebView2Pane()
    {
        var pane = _paneFactory.CreateWebView2Embed();
        AttachPaneEvents(pane);
        return pane;
    }

    private void AttachPaneEvents(IMediaPane pane)
    {
        pane.PositionChanged += OnPanePositionChanged;
        pane.DurationChanged += OnPaneDurationChanged;
        pane.StateChanged += OnPaneStateChanged;
        pane.ErrorOccurred += OnPaneErrorOccurred;
        pane.EndOfFileReached += OnPaneEndOfFileReached;
    }

    private void DetachPaneEvents(IMediaPane pane)
    {
        pane.PositionChanged -= OnPanePositionChanged;
        pane.DurationChanged -= OnPaneDurationChanged;
        pane.StateChanged -= OnPaneStateChanged;
        pane.ErrorOccurred -= OnPaneErrorOccurred;
        pane.EndOfFileReached -= OnPaneEndOfFileReached;
    }

    private void RenderCurrentStage()
    {
        if (_layout.Mode == ViewMode.Single)
        {
            // Single Mode: do NOT load MultiViewHostControl or any grid chrome.
            _multiViewHost?.DetachAllPanes();
            _multiViewHost = null;
            StageContainer.Children.Clear();

            if (_layout.Cells[0].Pane is IMediaPaneViewHost host)
            {
                MultiViewHostControl.DetachFromCurrentParent(host.RootElement);
                StageContainer.Children.Add(host.RootElement);
            }
        }
        else
        {
            if (_multiViewHost is null)
            {
                StageContainer.Children.Clear();
                _multiViewHost = CreateMultiViewHost();
                StageContainer.Children.Add(_multiViewHost);
            }

            _multiViewHost.RenderLayout(_layout);
            _multiViewHost.RefreshCellStates(_layout);
        }

        UpdateWindowTitle();
        UpdateBackToHolodexButtonVisibility();
        UpdateOscFromFocusedPane();
        UpdateAudioBadges();
        UpdateDisplaySleepLock();
    }

    private void UpdateDisplaySleepLock()
    {
        bool anyPlaying = _layout?.Cells.Any(c => c.Pane.State == PanePlaybackState.Playing) == true;
        if (anyPlaying != _displaySleepPrevented)
        {
            _displaySleepPrevented = anyPlaying;
            WindowHelper.SetPreventDisplaySleep(anyPlaying);
        }
    }

    private MultiViewHostControl CreateMultiViewHost()
    {
        var host = new MultiViewHostControl();
        host.CellFocused += (_, idx) =>
        {
            _layout.SetFocus(idx);
            host.RefreshCellStates(_layout);
            UpdateOscFromFocusedPane();
            UpdateWindowTitle();
            _ = SyncChatPanelWithFocusedPaneAsync(autoOpenIfYouTube: false);
        };
        host.CellRightTapped += (_, args) =>
        {
            ShowChrome();
            ShowMultiViewCellContextMenu(args.CellIndex, args.Anchor, args.Position);
        };
        host.CellOpenHolodexRequested += (_, idx) => OpenHolodexPickerWindowForCell(idx);
        host.CellOpenYouTubeRequested += async (_, idx) => await OpenYouTubePromptForCellAsync(idx);
        host.CellOpenLocalRequested += async (_, idx) => await PickAndOpenLocalFileAsync(idx);
        host.CellSwapRequested += async (_, pair) => await SwapMultiViewCellsAsync(pair.FromIndex, pair.ToIndex);
        host.CellVolumeChanged += async (_, args) => await SetCellVolumeAsync(args.CellIndex, args.VolumePercent);
        host.CellMuteToggled += async (_, idx) => await ToggleCellMuteAsync(idx);
        host.CellSoloToggled += async (_, idx) => await ToggleCellSoloAsync(idx);
        host.CellZoomToggled += (_, idx) => ToggleCellMaximize(idx);
        host.CellCloseRequested += async (_, idx) => await CloseCellAsync(idx, compactGrid: true);
        host.TrackWeightsChanged += (_, weights) => _layout.SetTrackWeights(weights.ColumnWeights, weights.RowWeights);
        return host;
    }

    private async Task SwapMultiViewCellsAsync(int fromIndex, int toIndex)
    {
        if (!_layout.SwapCells(fromIndex, toIndex)) return;

        RenderCurrentStage();
        await ApplyAudioPolicyToAllPanesAsync();
        await SyncChatPanelWithFocusedPaneAsync(autoOpenIfYouTube: false);
        ShowToast($"셀 #{fromIndex + 1} ↔ 셀 #{toIndex + 1} 위치 변경됨");
    }

    private async Task ApplyGridDimensionsAsync(int columns, int rows)
    {
        if (!LayoutGridModel.IsValidDimensions(columns, rows))
        {
            ShowToast(_localization.Get("GridMaxExceeded"));
            return;
        }

        if (columns * rows > 1)
        {
            HideStartupHolodex();
        }

        var transition = _layout.ApplyDimensions(columns, rows, () => CreateEmptySlotPane());

        foreach (var removed in transition.RemovedPanes)
        {
            DetachPaneEvents(removed);
            await removed.DisposeAsync();
        }

        RenderCurrentStage();
        await ApplyAudioPolicyToAllPanesAsync();

        if (transition.AudioModeSwitchedToShared)
        {
            ShowToast(_localization.Get("ToastSharedMixSwitched"));
        }
        else
        {
            ShowToast(LayoutGridModel.FormatDimensionLabel(columns, rows, _localization.CurrentCulture.StartsWith("ko")));
        }
    }

    private async Task ClearCellAsync(int cellIndex)
    {
        var result = _layout.ClearCell(cellIndex, () => CreateEmptySlotPane(cellIndex));
        foreach (var removed in result.RemovedPanes)
        {
            DetachPaneEvents(removed);
            await removed.DisposeAsync();
        }

        RenderCurrentStage();
        await ApplyAudioPolicyToAllPanesAsync();
    }

    private async Task CloseCellAsync(int cellIndex, bool compactGrid)
    {
        var result = _layout.CloseCell(cellIndex, compactGrid, () => CreateEmptySlotPane());
        foreach (var removed in result.RemovedPanes)
        {
            DetachPaneEvents(removed);
            await removed.DisposeAsync();
        }

        RenderCurrentStage();
        await ApplyAudioPolicyToAllPanesAsync();
    }

    private async Task ReturnToSingleModeAsync(int keepCellIndex)
    {
        var result = _layout.ReturnToSingleMode(keepCellIndex);
        foreach (var removed in result.RemovedPanes)
        {
            DetachPaneEvents(removed);
            await removed.DisposeAsync();
        }

        RenderCurrentStage();
        await ApplyAudioPolicyToAllPanesAsync();
        ShowToast("단일 모드로 복귀했습니다.");
    }

    private void ToggleCellMaximize(int cellIndex)
    {
        bool maximized = _layout.ToggleMaximizeCell(cellIndex);
        RenderCurrentStage();
        ShowToast(maximized ? $"셀 #{cellIndex + 1} 단독 확대 (다시 클릭하여 복귀)" : "멀티뷰 그리드로 복귀");
    }

    private async Task OpenYouTubePromptForCellAsync(int cellIndex)
    {
        var dialog = new YouTubeUrlDialog(_settings.PreferOfficialEmbedDefault)
        {
            XamlRoot = RootGrid.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return;

        string url = dialog.EnteredUrl;
        if (string.IsNullOrWhiteSpace(url)) return;

        await OpenYouTubeUrlInCellAsync(cellIndex, url, dialog.SelectedEnginePreference);
    }

    private async Task OpenYouTubeUrlInCellAsync(
        int cellIndex,
        string url,
        YouTubeEnginePreference preference,
        string? displayTitle = null)
    {
        if (cellIndex < 0 || cellIndex >= _layout.Cells.Count) return;

        HideStartupHolodex();
        var source = new MediaSource(MediaSourceKind.YouTubeUrl, url, displayTitle, preference);
        bool forceWeb = preference == YouTubeEnginePreference.ForceWebView2;

        IMediaPane newPane = forceWeb ? CreateWebView2Pane() : CreateYtDlpMpvPane();
        var oldPane = _layout.ReplaceCellPane(cellIndex, newPane);
        var preservedAudio = oldPane.AudioState;
        DetachPaneEvents(oldPane);
        await oldPane.DisposeAsync();

        ApplyPreservedAudioFlags(newPane, preservedAudio);
        RenderCurrentStage();

        var quality = new VideoQualityOptions(
            _settings.HwDecodeMode,
            _settings.ScalerPreset,
            _settings.HdrOutputMode,
            _settings.ManualYouTubeQualityOverride);

        TimeSpan? resumeAt = _settings.ResumePlayback
            ? await _resumeStore.GetResumePositionAsync(source)
            : null;

        await ApplyAudioPolicyToAllPanesAsync();
        await newPane.LoadAsync(source, new MediaLoadOptions(resumeAt, quality, AutoPlay: true));
        _resumeSaveTimer.Start();
        UpdateWindowTitle();
        _multiViewHost?.RefreshCellStates(_layout);

        if (cellIndex == _layout.FocusedCellIndex)
        {
            await SyncChatPanelWithFocusedPaneAsync(autoOpenIfYouTube: !_userManuallyHidChat);
        }
    }

    private Task FallbackPaneToWebViewAsync(IMediaPane failedPane, string reason)
    {
        var tcs = new TaskCompletionSource();
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                int cellIndex = FindCellIndex(failedPane);
                if (cellIndex < 0 || failedPane.Source is null)
                {
                    tcs.TrySetResult();
                    return;
                }

                _logger.Warn("YouTubeFallback", $"Cell #{cellIndex + 1} switching to WebView2 embed: {reason}");
                var webPane = CreateWebView2Pane();
                var preservedAudio = failedPane.AudioState;
                var source = failedPane.Source with { YouTubePreference = YouTubeEnginePreference.ForceWebView2 };

                _layout.ReplaceCellPane(cellIndex, webPane);
                DetachPaneEvents(failedPane);
                await failedPane.DisposeAsync();

                ApplyPreservedAudioFlags(webPane, preservedAudio);
                RenderCurrentStage();
                await ApplyAudioPolicyToAllPanesAsync();
                await webPane.LoadAsync(source);
                ShowToast($"셀 #{cellIndex + 1}: 공식 WebView2 임베드로 자동 전환되었습니다 (Web)");
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                _logger.Error("YouTubeFallback", "Fallback to WebView2 failed", ex);
                tcs.TrySetResult();
            }
        });

        return tcs.Task;
    }

    private static void ApplyPreservedAudioFlags(IMediaPane pane, AudioPaneState state)
    {
        if (pane is LocalMpvPane mpv)
        {
            mpv.UpdateLocalAudioFlags(state.VolumePercent, state.IsMuted, state.IsSolo, state.StereoPan);
        }
        else if (pane is WebView2EmbedPane web)
        {
            web.UpdateLocalAudioFlags(state.VolumePercent, state.IsMuted, state.IsSolo, state.StereoPan);
        }
    }

    private async Task OpenLocalFileInCellAsync(int cellIndex, string filePath)
    {
        if (!File.Exists(filePath))
        {
            ShowToast($"파일을 찾을 수 없습니다: {filePath}");
            return;
        }

        HideStartupHolodex();

        if (SubtitleLoaderService.IsSubtitleFile(filePath))
        {
            await _layout.Cells[cellIndex].Pane.AddExternalSubtitleAsync(filePath);
            ShowToast($"외부 자막 추가됨: {Path.GetFileName(filePath)}");
            return;
        }

        if (_layout.Mode == ViewMode.Single && cellIndex == 0)
        {
            // Local file playback must never exit to Holodex on Esc / Mouse Back,
            // and per-video transient sync/rotation offsets reset cleanly for the new movie.
            _canReturnToDexOnBack = false;
            _audioDelay = TimeSpan.Zero;
            _settings.SubtitleStyle = _settings.SubtitleStyle with { Delay = TimeSpan.Zero };
            _transform = _transform with { RotationDegrees = 0, FlipHorizontal = false };
        }

        var source = new MediaSource(MediaSourceKind.LocalFile, filePath);
        TimeSpan? resumeAt = _settings.ResumePlayback
            ? await _resumeStore.GetResumePositionAsync(source)
            : null;

        IMediaPane current = _layout.Cells[cellIndex].Pane;
        LocalMpvPane mpvPane;
        if (current is LocalMpvPane existing && existing.Kind == PaneKind.LocalMpv)
        {
            mpvPane = existing;
        }
        else
        {
            mpvPane = CreateLocalMpvPane();
            var old = _layout.ReplaceCellPane(cellIndex, mpvPane);
            DetachPaneEvents(old);
            await old.DisposeAsync();
            RenderCurrentStage();
        }

        var quality = new VideoQualityOptions(
            _settings.HwDecodeMode,
            _settings.ScalerPreset,
            _settings.HdrOutputMode,
            _settings.ManualYouTubeQualityOverride);

        await mpvPane.SetSubtitleStyleAsync(_settings.SubtitleStyle);
        await mpvPane.SetVideoTransformAsync(_transform);
        await mpvPane.LoadAsync(source, new MediaLoadOptions(resumeAt, quality, AutoPlay: true));
        await ApplyAudioPolicyToAllPanesAsync();

        if (_layout.Mode == ViewMode.Single)
        {
            int existingIdx = _playlist.FindIndex(p => string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
            {
                _playlistIndex = existingIdx;
            }
            else if (_settings.AutoLoadFolderPlaylist)
            {
                _playlist.Clear();
                _playlist.AddRange(SubtitleLoaderService.BuildFolderPlaylist(filePath, VideoExtensions));
                _playlistIndex = Math.Max(0, _playlist.FindIndex(p => string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase)));
            }
            else
            {
                _playlist.Clear();
                _playlist.Add(filePath);
                _playlistIndex = 0;
            }
        }

        _resumeSaveTimer.Start();
        UpdateWindowTitle();
        UpdateOscFromFocusedPane();
        _multiViewHost?.RefreshCellStates(_layout);
    }

    private async Task PickAndOpenLocalFileAsync(int cellIndex)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.VideosLibrary,
            ViewMode = PickerViewMode.List
        };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowHelper.GetHwnd(this));

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;

        var mediaPaths = files
            .Select(f => f.Path)
            .Where(p => VideoExtensions.Contains(Path.GetExtension(p)))
            .OrderBy(p => Path.GetFileName(p), NaturalStringComparer.Instance)
            .ToList();
        if (mediaPaths.Count > 0 && _layout.Mode == ViewMode.Single)
        {
            _playlist.Clear();
            if (mediaPaths.Count == 1 && _settings.AutoLoadFolderPlaylist)
            {
                _playlist.AddRange(SubtitleLoaderService.BuildFolderPlaylist(mediaPaths[0], VideoExtensions));
                _playlistIndex = Math.Max(0, _playlist.FindIndex(p => string.Equals(p, mediaPaths[0], StringComparison.OrdinalIgnoreCase)));
            }
            else
            {
                _playlist.AddRange(mediaPaths);
                _playlistIndex = 0;
            }
            await OpenLocalFileInCellAsync(cellIndex, mediaPaths[0]);
        }
        else
        {
            await OpenLocalFileInCellAsync(cellIndex, files[0].Path);
        }
    }

    private async Task ApplyAudioPolicyToAllPanesAsync()
    {
        var inputs = _layout.Cells
            .Select(c => (c.Pane.PaneId, c.Pane.AudioState, c.Pane.Kind != PaneKind.EmptySlot))
            .ToList();

        bool allowBitstream = _layout.Mode == ViewMode.Single && _settings.EnableAudioBitstreamPassthrough;
        var directives = _audioPolicy.ComputeDirectives(_layout.TotalCells, inputs);
        foreach (var cell in _layout.Cells)
        {
            if (cell.Pane is LocalMpvPane mpv)
            {
                mpv.ConfigureAudioHardware(_settings.PreferredAudioDevice, allowBitstream);
            }
            if (directives.TryGetValue(cell.Pane.PaneId, out var directive))
            {
                await cell.Pane.ApplyAudioDirectiveAsync(directive);
            }
        }

        UpdateAudioBadges();
        _multiViewHost?.RefreshCellStates(_layout);
    }

    private void UpdateAudioBadges()
    {
        var effectiveMode = _audioPolicy.ResolveEffectiveOutputMode(_layout.TotalCells);
        if (_layout.Mode == ViewMode.MultiView)
        {
            string badge = _localization.Get("BadgeSharedMix");
            OscBar.UpdateAudioModeBadge(badge);
            TopModeBadgeText.Text = $"{_layout.Columns}×{_layout.Rows} · {badge}";
            TopModeBadge.Visibility = Visibility.Visible;
        }
        else if (effectiveMode == AudioOutputMode.WasapiExclusive)
        {
            string badge = _localization.Get("BadgeExclusive");
            OscBar.UpdateAudioModeBadge(badge);
            TopModeBadgeText.Text = badge;
            TopModeBadge.Visibility = Visibility.Visible;
        }
        else
        {
            OscBar.UpdateAudioModeBadge(null);
            TopModeBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateWindowTitle()
    {
        var pane = FocusedPane;
        bool isEmpty = pane.Kind == PaneKind.EmptySlot || _startupHolodexActive;
        string title = isEmpty ? string.Empty : pane.Title;

        if (_layout.Mode == ViewMode.MultiView)
        {
            TopTitleText.Text = string.IsNullOrWhiteSpace(title)
                ? $"[{_layout.Columns}×{_layout.Rows}] 셀 #{_layout.FocusedCellIndex + 1}"
                : $"[{_layout.Columns}×{_layout.Rows}] 셀 #{_layout.FocusedCellIndex + 1} · {title}";
            TopTitleText.Visibility = Visibility.Visible;
            Title = string.IsNullOrWhiteSpace(title)
                ? $"MultiPlayer ({_layout.Columns}×{_layout.Rows})"
                : $"MultiPlayer ({_layout.Columns}×{_layout.Rows}) — {title}";
        }
        else if (!string.IsNullOrWhiteSpace(title))
        {
            // Display active video title centered in the top bar (between left controls and right caption buttons).
            TopTitleText.Text = title;
            TopTitleText.Visibility = Visibility.Visible;
            Title = $"{title} — MultiPlayer";
        }
        else
        {
            TopTitleText.Text = string.Empty;
            TopTitleText.Visibility = Visibility.Collapsed;
            Title = "MultiPlayer";
        }
    }

    private void WireOscEvents()
    {
        OscBar.PlayPauseRequested += async (_, _) => await FocusedPane.TogglePlayPauseAsync();
        OscBar.PreviousRequested += async (_, _) => await PlayPlaylistDeltaAsync(-1);
        OscBar.NextRequested += async (_, _) => await PlayPlaylistDeltaAsync(+1);
        OscBar.SeekBackwardRequested += async (_, _) => await FocusedPane.SeekAsync(TimeSpan.FromSeconds(-_settings.SeekStepSeconds), SeekMode.Relative);
        OscBar.SeekForwardRequested += async (_, _) => await FocusedPane.SeekAsync(TimeSpan.FromSeconds(_settings.SeekStepSeconds), SeekMode.Relative);
        OscBar.SeekRequested += async (_, pos) => await FocusedPane.SeekAsync(pos, SeekMode.Absolute);
        OscBar.VolumeChangedRequested += async (_, vol) => await SetCellVolumeAsync(_layout.FocusedCellIndex, vol);
        OscBar.MuteToggleRequested += async (_, _) => await ToggleCellMuteAsync(_layout.FocusedCellIndex);
        OscBar.SpeedCycleRequested += async (_, _) => await StepSpeedAsync(+1);
        OscBar.ChatToggleRequested += async (_, _) => await ToggleChatPanelAsync();
        OscBar.StatsToggleRequested += (_, _) => ToggleStatsOverlay();
        OscBar.FullscreenToggleRequested += (_, _) => ToggleFullscreen();
    }

    private async Task SetCellVolumeAsync(int cellIndex, double vol)
    {
        double clamped = Math.Clamp(vol, 0, _settings.EnableVolumeBoostUpTo150 ? 200 : 100);
        if (_layout.Cells[cellIndex].Pane is LocalMpvPane mpv)
            mpv.UpdateLocalAudioFlags(volume: clamped);
        else if (_layout.Cells[cellIndex].Pane is WebView2EmbedPane web)
            web.UpdateLocalAudioFlags(volume: clamped);

        await ApplyAudioPolicyToAllPanesAsync();
        if (cellIndex == _layout.FocusedCellIndex)
        {
            OscBar.UpdateVolume(clamped, FocusedPane.AudioState.IsMuted);
        }
    }

    private async Task ToggleCellMuteAsync(int cellIndex)
    {
        var pane = _layout.Cells[cellIndex].Pane;
        bool nextMute = !pane.AudioState.IsMuted;
        if (pane is LocalMpvPane mpv)
            mpv.UpdateLocalAudioFlags(isMuted: nextMute);
        else if (pane is WebView2EmbedPane web)
            web.UpdateLocalAudioFlags(isMuted: nextMute);

        await ApplyAudioPolicyToAllPanesAsync();
        if (cellIndex == _layout.FocusedCellIndex)
        {
            OscBar.UpdateVolume(pane.AudioState.VolumePercent, nextMute);
        }

        ShowToast(nextMute ? $"셀 #{cellIndex + 1} 음소거" : $"셀 #{cellIndex + 1} 음소거 해제");
    }

    private async Task ToggleCellSoloAsync(int cellIndex)
    {
        var pane = _layout.Cells[cellIndex].Pane;
        bool nextSolo = !pane.AudioState.IsSolo;
        if (pane is LocalMpvPane mpv)
            mpv.UpdateLocalAudioFlags(isSolo: nextSolo);
        else if (pane is WebView2EmbedPane web)
            web.UpdateLocalAudioFlags(isSolo: nextSolo);

        await ApplyAudioPolicyToAllPanesAsync();
        ShowToast(nextSolo ? $"Solo 활성화: 셀 #{cellIndex + 1}" : $"Solo 해제: 셀 #{cellIndex + 1}");
    }

    private async Task StepSpeedAsync(int delta)
    {
        double current = FocusedPane.PlaybackSpeed;
        int idx = Array.FindIndex(SpeedSteps, s => Math.Abs(s - current) < 0.05);
        if (idx < 0) idx = 3;
        int nextIdx = Math.Clamp(idx + delta, 0, SpeedSteps.Length - 1);
        double next = SpeedSteps[nextIdx];
        await FocusedPane.SetSpeedAsync(next);
        UpdateOscFromFocusedPane();
        ShowToast($"재생 속도: {next:0.##}x");
    }

    private async Task CycleAbLoopAsync()
    {
        var (a, b) = FocusedPane.AbLoop;
        if (a is null)
        {
            var pos = FocusedPane.Position;
            await FocusedPane.SetAbLoopAsync(pos, null);
            ShowToast(_localization.Get("ToastAbLoopSetA", pos.ToString(@"mm\:ss")));
        }
        else if (b is null)
        {
            var pos = FocusedPane.Position;
            if (pos > a.Value)
            {
                await FocusedPane.SetAbLoopAsync(a, pos);
                ShowToast(_localization.Get("ToastAbLoopSetB", a.Value.ToString(@"mm\:ss"), pos.ToString(@"mm\:ss")));
            }
            else
            {
                await FocusedPane.SetAbLoopAsync(null, null);
                ShowToast(_localization.Get("ToastAbLoopCleared"));
            }
        }
        else
        {
            await FocusedPane.SetAbLoopAsync(null, null);
            ShowToast(_localization.Get("ToastAbLoopCleared"));
        }
    }

    private async Task CaptureScreenshotAsync()
    {
        try
        {
            Directory.CreateDirectory(_settings.ScreenshotDirectory);
            string fileName = $"MultiPlayer_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
            string fullPath = Path.Combine(_settings.ScreenshotDirectory, fileName);
            await FocusedPane.CaptureScreenshotAsync(fullPath);
            ShowToast(_localization.Get("ToastScreenshotSaved", fileName));
        }
        catch (Exception ex)
        {
            _logger.Error("Screenshot", "Failed to capture screenshot", ex);
            ShowToast($"스크린샷 실패: {ex.Message}");
        }
    }

    private async Task PlayPlaylistDeltaAsync(int delta)
    {
        if (_playlist.Count == 0) return;
        int next = _playlistIndex + delta;
        if (next < 0 || next >= _playlist.Count)
        {
            ShowToast(delta > 0 ? "재생목록의 마지막 파일입니다." : "재생목록의 첫 번째 파일입니다.");
            return;
        }
        _playlistIndex = next;
        string nextFile = _playlist[_playlistIndex];
        await OpenLocalFileInCellAsync(_layout.FocusedCellIndex, nextFile);
        ShowToast($"재생 ({_playlistIndex + 1}/{_playlist.Count}): {Path.GetFileName(nextFile)}");
    }

    private void ToggleStatsOverlay()
    {
        if (StatsOverlay.Visibility == Visibility.Visible)
        {
            StatsOverlay.Visibility = Visibility.Collapsed;
            _statsTimer.Stop();
        }
        else
        {
            StatsOverlay.Visibility = Visibility.Visible;
            _statsTimer.Start();
            _ = RefreshStatsAsync();
        }
    }

    private async Task RefreshStatsAsync()
    {
        if (StatsOverlay.Visibility != Visibility.Visible) return;
        var stats = await FocusedPane.GetStatsAsync();
        StatsOverlay.UpdateStats(FocusedPane.Title, stats, _layout.FocusedCellIndex, _layout.TotalCells);
    }

    private void ToggleFullscreen()
    {
        bool isFull = WindowHelper.ToggleFullscreen(this);
        TitleBarRow.Height = isFull ? new GridLength(0) : new GridLength(36);
        TopTitleBar.Visibility = isFull ? Visibility.Collapsed : Visibility.Visible;

        if (isFull)
        {
            // Fill 100% of the entire screen with video by hiding right-side chat panel while in fullscreen.
            _wasChatVisibleBeforeFullscreen = _isChatPanelVisible;
            if (_isChatPanelVisible)
            {
                SetChatPanelVisibility(false, userInitiated: false);
            }
        }
        else if (_wasChatVisibleBeforeFullscreen)
        {
            _wasChatVisibleBeforeFullscreen = false;
            SetChatPanelVisibility(true, userInitiated: false);
        }

        if (isFull)
        {
            // Start 3-second idle countdown immediately upon entering fullscreen so cursor hides after 3s.
            ResetOscHideTimer();
        }
        else
        {
            ShowChrome();
        }

        UpdateOscFromFocusedPane();
    }

    private async Task AdjustSubtitleDelayAsync(int deltaMs, IMediaPane? targetPane = null)
    {
        var pane = targetPane ?? FocusedPane;
        var nextDelay = _settings.SubtitleStyle.Delay + TimeSpan.FromMilliseconds(deltaMs);
        _settings.SubtitleStyle = _settings.SubtitleStyle with { Delay = nextDelay };

        // Lightweight sub-delay-only update so playback NEVER pauses or stutters during sync adjustment.
        await pane.SetSubtitleDelayAsync(nextDelay);

        double sec = nextDelay.TotalSeconds;
        long ms = (long)Math.Round(nextDelay.TotalMilliseconds);
        string dirLabel = ms > 0 ? "늦게" : ms < 0 ? "빠르게" : "기본";
        string sign = sec > 0 ? "+" : "";
        ShowToast($"자막 싱크: {sign}{sec:0.0}초 ({ms:+0;-0;0}ms · {dirLabel})");
    }

    private async Task ResetSubtitleDelayAsync(IMediaPane? targetPane = null)
    {
        var pane = targetPane ?? FocusedPane;
        _settings.SubtitleStyle = _settings.SubtitleStyle with { Delay = TimeSpan.Zero };
        await pane.SetSubtitleDelayAsync(TimeSpan.Zero);
        ShowToast("자막 싱크: 0.0초 (기본 초기화)");
    }

    private async Task OpenSettingsDialogAsync()
    {
        var dialog = new SettingsDialog(_settings, GetAvailableAudioDevices()) { XamlRoot = RootGrid.XamlRoot };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return;

        dialog.ApplyTo(_settings);
        _localization.SetCulture(_settings.Language);
        _audioPolicy.PreferredSingleModeOutput = _settings.SingleModeAudioOutput;
        _audioPolicy.EnableSoftLimiter = _settings.EnableSoftLimiter;
        _audioPolicy.EnableAutoGainInMultiView = _settings.EnableAutoGainInMultiView;
        _audioPolicy.EnableTwoPaneStereoPan = _settings.EnableTwoPaneStereoPan;

        await _settingsStore.SaveSettingsAsync(_settings);

        // Immediately apply Startup Holodex visibility preference if currently idle on the startup screen
        if (!_settings.HolodexShowOnStartup && _startupHolodexActive)
        {
            HideStartupHolodex();
        }

        var quality = new VideoQualityOptions(
            _settings.HwDecodeMode,
            _settings.ScalerPreset,
            _settings.HdrOutputMode,
            _settings.ManualYouTubeQualityOverride);

        foreach (var cell in _layout.Cells)
        {
            await cell.Pane.SetVideoQualityAsync(quality);
            await cell.Pane.SetSubtitleStyleAsync(_settings.SubtitleStyle);
        }

        await ApplyAudioPolicyToAllPanesAsync();
        ShowToast("설정이 저장되었습니다.");
    }

    private MenuFlyoutSubItem BuildPresetsSubmenu()
    {
        var presetSub = new MenuFlyoutSubItem { Text = _localization.Get("MenuPresets") };

        var saveItem = new MenuFlyoutItem { Text = _localization.Get("MenuSavePreset") };
        saveItem.Click += async (_, _) => await PromptSavePresetAsync();
        presetSub.Items.Add(saveItem);

        presetSub.Items.Add(new MenuFlyoutSeparator());

        if (_presets.Count == 0)
        {
            presetSub.Items.Add(new MenuFlyoutItem { Text = "(저장된 프리셋 없음)", IsEnabled = false });
        }
        else
        {
            foreach (var preset in _presets)
            {
                var captured = preset;
                var loadItem = new MenuFlyoutItem { Text = $"{preset.Name} ({preset.Columns}×{preset.Rows})" };
                loadItem.Click += async (_, _) => await LoadPresetAsync(captured);
                presetSub.Items.Add(loadItem);
            }

            presetSub.Items.Add(new MenuFlyoutSeparator());
            var deleteSub = new MenuFlyoutSubItem { Text = "프리셋 삭제" };
            foreach (var preset in _presets)
            {
                string presetName = preset.Name;
                var delItem = new MenuFlyoutItem { Text = presetName };
                delItem.Click += async (_, _) =>
                {
                    await _settingsStore.DeletePresetAsync(presetName);
                    _presets = await _settingsStore.LoadPresetsAsync();
                    ShowToast($"프리셋 삭제됨: {presetName}");
                };
                deleteSub.Items.Add(delItem);
            }
            presetSub.Items.Add(deleteSub);
        }

        return presetSub;
    }

    private async Task PromptSavePresetAsync()
    {
        var nameBox = new TextBox
        {
            Header = "프리셋 이름",
            PlaceholderText = $"예: 멀티뷰 {_layout.Columns}x{_layout.Rows}",
            Text = $"레이아웃 {_layout.Columns}x{_layout.Rows} ({DateTime.Now:MM-dd HH:mm})"
        };

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = _localization.Get("MenuSavePreset"),
            Content = nameBox,
            PrimaryButtonText = _localization.Get("Save"),
            CloseButtonText = _localization.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        var res = await dialog.ShowAsync();
        if (res != ContentDialogResult.Primary) return;

        string name = nameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;

        var preset = _layout.ExportPreset(name);
        await _settingsStore.SavePresetAsync(preset);
        _presets = await _settingsStore.LoadPresetsAsync();
        ShowToast($"멀티뷰 프리셋 저장됨: {name}");
    }

    private async Task LoadPresetAsync(MultiViewPreset preset)
    {
        if (!LayoutGridModel.IsValidDimensions(preset.Columns, preset.Rows))
        {
            ShowToast("유효하지 않은 프리셋 레이아웃입니다.");
            return;
        }

        // Apply grid dimensions and splitter weights first.
        var transition = _layout.ApplyDimensions(preset.Columns, preset.Rows, () => CreateEmptySlotPane());
        foreach (var removed in transition.RemovedPanes)
        {
            DetachPaneEvents(removed);
            await removed.DisposeAsync();
        }

        _layout.SetTrackWeights(preset.ColumnWeights, preset.RowWeights);
        RenderCurrentStage();

        // Populate every saved cell; YouTube loads automatically funnel through YtDlpService concurrency queue (2~3).
        var loadTasks = new List<Task>();
        foreach (var cell in preset.Cells)
        {
            if (cell.CellIndex < 0 || cell.CellIndex >= _layout.Cells.Count) continue;

            if (cell.SourceKind == MediaSourceKind.YouTubeUrl && !string.IsNullOrWhiteSpace(cell.Location))
            {
                var pref = cell.YouTubePreference;
                loadTasks.Add(RestoreYouTubeCellFromPresetAsync(cell, pref));
            }
            else if (cell.SourceKind == MediaSourceKind.LocalFile && !string.IsNullOrWhiteSpace(cell.Location) && File.Exists(cell.Location))
            {
                loadTasks.Add(RestoreLocalCellFromPresetAsync(cell));
            }
            else
            {
                await ClearCellAsync(cell.CellIndex);
            }
        }

        await Task.WhenAll(loadTasks);
        await ApplyAudioPolicyToAllPanesAsync();
        ShowToast($"프리셋 불러옴: {preset.Name} ({preset.Columns}×{preset.Rows})");
    }

    private async Task RestoreYouTubeCellFromPresetAsync(MultiViewPresetCell cell, YouTubeEnginePreference pref)
    {
        await OpenYouTubeUrlInCellAsync(cell.CellIndex, cell.Location!, pref, cell.DisplayTitle);
        ApplyPreservedAudioFlags(_layout.Cells[cell.CellIndex].Pane, new AudioPaneState(cell.VolumePercent, cell.IsMuted, cell.IsSolo));
    }

    private async Task RestoreLocalCellFromPresetAsync(MultiViewPresetCell cell)
    {
        await OpenLocalFileInCellAsync(cell.CellIndex, cell.Location!);
        ApplyPreservedAudioFlags(_layout.Cells[cell.CellIndex].Pane, new AudioPaneState(cell.VolumePercent, cell.IsMuted, cell.IsSolo));
    }

    private async Task ResetAllCellsAudioMixAsync()
    {
        foreach (var cell in _layout.Cells)
        {
            ApplyPreservedAudioFlags(cell.Pane, new AudioPaneState(100, IsMuted: false, IsSolo: false, StereoPan: 0));
        }

        await ApplyAudioPolicyToAllPanesAsync();
        ShowToast("모든 셀의 음소거/Solo가 초기화되었습니다.");
    }

    private Popup? _activeGridPickerPopup;

    private MenuFlyoutItem CreateSplitScreenHoverMenuItem(MenuFlyout parentFlyout, string label)
    {
        var splitItem = new MenuFlyoutItem { Text = $"{label} ▸" };

        var openDelayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        var closeDelayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        bool pointerInItem = false;
        bool pointerInPopup = false;

        void CloseSidePopup()
        {
            openDelayTimer.Stop();
            closeDelayTimer.Stop();
            if (_activeGridPickerPopup is not null)
            {
                _activeGridPickerPopup.IsOpen = false;
                _activeGridPickerPopup = null;
            }
        }

        void ShowSidePopup(bool standaloneLightDismiss = false)
        {
            if (!standaloneLightDismiss && _activeGridPickerPopup is { IsOpen: true })
                return;

            CloseSidePopup();

            var picker = new GridPickerControl();
            picker.InitializeState(_layout.Columns, _layout.Rows, _localization.CurrentCulture.StartsWith("ko"));

            var container = new Border
            {
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(245, 24, 28, 37)),
                BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(72, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(4),
                Child = picker
            };

            container.PointerEntered += (_, _) =>
            {
                pointerInPopup = true;
                closeDelayTimer.Stop();
            };
            container.PointerExited += (_, _) =>
            {
                pointerInPopup = false;
                if (!standaloneLightDismiss && !pointerInItem)
                {
                    closeDelayTimer.Stop();
                    closeDelayTimer.Start();
                }
            };

            var popup = new Popup
            {
                XamlRoot = RootGrid.XamlRoot,
                IsLightDismissEnabled = standaloneLightDismiss,
                Child = container
            };

            // Position the grid picker directly to the right of the hovered menu item (flip left if near right edge).
            try
            {
                var transform = splitItem.TransformToVisual(RootGrid);
                var topLeft = transform.TransformPoint(new Point(0, 0));
                double itemW = splitItem.ActualWidth > 0 ? splitItem.ActualWidth : 210;
                const double estimatedPickerW = 260;
                const double estimatedPickerH = 310;

                double x = topLeft.X + itemW + 6;
                if (x + estimatedPickerW > RootGrid.ActualWidth - 8)
                {
                    x = Math.Max(8, topLeft.X - estimatedPickerW - 6);
                }

                double y = topLeft.Y - 8;
                if (y + estimatedPickerH > RootGrid.ActualHeight - 8)
                {
                    y = Math.Max(8, RootGrid.ActualHeight - estimatedPickerH - 8);
                }

                popup.HorizontalOffset = x;
                popup.VerticalOffset = y;
            }
            catch
            {
                popup.HorizontalOffset = 220;
                popup.VerticalOffset = 120;
            }

            picker.DimensionsSelected += async (_, dims) =>
            {
                CloseSidePopup();
                parentFlyout.Hide();
                await ApplyGridDimensionsAsync(dims.Columns, dims.Rows);
            };

            _activeGridPickerPopup = popup;
            popup.IsOpen = true;
        }

        openDelayTimer.Tick += (_, _) =>
        {
            openDelayTimer.Stop();
            if (pointerInItem) ShowSidePopup(standaloneLightDismiss: false);
        };

        closeDelayTimer.Tick += (_, _) =>
        {
            closeDelayTimer.Stop();
            if (!pointerInItem && !pointerInPopup) CloseSidePopup();
        };

        splitItem.PointerEntered += (_, _) =>
        {
            pointerInItem = true;
            closeDelayTimer.Stop();
            openDelayTimer.Stop();
            openDelayTimer.Start();
        };

        splitItem.PointerExited += (_, _) =>
        {
            pointerInItem = false;
            openDelayTimer.Stop();
            if (!pointerInPopup)
            {
                closeDelayTimer.Stop();
                closeDelayTimer.Start();
            }
        };

        bool openedViaClick = false;
        splitItem.Click += (_, _) =>
        {
            openedViaClick = true;
            ShowSidePopup(standaloneLightDismiss: true);
        };
        parentFlyout.Closed += (_, _) =>
        {
            if (!openedViaClick) CloseSidePopup();
        };

        return splitItem;
    }

    private void ShowSingleModeContextMenu(Point position)
    {
        var flyout = new MenuFlyout();

        var openFileItem = new MenuFlyoutItem { Text = $"{_localization.Get("MenuOpenFile")} (Ctrl+O)" };
        openFileItem.Click += async (_, _) => await PickAndOpenLocalFileAsync(0);
        flyout.Items.Add(openFileItem);

        var openHolodexItem = new MenuFlyoutItem { Text = "Holodex 방송 선택... (Ctrl+H)" };
        openHolodexItem.Click += (_, _) => OpenHolodexPickerWindowForCell(0);
        flyout.Items.Add(openHolodexItem);

        var openYtItem = new MenuFlyoutItem { Text = $"{_localization.Get("MenuOpenYouTube")} (Ctrl+U)" };
        openYtItem.Click += async (_, _) => await OpenYouTubePromptForCellAsync(0);
        flyout.Items.Add(openYtItem);

        // Google Sheets-style Grid Picker pops up on the right side when hovering this item.
        flyout.Items.Add(CreateSplitScreenHoverMenuItem(flyout, _localization.Get("MenuSplitScreen")));

        flyout.Items.Add(BuildPresetsSubmenu());

        flyout.Items.Add(new MenuFlyoutSeparator());
        AppendCommonPlayerMenuItems(flyout, 0);

        flyout.ShowAt(RootGrid, new FlyoutShowOptions { Position = position });
    }

    private void ShowMultiViewCellContextMenu(int cellIndex, UIElement anchor, Point position)
    {
        var pane = _layout.Cells[cellIndex].Pane;
        var flyout = new MenuFlyout();

        var cellHolodex = new MenuFlyoutItem { Text = "이 셀에 방송목록에서 넣기... (새 창)" };
        cellHolodex.Click += (_, _) => OpenHolodexPickerWindowForCell(cellIndex);
        flyout.Items.Add(cellHolodex);

        var cellYt = new MenuFlyoutItem { Text = _localization.Get("MenuCellOpenYouTube") };
        cellYt.Click += async (_, _) => await OpenYouTubePromptForCellAsync(cellIndex);
        flyout.Items.Add(cellYt);

        var cellLocal = new MenuFlyoutItem { Text = _localization.Get("MenuCellOpenLocal") };
        cellLocal.Click += async (_, _) => await PickAndOpenLocalFileAsync(cellIndex);
        flyout.Items.Add(cellLocal);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var muteItem = new ToggleMenuFlyoutItem { Text = _localization.Get("MenuCellMute"), IsChecked = pane.AudioState.IsMuted };
        muteItem.Click += async (_, _) => await ToggleCellMuteAsync(cellIndex);
        flyout.Items.Add(muteItem);

        var soloItem = new ToggleMenuFlyoutItem { Text = _localization.Get("MenuCellSolo"), IsChecked = pane.AudioState.IsSolo };
        soloItem.Click += async (_, _) => await ToggleCellSoloAsync(cellIndex);
        flyout.Items.Add(soloItem);

        var zoomItem = new ToggleMenuFlyoutItem
        {
            Text = _localization.Get("MenuCellZoomToggle"),
            IsChecked = _layout.MaximizedCellIndex == cellIndex
        };
        zoomItem.Click += (_, _) => ToggleCellMaximize(cellIndex);
        flyout.Items.Add(zoomItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var clearItem = new MenuFlyoutItem { Text = _localization.Get("MenuCellClear") };
        clearItem.Click += async (_, _) => await ClearCellAsync(cellIndex);
        flyout.Items.Add(clearItem);

        var closeCompactItem = new MenuFlyoutItem { Text = _localization.Get("MenuCellCloseCompact") };
        closeCompactItem.Click += async (_, _) => await CloseCellAsync(cellIndex, compactGrid: true);
        flyout.Items.Add(closeCompactItem);

        flyout.Items.Add(CreateSplitScreenHoverMenuItem(flyout, _localization.Get("MenuChangeSplit")));

        var returnSingle = new MenuFlyoutItem { Text = _localization.Get("MenuReturnSingle") };
        returnSingle.Click += async (_, _) => await ReturnToSingleModeAsync(cellIndex);
        flyout.Items.Add(returnSingle);

        // Multi-View Audio Mix quick controls
        var mixSub = new MenuFlyoutSubItem { Text = "멀티뷰 오디오 믹싱" };
        var limiterItem = new ToggleMenuFlyoutItem { Text = "Soft Limiter (클리핑 방지)", IsChecked = _settings.EnableSoftLimiter };
        limiterItem.Click += async (_, _) =>
        {
            _settings.EnableSoftLimiter = !_settings.EnableSoftLimiter;
            _audioPolicy.EnableSoftLimiter = _settings.EnableSoftLimiter;
            await _settingsStore.SaveSettingsAsync(_settings);
            await ApplyAudioPolicyToAllPanesAsync();
            ShowToast(_settings.EnableSoftLimiter ? "Soft Limiter 활성화" : "Soft Limiter 비활성화");
        };
        mixSub.Items.Add(limiterItem);

        var autoGainItem = new ToggleMenuFlyoutItem { Text = "자동 게인 보정", IsChecked = _settings.EnableAutoGainInMultiView };
        autoGainItem.Click += async (_, _) =>
        {
            _settings.EnableAutoGainInMultiView = !_settings.EnableAutoGainInMultiView;
            _audioPolicy.EnableAutoGainInMultiView = _settings.EnableAutoGainInMultiView;
            await _settingsStore.SaveSettingsAsync(_settings);
            await ApplyAudioPolicyToAllPanesAsync();
        };
        mixSub.Items.Add(autoGainItem);

        var twoPanItem = new ToggleMenuFlyoutItem
        {
            Text = "2분할 스테레오 패닝 (좌/우 분리)",
            IsChecked = _settings.EnableTwoPaneStereoPan,
            IsEnabled = _layout.TotalCells == 2
        };
        twoPanItem.Click += async (_, _) =>
        {
            _settings.EnableTwoPaneStereoPan = !_settings.EnableTwoPaneStereoPan;
            _audioPolicy.EnableTwoPaneStereoPan = _settings.EnableTwoPaneStereoPan;
            await _settingsStore.SaveSettingsAsync(_settings);
            await ApplyAudioPolicyToAllPanesAsync();
            ShowToast(_settings.EnableTwoPaneStereoPan ? "2분할 좌/우 스테레오 패닝 활성화" : "2분할 스테레오 패닝 해제");
        };
        mixSub.Items.Add(twoPanItem);

        mixSub.Items.Add(new MenuFlyoutSeparator());
        var resetAudioItem = new MenuFlyoutItem { Text = "모든 셀 음소거/Solo 초기화 (전체 동시 출력)" };
        resetAudioItem.Click += async (_, _) => await ResetAllCellsAudioMixAsync();
        mixSub.Items.Add(resetAudioItem);
        flyout.Items.Add(mixSub);

        flyout.Items.Add(BuildPresetsSubmenu());

        flyout.Items.Add(new MenuFlyoutSeparator());
        AppendCommonPlayerMenuItems(flyout, cellIndex);

        flyout.ShowAt(anchor, new FlyoutShowOptions { Position = position });
    }

    private void AppendCommonPlayerMenuItems(MenuFlyout flyout, int cellIndex)
    {
        var targetPane = _layout.Cells[cellIndex].Pane;

        var playPauseItem = new MenuFlyoutItem { Text = $"{_localization.Get("MenuPlayPause")} (Space)" };
        playPauseItem.Click += async (_, _) => await targetPane.TogglePlayPauseAsync();
        flyout.Items.Add(playPauseItem);

        // Audio tracks submenu
        var audioSub = new MenuFlyoutSubItem { Text = _localization.Get("MenuAudioTrack") };
        if (targetPane.AudioTracks.Count == 0)
        {
            audioSub.Items.Add(new MenuFlyoutItem { Text = "(트랙 없음)", IsEnabled = false });
        }
        else
        {
            foreach (var tr in targetPane.AudioTracks)
            {
                var item = new ToggleMenuFlyoutItem { Text = tr.DisplayName, IsChecked = tr.IsSelected };
                int id = tr.Id;
                item.Click += async (_, _) => await targetPane.SelectAudioTrackAsync(id);
                audioSub.Items.Add(item);
            }
        }
        audioSub.Items.Add(new MenuFlyoutSeparator());
        var audioDeviceSub = new MenuFlyoutSubItem { Text = "출력 장치 선택" };
        string curDev = string.IsNullOrWhiteSpace(_settings.PreferredAudioDevice) ? "auto" : _settings.PreferredAudioDevice;
        foreach (var dev in GetAvailableAudioDevices())
        {
            string devId = dev.Id;
            var devItem = new ToggleMenuFlyoutItem
            {
                Text = dev.DisplayName,
                IsChecked = string.Equals(curDev, devId, StringComparison.OrdinalIgnoreCase)
            };
            devItem.Click += async (_, _) =>
            {
                _settings.PreferredAudioDevice = devId;
                await _settingsStore.SaveSettingsAsync(_settings);
                await ApplyAudioPolicyToAllPanesAsync();
                ShowToast($"오디오 출력 장치: {dev.DisplayName}");
            };
            audioDeviceSub.Items.Add(devItem);
        }
        audioSub.Items.Add(audioDeviceSub);

        var bitstreamItem = new ToggleMenuFlyoutItem
        {
            Text = "HDMI / S/PDIF 비트스트림 패스스루 (AC3/DTS/TrueHD)",
            IsChecked = _settings.EnableAudioBitstreamPassthrough,
            IsEnabled = _layout.Mode == ViewMode.Single
        };
        bitstreamItem.Click += async (_, _) =>
        {
            _settings.EnableAudioBitstreamPassthrough = !_settings.EnableAudioBitstreamPassthrough;
            await _settingsStore.SaveSettingsAsync(_settings);
            await ApplyAudioPolicyToAllPanesAsync();
            ShowToast(_settings.EnableAudioBitstreamPassthrough
                ? "비트스트림 패스스루 활성화 (단일 모드)"
                : "비트스트림 패스스루 해제");
        };
        audioSub.Items.Add(bitstreamItem);

        audioSub.Items.Add(new MenuFlyoutSeparator());
        var audioDelayPlus = new MenuFlyoutItem { Text = "오디오 싱크 +100ms" };
        audioDelayPlus.Click += async (_, _) => { _audioDelay += TimeSpan.FromMilliseconds(100); await targetPane.SetAudioDelayAsync(_audioDelay); ShowToast($"오디오 싱크: {_audioDelay.TotalMilliseconds:0}ms"); };
        var audioDelayMinus = new MenuFlyoutItem { Text = "오디오 싱크 -100ms" };
        audioDelayMinus.Click += async (_, _) => { _audioDelay -= TimeSpan.FromMilliseconds(100); await targetPane.SetAudioDelayAsync(_audioDelay); ShowToast($"오디오 싱크: {_audioDelay.TotalMilliseconds:0}ms"); };
        var audioDelayReset = new MenuFlyoutItem { Text = "오디오 싱크 초기화 (0ms)" };
        audioDelayReset.Click += async (_, _) => { _audioDelay = TimeSpan.Zero; await targetPane.SetAudioDelayAsync(TimeSpan.Zero); ShowToast("오디오 싱크: 0ms (초기화)"); };
        audioSub.Items.Add(audioDelayPlus);
        audioSub.Items.Add(audioDelayMinus);
        audioSub.Items.Add(audioDelayReset);
        flyout.Items.Add(audioSub);

        // Subtitle submenu (Primary + Secondary Dual Subtitle)
        var subSub = new MenuFlyoutSubItem { Text = _localization.Get("MenuSubtitle") };
        var subOff = new ToggleMenuFlyoutItem { Text = "자막 끄기", IsChecked = targetPane.SubtitleTracks.All(t => !t.IsSelected) };
        subOff.Click += async (_, _) => await targetPane.SelectSubtitleTrackAsync(null);
        subSub.Items.Add(subOff);
        foreach (var tr in targetPane.SubtitleTracks)
        {
            var item = new ToggleMenuFlyoutItem { Text = tr.DisplayName, IsChecked = tr.IsSelected };
            int id = tr.Id;
            item.Click += async (_, _) => await targetPane.SelectSubtitleTrackAsync(id);
            subSub.Items.Add(item);
        }

        // Secondary Subtitle (Dual Subtitle at top of screen)
        var dualSubMenu = new MenuFlyoutSubItem { Text = "이중 자막 (상단 보조 자막)" };
        var dualSubOff = new ToggleMenuFlyoutItem
        {
            Text = "보조 자막 끄기",
            IsChecked = targetPane.SecondarySubtitleTrackId is null
        };
        dualSubOff.Click += async (_, _) =>
        {
            await targetPane.SelectSecondarySubtitleTrackAsync(null);
            ShowToast("보조 자막 꺼짐");
        };
        dualSubMenu.Items.Add(dualSubOff);
        foreach (var tr in targetPane.SubtitleTracks)
        {
            int id = tr.Id;
            var dualItem = new ToggleMenuFlyoutItem
            {
                Text = tr.DisplayName,
                IsChecked = targetPane.SecondarySubtitleTrackId == id,
                IsEnabled = !tr.IsSelected
            };
            dualItem.Click += async (_, _) =>
            {
                await targetPane.SelectSecondarySubtitleTrackAsync(id);
                ShowToast($"이중 자막(상단) 활성화: {tr.DisplayName}");
            };
            dualSubMenu.Items.Add(dualItem);
        }
        subSub.Items.Add(new MenuFlyoutSeparator());
        subSub.Items.Add(dualSubMenu);
        subSub.Items.Add(new MenuFlyoutSeparator());
        var subDelayPlus = new MenuFlyoutItem { Text = "자막 싱크 +100ms (>)" };
        subDelayPlus.Click += async (_, _) => await AdjustSubtitleDelayAsync(+100, targetPane);
        var subDelayMinus = new MenuFlyoutItem { Text = "자막 싱크 -100ms (<)" };
        subDelayMinus.Click += async (_, _) => await AdjustSubtitleDelayAsync(-100, targetPane);
        var subDelayPlus500 = new MenuFlyoutItem { Text = "자막 싱크 +500ms (Ctrl+>)" };
        subDelayPlus500.Click += async (_, _) => await AdjustSubtitleDelayAsync(+500, targetPane);
        var subDelayMinus500 = new MenuFlyoutItem { Text = "자막 싱크 -500ms (Ctrl+<)" };
        subDelayMinus500.Click += async (_, _) => await AdjustSubtitleDelayAsync(-500, targetPane);
        var subDelayReset = new MenuFlyoutItem { Text = "자막 싱크 초기화 (0ms)" };
        subDelayReset.Click += async (_, _) => await ResetSubtitleDelayAsync(targetPane);
        var subBigger = new MenuFlyoutItem { Text = "자막 크기 크게" };
        subBigger.Click += async (_, _) =>
        {
            _settings.SubtitleStyle = _settings.SubtitleStyle with { FontSize = Math.Min(120, _settings.SubtitleStyle.FontSize + 4) };
            await targetPane.SetSubtitleStyleAsync(_settings.SubtitleStyle);
            ShowToast($"자막 크기: {_settings.SubtitleStyle.FontSize}");
        };
        var subSmaller = new MenuFlyoutItem { Text = "자막 크기 작게" };
        subSmaller.Click += async (_, _) =>
        {
            _settings.SubtitleStyle = _settings.SubtitleStyle with { FontSize = Math.Max(20, _settings.SubtitleStyle.FontSize - 4) };
            await targetPane.SetSubtitleStyleAsync(_settings.SubtitleStyle);
            ShowToast($"자막 크기: {_settings.SubtitleStyle.FontSize}");
        };
        subSub.Items.Add(subDelayPlus);
        subSub.Items.Add(subDelayMinus);
        subSub.Items.Add(subDelayPlus500);
        subSub.Items.Add(subDelayMinus500);
        subSub.Items.Add(subDelayReset);
        subSub.Items.Add(new MenuFlyoutSeparator());
        subSub.Items.Add(subBigger);
        subSub.Items.Add(subSmaller);
        flyout.Items.Add(subSub);

        // Video options submenu
        var videoSub = new MenuFlyoutSubItem { Text = _localization.Get("MenuVideoOptions") };
        foreach (AspectRatioMode aspect in Enum.GetValues<AspectRatioMode>())
        {
            var item = new ToggleMenuFlyoutItem { Text = $"비율: {aspect}", IsChecked = _transform.AspectRatio == aspect };
            var captured = aspect;
            item.Click += async (_, _) =>
            {
                _transform = _transform with { AspectRatio = captured };
                await targetPane.SetVideoTransformAsync(_transform);
            };
            videoSub.Items.Add(item);
        }
        videoSub.Items.Add(new MenuFlyoutSeparator());
        var rotateItem = new MenuFlyoutItem { Text = "90° 회전" };
        rotateItem.Click += async (_, _) =>
        {
            _transform = _transform with { RotationDegrees = (_transform.RotationDegrees + 90) % 360 };
            await targetPane.SetVideoTransformAsync(_transform);
            ShowToast($"회전: {_transform.RotationDegrees}°");
        };
        var flipItem = new ToggleMenuFlyoutItem { Text = "좌우 반전", IsChecked = _transform.FlipHorizontal };
        flipItem.Click += async (_, _) =>
        {
            _transform = _transform with { FlipHorizontal = !_transform.FlipHorizontal };
            await targetPane.SetVideoTransformAsync(_transform);
        };
        var deinterlaceItem = new ToggleMenuFlyoutItem { Text = "디인터레이싱 (D)", IsChecked = _transform.Deinterlace };
        deinterlaceItem.Click += async (_, _) =>
        {
            _transform = _transform with { Deinterlace = !_transform.Deinterlace };
            await targetPane.SetVideoTransformAsync(_transform);
            ShowToast(_transform.Deinterlace ? "디인터레이싱: 켜짐" : "디인터레이싱: 꺼짐");
        };
        var abItem = new MenuFlyoutItem { Text = "A-B 구간 반복 (L)" };
        abItem.Click += async (_, _) => await CycleAbLoopAsync();
        var screenshotItem = new MenuFlyoutItem { Text = "무손실 PNG 스크린샷 (S)" };
        screenshotItem.Click += async (_, _) => await CaptureScreenshotAsync();
        videoSub.Items.Add(rotateItem);
        videoSub.Items.Add(flipItem);
        videoSub.Items.Add(deinterlaceItem);
        videoSub.Items.Add(abItem);
        videoSub.Items.Add(screenshotItem);
        flyout.Items.Add(videoSub);

        var aotItem = new ToggleMenuFlyoutItem { Text = _localization.Get("MenuAlwaysOnTop"), IsChecked = _settings.AlwaysOnTop };
        aotItem.Click += async (_, _) =>
        {
            _settings.AlwaysOnTop = !_settings.AlwaysOnTop;
            WindowHelper.SetAlwaysOnTop(this, _settings.AlwaysOnTop);
            await _settingsStore.SaveSettingsAsync(_settings);
        };
        flyout.Items.Add(aotItem);

        // Playlist submenu
        var playlistSub = new MenuFlyoutSubItem { Text = _localization.Get("MenuPlaylist") };
        if (_playlist.Count == 0)
        {
            playlistSub.Items.Add(new MenuFlyoutItem { Text = "(재생목록 비어 있음)", IsEnabled = false });
        }
        else
        {
            for (int i = 0; i < _playlist.Count; i++)
            {
                int capturedIdx = i;
                var pItem = new ToggleMenuFlyoutItem
                {
                    Text = $"{i + 1}. {Path.GetFileName(_playlist[i])}",
                    IsChecked = i == _playlistIndex
                };
                pItem.Click += async (_, _) =>
                {
                    _playlistIndex = capturedIdx;
                    await OpenLocalFileInCellAsync(_layout.FocusedCellIndex, _playlist[capturedIdx]);
                };
                playlistSub.Items.Add(pItem);
            }
        }
        flyout.Items.Add(playlistSub);

        var statsItem = new MenuFlyoutItem { Text = $"{_localization.Get("MenuStats")} (Tab)" };
        statsItem.Click += (_, _) => ToggleStatsOverlay();
        flyout.Items.Add(statsItem);

        var chatToggleItem = new ToggleMenuFlyoutItem
        {
            Text = "YouTube 채팅 / 댓글 패널 (C)",
            IsChecked = _isChatPanelVisible
        };
        chatToggleItem.Click += async (_, _) => await ToggleChatPanelAsync();
        flyout.Items.Add(chatToggleItem);

        var googleLoginItem = new MenuFlyoutItem { Text = "YouTube Google 로그인..." };
        googleLoginItem.Click += async (_, _) =>
        {
            SetChatPanelVisibility(true, userInitiated: true);
            await ChatPanel.StartGoogleLoginAsync();
        };
        flyout.Items.Add(googleLoginItem);

        var assocSub = new MenuFlyoutSubItem { Text = "기본 프로그램 / 확장자 연결" };
        var registerAssocItem = new MenuFlyoutItem { Text = "동영상 확장자 연결 등록 (탐색기 우클릭 포함)" };
        registerAssocItem.Click += (_, _) =>
        {
            try
            {
                var report = FileAssociationService.RegisterAll();
                if (report.HasWindowsLockedExtensions)
                {
                    ShowToast($"확장자 {report.AutoAssociatedExtensions.Count}/{report.TotalExtensions}개 자동 연결됨 (일부 Windows 잠금 확장자는 기본 앱 설정에서 확정)");
                }
                else
                {
                    ShowToast($"모든 확장자({report.TotalExtensions}개)가 MultiPlayer 및 파일 아이콘으로 자동 연결되었습니다.");
                }
            }
            catch (Exception ex)
            {
                ShowToast($"확장자 등록 실패: {ex.Message}");
            }
        };
        var openDefaultAppsItem = new MenuFlyoutItem { Text = "기본 프로그램 변경 (Windows 기본 앱 설정 열기)" };
        openDefaultAppsItem.Click += (_, _) =>
        {
            try
            {
                FileAssociationService.OpenWindowsDefaultAppsSettings();
            }
            catch (Exception ex)
            {
                ShowToast($"Windows 설정 열기 실패: {ex.Message}");
            }
        };
        var unregisterAssocItem = new MenuFlyoutItem { Text = "확장자 연결 해제" };
        unregisterAssocItem.Click += (_, _) =>
        {
            try
            {
                FileAssociationService.UnregisterAll();
                ShowToast("동영상 확장자 연결이 해제되었습니다.");
            }
            catch (Exception ex)
            {
                ShowToast($"확장자 해제 실패: {ex.Message}");
            }
        };
        assocSub.Items.Add(registerAssocItem);
        assocSub.Items.Add(openDefaultAppsItem);
        assocSub.Items.Add(new MenuFlyoutSeparator());
        assocSub.Items.Add(unregisterAssocItem);
        flyout.Items.Add(assocSub);

        var checkUpdateItem = new MenuFlyoutItem { Text = "업데이트 확인 (GitHub)" };
        checkUpdateItem.Click += async (_, _) => await CheckForGitHubUpdateAsync(manualTrigger: true);
        flyout.Items.Add(checkUpdateItem);

        var settingsItem = new MenuFlyoutItem { Text = _localization.Get("MenuSettings") };
        settingsItem.Click += async (_, _) => await OpenSettingsDialogAsync();
        flyout.Items.Add(settingsItem);
    }

    private void UpdateOscFromFocusedPane()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var pane = FocusedPane;
            string oscTitle = pane.Kind == PaneKind.EmptySlot ? "MultiPlayer" : pane.Title;
            bool isYouTube = pane.Source?.Kind == MediaSourceKind.YouTubeUrl;
            OscBar.UpdatePlaybackState(
                pane.State == PanePlaybackState.Playing,
                oscTitle,
                pane.PlaybackSpeed,
                WindowHelper.IsFullscreen(this));
            OscBar.SetChatButtonVisible(isYouTube);
            OscBar.UpdateTimeline(pane.Position, pane.Duration);
            OscBar.UpdateVolume(pane.AudioState.VolumePercent, pane.AudioState.IsMuted);
        });
    }

    private void ShowChrome()
    {
        OscBar.Opacity = 1;
        OscBar.IsHitTestVisible = true;
        if (_cursorHidden)
        {
            WindowHelper.SetCursorVisible(true);
            _cursorHidden = false;
        }

        if (_displaySleepPrevented)
        {
            _displaySleepPrevented = false;
            WindowHelper.SetPreventDisplaySleep(false);
        }

        ResetOscHideTimer();
    }

    private void ResetOscHideTimer()
    {
        _oscHideTimer.Stop();
        bool isFullscreen = WindowHelper.IsFullscreen(this);
        bool anyPlaying = _layout.Cells.Any(c => c.Pane.State == PanePlaybackState.Playing);
        if (!_isPointerOverOsc && !_startupHolodexActive && (isFullscreen || anyPlaying))
        {
            _oscHideTimer.Start();
        }
    }

    private void HideChrome()
    {
        _oscHideTimer.Stop();
        bool isFullscreen = WindowHelper.IsFullscreen(this);
        bool anyPlaying = _layout.Cells.Any(c => c.Pane.State == PanePlaybackState.Playing);
        if (_isPointerOverOsc || _startupHolodexActive || (!isFullscreen && !anyPlaying))
            return;

        OscBar.Opacity = 0;
        OscBar.IsHitTestVisible = false;
        if (!_cursorHidden && (isFullscreen || (_layout.Mode == ViewMode.Single && !_isChatPanelVisible)))
        {
            WindowHelper.SetCursorVisible(false);
            _cursorHidden = true;
        }
    }

    private void SetChatPanelVisibility(bool visible, bool userInitiated)
    {
        _isChatPanelVisible = visible;
        if (userInitiated)
        {
            _userManuallyHidChat = !visible;
        }

        if (visible)
        {
            ChatSplitterColumn.Width = new GridLength(5);
            ChatPanelColumn.Width = new GridLength(Math.Clamp(_chatPanelWidth, 280, 640));
            ChatSplitter.Visibility = Visibility.Visible;
            ChatPanel.Visibility = Visibility.Visible;
        }
        else
        {
            ChatSplitterColumn.Width = new GridLength(0);
            ChatPanelColumn.Width = new GridLength(0);
            ChatSplitter.Visibility = Visibility.Collapsed;
            ChatPanel.Visibility = Visibility.Collapsed;
        }
    }

    private async Task ToggleChatPanelAsync()
    {
        bool next = !_isChatPanelVisible;
        SetChatPanelVisibility(next, userInitiated: true);
        if (next)
        {
            await SyncChatPanelWithFocusedPaneAsync(autoOpenIfYouTube: false);
        }
    }

    private async Task SyncChatPanelWithFocusedPaneAsync(bool autoOpenIfYouTube)
    {
        var pane = FocusedPane;
        bool isYouTube = pane.Source?.Kind == MediaSourceKind.YouTubeUrl;
        if (isYouTube && autoOpenIfYouTube && !_isChatPanelVisible)
        {
            SetChatPanelVisibility(true, userInitiated: false);
        }

        if (_isChatPanelVisible || isYouTube)
        {
            string label = _layout.Mode == ViewMode.MultiView
                ? $"셀 #{_layout.FocusedCellIndex + 1} · {pane.Title}"
                : pane.Title;

            if (_isChatPanelVisible)
            {
                await ChatPanel.SetVideoAsync(isYouTube ? pane.Source?.Location : null, label);
            }
        }
    }

    private void ChatSplitter_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        ChatSplitter.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(200, 76, 194, 255));
    }

    private void ChatSplitter_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingChatSplitter)
        {
            ChatSplitter.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(56, 255, 255, 255));
        }
    }

    private void ChatSplitter_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingChatSplitter = true;
        _chatDragStartX = e.GetCurrentPoint(ContentLayoutGrid).Position.X;
        _chatDragStartWidth = ChatPanelColumn.Width.Value;
        ChatSplitter.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void ChatSplitter_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingChatSplitter) return;
        double currentX = e.GetCurrentPoint(ContentLayoutGrid).Position.X;
        double delta = _chatDragStartX - currentX;
        _chatPanelWidth = Math.Clamp(_chatDragStartWidth + delta, 280, 640);
        ChatPanelColumn.Width = new GridLength(_chatPanelWidth);
    }

    private void ChatSplitter_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingChatSplitter) return;
        _isDraggingChatSplitter = false;
        ChatSplitter.ReleasePointerCapture(e.Pointer);
        ChatSplitter.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(56, 255, 255, 255));
        e.Handled = true;
    }

    private void ChatSplitter_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingChatSplitter = false;
        ChatSplitter.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(56, 255, 255, 255));
    }

    private void ShowToast(string message)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ToastText.Text = message;
            ToastBanner.Opacity = 1;
            _toastTimer.Stop();
            _toastTimer.Start();
        });
    }

    private async Task SaveCurrentResumePositionAsync()
    {
        if (!_settings.ResumePlayback) return;
        foreach (var cell in _layout.Cells)
        {
            if (cell.Pane.Source is not null && cell.Pane.Duration.TotalSeconds > 10)
            {
                await _resumeStore.SavePositionAsync(cell.Pane.Source, cell.Pane.Position, cell.Pane.Duration);
            }
        }
    }

    private void OnPanePositionChanged(object? sender, TimeSpan pos)
    {
        if (ReferenceEquals(sender, FocusedPane))
        {
            DispatcherQueue.TryEnqueue(() => OscBar.UpdateTimeline(pos, FocusedPane.Duration));
        }
    }

    private void OnPaneDurationChanged(object? sender, TimeSpan dur)
    {
        if (ReferenceEquals(sender, FocusedPane))
        {
            DispatcherQueue.TryEnqueue(() => OscBar.UpdateTimeline(FocusedPane.Position, dur));
        }
    }

    private void OnPaneStateChanged(object? sender, PanePlaybackState state)
    {
        DispatcherQueue.TryEnqueue(UpdateDisplaySleepLock);
        if (ReferenceEquals(sender, FocusedPane))
        {
            UpdateOscFromFocusedPane();
            DispatcherQueue.TryEnqueue(ResetOscHideTimer);
        }
    }

    private void OnPaneErrorOccurred(object? sender, PaneErrorEventArgs e)
    {
        _logger.Error("Playback", e.Message);
        ShowToast($"재생 오류: {e.Message}");
    }

    private void OnPaneEndOfFileReached(object? sender, EventArgs e)
    {
        if (_layout.Mode == ViewMode.Single && _playlistIndex + 1 < _playlist.Count)
        {
            DispatcherQueue.TryEnqueue(async () => await PlayPlaylistDeltaAsync(+1));
        }
    }

    private void RootGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pos = e.GetCurrentPoint(RootGrid).Position;
        // Ignore spurious 0px/sub-pixel synthetic PointerMoved events from SwapChain updates so the 3s hide timer completes reliably.
        if (Math.Abs(pos.X - _lastPointerPosition.X) < 2.0 && Math.Abs(pos.Y - _lastPointerPosition.Y) < 2.0)
            return;

        _lastPointerPosition = pos;
        ShowChrome();
    }

    private bool CanReturnToStartupDexOnBackNavigation() =>
        !_startupHolodexActive &&
        _layout.Mode == ViewMode.Single &&
        _canReturnToDexOnBack &&
        FocusedPane.Source?.Kind == MediaSourceKind.YouTubeUrl;

    private async void RootGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var props = e.GetCurrentPoint(RootGrid).Properties;
        if (props.PointerUpdateKind != PointerUpdateKind.XButton1Pressed && !props.IsXButton1Pressed)
            return;

        if (_startupHolodexActive)
            return;
        if (e.OriginalSource is DependencyObject src && IsDescendantOf(src, ChatPanel))
            return;

        if (WindowHelper.IsFullscreen(this))
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }

        if (_layout.Mode == ViewMode.MultiView && _layout.MaximizedCellIndex is not null)
        {
            e.Handled = true;
            await ReturnToStartupHolodexAsync();
            return;
        }

        if (CanReturnToStartupDexOnBackNavigation())
        {
            e.Handled = true;
            await ReturnToStartupHolodexAsync();
        }
    }

    private void RootGrid_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_cursorHidden)
        {
            WindowHelper.SetCursorVisible(true);
            _cursorHidden = false;
        }

        if (_displaySleepPrevented)
        {
            _displaySleepPrevented = false;
            WindowHelper.SetPreventDisplaySleep(false);
        }
    }

    private void RootGrid_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        ShowChrome();
        if (_layout.Mode == ViewMode.Single)
        {
            ShowSingleModeContextMenu(e.GetPosition(RootGrid));
        }
        else
        {
            ShowMultiViewCellContextMenu(_layout.FocusedCellIndex, RootGrid, e.GetPosition(RootGrid));
        }
        e.Handled = true;
    }

    private void RootGrid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement fe && IsDescendantOf(fe, OscBar))
            return;
        ToggleFullscreen();
    }

    private static bool IsDescendantOf(DependencyObject child, DependencyObject target)
    {
        DependencyObject? cur = child;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, target)) return true;
            cur = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(cur);
        }

        return false;
    }

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        bool accepts = e.DataView.Contains(StandardDataFormats.StorageItems)
            || e.DataView.Contains(StandardDataFormats.WebLink)
            || e.DataView.Contains(StandardDataFormats.Text);

        e.AcceptedOperation = accepts ? DataPackageOperation.Copy : DataPackageOperation.None;
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.WebLink))
        {
            var uri = await e.DataView.GetWebLinkAsync();
            if (YouTubeUrlParser.IsYouTubeUrl(uri.AbsoluteUri))
            {
                var pref = _settings.PreferOfficialEmbedDefault
                    ? YouTubeEnginePreference.ForceWebView2
                    : YouTubeEnginePreference.AutoYtDlpFirst;
                await OpenYouTubeUrlInCellAsync(_layout.FocusedCellIndex, uri.AbsoluteUri, pref);
                return;
            }
        }
        else if (e.DataView.Contains(StandardDataFormats.Text) && !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            string text = await e.DataView.GetTextAsync();
            string? yt = YouTubeUrlParser.ExtractFirstYouTubeUrlFromText(text);
            if (!string.IsNullOrWhiteSpace(yt))
            {
                var pref = _settings.PreferOfficialEmbedDefault
                    ? YouTubeEnginePreference.ForceWebView2
                    : YouTubeEnginePreference.AutoYtDlpFirst;
                await OpenYouTubeUrlInCellAsync(_layout.FocusedCellIndex, yt, pref);
                return;
            }
        }

        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        if (items.Count == 0) return;

        var videoFiles = new List<string>();
        var subFiles = new List<string>();

        foreach (var item in items)
        {
            if (item is StorageFile file)
            {
                if (SubtitleLoaderService.IsSubtitleFile(file.Path)) subFiles.Add(file.Path);
                else videoFiles.Add(file.Path);
            }
            else if (item is StorageFolder folder)
            {
                var found = Directory.EnumerateFiles(folder.Path, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(p => VideoExtensions.Contains(Path.GetExtension(p)))
                    .OrderBy(p => Path.GetFileName(p), NaturalStringComparer.Instance);
                videoFiles.AddRange(found);
            }
        }

        foreach (string sub in subFiles)
        {
            await FocusedPane.AddExternalSubtitleAsync(sub);
            ShowToast($"자막 추가: {Path.GetFileName(sub)}");
        }

        if (videoFiles.Count > 0)
        {
            videoFiles.Sort((a, b) => NaturalStringComparer.Instance.Compare(Path.GetFileName(a), Path.GetFileName(b)));
            if (_layout.Mode == ViewMode.Single)
            {
                _playlist.Clear();
                if (videoFiles.Count == 1 && _settings.AutoLoadFolderPlaylist)
                {
                    _playlist.AddRange(SubtitleLoaderService.BuildFolderPlaylist(videoFiles[0], VideoExtensions));
                    _playlistIndex = Math.Max(0, _playlist.FindIndex(p => string.Equals(p, videoFiles[0], StringComparison.OrdinalIgnoreCase)));
                }
                else
                {
                    _playlist.AddRange(videoFiles);
                    _playlistIndex = 0;
                }
            }
            await OpenLocalFileInCellAsync(_layout.FocusedCellIndex, videoFiles[0]);
        }
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Intercept Enter BEFORE any focused toolbar button (like TopOpenFileButton) can handle it as a Click.
        if (e.Key != VirtualKey.Enter)
            return;

        if (_startupHolodexActive)
            return;

        if (e.OriginalSource is DependencyObject src &&
            (IsDescendantOf(src, ChatPanel) ||
             IsDescendantOf(src, StartupHolodexView) ||
             src is TextBox or PasswordBox or RichEditBox or NumberBox))
        {
            return;
        }

        // Do not hijack Enter when a modal ContentDialog is open.
        if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
            .Any(p => p.Child is ContentDialog))
        {
            return;
        }

        ToggleFullscreen();
        e.Handled = true;
    }

    private async void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Do not hijack keyboard shortcuts while user is typing inside the YouTube Chat or Startup Holodex view.
        if (e.OriginalSource is DependencyObject src &&
            (IsDescendantOf(src, ChatPanel) || IsDescendantOf(src, StartupHolodexView)))
            return;

        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
        bool alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down);

        // 1~9 focus switch in Multi-View mode
        if (!ctrl && !alt && e.Key >= VirtualKey.Number1 && e.Key <= VirtualKey.Number9)
        {
            int targetCell = (int)(e.Key - VirtualKey.Number1);
            if (targetCell < _layout.TotalCells)
            {
                _layout.SetFocus(targetCell);
                _multiViewHost?.RefreshCellStates(_layout);
                UpdateOscFromFocusedPane();
                UpdateWindowTitle();
                await SyncChatPanelWithFocusedPaneAsync(autoOpenIfYouTube: false);
                e.Handled = true;
                return;
            }
        }

        switch (e.Key)
        {
            case VirtualKey.Space:
                if (shift)
                {
                    foreach (var cell in _layout.Cells) await cell.Pane.TogglePlayPauseAsync();
                }
                else
                {
                    await FocusedPane.TogglePlayPauseAsync();
                }
                e.Handled = true;
                break;

            case VirtualKey.Left:
                await FocusedPane.SeekAsync(TimeSpan.FromSeconds(-(shift ? _settings.LargeSeekStepSeconds : _settings.SeekStepSeconds)), SeekMode.Relative);
                e.Handled = true;
                break;

            case VirtualKey.Right:
                await FocusedPane.SeekAsync(TimeSpan.FromSeconds(shift ? _settings.LargeSeekStepSeconds : _settings.SeekStepSeconds), SeekMode.Relative);
                e.Handled = true;
                break;

            case VirtualKey.Up:
                await SetCellVolumeAsync(_layout.FocusedCellIndex, FocusedPane.AudioState.VolumePercent + 5);
                e.Handled = true;
                break;

            case VirtualKey.Down:
                await SetCellVolumeAsync(_layout.FocusedCellIndex, FocusedPane.AudioState.VolumePercent - 5);
                e.Handled = true;
                break;

            case VirtualKey.M:
                await ToggleCellMuteAsync(_layout.FocusedCellIndex);
                e.Handled = true;
                break;

            case VirtualKey.Enter:
                ToggleFullscreen();
                e.Handled = true;
                break;

            case VirtualKey.Escape:
            case VirtualKey.GoBack:
                if (WindowHelper.IsFullscreen(this))
                {
                    ToggleFullscreen();
                    e.Handled = true;
                }
                else if (_layout.Mode == ViewMode.MultiView && _layout.MaximizedCellIndex is not null)
                {
                    await ReturnToStartupHolodexAsync();
                    e.Handled = true;
                }
                else if (CanReturnToStartupDexOnBackNavigation())
                {
                    await ReturnToStartupHolodexAsync();
                    e.Handled = true;
                }
                break;

            case VirtualKey.PageUp:
                await PlayPlaylistDeltaAsync(-1);
                e.Handled = true;
                break;

            case VirtualKey.PageDown:
                await PlayPlaylistDeltaAsync(+1);
                e.Handled = true;
                break;

            case VirtualKey.D when !ctrl && !alt:
                _transform = _transform with { Deinterlace = !_transform.Deinterlace };
                await FocusedPane.SetVideoTransformAsync(_transform);
                ShowToast(_transform.Deinterlace ? "디인터레이싱: 켜짐" : "디인터레이싱: 꺼짐");
                e.Handled = true;
                break;

            case VirtualKey.O when ctrl:
                await PickAndOpenLocalFileAsync(_layout.FocusedCellIndex);
                e.Handled = true;
                break;

            case VirtualKey.U when ctrl:
                await OpenYouTubePromptForCellAsync(_layout.FocusedCellIndex);
                e.Handled = true;
                break;

            case VirtualKey.H when ctrl:
                OpenHolodexPickerWindowForCell(_layout.FocusedCellIndex);
                e.Handled = true;
                break;

            case VirtualKey.Tab:
            case VirtualKey.J when ctrl:
                ToggleStatsOverlay();
                e.Handled = true;
                break;

            case VirtualKey.S when !ctrl:
                await CaptureScreenshotAsync();
                e.Handled = true;
                break;

            case VirtualKey.L:
                await CycleAbLoopAsync();
                e.Handled = true;
                break;

            case VirtualKey.C when !ctrl && !alt:
                await ToggleChatPanelAsync();
                e.Handled = true;
                break;

            case (VirtualKey)190: // '.' (frame step) vs '>' = Shift + '.' (subtitle sync)
                if (shift)
                {
                    await AdjustSubtitleDelayAsync(ctrl ? +500 : +100);
                }
                else
                {
                    await FocusedPane.StepFrameAsync(+1);
                    ShowToast("다음 프레임 (+1f)");
                }
                e.Handled = true;
                break;

            case (VirtualKey)188: // ',' (frame step) vs '<' = Shift + ',' (subtitle sync)
                if (shift)
                {
                    await AdjustSubtitleDelayAsync(ctrl ? -500 : -100);
                }
                else
                {
                    await FocusedPane.StepFrameAsync(-1);
                    ShowToast("이전 프레임 (-1f)");
                }
                e.Handled = true;
                break;

            case (VirtualKey)219: // '['
                await StepSpeedAsync(-1);
                e.Handled = true;
                break;

            case (VirtualKey)221: // ']'
                await StepSpeedAsync(+1);
                e.Handled = true;
                break;
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _oscHideTimer.Stop();
        _statsTimer.Stop();
        _toastTimer.Stop();
        _resumeSaveTimer.Stop();
        try { _windowLifetimeCts.Cancel(); } catch { }
        _windowLifetimeCts.Dispose();
        _updateService.Dispose();

        if (_cursorHidden)
        {
            WindowHelper.SetCursorVisible(true);
            _cursorHidden = false;
        }

        if (_displaySleepPrevented)
        {
            _displaySleepPrevented = false;
            WindowHelper.SetPreventDisplaySleep(false);
        }

        // Snapshot resume positions synchronously on UI thread, then persist on ThreadPool
        // (avoids DispatcherQueueSynchronizationContext deadlock from blocking .GetResult() on UI thread).
        var resumeSnapshots = new List<(MediaSource Source, TimeSpan Position, TimeSpan Duration)>();
        if (_settings.ResumePlayback)
        {
            foreach (var cell in _layout.Cells)
            {
                if (cell.Pane.Source is not null && cell.Pane.Duration.TotalSeconds > 10)
                {
                    resumeSnapshots.Add((cell.Pane.Source, cell.Pane.Position, cell.Pane.Duration));
                }
            }
        }

        var panesToDispose = _layout.Cells.Select(c => c.Pane).ToList();
        foreach (var pane in panesToDispose)
        {
            DetachPaneEvents(pane);
        }

        try
        {
            Task.Run(async () =>
            {
                foreach (var (src, pos, dur) in resumeSnapshots)
                {
                    try { await _resumeStore.SavePositionAsync(src, pos, dur).ConfigureAwait(false); } catch { }
                }
            }).Wait(TimeSpan.FromMilliseconds(600));
        }
        catch { }

        // Close any open Holodex picker windows cleanly.
        foreach (var pickerWin in _openHolodexWindows.ToList())
        {
            try { pickerWin.Close(); } catch { }
        }
        _openHolodexWindows.Clear();

        // Detach visual trees on UI thread first, then tear down native mpv/yt-dlp handles off the UI thread.
        StartupHolodexView.Dispose();
        ChatPanel.Dispose();
        _multiViewHost?.DetachAllPanes();
        StageContainer.Children.Clear();

        try
        {
            Task.Run(() =>
            {
                foreach (var pane in panesToDispose)
                {
                    try { pane.Dispose(); } catch { }
                }

                try { _ytDlpService.Dispose(); } catch { }
            }).Wait(TimeSpan.FromMilliseconds(1500));
        }
        catch { }
    }
}
