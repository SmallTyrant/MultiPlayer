using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MultiPlayer.Core.Models;
using MultiPlayer.Engine.SystemIntegration;

namespace MultiPlayer.App.Controls;

public sealed partial class SettingsDialog : ContentDialog
{
    public SettingsDialog(AppSettings current)
    {
        InitializeComponent();
        SelectByTag(HwDecodeCombo, current.HwDecodeMode.ToString());
        SelectByTag(ScalerCombo, current.ScalerPreset.ToString());
        SelectByTag(HdrCombo, current.HdrOutputMode.ToString());
        SelectByTag(AudioOutputCombo, current.SingleModeAudioOutput.ToString());
        SoftLimiterToggle.IsOn = current.EnableSoftLimiter;
        AutoGainToggle.IsOn = current.EnableAutoGainInMultiView;
        TwoPanePanToggle.IsOn = current.EnableTwoPaneStereoPan;
        SeekStepBox.Value = current.SeekStepSeconds;
        ResumeToggle.IsOn = current.ResumePlayback;
        EmbedDefaultToggle.IsOn = current.PreferOfficialEmbedDefault;
        HolodexApiKeyBox.Text = current.HolodexApiKey;
        HolodexStartupToggle.IsOn = current.HolodexShowOnStartup;
        CheckUpdatesToggle.IsOn = current.CheckUpdatesOnStartup;
        SelectByTag(QualityOverrideCombo, current.ManualYouTubeQualityOverride.ToString());
        SelectByTag(LanguageCombo, current.Language);
        RefreshAssociationStatus();
    }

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
            FileAssociationService.RegisterAll();
            RefreshAssociationStatus();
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
        if (Enum.TryParse<HwDecodeMode>(GetSelectedTag(HwDecodeCombo), out var hw)) target.HwDecodeMode = hw;
        if (Enum.TryParse<VideoScalerPreset>(GetSelectedTag(ScalerCombo), out var sc)) target.ScalerPreset = sc;
        if (Enum.TryParse<HdrOutputMode>(GetSelectedTag(HdrCombo), out var hdr)) target.HdrOutputMode = hdr;
        if (Enum.TryParse<AudioOutputMode>(GetSelectedTag(AudioOutputCombo), out var ao)) target.SingleModeAudioOutput = ao;

        target.EnableSoftLimiter = SoftLimiterToggle.IsOn;
        target.EnableAutoGainInMultiView = AutoGainToggle.IsOn;
        target.EnableTwoPaneStereoPan = TwoPanePanToggle.IsOn;
        target.SeekStepSeconds = (int)Math.Clamp(SeekStepBox.Value, 1, 120);
        target.ResumePlayback = ResumeToggle.IsOn;
        target.PreferOfficialEmbedDefault = EmbedDefaultToggle.IsOn;
        target.HolodexApiKey = HolodexApiKeyBox.Text.Trim();
        target.HolodexShowOnStartup = HolodexStartupToggle.IsOn;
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
