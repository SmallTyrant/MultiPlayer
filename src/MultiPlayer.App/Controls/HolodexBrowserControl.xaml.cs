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

public sealed record HolodexHiddenChangedEventArgs(
    IReadOnlyList<HiddenHolodexChannel> HiddenChannels,
    IReadOnlyList<HiddenHolodexVideo> HiddenVideos);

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

    private List<HiddenHolodexChannel> _hiddenChannels = [];
    private List<HiddenHolodexVideo> _hiddenVideos = [];
    private List<HolodexVideoItem> _lastApiVideos = [];

    public HolodexBrowserControl()
    {
        InitializeComponent();
        SelectOrgInCombo(_selectedOrg);
    }

    public event EventHandler<HolodexVideoSelectedEventArgs>? VideoSelected;
    public event EventHandler<string>? ApiKeyChanged;
    public event EventHandler<string>? OrganizationChanged;
    public event EventHandler<HolodexHiddenChangedEventArgs>? HiddenFiltersChanged;
    public event EventHandler<FrameworkElement>? OpenSplitPickerRequested;
    public event EventHandler? OpenYouTubeUrlRequested;
    public event EventHandler? OpenLocalFileRequested;

    public async Task InitializeAsync(
        string? apiKey,
        string? preferredOrg,
        string headerTitle,
        bool showQuickMediaButtons = false,
        IEnumerable<HiddenHolodexChannel>? hiddenChannels = null,
        IEnumerable<HiddenHolodexVideo>? hiddenVideos = null)
    {
        _apiKey = apiKey?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(preferredOrg))
        {
            _selectedOrg = preferredOrg;
            SelectOrgInCombo(_selectedOrg);
        }
        UpdateOrgToggleButtons();

        if (hiddenChannels is not null || hiddenVideos is not null)
        {
            _hiddenChannels = hiddenChannels?.ToList() ?? [];
            _hiddenVideos = hiddenVideos?.ToList() ?? [];
            UpdateHiddenButtonLabel();
        }

        HeaderTitleText.Text = headerTitle;
        QuickSplitButton.Visibility = showQuickMediaButtons ? Visibility.Visible : Visibility.Collapsed;
        QuickYouTubeButton.Visibility = showQuickMediaButtons ? Visibility.Visible : Visibility.Collapsed;
        QuickLocalButton.Visibility = showQuickMediaButtons ? Visibility.Visible : Visibility.Collapsed;

        // Default to API mode if user configured a Holodex X-APIKEY; otherwise open Web mode immediately with zero setup.
        bool preferApi = !string.IsNullOrWhiteSpace(_apiKey);
        await SwitchModeAsync(useWebMode: !preferApi);
    }

    public string CurrentOrg => _selectedOrg;

    private static string GetWebUrlForOrg(string? org)
    {
        if (string.IsNullOrWhiteSpace(org) || string.Equals(org, "All", StringComparison.OrdinalIgnoreCase))
            return HolodexHomeUrl;

        return $"https://holodex.net/?org={Uri.EscapeDataString(org)}";
    }

    public async Task SwitchOrganizationAsync(string org, string? headerTitle = null, bool notifyChange = false)
    {
        if (_disposed) return;

        _selectedOrg = string.IsNullOrWhiteSpace(org) ? "Hololive" : org;
        if (!string.IsNullOrWhiteSpace(headerTitle))
            HeaderTitleText.Text = headerTitle;
        SelectOrgInCombo(_selectedOrg);
        UpdateOrgToggleButtons();

        if (notifyChange)
        {
            OrganizationChanged?.Invoke(this, _selectedOrg);
        }

        if (_useWebMode)
        {
            await EnsureWebViewLoadedAsync();
            if (!_disposed && HolodexWebView.CoreWebView2 is not null)
            {
                SetLoading(true);
                HolodexWebView.CoreWebView2.Navigate(GetWebUrlForOrg(_selectedOrg));
            }
        }
        else
        {
            await LoadFromApiAsync(SearchBox.Text);
        }
    }

    private void UpdateOrgToggleButtons()
    {
        bool isNiji = string.Equals(_selectedOrg, "Nijisanji", StringComparison.OrdinalIgnoreCase);
        bool isHolo = string.Equals(_selectedOrg, "Hololive", StringComparison.OrdinalIgnoreCase);
        QuickHololiveOrgButton.IsChecked = isHolo;
        QuickNijisanjiOrgButton.IsChecked = isNiji;
    }

    public void UpdateApiKey(string? apiKey)
    {
        _apiKey = apiKey?.Trim() ?? string.Empty;
    }

    public void UpdateHiddenFilters(
        IEnumerable<HiddenHolodexChannel> hiddenChannels,
        IEnumerable<HiddenHolodexVideo> hiddenVideos)
    {
        _hiddenChannels = hiddenChannels.ToList();
        _hiddenVideos = hiddenVideos.ToList();
        UpdateHiddenButtonLabel();
        RefreshFilteredApiGrid();
        _ = PushHiddenFiltersToWebViewAsync();
    }

    private void UpdateHiddenButtonLabel()
    {
        int total = _hiddenChannels.Count + _hiddenVideos.Count;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_disposed) return;
            HiddenManageButton.Content = total > 0 ? $"숨김 관리 ({total})" : "숨김 관리";
        });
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
            await PushHiddenFiltersToWebViewAsync();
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

            // Inject click interceptor + local hide filter + Holodex "..." menu enhancer on every page.
            await core.AddScriptToExecuteOnDocumentCreatedAsync("""
                (() => {
                    if (window.__mpHolodexHooked) return;
                    window.__mpHolodexHooked = true;

                    window.__mpHiddenVideos = new Set();
                    window.__mpHiddenChannels = new Set();
                    window.__mpLastMenuCard = null;
                    window.__mpLastMenuAt = 0;

                    const extractCardMeta = (startEl) => {
                        let node = startEl;
                        for (let i = 0; i < 10 && node; i++) {
                            if (node.querySelector) {
                                const watchA = node.querySelector('a[href*="/watch/"]');
                                if (watchA) {
                                    const href = watchA.getAttribute('href') || '';
                                    const vm = href.match(/\/watch\/([A-Za-z0-9_-]{11})/);
                                    if (vm) {
                                        const chA = node.querySelector('a[href*="/channel/"]');
                                        let channelId = '';
                                        let channelName = '';
                                        if (chA) {
                                            const chHref = chA.getAttribute('href') || '';
                                            const cm = chHref.match(/\/channel\/([^/?#]+)/);
                                            if (cm) channelId = cm[1];
                                            channelName = (chA.innerText || chA.getAttribute('title') || '').trim();
                                        }
                                        const titleEl = node.querySelector('.video-card-title, [class*="video-card-title"]') || watchA;
                                        const title = (titleEl.getAttribute && titleEl.getAttribute('title')) || (titleEl.innerText || '').trim().split('\n')[0] || '';
                                        return { cardEl: node, videoId: vm[1], title, channelId, channelName };
                                    }
                                }
                            }
                            node = node.parentElement;
                        }
                        return null;
                    };

                    const findGridWrapper = (cardEl) => {
                        let cur = cardEl;
                        for (let i = 0; i < 4 && cur && cur.parentElement; i++) {
                            const cls = cur.className || '';
                            if (typeof cls === 'string' && (/\bcol\b|\bcol-|\bvideo-card\b/.test(cls))) {
                                if (cur.querySelectorAll('a[href*="/watch/"]').length <= 2) {
                                    // Prefer outer .col wrapper when it only contains this card so hidden cards leave no blank gap.
                                    if (/\bcol\b|\bcol-/.test(cls)) return cur;
                                }
                            }
                            cur = cur.parentElement;
                        }
                        return cardEl;
                    };

                    const applyHiddenFilters = () => {
                        const links = document.querySelectorAll('a[href*="/watch/"]');
                        const visited = new Set();
                        links.forEach((a) => {
                            const meta = extractCardMeta(a);
                            if (!meta || visited.has(meta.cardEl)) return;
                            visited.add(meta.cardEl);
                            const hide = window.__mpHiddenVideos.has(meta.videoId) ||
                                         (meta.channelId && window.__mpHiddenChannels.has(meta.channelId));
                            const wrapper = findGridWrapper(meta.cardEl);
                            if (hide) {
                                wrapper.setAttribute('data-mp-hidden', '1');
                                wrapper.style.setProperty('display', 'none', 'important');
                            } else if (wrapper.getAttribute('data-mp-hidden') === '1') {
                                wrapper.removeAttribute('data-mp-hidden');
                                wrapper.style.removeProperty('display');
                            }
                        });
                    };

                    window.__mpSetHiddenFilters = (videoIds, channelIds) => {
                        window.__mpHiddenVideos = new Set(videoIds || []);
                        window.__mpHiddenChannels = new Set(channelIds || []);
                        applyHiddenFilters();
                    };

                    const postToHost = (payload) => {
                        try { window.chrome.webview.postMessage(JSON.stringify(payload)); } catch {}
                    };

                    const closeVuetifyMenus = () => {
                        document.querySelectorAll('.v-menu__content.menuable__content__active, .v-overlay--active').forEach((m) => {
                            if (m.querySelector('[data-mp-local-hide="1"]')) {
                                m.style.display = 'none';
                            }
                        });
                        const fallback = document.getElementById('mp-local-hide-popup');
                        if (fallback) fallback.remove();
                        document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', keyCode: 27, bubbles: true }));
                    };

                    const createHideMenuItems = (card, onDone) => {
                        const frag = document.createDocumentFragment();

                        const makeItem = (label, color, onClick) => {
                            const item = document.createElement('div');
                            item.setAttribute('data-mp-local-hide', '1');
                            item.setAttribute('role', 'menuitem');
                            item.style.cssText = `padding:9px 16px;font-size:13px;font-weight:600;color:${color};cursor:pointer;display:flex;align-items:center;gap:8px;user-select:none;white-space:nowrap;`;
                            item.textContent = label;
                            item.addEventListener('mouseenter', () => { item.style.background = 'rgba(255,255,255,0.10)'; });
                            item.addEventListener('mouseleave', () => { item.style.background = 'transparent'; });
                            item.addEventListener('click', (ev) => {
                                ev.preventDefault();
                                ev.stopPropagation();
                                ev.stopImmediatePropagation();
                                onClick();
                                if (onDone) onDone();
                            }, true);
                            return item;
                        };

                        frag.appendChild(makeItem('이 방송 숨기기 (로컬)', '#ffb86c', () => {
                            window.__mpHiddenVideos.add(card.videoId);
                            applyHiddenFilters();
                            postToHost({ type: 'hideVideo', videoId: card.videoId, title: card.title });
                        }));

                        if (card.channelId) {
                            const chLabel = card.channelName ? `방송인 숨기기: ${card.channelName} (로컬)` : '이 방송인 숨기기 (로컬)';
                            frag.appendChild(makeItem(chLabel, '#ff7b72', () => {
                                window.__mpHiddenChannels.add(card.channelId);
                                applyHiddenFilters();
                                postToHost({ type: 'hideChannel', channelId: card.channelId, channelName: card.channelName || card.channelId });
                            }));
                        }

                        return frag;
                    };

                    const showFallbackLocalPopup = (card, clientX, clientY) => {
                        const existing = document.getElementById('mp-local-hide-popup');
                        if (existing) existing.remove();

                        const popup = document.createElement('div');
                        popup.id = 'mp-local-hide-popup';
                        popup.setAttribute('data-mp-local-hide', '1');
                        popup.style.cssText = 'position:fixed;z-index:999999;background:#1d212b;border:1px solid rgba(255,255,255,0.18);border-radius:8px;padding:4px 0;box-shadow:0 8px 28px rgba(0,0,0,0.65);min-width:200px;';
                        popup.appendChild(createHideMenuItems(card, closeVuetifyMenus));
                        document.body.appendChild(popup);

                        const rect = popup.getBoundingClientRect();
                        const left = Math.max(8, Math.min(clientX - rect.width + 12, window.innerWidth - rect.width - 8));
                        const top = Math.max(8, Math.min(clientY + 6, window.innerHeight - rect.height - 8));
                        popup.style.left = `${left}px`;
                        popup.style.top = `${top}px`;
                    };

                    const injectLocalHideIntoOpenMenus = () => {
                        const card = window.__mpLastMenuCard;
                        if (!card || (Date.now() - window.__mpLastMenuAt) > 2500) return false;

                        const lists = document.querySelectorAll('.v-menu__content.menuable__content__active .v-list, .v-overlay--active .v-list, [role="menu"] .v-list, [role="menu"]');
                        let injectedAny = false;
                        lists.forEach((list) => {
                            if (list.id === 'mp-local-hide-popup') return;
                            const style = window.getComputedStyle(list);
                            if (style.display === 'none' || style.visibility === 'hidden') return;
                            if (list.querySelector('[data-mp-local-hide="1"]')) {
                                injectedAny = true;
                                return;
                            }

                            const sep = document.createElement('hr');
                            sep.setAttribute('data-mp-local-hide', '1');
                            sep.style.cssText = 'border:0;border-top:1px solid rgba(255,255,255,0.16);margin:4px 0;';
                            list.appendChild(sep);
                            list.appendChild(createHideMenuItems(card, closeVuetifyMenus));
                            injectedAny = true;
                        });
                        return injectedAny;
                    };

                    // Capture clicks:
                    // 1) Allow any card button (including the vertical "..." button even when nested inside <a href="/watch/...">)
                    //    to run natively, and append our local hide actions to the opened menu (with a fallback popup if needed).
                    // 2) Intercept regular card link clicks so the broadcast plays directly in libmpv.
                    document.addEventListener('click', (e) => {
                        const target = e.target;
                        if (!target || !target.closest) return;

                        if (target.closest('[data-mp-local-hide="1"]')) return;

                        const existingFallback = document.getElementById('mp-local-hide-popup');
                        if (existingFallback) existingFallback.remove();

                        // IMPORTANT: Holodex nests the vertical "..." button inside the card's <a> element!
                        // Check button/icon-button FIRST before checking <a> so "..." is always clickable.
                        const btn = target.closest('button, [role="button"], .v-btn, .video-card-menu, .video-card-action, [aria-haspopup]');
                        if (btn) {
                            const meta = extractCardMeta(btn);
                            if (meta) {
                                window.__mpLastMenuCard = meta;
                                window.__mpLastMenuAt = Date.now();
                                const clickX = e.clientX;
                                const clickY = e.clientY;

                                // Detect if this is the card's "..." menu button (not the thumbnail "+" overlay button)
                                const inThumb = !!btn.closest('.video-thumbnail, .v-image, [class*="thumb"]');

                                setTimeout(injectLocalHideIntoOpenMenus, 40);
                                setTimeout(injectLocalHideIntoOpenMenus, 140);
                                setTimeout(() => {
                                    const injected = injectLocalHideIntoOpenMenus();
                                    if (!injected && !inThumb && window.__mpLastMenuCard === meta) {
                                        showFallbackLocalPopup(meta, clickX, clickY);
                                    }
                                }, 260);
                                return;
                            }
                            return;
                        }

                        const a = target.closest('a[href]');
                        if (!a) return;
                        const href = a.getAttribute('href') || '';
                        const m = href.match(/(?:^\/watch\/|holodex\.net\/watch\/|youtube\.com\/watch\?v=|youtu\.be\/)([A-Za-z0-9_-]{11})/);
                        if (!m) return;
                        e.preventDefault();
                        e.stopPropagation();
                        e.stopImmediatePropagation();
                        const meta = extractCardMeta(a);
                        const title = (meta && meta.title) || (a.innerText || '').trim().split('\n')[0] || '';
                        postToHost({ type: 'selectVideo', videoId: m[1], title });
                    }, true);

                    let filterTimer = null;
                    const scheduleApply = () => {
                        if (filterTimer) return;
                        filterTimer = setTimeout(() => {
                            filterTimer = null;
                            applyHiddenFilters();
                            injectLocalHideIntoOpenMenus();
                        }, 60);
                    };

                    const startObserver = () => {
                        if (!document.body) return;
                        const obs = new MutationObserver(scheduleApply);
                        obs.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['class', 'style'] });
                        applyHiddenFilters();
                    };

                    if (document.readyState === 'loading') {
                        document.addEventListener('DOMContentLoaded', startObserver);
                    } else {
                        startObserver();
                    }
                })();
                """);

            core.WebMessageReceived += (_, args) =>
            {
                try
                {
                    string json = args.TryGetWebMessageAsString();
                    using var doc = JsonDocument.Parse(json);
                    string? msgType = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;

                    if (msgType == "selectVideo")
                    {
                        string? videoId = doc.RootElement.TryGetProperty("videoId", out var idEl) ? idEl.GetString() : null;
                        string? title = doc.RootElement.TryGetProperty("title", out var ttEl) ? ttEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(videoId))
                        {
                            EmitVideoSelected(videoId, title);
                        }
                    }
                    else if (msgType == "hideVideo")
                    {
                        string? videoId = doc.RootElement.TryGetProperty("videoId", out var idEl) ? idEl.GetString() : null;
                        string? title = doc.RootElement.TryGetProperty("title", out var ttEl) ? ttEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(videoId))
                        {
                            AddHiddenVideo(videoId, string.IsNullOrWhiteSpace(title) ? videoId : title);
                        }
                    }
                    else if (msgType == "hideChannel")
                    {
                        string? chId = doc.RootElement.TryGetProperty("channelId", out var cidEl) ? cidEl.GetString() : null;
                        string? chName = doc.RootElement.TryGetProperty("channelName", out var cnEl) ? cnEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(chId))
                        {
                            AddHiddenChannel(chId, string.IsNullOrWhiteSpace(chName) ? chId : chName);
                        }
                    }
                }
                catch { }
            };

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
                    return;
                }

                // Track org query changes if user switches organization inside holodex.net web UI.
                if (Uri.TryCreate(src, UriKind.Absolute, out var uri) &&
                    uri.Host.EndsWith("holodex.net", StringComparison.OrdinalIgnoreCase))
                {
                    var orgParam = ExtractQueryParam(uri.Query, "org");
                    if (!string.IsNullOrWhiteSpace(orgParam) &&
                        !string.Equals(orgParam, _selectedOrg, StringComparison.OrdinalIgnoreCase))
                    {
                        _selectedOrg = orgParam;
                        SelectOrgInCombo(_selectedOrg);
                        UpdateOrgToggleButtons();
                        OrganizationChanged?.Invoke(this, _selectedOrg);
                    }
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

            core.NavigationCompleted += async (_, _) =>
            {
                SetLoading(false);
                await PushHiddenFiltersToWebViewAsync();
            };

            _webViewInitialized = true;
            core.Navigate(GetWebUrlForOrg(_selectedOrg));
        }
        finally
        {
            _webViewInitializing = false;
            SetLoading(false);
        }
    }

    private async Task PushHiddenFiltersToWebViewAsync()
    {
        if (_disposed || !_webViewInitialized || HolodexWebView.CoreWebView2 is null)
            return;

        string vidsJson = JsonSerializer.Serialize(_hiddenVideos.Select(v => v.VideoId).ToList());
        string chsJson = JsonSerializer.Serialize(_hiddenChannels.Select(c => c.ChannelId).ToList());

        try
        {
            await HolodexWebView.CoreWebView2.ExecuteScriptAsync(
                $"window.__mpSetHiddenFilters && window.__mpSetHiddenFilters({vidsJson}, {chsJson});");
        }
        catch { }
    }

    private void AddHiddenVideo(string videoId, string title)
    {
        if (_hiddenVideos.Any(v => string.Equals(v.VideoId, videoId, StringComparison.Ordinal)))
            return;

        _hiddenVideos.Add(new HiddenHolodexVideo(videoId, title, DateTimeOffset.UtcNow));
        NotifyHiddenChanged();
    }

    private void AddHiddenChannel(string channelId, string channelName)
    {
        if (_hiddenChannels.Any(c => string.Equals(c.ChannelId, channelId, StringComparison.Ordinal)))
            return;

        _hiddenChannels.Add(new HiddenHolodexChannel(channelId, channelName, DateTimeOffset.UtcNow));
        NotifyHiddenChanged();
    }

    private void NotifyHiddenChanged()
    {
        UpdateHiddenButtonLabel();
        RefreshFilteredApiGrid();
        _ = PushHiddenFiltersToWebViewAsync();

        DispatcherQueue.TryEnqueue(() =>
            HiddenFiltersChanged?.Invoke(this, new HolodexHiddenChangedEventArgs(_hiddenChannels.ToList(), _hiddenVideos.ToList())));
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
                _lastApiVideos = [];
                VideoGridView.ItemsSource = null;
                ApiStatusMessage.Text = result.Status == HolodexApiStatus.MissingApiKey
                    ? "Holodex API v2(docs.holodex.net)는 X-APIKEY가 필요합니다.\nholodex.net 계정 설정에서 발급한 API 키를 입력하거나, 키 없이 '웹 모드'로 바로 이용할 수 있습니다."
                    : result.ErrorMessage ?? "Holodex 데이터를 불러오지 못했습니다.";
                ApiStatusOverlay.Visibility = Visibility.Visible;
                return;
            }

            _lastApiVideos = result.Videos.ToList();
            RefreshFilteredApiGrid();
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

    private void RefreshFilteredApiGrid()
    {
        if (_useWebMode) return;

        var hiddenVidSet = _hiddenVideos.Select(v => v.VideoId).ToHashSet(StringComparer.Ordinal);
        var hiddenChSet = _hiddenChannels.Select(c => c.ChannelId).ToHashSet(StringComparer.Ordinal);

        var filtered = _lastApiVideos
            .Where(v => !hiddenVidSet.Contains(v.Id) &&
                        (v.Channel is null || !hiddenChSet.Contains(v.Channel.Id)))
            .ToList();

        VideoGridView.ItemsSource = filtered;
        if (filtered.Count == 0 && _lastApiVideos.Count > 0)
        {
            ApiStatusMessage.Text = "모든 방송이 로컬 숨김 필터로 가려져 있습니다. 상단 '숨김 관리'에서 복원할 수 있습니다.";
            ApiStatusOverlay.Visibility = Visibility.Visible;
        }
        else if (filtered.Count > 0)
        {
            ApiStatusOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private async Task ShowHiddenManagerDialogAsync()
    {
        var rootStack = new StackPanel { Spacing = 12, MinWidth = 430 };

        void RebuildDialogContent()
        {
            rootStack.Children.Clear();

            rootStack.Children.Add(new TextBlock
            {
                Text = "웹 모드에서 영상 카드의 '...' 메뉴를 누르면 '이 방송 숨기기 (로컬)' / '방송인 숨기기 (로컬)' 항목이 표시됩니다.",
                FontSize = 11.5,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(170, 210, 220, 235)),
                TextWrapping = TextWrapping.Wrap
            });

            if (_hiddenChannels.Count == 0 && _hiddenVideos.Count == 0)
            {
                rootStack.Children.Add(new TextBlock
                {
                    Text = "숨겨진 방송인이나 방송이 없습니다.",
                    Margin = new Thickness(0, 12, 0, 12),
                    Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(190, 255, 255, 255))
                });
                return;
            }

            if (_hiddenChannels.Count > 0)
            {
                rootStack.Children.Add(new TextBlock
                {
                    Text = $"숨긴 방송인 ({_hiddenChannels.Count})",
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 100, 210, 255))
                });

                foreach (var ch in _hiddenChannels.ToList())
                {
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var nameTxt = new TextBlock
                    {
                        Text = ch.ChannelName,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    var restoreBtn = new Button { Content = "복원", Padding = new Thickness(10, 3, 10, 3), FontSize = 11.5 };
                    string capturedId = ch.ChannelId;
                    restoreBtn.Click += (_, _) =>
                    {
                        _hiddenChannels.RemoveAll(c => c.ChannelId == capturedId);
                        NotifyHiddenChanged();
                        RebuildDialogContent();
                    };

                    Grid.SetColumn(nameTxt, 0);
                    Grid.SetColumn(restoreBtn, 1);
                    row.Children.Add(nameTxt);
                    row.Children.Add(restoreBtn);
                    rootStack.Children.Add(row);
                }
            }

            if (_hiddenVideos.Count > 0)
            {
                rootStack.Children.Add(new TextBlock
                {
                    Text = $"숨긴 방송 ({_hiddenVideos.Count})",
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Margin = new Thickness(0, 6, 0, 0),
                    Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 184, 108))
                });

                foreach (var vid in _hiddenVideos.ToList())
                {
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var titleTxt = new TextBlock
                    {
                        Text = vid.Title,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    var restoreBtn = new Button { Content = "복원", Padding = new Thickness(10, 3, 10, 3), FontSize = 11.5 };
                    string capturedId = vid.VideoId;
                    restoreBtn.Click += (_, _) =>
                    {
                        _hiddenVideos.RemoveAll(v => v.VideoId == capturedId);
                        NotifyHiddenChanged();
                        RebuildDialogContent();
                    };

                    Grid.SetColumn(titleTxt, 0);
                    Grid.SetColumn(restoreBtn, 1);
                    row.Children.Add(titleTxt);
                    row.Children.Add(restoreBtn);
                    rootStack.Children.Add(row);
                }
            }
        }

        RebuildDialogContent();

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Holodex 로컬 숨김 관리",
            Content = new ScrollViewer { MaxHeight = 420, Content = rootStack },
            PrimaryButtonText = "모두 복원",
            CloseButtonText = "닫기",
            IsPrimaryButtonEnabled = (_hiddenChannels.Count + _hiddenVideos.Count) > 0
        };

        var res = await dialog.ShowAsync();
        if (res == ContentDialogResult.Primary)
        {
            _hiddenChannels.Clear();
            _hiddenVideos.Clear();
            NotifyHiddenChanged();
        }
    }

    private void ApiVideoCard_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not HolodexVideoItem item)
            return;

        var flyout = new MenuFlyout();

        var hideVid = new MenuFlyoutItem { Text = "이 방송 숨기기 (로컬)" };
        hideVid.Click += (_, _) => AddHiddenVideo(item.Id, item.Title);
        flyout.Items.Add(hideVid);

        if (item.Channel is not null && !string.IsNullOrWhiteSpace(item.Channel.Id))
        {
            var hideCh = new MenuFlyoutItem { Text = $"방송인 숨기기: {item.Channel.DisplayName} (로컬)" };
            hideCh.Click += (_, _) => AddHiddenChannel(item.Channel.Id, item.Channel.DisplayName);
            flyout.Items.Add(hideCh);
        }

        flyout.ShowAt(fe, new FlyoutShowOptions { Position = e.GetPosition(fe) });
        e.Handled = true;
    }

    private void EmitVideoSelected(string videoId, string? title)
    {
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

    private static string? ExtractQueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return null;
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            if (string.Equals(Uri.UnescapeDataString(pair[..eq]), key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(pair[(eq + 1)..]);
        }

        return null;
    }

    private async void QuickHololiveOrgButton_Click(object sender, RoutedEventArgs e)
    {
        string nextTitle = HeaderTitleText.Text.Contains("셀 #", StringComparison.Ordinal)
            ? HeaderTitleText.Text.Replace("Nijidex", "Holodex")
            : "Holodex — 방송 선택";
        await SwitchOrganizationAsync("Hololive", nextTitle, notifyChange: true);
    }

    private async void QuickNijisanjiOrgButton_Click(object sender, RoutedEventArgs e)
    {
        string nextTitle = HeaderTitleText.Text.Contains("셀 #", StringComparison.Ordinal)
            ? HeaderTitleText.Text.Replace("Holodex", "Nijidex")
            : "Nijidex — 방송 선택";
        await SwitchOrganizationAsync("Nijisanji", nextTitle, notifyChange: true);
    }

    private async void ApiModeButton_Click(object sender, RoutedEventArgs e) =>
        await SwitchModeAsync(useWebMode: false);

    private async void WebModeButton_Click(object sender, RoutedEventArgs e) =>
        await SwitchModeAsync(useWebMode: true);

    private async void HiddenManageButton_Click(object sender, RoutedEventArgs e) =>
        await ShowHiddenManagerDialogAsync();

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
            bool changed = !string.Equals(_selectedOrg, org, StringComparison.OrdinalIgnoreCase);
            _selectedOrg = org;
            UpdateOrgToggleButtons();
            if (IsLoaded && changed)
            {
                OrganizationChanged?.Invoke(this, org);
            }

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
