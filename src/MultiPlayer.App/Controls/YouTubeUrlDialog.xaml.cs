using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MultiPlayer.Core.Models;
using MultiPlayer.Core.Services;
using Windows.ApplicationModel.DataTransfer;

namespace MultiPlayer.App.Controls;

public sealed partial class YouTubeUrlDialog : ContentDialog
{
    public YouTubeUrlDialog(bool preferOfficialEmbedDefault)
    {
        InitializeComponent();

        if (preferOfficialEmbedDefault)
            WebViewEngineRadio.IsChecked = true;
        else
            AutoEngineRadio.IsChecked = true;

        IsPrimaryButtonEnabled = false;
        Loaded += async (_, _) => await TryAutoFillFromClipboardAsync();
    }

    public string EnteredUrl => UrlTextBox.Text.Trim();

    public YouTubeEnginePreference SelectedEnginePreference =>
        WebViewEngineRadio.IsChecked == true
            ? YouTubeEnginePreference.ForceWebView2
            : YouTubeEnginePreference.AutoYtDlpFirst;

    private async Task TryAutoFillFromClipboardAsync()
    {
        try
        {
            var data = Clipboard.GetContent();
            if (!data.Contains(StandardDataFormats.Text)) return;
            string text = await data.GetTextAsync();
            string? ytUrl = YouTubeUrlParser.ExtractFirstYouTubeUrlFromText(text);
            if (!string.IsNullOrWhiteSpace(ytUrl) && string.IsNullOrWhiteSpace(UrlTextBox.Text))
            {
                UrlTextBox.Text = ytUrl;
                UrlTextBox.SelectAll();
                ValidationInfo.Text = "클립보드에서 YouTube URL을 자동 감지했습니다.";
            }
        }
        catch
        {
            // Clipboard access may fail if locked by another app.
        }
    }

    private async void PasteClipboardButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var data = Clipboard.GetContent();
            if (!data.Contains(StandardDataFormats.Text)) return;
            string text = await data.GetTextAsync();
            string? ytUrl = YouTubeUrlParser.ExtractFirstYouTubeUrlFromText(text);
            UrlTextBox.Text = ytUrl ?? text.Trim();
        }
        catch
        {
            // Ignore clipboard errors.
        }
    }

    private void UrlTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string raw = UrlTextBox.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            IsPrimaryButtonEnabled = false;
            ValidationInfo.Text = string.Empty;
            return;
        }

        if (YouTubeUrlParser.TryParse(raw, out var parsed) && parsed is not null)
        {
            IsPrimaryButtonEnabled = true;
            ValidationInfo.Text = $"인식됨: ID {parsed.VideoId}" + (parsed.IsLive ? " (LIVE)" : parsed.IsShorts ? " (Shorts)" : "");
        }
        else
        {
            IsPrimaryButtonEnabled = false;
            ValidationInfo.Text = "유효한 YouTube URL을 입력해 주세요.";
        }
    }
}
