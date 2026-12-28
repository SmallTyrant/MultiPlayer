using Microsoft.Web.WebView2.Core;

namespace MultiPlayer.App.Interop;

/// <summary>
/// Provides a single shared, persistent CoreWebView2Environment so Google login cookies
/// persist across sessions and are shared between the YouTube Chat panel and WebView2 embeds.
/// </summary>
internal static class WebView2ProfileHelper
{
    private static readonly SemaphoreSlim InitLock = new(1, 1);
    private static CoreWebView2Environment? _sharedEnvironment;

    public static string UserDataFolder => Path.Combine(App.DataDirectory, "WebView2Profile");

    public static async Task<CoreWebView2Environment> GetSharedEnvironmentAsync()
    {
        if (_sharedEnvironment is not null)
            return _sharedEnvironment;

        await InitLock.WaitAsync();
        try
        {
            if (_sharedEnvironment is not null)
                return _sharedEnvironment;

            Directory.CreateDirectory(UserDataFolder);
            var options = new CoreWebView2EnvironmentOptions
            {
                Language = "ko-KR"
            };

            _sharedEnvironment = await CoreWebView2Environment.CreateWithOptionsAsync(
                browserExecutableFolder: null,
                userDataFolder: UserDataFolder,
                options: options);

            return _sharedEnvironment;
        }
        finally
        {
            InitLock.Release();
        }
    }
}
