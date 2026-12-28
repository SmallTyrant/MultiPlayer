using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MultiPlayer.Engine.SystemIntegration;

public sealed record FileAssociationStatus(
    bool IsRegistered,
    string? RegisteredExecutablePath,
    bool MatchesCurrentExecutable);

/// <summary>
/// Manages per-user (HKCU, no administrator elevation required) Windows file associations,
/// Explorer "Open With" / context menu registration, and Windows 10/11 Default Apps integration.
/// </summary>
public static class FileAssociationService
{
    public const string AppRegistryName = "MultiPlayer";
    public const string ProgId = "MultiPlayer.MediaFile";
    private const string CapabilitiesKeyPath = @"Software\MultiPlayer\Capabilities";
    private const string ExplorerVideoShellKeyPath = @"Software\Classes\SystemFileAssociations\video\shell\OpenWithMultiPlayer";

    public static readonly IReadOnlyList<string> SupportedVideoExtensions =
    [
        ".mkv", ".mp4", ".mov", ".avi", ".webm", ".ts", ".m2ts", ".mts",
        ".flv", ".wmv", ".m4v", ".mpg", ".mpeg", ".3gp", ".ogv"
    ];

    public static readonly IReadOnlyList<string> SupportedAudioExtensions =
    [
        ".flac", ".alac", ".wav", ".dsf", ".dff", ".opus", ".aac", ".mp3", ".ogg", ".m4a"
    ];

    public static IReadOnlyList<string> AllSupportedExtensions =>
        [.. SupportedVideoExtensions, .. SupportedAudioExtensions];

