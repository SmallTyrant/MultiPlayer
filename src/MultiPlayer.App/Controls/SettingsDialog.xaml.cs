using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MultiPlayer.Core.Models;
using MultiPlayer.Engine.SystemIntegration;

namespace MultiPlayer.App.Controls;

public sealed partial class SettingsDialog : ContentDialog
{
    public SettingsDialog(AppSettings current, IReadOnlyList<AudioDeviceInfo>? audioDevices = null)
    {
        InitializeComponent();

        // Startup & general desktop player settings
        HolodexStartupToggle.IsOn = current.HolodexShowOnStartup;
        SingleInstanceToggle.IsOn = !current.AllowMultipleInstances;
        AutoFolderPlaylistToggle.IsOn = current.AutoLoadFolderPlaylist;
        ResumeToggle.IsOn = current.ResumePlayback;
        SeekStepBox.Value = current.SeekStepSeconds;

        // Video & rendering
        SelectByTag(HwDecodeCombo, current.HwDecodeMode.ToString());
        SelectByTag(ScalerCombo, current.ScalerPreset.ToString());
        SelectByTag(HdrCombo, current.HdrOutputMode.ToString());

        // Audio output device & passthrough & mixing
        PopulateAudioDevices(audioDevices, current.PreferredAudioDevice);
        SelectByTag(AudioOutputCombo, current.SingleModeAudioOutput.ToString());
        BitstreamToggle.IsOn = current.EnableAudioBitstreamPassthrough;
        SoftLimiterToggle.IsOn = current.EnableSoftLimiter;
        AutoGainToggle.IsOn = current.EnableAutoGainInMultiView;
        TwoPanePanToggle.IsOn = current.EnableTwoPaneStereoPan;

        // Subtitles
        var sub = current.SubtitleStyle ?? SubtitleStyleOptions.Default;
        SelectByTag(SubFontCombo, string.IsNullOrWhiteSpace(sub.FontFamily) ? "Malgun Gothic" : sub.FontFamily);
        SubFontSizeBox.Value = Math.Clamp(sub.FontSize, 20, 120);
        SubBorderSizeBox.Value = Math.Clamp(sub.BorderSizePx, 0, 10);
        SubShadowBox.Value = Math.Clamp(sub.ShadowOffsetPx, 0, 8);
        SubPosBox.Value = Math.Clamp(sub.VerticalPositionPercent, 10, 100);
        SelectByTag(SubColorCombo, string.IsNullOrWhiteSpace(sub.TextColorHex) ? "#FFFFFF" : sub.TextColorHex);
        SubBoldToggle.IsOn = sub.Bold;
        SubBoxToggle.IsOn = sub.OpaqueBackgroundBox;
        SubOverrideAssToggle.IsOn = sub.OverrideAssStyle;

        // YouTube & Multi-View
        EmbedDefaultToggle.IsOn = current.PreferOfficialEmbedDefault;
        HolodexApiKeyBox.Text = current.HolodexApiKey;
        CheckUpdatesToggle.IsOn = current.CheckUpdatesOnStartup;
        SelectByTag(QualityOverrideCombo, current.ManualYouTubeQualityOverride.ToString());
        SelectByTag(LanguageCombo, current.Language);

        RefreshAssociationStatus();
        UpdateSubtitlePreview();
    }

    private void PopulateAudioDevices(IReadOnlyList<AudioDeviceInfo>? devices, string? preferredId)
    {
        AudioDeviceCombo.Items.Clear();
        var effectiveList = devices is { Count: > 0 }
            ? devices
            : [new AudioDeviceInfo("auto", "시스템 기본 출력 장치 (자동)")];

        foreach (var dev in effectiveList)
        {
            AudioDeviceCombo.Items.Add(new ComboBoxItem
            {
                Tag = dev.Id,
                Content = dev.DisplayName
            });
        }

        string target = string.IsNullOrWhiteSpace(preferredId) ? "auto" : preferredId;
        // If user had a disconnected USB/Bluetooth DAC saved previously, keep it visible rather than silently losing it
        bool exists = effectiveList.Any(d => string.Equals(d.Id, target, StringComparison.OrdinalIgnoreCase));
        if (!exists && !string.Equals(target, "auto", StringComparison.OrdinalIgnoreCase))
        {
            AudioDeviceCombo.Items.Add(new ComboBoxItem
            {
                Tag = target,
                Content = $"저장된 장치 (연결 안 됨: {target})"
            });
        }

        SelectByTag(AudioDeviceCombo, target);
    }

