using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MultiPlayer.Engine.SystemIntegration;

public sealed record FileAssociationStatus(
    bool IsRegistered,
    string? RegisteredExecutablePath,
    bool MatchesCurrentExecutable);

public sealed record FileAssociationRegistrationReport(
    int TotalExtensions,
    IReadOnlyList<string> AutoAssociatedExtensions,
    IReadOnlyList<string> UserChoiceLockedExtensions)
{
    public bool HasWindowsLockedExtensions => UserChoiceLockedExtensions.Count > 0;
}

/// <summary>
/// Manages per-user (HKCU, no administrator elevation required) Windows file associations,
/// custom MediaFile.ico icons (like VLC / MPC-BE), Explorer "Open With" & context menu entries,
/// and Windows 10/11 Default Apps integration.
/// </summary>
public static class FileAssociationService
{
    public const string AppRegistryName = "MultiPlayer";
    public const string ProgId = "MultiPlayer.MediaFile";
    private const string BackupValueName = "MultiPlayer_PrevDefault";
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

    public static string GetMediaFileIconSpec(string? executablePath = null)
    {
        string exePath = executablePath ?? GetCurrentExecutablePath();
        string? dir = Path.GetDirectoryName(exePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            string mediaIco = Path.Combine(dir, "Assets", "MediaFile.ico");
            if (File.Exists(mediaIco))
                return $"\"{mediaIco}\",0";
        }

        return $"\"{exePath}\",0";
    }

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

    public static FileAssociationRegistrationReport RegisterAll(string? executablePath = null, bool includeAudio = true)
    {
        string exePath = executablePath ?? GetCurrentExecutablePath();
        string exeFileName = Path.GetFileName(exePath);
        string openCommand = BuildOpenCommand(exePath);
        string appIconValue = $"\"{exePath}\",0";
        string mediaIconValue = GetMediaFileIconSpec(exePath);

        var extensions = includeAudio ? AllSupportedExtensions : SupportedVideoExtensions;

        // 1. ProgID definition with dedicated MediaFile.ico icon (VLC / MPC-BE style)
        using (var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            progKey.SetValue(null, "MultiPlayer 미디어 파일");
            progKey.SetValue("FriendlyTypeName", "MultiPlayer 미디어 파일");
            using var iconKey = progKey.CreateSubKey("DefaultIcon");
            iconKey.SetValue(null, mediaIconValue);
            using var cmdKey = progKey.CreateSubKey(@"shell\open\command");
            cmdKey.SetValue(null, openCommand);
        }

        // 2. Applications\<exe> (Explorer "연결 프로그램 / Open With")
        using (var appKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\Applications\{exeFileName}"))
        {
            appKey.SetValue("FriendlyAppName", AppRegistryName);
            using var iconKey = appKey.CreateSubKey("DefaultIcon");
            iconKey.SetValue(null, appIconValue);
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

        // 3. Per-extension HKCU direct class association + OpenWithProgids
        var autoAssociated = new List<string>();
        var userChoiceLocked = new List<string>();

        foreach (string ext in extensions)
        {
            using (var extKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}"))
            {
                string? existingDefault = extKey.GetValue(null) as string;
                if (!string.IsNullOrWhiteSpace(existingDefault) &&
                    !string.Equals(existingDefault, ProgId, StringComparison.OrdinalIgnoreCase) &&
                    extKey.GetValue(BackupValueName) is null)
                {
                    extKey.SetValue(BackupValueName, existingDefault);
                }

                // Automatically bind extensions that don't have a conflicting Windows UserChoice lock.
                extKey.SetValue(null, ProgId);
            }

            using (var openWithKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}\OpenWithProgids"))
            {
                openWithKey.SetValue(ProgId, string.Empty, RegistryValueKind.String);
            }

            if (IsLockedByAnotherUserChoice(ext))
                userChoiceLocked.Add(ext);
            else
                autoAssociated.Add(ext);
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
            shellKey.SetValue("Icon", appIconValue);
            using var cmdKey = shellKey.CreateSubKey("command");
            cmdKey.SetValue(null, openCommand);
        }

        NotifyShellAssociationChanged();
        return new FileAssociationRegistrationReport(extensions.Count, autoAssociated, userChoiceLocked);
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

        DeleteSubKeyTreeSafe(@"Software\MultiPlayer");
        DeleteSubKeyTreeSafe($@"Software\Classes\{ProgId}");
        DeleteSubKeyTreeSafe($@"Software\Classes\Applications\{exeFileName}");
        DeleteSubKeyTreeSafe(ExplorerVideoShellKeyPath);

        foreach (string ext in AllSupportedExtensions)
        {
            try
            {
                using var extKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}", writable: true);
                if (extKey is not null)
                {
                    string? cur = extKey.GetValue(null) as string;
                    if (string.Equals(cur, ProgId, StringComparison.OrdinalIgnoreCase))
                    {
                        string? backup = extKey.GetValue(BackupValueName) as string;
                        if (!string.IsNullOrWhiteSpace(backup))
                            extKey.SetValue(null, backup);
                        else
                            extKey.DeleteValue(string.Empty, throwOnMissingValue: false);
                    }

                    extKey.DeleteValue(BackupValueName, throwOnMissingValue: false);
                }

                using var openWithKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}\OpenWithProgids", writable: true);
                openWithKey?.DeleteValue(ProgId, throwOnMissingValue: false);
            }
            catch { }
        }

        NotifyShellAssociationChanged();
    }

    /// <summary>
    /// Opens Windows 10/11 Default Apps Settings directly on MultiPlayer's extension list
    /// for extensions locked by Windows 10/11 UserChoice protection.
    /// </summary>
    public static void OpenWindowsDefaultAppsSettings()
    {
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

    private static bool IsLockedByAnotherUserChoice(string ext)
    {
        try
        {
            using var uc = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\UserChoice",
                writable: false);
            string? existingProgId = uc?.GetValue("ProgId") as string;
            return !string.IsNullOrWhiteSpace(existingProgId) &&
                   !string.Equals(existingProgId, ProgId, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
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
