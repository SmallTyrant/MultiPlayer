using Microsoft.UI.Xaml;
using MultiPlayer.App.Controls;
using MultiPlayer.App.Interop;
using MultiPlayer.Core.Models;

namespace MultiPlayer.App.Views;

/// <summary>
/// Dedicated secondary window opened when clicking "홀로덱스" on a specific split cell (e.g. cell #5).
/// Selecting any broadcast immediately routes playback into that exact cell index and closes this window.
/// </summary>
public sealed partial class HolodexPickerWindow : Window
{
    public int TargetCellIndex { get; }

    public event EventHandler<(int CellIndex, HolodexVideoSelectedEventArgs Video)>? StreamPicked;
    public event EventHandler<string>? ApiKeyUpdated;
    public event EventHandler<string>? OrganizationUpdated;
    public event EventHandler<HolodexHiddenChangedEventArgs>? HiddenFiltersUpdated;

    public HolodexPickerWindow(
        int targetCellIndex,
        string? apiKey,
        string? preferredOrg,
        IEnumerable<HiddenHolodexChannel>? hiddenChannels = null,
        IEnumerable<HiddenHolodexVideo>? hiddenVideos = null)
    {
        TargetCellIndex = targetCellIndex;
        InitializeComponent();

        string brand = string.Equals(preferredOrg, "Nijisanji", StringComparison.OrdinalIgnoreCase)
            ? "Nijidex"
            : "Holodex";
        string label = $"셀 #{targetCellIndex + 1} 방송 선택 — {brand}";
        Title = label;

        var appWindow = WindowHelper.GetAppWindow(this);
        appWindow.Resize(new Windows.Graphics.SizeInt32(1100, 740));
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "MultiPlayer.ico");
        if (File.Exists(iconPath))
        {
            try { appWindow.SetIcon(iconPath); } catch { }
        }

        BrowserControl.VideoSelected += (_, video) =>
        {
            StreamPicked?.Invoke(this, (TargetCellIndex, video));
            Close();
        };

        BrowserControl.ApiKeyChanged += (_, key) => ApiKeyUpdated?.Invoke(this, key);
        BrowserControl.OrganizationChanged += (_, org) =>
        {
            string b = string.Equals(org, "Nijisanji", StringComparison.OrdinalIgnoreCase) ? "Nijidex" : "Holodex";
            Title = $"셀 #{targetCellIndex + 1} 방송 선택 — {b}";
            OrganizationUpdated?.Invoke(this, org);
        };
        BrowserControl.HiddenFiltersChanged += (_, args) => HiddenFiltersUpdated?.Invoke(this, args);
        Closed += (_, _) => BrowserControl.Dispose();

        _ = BrowserControl.InitializeAsync(
            apiKey,
            preferredOrg,
            label,
            showQuickMediaButtons: false,
            hiddenChannels: hiddenChannels,
            hiddenVideos: hiddenVideos);
    }

    public void SyncHiddenFilters(
        IEnumerable<HiddenHolodexChannel> hiddenChannels,
        IEnumerable<HiddenHolodexVideo> hiddenVideos)
    {
        BrowserControl.UpdateHiddenFilters(hiddenChannels, hiddenVideos);
    }

    public Task SwitchOrganizationAsync(string org)
    {
        string b = string.Equals(org, "Nijisanji", StringComparison.OrdinalIgnoreCase) ? "Nijidex" : "Holodex";
        string label = $"셀 #{TargetCellIndex + 1} 방송 선택 — {b}";
        Title = label;
        return BrowserControl.SwitchOrganizationAsync(org, label, notifyChange: false);
    }
}