    private const uint ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, nint dwItem1, nint dwItem2);

    public static string GetCurrentExecutablePath() =>
        Environment.ProcessPath
        ?? Path.Combine(AppContext.BaseDirectory, "MultiPlayer.App.exe");

    public static string BuildOpenCommand(string exePath) => $"\"{exePath}\" \"%1\"";

    public static FileAssociationStatus GetStatus(string? currentExePath = null)
    {
        string current = currentExePath ?? GetCurrentExecutablePath();
        try
        {
            using var regApps = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: false);
            string? capPath = regApps?.GetValue(AppRegistryName) as string;

            using var cmdKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgId}\shell\open\command", writable: false);
            string? cmd = cmdKey?.GetValue(null) as string;

            if (string.IsNullOrWhiteSpace(capPath) || string.IsNullOrWhiteSpace(cmd))
                return new FileAssociationStatus(false, null, false);

            string? extractedExe = ExtractExecutableFromCommand(cmd);
            bool matches = !string.IsNullOrWhiteSpace(extractedExe) &&
                           string.Equals(
                               Path.GetFullPath(extractedExe),
                               Path.GetFullPath(current),
                               StringComparison.OrdinalIgnoreCase);

            return new FileAssociationStatus(true, extractedExe, matches);
        }
        catch
        {
            return new FileAssociationStatus(false, null, false);
        }
    }

    public static void RegisterAll(string? executablePath = null, bool includeAudio = true)
    {
        string exePath = executablePath ?? GetCurrentExecutablePath();
        string exeFileName = Path.GetFileName(exePath);
        string openCommand = BuildOpenCommand(exePath);
        string iconValue = $"\"{exePath}\",0";

        var extensions = includeAudio ? AllSupportedExtensions : SupportedVideoExtensions;

        // 1. ProgID definition
        using (var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            progKey.SetValue(null, "MultiPlayer 미디어 파일");
            progKey.SetValue("FriendlyTypeName", "MultiPlayer 미디어 파일");
            using var iconKey = progKey.CreateSubKey("DefaultIcon");
            iconKey.SetValue(null, iconValue);
            using var cmdKey = progKey.CreateSubKey(@"shell\open\command");
            cmdKey.SetValue(null, openCommand);
        }

        // 2. Applications\<exe> (shows MultiPlayer cleanly in Explorer "연결 프로그램 / Open With")
        using (var appKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\Applications\{exeFileName}"))
        {
            appKey.SetValue("FriendlyAppName", AppRegistryName);
            using var iconKey = appKey.CreateSubKey("DefaultIcon");
            iconKey.SetValue(null, iconValue);
            using var openKey = appKey.CreateSubKey(@"shell\open");
            openKey.SetValue("FriendlyAppName", AppRegistryName);
            using var cmdKey = openKey.CreateSubKey("command");
            cmdKey.SetValue(null, openCommand);

            using var supportedKey = appKey.CreateSubKey("SupportedTypes");
            foreach (string ext in extensions)
            {
                supportedKey.SetValue(ext, string.Empty);
            }
        }

        // 3. Per-extension OpenWithProgids (enables Right-Click -> 연결 프로그램 -> MultiPlayer / 기본 프로그램 변경)
        foreach (string ext in extensions)
        {
            using var openWithKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}\OpenWithProgids");
            openWithKey.SetValue(ProgId, string.Empty, RegistryValueKind.String);
        }

        // 4. Windows Default Apps RegisteredApplications + Capabilities
        using (var capKey = Registry.CurrentUser.CreateSubKey(CapabilitiesKeyPath))
        {
            capKey.SetValue("ApplicationName", AppRegistryName);
            capKey.SetValue("ApplicationDescription", "심플 고화질 동영상 플레이어 (Single + YouTube Multi-View)");
            using var assocKey = capKey.CreateSubKey("FileAssociations");
            foreach (string ext in extensions)
            {
                assocKey.SetValue(ext, ProgId);
            }
        }

        using (var regApps = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
        {
            regApps.SetValue(AppRegistryName, CapabilitiesKeyPath);
        }

        // 5. Explorer right-click direct entry on video files ("MultiPlayer로 재생")
        using (var shellKey = Registry.CurrentUser.CreateSubKey(ExplorerVideoShellKeyPath))
        {
            shellKey.SetValue(null, "MultiPlayer로 재생");
            shellKey.SetValue("Icon", iconValue);
            using var cmdKey = shellKey.CreateSubKey("command");
            cmdKey.SetValue(null, openCommand);
        }

        NotifyShellAssociationChanged();
    }

    public static void UnregisterAll(string? executablePath = null)
    {
        string exeFileName = Path.GetFileName(executablePath ?? GetCurrentExecutablePath());

        try
        {
            using var regApps = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true);
            regApps?.DeleteValue(AppRegistryName, throwOnMissingValue: false);
        }
        catch { }

        DeleteSubKeyTreeSafe($@"Software\MultiPlayer");
        DeleteSubKeyTreeSafe($@"Software\Classes\{ProgId}");
        DeleteSubKeyTreeSafe($@"Software\Classes\Applications\{exeFileName}");
        DeleteSubKeyTreeSafe(ExplorerVideoShellKeyPath);

        foreach (string ext in AllSupportedExtensions)
        {
            try
            {
                using var openWithKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}\OpenWithProgids", writable: true);
                openWithKey?.DeleteValue(ProgId, throwOnMissingValue: false);
            }
            catch { }
        }

        NotifyShellAssociationChanged();
    }

    /// <summary>
    /// Opens Windows 10/11 Default Apps Settings directly on MultiPlayer's extension list
    /// so the user can switch default video extensions cleanly (Windows 10/11 UserChoice compliant).
    /// </summary>
    public static void OpenWindowsDefaultAppsSettings()
    {
        // Ensure registration exists before deep-linking to registeredAppUser=MultiPlayer
        var status = GetStatus();
        if (!status.IsRegistered || !status.MatchesCurrentExecutable)
        {
            RegisterAll();
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"ms-settings:defaultapps?registeredAppUser={AppRegistryName}",
                UseShellExecute = true
            });
        }
        catch
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:defaultapps",
                UseShellExecute = true
            });
        }
    }

    public static string? ExtractExecutableFromCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            return endQuote > 1 ? trimmed[1..endQuote] : null;
        }

        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    private static void DeleteSubKeyTreeSafe(string subKeyPath)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKeyPath, throwOnMissingSubKey: false);
        }
        catch { }
    }

    private static void NotifyShellAssociationChanged()
    {
        try
        {
            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, nint.Zero, nint.Zero);
        }
        catch { }
    }
}
