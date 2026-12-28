using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using MultiPlayer.App.Interop;
using MultiPlayer.Core.Models;
using MultiPlayer.Core.Services;
using Windows.System;

namespace MultiPlayer.App.Controls;

public sealed record HolodexVideoSelectedEventArgs(string VideoId, string YouTubeUrl, string? Title);

public sealed partial class HolodexBrowserControl : UserControl, IDisposable
{
    private const string HolodexHomeUrl = "https://holodex.net/";

    private readonly HolodexApiClient _apiClient = new();
    private CancellationTokenSource? _fetchCts;
    private string _apiKey = string.Empty;
    private string _selectedOrg = "Hololive";
    private string _selectedStatus = "live";
    private bool _useWebMode = true;
    private bool _webViewInitialized;
    private bool _webViewInitializing;
    private bool _disposed;
    private string? _lastInterceptedVideoId;
    private DateTimeOffset _lastInterceptTime;

    public HolodexBrowserControl()
    {
        InitializeComponent();
        SelectOrgInCombo(_selectedOrg);
    }

    public event EventHandler<HolodexVideoSelectedEventArgs>? VideoSelected;
    public event EventHandler<string>? ApiKeyChanged;
    public event EventHandler<FrameworkElement>? OpenSplitPickerRequested;
    public event EventHandler? OpenYouTubeUrlRequested;
    public event EventHandler? OpenLocalFileRequested;

    public async Task InitializeAsync(
        string? apiKey,
        string? preferredOrg,
        string headerTitle,
        bool showQuickMediaButtons = false)
    {
        _apiKey = apiKey?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(preferredOrg))
        {
            _selectedOrg = preferredOrg;
            SelectOrgInCombo(_selectedOrg);
        }

        HeaderTitleText.Text = headerTitle;
        QuickSplitButton.Visibility = showQuickMediaButtons ? Visibility.Visible : Visibility.Collapsed;
        QuickYouTubeButton.Visibility = showQuickMediaButtons ? Visibility.Visible : Visibility.Collapsed;
        QuickLocalButton.Visibility = showQuickMediaButtons ? Visibility.Visible : Visibility.Collapsed;

