using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace MultiPlayer.App.Controls;

public sealed partial class FloatingOscBar : UserControl
{
    private bool _suppressSeekEvent;
    private bool _suppressVolumeEvent;
    private bool _isUserDraggingSeek;

    public FloatingOscBar()
    {
        InitializeComponent();
        SeekSlider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => _isUserDraggingSeek = true), true);
        SeekSlider.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            if (_isUserDraggingSeek)
            {
                _isUserDraggingSeek = false;
                SeekRequested?.Invoke(this, TimeSpan.FromSeconds(SeekSlider.Value));
            }
        }), true);
    }

    public event EventHandler? PlayPauseRequested;
    public event EventHandler? PreviousRequested;
    public event EventHandler? NextRequested;
    public event EventHandler? SeekBackwardRequested;
    public event EventHandler? SeekForwardRequested;
    public event EventHandler<TimeSpan>? SeekRequested;
    public event EventHandler<double>? VolumeChangedRequested;
    public event EventHandler? MuteToggleRequested;
    public event EventHandler? SpeedCycleRequested;
    public event EventHandler? ChatToggleRequested;
    public event EventHandler? StatsToggleRequested;
    public event EventHandler? FullscreenToggleRequested;

    public void UpdatePlaybackState(bool isPlaying, string title, double speed, bool isFullscreen)
    {
        PlayPauseIcon.Glyph = isPlaying ? "\uE769" : "\uE768";
        SpeedButton.Content = $"{speed:0.##}x";
        FullscreenIcon.Glyph = isFullscreen ? "\uE73F" : "\uE740";
    }

    public void UpdateTimeline(TimeSpan position, TimeSpan duration)
    {
        PositionText.Text = FormatTime(position);
        DurationText.Text = FormatTime(duration);

        if (_isUserDraggingSeek) return;

        _suppressSeekEvent = true;
        SeekSlider.Maximum = Math.Max(1.0, duration.TotalSeconds);
        SeekSlider.Value = Math.Clamp(position.TotalSeconds, 0, SeekSlider.Maximum);
        _suppressSeekEvent = false;
    }

    public void UpdateVolume(double volumePercent, bool isMuted)
    {
        _suppressVolumeEvent = true;
        VolumeSlider.Value = Math.Clamp(volumePercent, 0, 200);
        VolumeIcon.Glyph = isMuted || volumePercent <= 0.1 ? "\uE74F" : "\uE767";
        _suppressVolumeEvent = false;
    }

    public void SetChatButtonVisible(bool visible)
    {
        ChatButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public void UpdateAudioModeBadge(string? badgeText)
    {
        if (string.IsNullOrWhiteSpace(badgeText))
        {
            AudioModeBadge.Visibility = Visibility.Collapsed;
        }
        else
        {
            AudioModeBadgeText.Text = badgeText;
            AudioModeBadge.Visibility = Visibility.Visible;
        }
    }

    private static string FormatTime(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) => PlayPauseRequested?.Invoke(this, EventArgs.Empty);
    private void PrevButton_Click(object sender, RoutedEventArgs e) => PreviousRequested?.Invoke(this, EventArgs.Empty);
    private void NextButton_Click(object sender, RoutedEventArgs e) => NextRequested?.Invoke(this, EventArgs.Empty);
    private void SeekBackButton_Click(object sender, RoutedEventArgs e) => SeekBackwardRequested?.Invoke(this, EventArgs.Empty);
    private void SeekForwardButton_Click(object sender, RoutedEventArgs e) => SeekForwardRequested?.Invoke(this, EventArgs.Empty);
    private void MuteButton_Click(object sender, RoutedEventArgs e) => MuteToggleRequested?.Invoke(this, EventArgs.Empty);
    private void SpeedButton_Click(object sender, RoutedEventArgs e) => SpeedCycleRequested?.Invoke(this, EventArgs.Empty);
    private void ChatButton_Click(object sender, RoutedEventArgs e) => ChatToggleRequested?.Invoke(this, EventArgs.Empty);
    private void StatsButton_Click(object sender, RoutedEventArgs e) => StatsToggleRequested?.Invoke(this, EventArgs.Empty);
    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => FullscreenToggleRequested?.Invoke(this, EventArgs.Empty);

    private void SeekSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isUserDraggingSeek)
        {
            _isUserDraggingSeek = false;
            SeekRequested?.Invoke(this, TimeSpan.FromSeconds(SeekSlider.Value));
        }
    }

    private void SeekSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressSeekEvent) return;
        if (!_isUserDraggingSeek)
        {
            SeekRequested?.Invoke(this, TimeSpan.FromSeconds(e.NewValue));
        }
        else
        {
            PositionText.Text = FormatTime(TimeSpan.FromSeconds(e.NewValue));
        }
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressVolumeEvent) return;
        VolumeChangedRequested?.Invoke(this, e.NewValue);
    }
}
