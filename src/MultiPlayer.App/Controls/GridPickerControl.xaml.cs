using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using MultiPlayer.Core.Layout;

namespace MultiPlayer.App.Controls;

public sealed partial class GridPickerControl : UserControl
{
    private static readonly SolidColorBrush ActiveCellFill = new(Windows.UI.Color.FromArgb(200, 76, 194, 255));
    private static readonly SolidColorBrush ActiveCellBorder = new(Windows.UI.Color.FromArgb(255, 140, 224, 255));
    private static readonly SolidColorBrush IdleCellFill = new(Windows.UI.Color.FromArgb(90, 255, 255, 255));
    private static readonly SolidColorBrush IdleCellBorder = new(Windows.UI.Color.FromArgb(110, 255, 255, 255));
    private static readonly SolidColorBrush DisabledCellFill = new(Windows.UI.Color.FromArgb(28, 160, 160, 170));
    private static readonly SolidColorBrush DisabledCellBorder = new(Windows.UI.Color.FromArgb(40, 160, 160, 170));

    private readonly Border[,] _cells = new Border[LayoutGridModel.PickerVisualSize, LayoutGridModel.PickerVisualSize];
    private int _currentCols = 1;
    private int _currentRows = 1;
    private bool _koreanLabels = true;

    public GridPickerControl()
    {
        InitializeComponent();
        BuildMatrix();
    }

    public event EventHandler<(int Columns, int Rows)>? DimensionsSelected;

    public void InitializeState(int currentColumns, int currentRows, bool korean = true)
    {
        _currentCols = currentColumns;
        _currentRows = currentRows;
        _koreanLabels = korean;

        ColsBox.Value = currentColumns;
        RowsBox.Value = currentRows;
        HighlightMatrix(currentColumns, currentRows);
        UpdateCustomValidation();
    }

    private void BuildMatrix()
    {
        MatrixGrid.RowDefinitions.Clear();
        MatrixGrid.ColumnDefinitions.Clear();
        MatrixGrid.Children.Clear();

        for (int i = 0; i < LayoutGridModel.PickerVisualSize; i++)
        {
            MatrixGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            MatrixGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        for (int r = 1; r <= LayoutGridModel.PickerVisualSize; r++)
        {
            for (int c = 1; c <= LayoutGridModel.PickerVisualSize; c++)
            {
                bool valid = LayoutGridModel.IsValidDimensions(c, r);
                int capturedCols = c;
                int capturedRows = r;

                var cell = new Border
                {
                    Width = 38,
                    Height = 30,
                    CornerRadius = new CornerRadius(5),
                    BorderThickness = new Thickness(1),
                    Background = valid ? IdleCellFill : DisabledCellFill,
                    BorderBrush = valid ? IdleCellBorder : DisabledCellBorder,
                    Opacity = valid ? 1.0 : 0.45
                };

                if (valid)
                {
                    cell.PointerEntered += (_, _) => HighlightMatrix(capturedCols, capturedRows);
                    cell.PointerPressed += (_, e) =>
                    {
                        if (!e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed)
                            return;
                        DimensionsSelected?.Invoke(this, (capturedCols, capturedRows));
                        e.Handled = true;
                    };
                }
                else
                {
                    ToolTipService.SetToolTip(cell, $"{c} × {r} = {c * r}칸 (최대 9칸 초과)");
                }

                Grid.SetRow(cell, r - 1);
                Grid.SetColumn(cell, c - 1);
                MatrixGrid.Children.Add(cell);
                _cells[r - 1, c - 1] = cell;
            }
        }
    }

    private void HighlightMatrix(int cols, int rows)
    {
        for (int r = 1; r <= LayoutGridModel.PickerVisualSize; r++)
        {
            for (int c = 1; c <= LayoutGridModel.PickerVisualSize; c++)
            {
                var cell = _cells[r - 1, c - 1];
                bool valid = LayoutGridModel.IsValidDimensions(c, r);
                if (!valid)
                {
                    cell.Background = DisabledCellFill;
                    cell.BorderBrush = DisabledCellBorder;
                    continue;
                }

                bool selected = c <= cols && r <= rows;
                cell.Background = selected ? ActiveCellFill : IdleCellFill;
                cell.BorderBrush = selected ? ActiveCellBorder : IdleCellBorder;
            }
        }

        StatusLabel.Text = LayoutGridModel.FormatDimensionLabel(cols, rows, _koreanLabels);
    }

    private void MatrixGrid_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        HighlightMatrix(_currentCols, _currentRows);
    }

    private void CustomSpin_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        UpdateCustomValidation();
    }

    private void UpdateCustomValidation()
    {
        if (ColsBox is null || RowsBox is null || ApplyCustomButton is null) return;

        int cols = double.IsNaN(ColsBox.Value) ? 1 : (int)Math.Round(ColsBox.Value);
        int rows = double.IsNaN(RowsBox.Value) ? 1 : (int)Math.Round(RowsBox.Value);
        bool valid = LayoutGridModel.IsValidDimensions(cols, rows);

        ApplyCustomButton.IsEnabled = valid;
        ValidationText.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        StatusLabel.Text = LayoutGridModel.FormatDimensionLabel(cols, rows, _koreanLabels);
    }

    private void ApplyCustomButton_Click(object sender, RoutedEventArgs e)
    {
        int cols = double.IsNaN(ColsBox.Value) ? 1 : (int)Math.Round(ColsBox.Value);
        int rows = double.IsNaN(RowsBox.Value) ? 1 : (int)Math.Round(RowsBox.Value);
        if (!LayoutGridModel.IsValidDimensions(cols, rows)) return;

        DimensionsSelected?.Invoke(this, (cols, rows));
    }
}
