using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using MultiPlayer.App.Panes;
using MultiPlayer.Core.Layout;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace MultiPlayer.App.Controls;

public sealed partial class MultiViewHostControl : UserControl
{
    private const string DragCellPropKey = "MultiPlayerDragCellIndex";

    private static readonly SolidColorBrush FocusedBorderBrush = new(Windows.UI.Color.FromArgb(230, 76, 194, 255));
    private static readonly SolidColorBrush DropTargetBorderBrush = new(Windows.UI.Color.FromArgb(255, 80, 230, 170));
    private static readonly SolidColorBrush UnfocusedBorderBrush = new(Windows.UI.Color.FromArgb(40, 255, 255, 255));
    private static readonly SolidColorBrush SplitterIdleBrush = new(Windows.UI.Color.FromArgb(70, 255, 255, 255));
    private static readonly SolidColorBrush SplitterHoverBrush = new(Windows.UI.Color.FromArgb(190, 76, 194, 255));
    private static readonly SolidColorBrush ToolbarBackground = new(Windows.UI.Color.FromArgb(205, 14, 17, 24));
    private static readonly SolidColorBrush ActiveToggleTint = new(Windows.UI.Color.FromArgb(180, 76, 194, 255));

    private sealed class CellChrome
    {
        public required int CellIndex { get; init; }
        public required Border OuterBorder { get; init; }
        public required Grid ContentSlot { get; init; }
        public required Border MiniToolbar { get; init; }
        public required TextBlock TitleText { get; init; }
        public required Border WebBadge { get; init; }
        public required Slider VolumeSlider { get; init; }
        public required Button MuteButton { get; init; }
        public required FontIcon MuteIcon { get; init; }
        public required Button SoloButton { get; init; }
        public required Button ZoomButton { get; init; }
        public bool SuppressVolumeEvent { get; set; }
    }

    private readonly List<CellChrome> _cellChromes = [];
    private int _columns = 1;
    private int _rows = 1;
    private double[] _colWeights = [1.0];
    private double[] _rowWeights = [1.0];

    public MultiViewHostControl()
    {
        InitializeComponent();
    }

    public event EventHandler<int>? CellFocused;
    public event EventHandler<(int CellIndex, Point Position, UIElement Anchor)>? CellRightTapped;
    public event EventHandler<int>? CellOpenHolodexRequested;
    public event EventHandler<int>? CellOpenYouTubeRequested;
    public event EventHandler<int>? CellOpenLocalRequested;
    public event EventHandler<(int FromIndex, int ToIndex)>? CellSwapRequested;
    public event EventHandler<(int CellIndex, double VolumePercent)>? CellVolumeChanged;
    public event EventHandler<int>? CellMuteToggled;
    public event EventHandler<int>? CellSoloToggled;
    public event EventHandler<int>? CellZoomToggled;
    public event EventHandler<int>? CellCloseRequested;
    public event EventHandler<(IReadOnlyList<double> ColumnWeights, IReadOnlyList<double> RowWeights)>? TrackWeightsChanged;

    public void DetachAllPanes()
    {
        foreach (var chrome in _cellChromes)
        {
            chrome.ContentSlot.Children.Clear();
        }

        _cellChromes.Clear();
        LayoutRoot.Children.Clear();
        LayoutRoot.RowDefinitions.Clear();
        LayoutRoot.ColumnDefinitions.Clear();
    }

