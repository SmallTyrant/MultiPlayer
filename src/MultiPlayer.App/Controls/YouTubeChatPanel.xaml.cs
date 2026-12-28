using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using MultiPlayer.App.Interop;
using MultiPlayer.Core.Services;

namespace MultiPlayer.App.Controls;

public enum YouTubeChatPanelMode
{
    LiveChat,
    Comments
}

public sealed partial class YouTubeChatPanel : UserControl, IDisposable
{
    private const string GoogleSignInUrl =
        "https://accounts.google.com/ServiceLogin?service=youtube&passive=true&continue=https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26app%3Ddesktop%26hl%3Dko%26next%3Dhttps%253A%252F%252Fwww.youtube.com%252F";

    private bool _initialized;
    private bool _initializing;
    private bool _disposed;
    private bool _inLoginFlow;
    private string? _currentVideoId;
    private YouTubeChatPanelMode _mode = YouTubeChatPanelMode.LiveChat;

    public YouTubeChatPanel()
    {
        InitializeComponent();
    }

    public event EventHandler? CloseRequested;

    public string? CurrentVideoId => _currentVideoId;

    public async Task SetVideoAsync(string? youtubeUrl, string? contextLabel = null)
    {
        if (_disposed) return;

        if (!string.IsNullOrWhiteSpace(contextLabel))
            HeaderContextText.Text = contextLabel;

        if (string.IsNullOrWhiteSpace(youtubeUrl) || !YouTubeUrlParser.TryParse(youtubeUrl, out var parsed) || parsed is null)
        {
            _currentVideoId = null;
            EmptyStatePanel.Visibility = Visibility.Visible;
            HeaderContextText.Text = "YouTube";
            return;
        }

        bool sameVideo = string.Equals(_currentVideoId, parsed.VideoId, StringComparison.Ordinal);
        _currentVideoId = parsed.VideoId;
        EmptyStatePanel.Visibility = Visibility.Collapsed;

        if (sameVideo && _initialized && !_inLoginFlow)
            return;

        _inLoginFlow = false;
        await NavigateToCurrentModeAsync();
    }

    public async Task StartGoogleLoginAsync()
    {
        if (_disposed) return;
        await EnsureInitializedAsync();
        if (_disposed || ChatWebView.CoreWebView2 is null) return;

        _inLoginFlow = true;
        EmptyStatePanel.Visibility = Visibility.Collapsed;
        HeaderContextText.Text = "Google 로그인 중...";
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        ChatWebView.CoreWebView2.Navigate(GoogleSignInUrl);
    }

    private async Task EnsureInitializedAsync()
    {
        if (_initialized || _disposed) return;
        if (_initializing)
        {
            while (_initializing && !_disposed)
                await Task.Delay(40);
            return;
        }

        _initializing = true;
        try
        {
            LoadingRing.IsActive = true;
            LoadingRing.Visibility = Visibility.Visible;

            var env = await WebView2ProfileHelper.GetSharedEnvironmentAsync();
            await ChatWebView.EnsureCoreWebView2Async(env);
            if (_disposed || ChatWebView.CoreWebView2 is null) return;

            var core = ChatWebView.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;

            // Keep OAuth / chat popups inside the panel (restrict strictly to https:// URLs).
            core.NewWindowRequested += (_, args) =>
            {
                if (!string.IsNullOrWhiteSpace(args.Uri) &&
                    Uri.TryCreate(args.Uri, UriKind.Absolute, out var popupUri) &&
                    string.Equals(popupUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    args.Handled = true;
                    core.Navigate(args.Uri);
                }
            };

            core.NavigationCompleted += async (_, args) =>
            {
                if (_disposed) return;
                LoadingRing.IsActive = false;
                LoadingRing.Visibility = Visibility.Collapsed;

                string currentUrl = core.Source ?? string.Empty;

                // Detect completion of Google Sign-In redirect back to youtube.com and return to the active video's chat!
                if (_inLoginFlow &&
                    currentUrl.StartsWith("https://www.youtube.com", StringComparison.OrdinalIgnoreCase) &&
                    !currentUrl.Contains("/signin", StringComparison.OrdinalIgnoreCase))
                {
                    _inLoginFlow = false;
                    HeaderContextText.Text = "로그인 완료";
                    if (!string.IsNullOrWhiteSpace(_currentVideoId))
                    {
                        await NavigateToCurrentModeAsync();
                    }
                    return;
                }

                // In Comments mode, mute & pause the mobile page's duplicate player so only libmpv plays audio.
                if (_mode == YouTubeChatPanelMode.Comments &&
                    currentUrl.Contains("m.youtube.com/watch", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        await core.ExecuteScriptAsync("""
                            (() => {
                                const muteAndHide = () => {
                                    document.querySelectorAll('video').forEach(v => {
                                        v.muted = true;
                                        try { v.pause(); } catch {}
                                    });
                                    const player = document.querySelector('#player-container-id, .player-container');
                                    if (player) player.style.display = 'none';
                                };
                                muteAndHide();
                                setInterval(muteAndHide, 1000);
                            })();
                            """);
                    }
                    catch { }
                }
            };

            _initialized = true;
        }
        finally
        {
            _initializing = false;
            if (!_disposed)
            {
                LoadingRing.IsActive = false;
                LoadingRing.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async Task NavigateToCurrentModeAsync()
    {
        if (string.IsNullOrWhiteSpace(_currentVideoId) || _disposed) return;

        await EnsureInitializedAsync();
        if (_disposed || ChatWebView.CoreWebView2 is null) return;

        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;

        string targetUrl = _mode == YouTubeChatPanelMode.LiveChat
            ? $"https://www.youtube.com/live_chat?is_popout=1&v={_currentVideoId}&dark_theme=1"
            : $"https://m.youtube.com/watch?v={_currentVideoId}";

        ChatWebView.CoreWebView2.IsMuted = _mode == YouTubeChatPanelMode.Comments;
        ChatWebView.CoreWebView2.Navigate(targetUrl);
    }

    private async void LiveChatTabButton_Click(object sender, RoutedEventArgs e)
    {
        LiveChatTabButton.IsChecked = true;
        CommentsTabButton.IsChecked = false;
        _mode = YouTubeChatPanelMode.LiveChat;
        _inLoginFlow = false;
        await NavigateToCurrentModeAsync();
    }

    private async void CommentsTabButton_Click(object sender, RoutedEventArgs e)
    {
        LiveChatTabButton.IsChecked = false;
        CommentsTabButton.IsChecked = true;
        _mode = YouTubeChatPanelMode.Comments;
        _inLoginFlow = false;
        await NavigateToCurrentModeAsync();
    }

    private async void GoogleLoginButton_Click(object sender, RoutedEventArgs e) =>
        await StartGoogleLoginAsync();

    private async void ReloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_inLoginFlow)
        {
            await StartGoogleLoginAsync();
        }
        else if (!string.IsNullOrWhiteSpace(_currentVideoId))
        {
            await NavigateToCurrentModeAsync();
        }
    }

    private void ClosePanelButton_Click(object sender, RoutedEventArgs e) =>
        CloseRequested?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { ChatWebView.Close(); } catch { }
    }
}
