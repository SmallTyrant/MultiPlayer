using Microsoft.UI.Xaml;
using MultiPlayer.App.Controls;
using MultiPlayer.App.Interop;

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

    public HolodexPickerWindow(int targetCellIndex, string? apiKey, string? preferredOrg)
    {
        TargetCellIndex = targetCellIndex;
        InitializeComponent();

        string label = $"셀 #{targetCellIndex + 1} 방송 선택 — Holodex";
        Title = label;

        var appWindow = WindowHelper.GetAppWindow(this);
        appWindow.Resize(new Windows.Graphics.SizeInt32(1100, 740));

        BrowserControl.VideoSelected += (_, video) =>
        {
            StreamPicked?.Invoke(this, (TargetCellIndex, video));
            Close();
        };

        BrowserControl.ApiKeyChanged += (_, key) => ApiKeyUpdated?.Invoke(this, key);
        Closed += (_, _) => BrowserControl.Dispose();

        _ = BrowserControl.InitializeAsync(apiKey, preferredOrg, label, showQuickMediaButtons: false);
    }
}
