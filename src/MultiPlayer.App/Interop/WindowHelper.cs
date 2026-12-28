using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace MultiPlayer.App.Interop;

internal static class WindowHelper
{
    private const int SwShow = 5;

    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool bShow);

    [DllImport("user32.dll")]
    private static extern nint SetCursor(nint hCursor);

    public static nint GetHwnd(Window window) => WindowNative.GetWindowHandle(window);

    public static AppWindow GetAppWindow(Window window)
    {
        nint hwnd = GetHwnd(window);
        WindowId id = Win32Interop.GetWindowIdFromWindow(hwnd);
        return AppWindow.GetFromWindowId(id);
    }

    public static void ConfigureFramelessWindow(Window window, int width = 1280, int height = 740)
    {
        window.ExtendsContentIntoTitleBar = true;
        var appWindow = GetAppWindow(window);
        appWindow.Resize(new SizeInt32(width, height));

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "MultiPlayer.ico");
        if (File.Exists(iconPath))
        {
            try { appWindow.SetIcon(iconPath); } catch { }
        }

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var tb = appWindow.TitleBar;
            tb.ExtendsContentIntoTitleBar = true;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            tb.ButtonForegroundColor = Windows.UI.Color.FromArgb(220, 240, 240, 245);
            tb.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(50, 255, 255, 255);
            tb.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(80, 255, 255, 255);
        }
    }

    public static void SetAlwaysOnTop(Window window, bool alwaysOnTop)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = alwaysOnTop;
        }
    }

    public static bool ToggleFullscreen(Window window)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
        {
            appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            return false;
        }

        appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        return true;
    }

    public static bool IsFullscreen(Window window) =>
        GetAppWindow(window).Presenter.Kind == AppWindowPresenterKind.FullScreen;

    public static void SetCursorVisible(bool visible)
    {
        if (visible)
        {
            while (ShowCursor(true) < 0) { }
        }
        else
        {
            while (ShowCursor(false) >= 0) { }
            SetCursor(nint.Zero);
        }
    }
}