    private void UpdateSubtitlePreview()
    {
        if (SubtitlePreviewText is null || SubFontCombo is null) return;
        string font = GetSelectedTag(SubFontCombo);
        if (!string.IsNullOrWhiteSpace(font))
            SubtitlePreviewText.FontFamily = new FontFamily(font);

        double size = double.IsNaN(SubFontSizeBox.Value) ? 52 : SubFontSizeBox.Value;
        SubtitlePreviewText.FontSize = Math.Clamp(size * 0.36, 12, 28);
        SubtitlePreviewText.FontWeight = SubBoldToggle.IsOn ? FontWeights.Bold : FontWeights.Normal;

        string hex = GetSelectedTag(SubColorCombo);
        SubtitlePreviewText.Foreground = hex switch
        {
            "#FFEE58" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 238, 88)),
            "#80DEEA" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 128, 222, 234)),
            "#A5D6A7" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 165, 214, 167)),
            _ => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255))
        };

        double borderPx = double.IsNaN(SubBorderSizeBox.Value) ? 2.5 : SubBorderSizeBox.Value;
        SubtitlePreviewText.Text = $"자막 미리보기 — 테두리 {borderPx:0.#}px · {(SubBoldToggle.IsOn ? "Bold" : "Regular")}";
    }

    private void SubtitlePreview_Changed(object sender, SelectionChangedEventArgs e) => UpdateSubtitlePreview();
    private void SubtitlePreviewNum_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args) => UpdateSubtitlePreview();
    private void SubtitlePreview_Toggled(object sender, RoutedEventArgs e) => UpdateSubtitlePreview();

    private void RefreshAssociationStatus()
    {
        var status = FileAssociationService.GetStatus();
        if (status.IsRegistered && status.MatchesCurrentExecutable)
        {
            AssociationStatusText.Text = "상태: 등록됨 (MKV, MP4, MOV, AVI, WebM, TS, FLAC 등 연결 가능)";
        }
        else if (status.IsRegistered)
        {
            AssociationStatusText.Text = $"상태: 다른 경로로 등록되어 있음 ({status.RegisteredExecutablePath}) — '확장자 연결 등록'을 눌러 현재 실행 경로로 갱신하세요.";
        }
        else
        {
            AssociationStatusText.Text = "상태: 미등록 (등록 시 탐색기 우클릭 및 기본 프로그램 선택에 MultiPlayer가 추가됩니다)";
        }
    }

    private void RegisterAssocButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var report = FileAssociationService.RegisterAll();
            RefreshAssociationStatus();
            if (report.HasWindowsLockedExtensions)
            {
                string lockedSample = string.Join(", ", report.UserChoiceLockedExtensions.Take(5));
                AssociationStatusText.Text =
                    $"자동 등록 완료 ({report.AutoAssociatedExtensions.Count}/{report.TotalExtensions}개 즉시 연결 · 아이콘 적용됨). " +
                    $"Windows 보안 잠금 확장자({lockedSample} 등)는 아래 'Windows 기본 앱 설정 열기'에서 1회 확정해 주세요.";
            }
            else
            {
                AssociationStatusText.Text = $"모든 확장자({report.TotalExtensions}개)가 MultiPlayer와 MediaFile 아이콘으로 자동 연결되었습니다!";
            }
        }
        catch (Exception ex)
        {
            AssociationStatusText.Text = $"등록 오류: {ex.Message}";
        }
    }

    private void OpenDefaultAppsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            FileAssociationService.OpenWindowsDefaultAppsSettings();
            RefreshAssociationStatus();
        }
        catch (Exception ex)
        {
            AssociationStatusText.Text = $"Windows 기본 앱 설정 열기 실패: {ex.Message}";
        }
    }

    private void UnregisterAssocButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            FileAssociationService.UnregisterAll();
            RefreshAssociationStatus();
        }
        catch (Exception ex)
        {
            AssociationStatusText.Text = $"해제 오류: {ex.Message}";
        }
    }

    public void ApplyTo(AppSettings target)
    {
        target.HolodexShowOnStartup = HolodexStartupToggle.IsOn;
        target.AllowMultipleInstances = !SingleInstanceToggle.IsOn;
        target.AutoLoadFolderPlaylist = AutoFolderPlaylistToggle.IsOn;
        target.ResumePlayback = ResumeToggle.IsOn;
        target.SeekStepSeconds = double.IsNaN(SeekStepBox.Value) ? 5 : (int)Math.Clamp(SeekStepBox.Value, 1, 120);

        if (Enum.TryParse<HwDecodeMode>(GetSelectedTag(HwDecodeCombo), out var hw)) target.HwDecodeMode = hw;
        if (Enum.TryParse<VideoScalerPreset>(GetSelectedTag(ScalerCombo), out var sc)) target.ScalerPreset = sc;
        if (Enum.TryParse<HdrOutputMode>(GetSelectedTag(HdrCombo), out var hdr)) target.HdrOutputMode = hdr;
        if (Enum.TryParse<AudioOutputMode>(GetSelectedTag(AudioOutputCombo), out var ao)) target.SingleModeAudioOutput = ao;

        string selectedDev = GetSelectedTag(AudioDeviceCombo);
        target.PreferredAudioDevice = string.IsNullOrWhiteSpace(selectedDev) ? "auto" : selectedDev;
        target.EnableAudioBitstreamPassthrough = BitstreamToggle.IsOn;
        target.EnableSoftLimiter = SoftLimiterToggle.IsOn;
        target.EnableAutoGainInMultiView = AutoGainToggle.IsOn;
        target.EnableTwoPaneStereoPan = TwoPanePanToggle.IsOn;

        var existingSub = target.SubtitleStyle ?? SubtitleStyleOptions.Default;
        target.SubtitleStyle = existingSub with
        {
            FontFamily = string.IsNullOrWhiteSpace(GetSelectedTag(SubFontCombo)) ? "Malgun Gothic" : GetSelectedTag(SubFontCombo),
            FontSize = double.IsNaN(SubFontSizeBox.Value) ? 52 : (int)Math.Clamp(SubFontSizeBox.Value, 20, 120),
            Bold = SubBoldToggle.IsOn,
            BorderSizePx = double.IsNaN(SubBorderSizeBox.Value) ? 2.5 : Math.Clamp(SubBorderSizeBox.Value, 0, 10),
            ShadowOffsetPx = double.IsNaN(SubShadowBox.Value) ? 1.0 : Math.Clamp(SubShadowBox.Value, 0, 8),
            VerticalPositionPercent = double.IsNaN(SubPosBox.Value) ? 98 : (int)Math.Clamp(SubPosBox.Value, 10, 100),
            TextColorHex = string.IsNullOrWhiteSpace(GetSelectedTag(SubColorCombo)) ? "#FFFFFF" : GetSelectedTag(SubColorCombo),
            OpaqueBackgroundBox = SubBoxToggle.IsOn,
            OverrideAssStyle = SubOverrideAssToggle.IsOn
        };

        target.PreferOfficialEmbedDefault = EmbedDefaultToggle.IsOn;
        target.HolodexApiKey = HolodexApiKeyBox.Text.Trim();
        target.CheckUpdatesOnStartup = CheckUpdatesToggle.IsOn;

        if (Enum.TryParse<VideoQualityCap>(GetSelectedTag(QualityOverrideCombo), out var cap))
            target.ManualYouTubeQualityOverride = cap;

        string lang = GetSelectedTag(LanguageCombo);
        if (!string.IsNullOrWhiteSpace(lang))
            target.Language = lang;
    }

    private static void SelectByTag(ComboBox combo, string tag)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item && string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }

        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static string GetSelectedTag(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
}