        // Default to API mode if user configured a Holodex X-APIKEY; otherwise open Web mode immediately with zero setup.
        bool preferApi = !string.IsNullOrWhiteSpace(_apiKey);
        await SwitchModeAsync(useWebMode: !preferApi);
    }

    public void UpdateApiKey(string? apiKey)
    {
        _apiKey = apiKey?.Trim() ?? string.Empty;
    }

    private async Task SwitchModeAsync(bool useWebMode)
    {
        _useWebMode = useWebMode;
        ApiModeButton.IsChecked = !useWebMode;
        WebModeButton.IsChecked = useWebMode;

        ApiFilterBar.Visibility = useWebMode ? Visibility.Collapsed : Visibility.Visible;
        ApiGridContainer.Visibility = useWebMode ? Visibility.Collapsed : Visibility.Visible;
        HolodexWebView.Visibility = useWebMode ? Visibility.Visible : Visibility.Collapsed;

        if (useWebMode)
        {
            await EnsureWebViewLoadedAsync();
        }
        else
        {
            await LoadFromApiAsync();
        }
    }

    private async Task EnsureWebViewLoadedAsync()
    {
        if (_disposed) return;

        if (_webViewInitialized)
            return;

        if (_webViewInitializing)
        {
            while (_webViewInitializing && !_disposed)
                await Task.Delay(40);
            return;
        }

        _webViewInitializing = true;
        SetLoading(true);
        try
        {
            var env = await WebView2ProfileHelper.GetSharedEnvironmentAsync();
            await HolodexWebView.EnsureCoreWebView2Async(env);
            if (_disposed || HolodexWebView.CoreWebView2 is null) return;

            var core = HolodexWebView.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = false;

            // Inject capture-phase click interceptor on every page so clicking any Holodex stream plays in libmpv immediately.
            await core.AddScriptToExecuteOnDocumentCreatedAsync("""
                (() => {
                    if (window.__mpHolodexHooked) return;
                    window.__mpHolodexHooked = true;
                    document.addEventListener('click', (e) => {
                        const a = e.target && e.target.closest ? e.target.closest('a[href]') : null;
                        if (!a) return;
                        const href = a.getAttribute('href') || '';
                        const m = href.match(/(?:^\/watch\/|holodex\.net\/watch\/|youtube\.com\/watch\?v=|youtu\.be\/)([A-Za-z0-9_-]{11})/);
                        if (!m) return;
                        e.preventDefault();
                        e.stopPropagation();
                        e.stopImmediatePropagation();
                        const titleEl = a.querySelector('.video-card-title, [title]') || a;
                        const title = (titleEl.getAttribute && titleEl.getAttribute('title')) || (a.innerText || '').trim().split('\n')[0] || '';
                        window.chrome.webview.postMessage(JSON.stringify({ type: 'selectVideo', videoId: m[1], title }));
                    }, true);
                })();
                """);

            core.WebMessageReceived += (_, args) =>
            {
                try
                {
                    string json = args.TryGetWebMessageAsString();
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "selectVideo")
                    {
                        string? videoId = doc.RootElement.TryGetProperty("videoId", out var idEl) ? idEl.GetString() : null;
                        string? title = doc.RootElement.TryGetProperty("title", out var ttEl) ? ttEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(videoId))
                        {
                            EmitVideoSelected(videoId, title);
                        }
                    }
                }
                catch { }
            };

            // Fallback interception if SPA history navigation or external link navigates to /watch/<id>.
            core.NavigationStarting += (_, args) =>
            {
                if (HolodexUrlHelper.TryExtractVideoId(args.Uri, out var vid) && !string.IsNullOrWhiteSpace(vid))
                {
                    args.Cancel = true;
                    EmitVideoSelected(vid, null);
                }
            };

            core.SourceChanged += async (_, _) =>
            {
                string src = core.Source ?? string.Empty;
                if (HolodexUrlHelper.TryExtractVideoId(src, out var vid) && !string.IsNullOrWhiteSpace(vid))
                {
                    EmitVideoSelected(vid, null);
                    try
                    {
                        await core.ExecuteScriptAsync("if (history.length > 1) history.back(); else location.href = 'https://holodex.net/';");
                    }
                    catch { }
                }
            };

            core.NewWindowRequested += (_, args) =>
            {
                if (HolodexUrlHelper.TryExtractVideoId(args.Uri, out var vid) && !string.IsNullOrWhiteSpace(vid))
                {
                    args.Handled = true;
                    EmitVideoSelected(vid, null);
                }
            };

            core.NavigationCompleted += (_, _) => SetLoading(false);

            _webViewInitialized = true;
            core.Navigate(HolodexHomeUrl);
        }
        finally
        {
            _webViewInitializing = false;
            SetLoading(false);
        }
    }

    private async Task LoadFromApiAsync(string? searchQuery = null)
    {
        if (_disposed) return;

        CancelPendingFetch();
        _fetchCts = new CancellationTokenSource();
        var ct = _fetchCts.Token;

        SetLoading(true);
        ApiStatusOverlay.Visibility = Visibility.Collapsed;

        try
        {
            HolodexFetchResult result = string.IsNullOrWhiteSpace(searchQuery)
                ? await _apiClient.GetLiveAsync(_apiKey, _selectedOrg, _selectedStatus, limit: 45, ct)
                : await _apiClient.SearchVideosAsync(_apiKey, searchQuery, _selectedOrg, limit: 35, ct);

            if (ct.IsCancellationRequested || _disposed) return;

            if (result.Status != HolodexApiStatus.Ok)
            {
                VideoGridView.ItemsSource = null;
                ApiStatusMessage.Text = result.Status == HolodexApiStatus.MissingApiKey
                    ? "Holodex API v2(docs.holodex.net)는 X-APIKEY가 필요합니다.\nholodex.net 계정 설정에서 발급한 API 키를 입력하거나, 키 없이 '웹 모드'로 바로 이용할 수 있습니다."
                    : result.ErrorMessage ?? "Holodex 데이터를 불러오지 못했습니다.";
                ApiStatusOverlay.Visibility = Visibility.Visible;
                return;
            }

            VideoGridView.ItemsSource = result.Videos;
            if (result.Videos.Count == 0)
            {
                ApiStatusMessage.Text = "표시할 방송이 없습니다.";
                ApiStatusOverlay.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer request.
        }
        finally
        {
            SetLoading(false);
        }
    }

    private void EmitVideoSelected(string videoId, string? title)
    {
        // Debounce duplicate events (e.g., click hook + SourceChanged within 500ms)
        var now = DateTimeOffset.UtcNow;
        if (string.Equals(_lastInterceptedVideoId, videoId, StringComparison.Ordinal) &&
            (now - _lastInterceptTime).TotalMilliseconds < 600)
        {
            return;
        }

        _lastInterceptedVideoId = videoId;
        _lastInterceptTime = now;

        string watchUrl = $"https://www.youtube.com/watch?v={videoId}";
        DispatcherQueue.TryEnqueue(() =>
            VideoSelected?.Invoke(this, new HolodexVideoSelectedEventArgs(videoId, watchUrl, title)));
    }

    private async Task PromptApiKeyAsync()
    {
        var keyBox = new TextBox
        {
            Header = "Holodex X-APIKEY (https://holodex.net/login → Account Settings)",
            PlaceholderText = "발급받은 Holodex API 키를 붙여넣으세요",
            Text = _apiKey,
            Width = 420
        };

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Holodex API 키 설정",
            Content = keyBox,
            PrimaryButtonText = "저장 및 API 모드 열기",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Primary
        };

        var res = await dialog.ShowAsync();
        if (res != ContentDialogResult.Primary) return;

        _apiKey = keyBox.Text.Trim();
        ApiKeyChanged?.Invoke(this, _apiKey);

        if (!string.IsNullOrWhiteSpace(_apiKey))
        {
            await SwitchModeAsync(useWebMode: false);
        }
    }

    private void SelectOrgInCombo(string org)
    {
        for (int i = 0; i < OrgCombo.Items.Count; i++)
        {
            if (OrgCombo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag?.ToString(), org, StringComparison.OrdinalIgnoreCase))
            {
                OrgCombo.SelectedIndex = i;
                return;
            }
        }

        if (OrgCombo.Items.Count > 0) OrgCombo.SelectedIndex = 0;
    }

    private void SetLoading(bool loading)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_disposed) return;
            LoadingRing.IsActive = loading;
            LoadingRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    private void CancelPendingFetch()
    {
        if (_fetchCts is not null)
        {
            try { _fetchCts.Cancel(); } catch { }
            _fetchCts.Dispose();
            _fetchCts = null;
        }
    }

    private async void ApiModeButton_Click(object sender, RoutedEventArgs e) =>
        await SwitchModeAsync(useWebMode: false);

    private async void WebModeButton_Click(object sender, RoutedEventArgs e) =>
        await SwitchModeAsync(useWebMode: true);

    private async void ApiKeyButton_Click(object sender, RoutedEventArgs e) =>
        await PromptApiKeyAsync();

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_useWebMode)
        {
            if (_webViewInitialized && HolodexWebView.CoreWebView2 is not null)
                HolodexWebView.CoreWebView2.Reload();
            else
                await EnsureWebViewLoadedAsync();
        }
        else
        {
            await LoadFromApiAsync(SearchBox.Text);
        }
    }

    private async void StatusTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked) return;
        string status = clicked.Tag?.ToString() ?? "live";
        _selectedStatus = status;

        LiveTabBtn.IsChecked = status == "live";
        UpcomingTabBtn.IsChecked = status == "upcoming";
        PastTabBtn.IsChecked = status == "past";

        await LoadFromApiAsync();
    }

    private async void OrgCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OrgCombo.SelectedItem is ComboBoxItem item && item.Tag is string org)
        {
            _selectedOrg = org;
            if (!_useWebMode && IsLoaded)
            {
                await LoadFromApiAsync(SearchBox.Text);
            }
        }
    }

    private async void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await LoadFromApiAsync(SearchBox.Text);
        }
    }

    private async void SearchButton_Click(object sender, RoutedEventArgs e) =>
        await LoadFromApiAsync(SearchBox.Text);

    private void VideoGridView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is HolodexVideoItem item && !string.IsNullOrWhiteSpace(item.Id))
        {
            EmitVideoSelected(item.Id, item.Title);
        }
    }

    private void QuickSplitButton_Click(object sender, RoutedEventArgs e) =>
        OpenSplitPickerRequested?.Invoke(this, QuickSplitButton);

    private void QuickYouTubeButton_Click(object sender, RoutedEventArgs e) =>
        OpenYouTubeUrlRequested?.Invoke(this, EventArgs.Empty);

    private void QuickLocalButton_Click(object sender, RoutedEventArgs e) =>
        OpenLocalFileRequested?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelPendingFetch();
        _apiClient.Dispose();
        try { HolodexWebView.Close(); } catch { }
    }
}
