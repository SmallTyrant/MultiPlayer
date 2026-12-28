using Microsoft.UI.Xaml.Controls;
using MultiPlayer.Core.Models;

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