    public void RenderLayout(LayoutGridModel model)
    {
        // Safely detach existing pane visuals first without destroying IMediaPane instances (continuity rule).
        DetachAllPanes();

        _columns = model.Columns;
        _rows = model.Rows;
        _colWeights = model.ColumnWeights.ToArray();
        _rowWeights = model.RowWeights.ToArray();

        if (model.MaximizedCellIndex is int maxIdx && maxIdx >= 0 && maxIdx < model.Cells.Count)
        {
            LayoutRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            LayoutRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var slot = model.Cells[maxIdx];
            var chrome = CreateCellChrome(slot, model.FocusedCellIndex == maxIdx, isMaximized: true);
            Grid.SetRow(chrome.OuterBorder, 0);
            Grid.SetColumn(chrome.OuterBorder, 0);
            LayoutRoot.Children.Add(chrome.OuterBorder);
            _cellChromes.Add(chrome);
            return;
        }

        // Build interleaved grid tracks: Cell, Splitter(5px), Cell, ...
        for (int c = 0; c < _columns; c++)
        {
            LayoutRoot.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(Math.Max(0.1, _colWeights[c]), GridUnitType.Star)
            });
            if (c < _columns - 1)
            {
                LayoutRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            }
        }

        for (int r = 0; r < _rows; r++)
        {
            LayoutRoot.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(Math.Max(0.1, _rowWeights[r]), GridUnitType.Star)
            });
            if (r < _rows - 1)
            {
                LayoutRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
            }
        }

        foreach (var slot in model.Cells)
        {
            var chrome = CreateCellChrome(slot, slot.Index == model.FocusedCellIndex, isMaximized: false);
            Grid.SetRow(chrome.OuterBorder, slot.Row * 2);
            Grid.SetColumn(chrome.OuterBorder, slot.Column * 2);
            LayoutRoot.Children.Add(chrome.OuterBorder);
            _cellChromes.Add(chrome);
        }

        // Vertical column splitters
        for (int c = 0; c < _columns - 1; c++)
        {
            var splitter = CreateSplitter(isVertical: true, trackIndex: c);
            Grid.SetColumn(splitter, c * 2 + 1);
            Grid.SetRow(splitter, 0);
            Grid.SetRowSpan(splitter, _rows * 2 - 1);
            LayoutRoot.Children.Add(splitter);
        }

        // Horizontal row splitters
        for (int r = 0; r < _rows - 1; r++)
        {
            var splitter = CreateSplitter(isVertical: false, trackIndex: r);
            Grid.SetRow(splitter, r * 2 + 1);
            Grid.SetColumn(splitter, 0);
            Grid.SetColumnSpan(splitter, _columns * 2 - 1);
            LayoutRoot.Children.Add(splitter);
        }
    }

    public void RefreshCellStates(LayoutGridModel model)
    {
        foreach (var chrome in _cellChromes)
        {
            if (chrome.CellIndex < 0 || chrome.CellIndex >= model.Cells.Count) continue;
            var pane = model.Cells[chrome.CellIndex].Pane;

            bool focused = chrome.CellIndex == model.FocusedCellIndex;
            chrome.OuterBorder.BorderBrush = focused ? FocusedBorderBrush : UnfocusedBorderBrush;
            chrome.OuterBorder.BorderThickness = focused ? new Thickness(1.5) : new Thickness(1);

            chrome.TitleText.Text = $"#{chrome.CellIndex + 1} · {pane.Title}";
            chrome.WebBadge.Visibility = pane.IsWebFallback ? Visibility.Visible : Visibility.Collapsed;

            chrome.SuppressVolumeEvent = true;
            chrome.VolumeSlider.Value = Math.Clamp(pane.AudioState.VolumePercent, 0, 200);
            chrome.SuppressVolumeEvent = false;

            chrome.MuteIcon.Glyph = pane.AudioState.IsMuted ? "\uE74F" : "\uE767";
            chrome.MuteButton.Background = pane.AudioState.IsMuted
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(140, 220, 70, 70))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

            chrome.SoloButton.Background = pane.AudioState.IsSolo
                ? ActiveToggleTint
                : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        }
    }

    private CellChrome CreateCellChrome(GridCellSlot slot, bool isFocused, bool isMaximized)
    {
        int cellIndex = slot.Index;

        var contentSlot = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        if (slot.Pane is IMediaPaneViewHost host)
        {
            DetachFromCurrentParent(host.RootElement);
            contentSlot.Children.Add(host.RootElement);
        }

        // Hover mini-toolbar (only visible when mouse hovers this cell)
        var titleText = new TextBlock
        {
            Text = $"#{cellIndex + 1} · {slot.Pane.Title}",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(235, 240, 244, 250)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 170
        };

        var webBadge = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(190, 230, 130, 35)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(5, 1, 5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = slot.Pane.IsWebFallback ? Visibility.Visible : Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = "Web",
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255))
            }
        };

        var leftInfo = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        var dragGrip = new FontIcon
        {
            Glyph = "\uE784",
            FontSize = 11,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(180, 200, 215, 235)),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(dragGrip, "드래그하여 다른 셀과 위치 변경");

        leftInfo.Children.Add(dragGrip);
        leftInfo.Children.Add(titleText);
        leftInfo.Children.Add(webBadge);

        var holodexBtn = CreateMiniButton("\uE774", "홀로덱스 방송 선택 (새 창)");
        holodexBtn.Click += (_, _) => CellOpenHolodexRequested?.Invoke(this, cellIndex);

        var urlBtn = CreateMiniButton("\uE71B", "YouTube URL 입력");
        urlBtn.Click += (_, _) => CellOpenYouTubeRequested?.Invoke(this, cellIndex);

        var fileBtn = CreateMiniButton("\uE8E5", "로컬 파일 열기");
        fileBtn.Click += (_, _) => CellOpenLocalRequested?.Invoke(this, cellIndex);

        var muteIcon = new FontIcon
        {
            Glyph = slot.Pane.AudioState.IsMuted ? "\uE74F" : "\uE767",
            FontSize = 12
        };
        var muteBtn = new Button
        {
            Content = muteIcon,
            Padding = new Thickness(6, 3, 6, 3),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6)
        };
        ToolTipService.SetToolTip(muteBtn, "음소거");
        muteBtn.Click += (_, _) => CellMuteToggled?.Invoke(this, cellIndex);

        var volSlider = new Slider
        {
            Width = 64,
            Minimum = 0,
            Maximum = 200,
            Value = Math.Clamp(slot.Pane.AudioState.VolumePercent, 0, 200),
            VerticalAlignment = VerticalAlignment.Center
        };

        var soloBtn = new Button
        {
            Content = "S",
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Padding = new Thickness(7, 2, 7, 2),
            Background = slot.Pane.AudioState.IsSolo
                ? ActiveToggleTint
                : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6)
        };
        ToolTipService.SetToolTip(soloBtn, "Solo (이 셀만 듣기)");
        soloBtn.Click += (_, _) => CellSoloToggled?.Invoke(this, cellIndex);

        var zoomBtn = CreateMiniButton(isMaximized ? "\uE73F" : "\uE740", isMaximized ? "그리드로 복귀" : "이 셀 크게 보기 (100%)");
        zoomBtn.Click += (_, _) => CellZoomToggled?.Invoke(this, cellIndex);

        var closeBtn = CreateMiniButton("\uE711", "이 셀 닫기");
        closeBtn.Click += (_, _) => CellCloseRequested?.Invoke(this, cellIndex);

        var rightControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        rightControls.Children.Add(holodexBtn);
        rightControls.Children.Add(urlBtn);
        rightControls.Children.Add(fileBtn);
        rightControls.Children.Add(muteBtn);
        rightControls.Children.Add(volSlider);
        rightControls.Children.Add(soloBtn);
        rightControls.Children.Add(zoomBtn);
        rightControls.Children.Add(closeBtn);

        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(leftInfo, 0);
        Grid.SetColumn(rightControls, 1);
        barGrid.Children.Add(leftInfo);
        barGrid.Children.Add(rightControls);

        var miniToolbar = new Border
        {
            Height = 32,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(8, 2, 6, 2),
            Background = ToolbarBackground,
            Opacity = 0,
            CanDrag = true,
            Child = barGrid
        };
        miniToolbar.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        miniToolbar.DragStarting += (_, args) =>
        {
            args.Data.RequestedOperation = DataPackageOperation.Move;
            args.Data.Properties[DragCellPropKey] = cellIndex;
            args.Data.SetText($"multiplayer-cell:{cellIndex}");
            args.DragUI.SetContentFromDataPackage();
        };

        var dropHighlightOverlay = new Border
        {
            BorderThickness = new Thickness(3),
            BorderBrush = DropTargetBorderBrush,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 80, 230, 170)),
            CornerRadius = new CornerRadius(4),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };

        var cellGrid = new Grid();
        cellGrid.Children.Add(contentSlot);
        cellGrid.Children.Add(miniToolbar);
        cellGrid.Children.Add(dropHighlightOverlay);

        var outerBorder = new Border
        {
            BorderThickness = isFocused ? new Thickness(1.5) : new Thickness(1),
            BorderBrush = isFocused ? FocusedBorderBrush : UnfocusedBorderBrush,
            CornerRadius = new CornerRadius(3),
            AllowDrop = true,
            CanDrag = true,
            Child = cellGrid
        };

        outerBorder.DragStarting += (_, args) =>
        {
            args.Data.RequestedOperation = DataPackageOperation.Move;
            args.Data.Properties[DragCellPropKey] = cellIndex;
            args.Data.SetText($"multiplayer-cell:{cellIndex}");
        };

        outerBorder.DragOver += (_, args) =>
        {
            if (args.DataView.Properties.TryGetValue(DragCellPropKey, out var obj) && obj is int srcIdx && srcIdx != cellIndex)
            {
                args.AcceptedOperation = DataPackageOperation.Move;
                args.DragUIOverride.Caption = $"셀 #{srcIdx + 1} ↔ 셀 #{cellIndex + 1} 위치 변경";
                args.DragUIOverride.IsCaptionVisible = true;
                args.DragUIOverride.IsGlyphVisible = false;
                dropHighlightOverlay.Visibility = Visibility.Visible;
                args.Handled = true;
            }
        };

        outerBorder.DragLeave += (_, _) =>
        {
            dropHighlightOverlay.Visibility = Visibility.Collapsed;
        };

        outerBorder.Drop += (_, args) =>
        {
            dropHighlightOverlay.Visibility = Visibility.Collapsed;
            if (args.DataView.Properties.TryGetValue(DragCellPropKey, out var obj) && obj is int srcIdx && srcIdx != cellIndex)
            {
                CellSwapRequested?.Invoke(this, (srcIdx, cellIndex));
                args.Handled = true;
            }
        };

        var chrome = new CellChrome
        {
            CellIndex = cellIndex,
            OuterBorder = outerBorder,
            ContentSlot = contentSlot,
            MiniToolbar = miniToolbar,
            TitleText = titleText,
            WebBadge = webBadge,
            VolumeSlider = volSlider,
            MuteButton = muteBtn,
            MuteIcon = muteIcon,
            SoloButton = soloBtn,
            ZoomButton = zoomBtn
        };

        volSlider.ValueChanged += (_, e) =>
        {
            if (chrome.SuppressVolumeEvent) return;
            CellVolumeChanged?.Invoke(this, (cellIndex, e.NewValue));
        };

        outerBorder.PointerEntered += (_, _) => miniToolbar.Opacity = 1;
        outerBorder.PointerExited += (_, _) => miniToolbar.Opacity = 0;
        outerBorder.PointerPressed += (_, _) => CellFocused?.Invoke(this, cellIndex);
        outerBorder.RightTapped += (_, e) =>
        {
            CellFocused?.Invoke(this, cellIndex);
            CellRightTapped?.Invoke(this, (cellIndex, e.GetPosition(outerBorder), outerBorder));
            e.Handled = true;
        };

        return chrome;
    }

    private Border CreateSplitter(bool isVertical, int trackIndex)
    {
        var splitter = new Border
        {
            Background = SplitterIdleBrush,
            HorizontalAlignment = isVertical ? HorizontalAlignment.Stretch : HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        bool dragging = false;
        Point dragStart = default;
        double startA = 1.0;
        double startB = 1.0;

        splitter.PointerEntered += (_, _) => splitter.Background = SplitterHoverBrush;
        splitter.PointerExited += (_, _) =>
        {
            if (!dragging) splitter.Background = SplitterIdleBrush;
        };

        splitter.PointerPressed += (_, e) =>
        {
            dragging = true;
            dragStart = e.GetCurrentPoint(LayoutRoot).Position;
            if (isVertical)
            {
                startA = _colWeights[trackIndex];
                startB = _colWeights[trackIndex + 1];
            }
            else
            {
                startA = _rowWeights[trackIndex];
                startB = _rowWeights[trackIndex + 1];
            }

            splitter.CapturePointer(e.Pointer);
            e.Handled = true;
        };

        splitter.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            var pos = e.GetCurrentPoint(LayoutRoot).Position;

            if (isVertical && LayoutRoot.ActualWidth > 10)
            {
                double totalWeight = _colWeights.Sum();
                double deltaWeight = ((pos.X - dragStart.X) / LayoutRoot.ActualWidth) * totalWeight;
                double combined = startA + startB;
                double nextA = Math.Clamp(startA + deltaWeight, 0.15, combined - 0.15);
                double nextB = combined - nextA;

                _colWeights[trackIndex] = nextA;
                _colWeights[trackIndex + 1] = nextB;
                LayoutRoot.ColumnDefinitions[trackIndex * 2].Width = new GridLength(nextA, GridUnitType.Star);
                LayoutRoot.ColumnDefinitions[(trackIndex + 1) * 2].Width = new GridLength(nextB, GridUnitType.Star);
            }
            else if (!isVertical && LayoutRoot.ActualHeight > 10)
            {
                double totalWeight = _rowWeights.Sum();
                double deltaWeight = ((pos.Y - dragStart.Y) / LayoutRoot.ActualHeight) * totalWeight;
                double combined = startA + startB;
                double nextA = Math.Clamp(startA + deltaWeight, 0.15, combined - 0.15);
                double nextB = combined - nextA;

                _rowWeights[trackIndex] = nextA;
                _rowWeights[trackIndex + 1] = nextB;
                LayoutRoot.RowDefinitions[trackIndex * 2].Height = new GridLength(nextA, GridUnitType.Star);
                LayoutRoot.RowDefinitions[(trackIndex + 1) * 2].Height = new GridLength(nextB, GridUnitType.Star);
            }
        };

        splitter.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            splitter.ReleasePointerCapture(e.Pointer);
            splitter.Background = SplitterIdleBrush;
            TrackWeightsChanged?.Invoke(this, (_colWeights.ToArray(), _rowWeights.ToArray()));
            e.Handled = true;
        };

        splitter.PointerCaptureLost += (_, _) =>
        {
            if (!dragging) return;
            dragging = false;
            splitter.Background = SplitterIdleBrush;
            TrackWeightsChanged?.Invoke(this, (_colWeights.ToArray(), _rowWeights.ToArray()));
        };

        return splitter;
    }

    private static Button CreateMiniButton(string glyph, string tooltip)
    {
        var btn = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 11.5 },
            Padding = new Thickness(6, 3, 6, 3),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6)
        };
        ToolTipService.SetToolTip(btn, tooltip);
        return btn;
    }

    public static void DetachFromCurrentParent(FrameworkElement element)
    {
        if (element.Parent is Panel panel)
        {
            panel.Children.Remove(element);
        }
        else if (element.Parent is ContentControl cc)
        {
            cc.Content = null;
        }
        else if (element.Parent is Border border)
        {
            border.Child = null;
        }
    }
}
