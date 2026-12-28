using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Models;

namespace MultiPlayer.Core.Layout;

public enum ViewMode
{
    Single,
    MultiView
}

public sealed record GridCellSlot(int Index, int Row, int Column, IMediaPane Pane);

public sealed record LayoutTransitionResult(
    ViewMode PreviousMode,
    ViewMode CurrentMode,
    int Columns,
    int Rows,
    IReadOnlyList<IMediaPane> RemovedPanes,
    bool AudioModeSwitchedToShared);

public sealed record MultiViewPresetCell(
    int CellIndex,
    MediaSourceKind? SourceKind,
    string? Location,
    string? DisplayTitle,
    YouTubeEnginePreference YouTubePreference,
    double VolumePercent,
    bool IsMuted,
    bool IsSolo);

public sealed record MultiViewPreset(
    string Name,
    int Columns,
    int Rows,
    IReadOnlyList<double> ColumnWeights,
    IReadOnlyList<double> RowWeights,
    IReadOnlyList<MultiViewPresetCell> Cells,
    DateTimeOffset SavedAtUtc);

public sealed class LayoutGridModel
{
    public const int MaxCells = 9;
    public const int PickerVisualSize = 4;

    private readonly List<GridCellSlot> _cells = [];
    private double[] _columnWeights = [1.0];
    private double[] _rowWeights = [1.0];

    public LayoutGridModel(IMediaPane initialPane)
    {
        ArgumentNullException.ThrowIfNull(initialPane);
        _cells.Add(new GridCellSlot(0, 0, 0, initialPane));
    }

    public int Columns { get; private set; } = 1;
    public int Rows { get; private set; } = 1;
    public int TotalCells => Columns * Rows;
    public ViewMode Mode => TotalCells <= 1 ? ViewMode.Single : ViewMode.MultiView;

    public IReadOnlyList<GridCellSlot> Cells => _cells;
    public int FocusedCellIndex { get; private set; }
    public int? MaximizedCellIndex { get; private set; }
    public IReadOnlyList<double> ColumnWeights => _columnWeights;
    public IReadOnlyList<double> RowWeights => _rowWeights;

    public GridCellSlot FocusedCell => _cells[Math.Clamp(FocusedCellIndex, 0, _cells.Count - 1)];

    public static bool IsValidDimensions(int columns, int rows) =>
        columns >= 1 && rows >= 1 && columns <= MaxCells && rows <= MaxCells && (columns * rows) <= MaxCells;

    public static string FormatDimensionLabel(int columns, int rows, bool korean = true)
    {
        int total = columns * rows;
        if (!IsValidDimensions(columns, rows))
            return korean ? $"{columns} × {rows} (최대 9칸 초과)" : $"{columns} × {rows} (Max 9 cells)";

        if (total == 1)
            return korean ? "1 × 1 (단일 모드)" : "1 × 1 (Single Mode)";
        if (rows == 1)
            return korean ? $"{columns} × 1 (가로 {total}분할)" : $"{columns} × 1 (Horizontal {total}-split)";
        if (columns == 1)
            return korean ? $"1 × {rows} (세로 {total}분할)" : $"1 × {rows} (Vertical {total}-split)";

        return korean ? $"{columns} × {rows} ({total}분할)" : $"{columns} × {rows} ({total}-split)";
    }

    public LayoutTransitionResult ApplyDimensions(
        int columns,
        int rows,
        Func<IMediaPane> createEmptyPane)
    {
        ArgumentNullException.ThrowIfNull(createEmptyPane);
        if (!IsValidDimensions(columns, rows))
        {
            throw new ArgumentOutOfRangeException(
                nameof(columns),
                $"Invalid grid dimensions {columns}x{rows}. Total cells must be between 1 and {MaxCells}.");
        }

        ViewMode previousMode = Mode;
        int newTotal = columns * rows;
        var existingPanes = _cells.Select(c => c.Pane).ToList();
        var removedPanes = new List<IMediaPane>();

        // Continuity rule: preserve existing panes starting at cell 0 without recreating/interruption.
        var nextPanes = new List<IMediaPane>(newTotal);
        int keepCount = Math.Min(existingPanes.Count, newTotal);
        for (int i = 0; i < keepCount; i++)
        {
            nextPanes.Add(existingPanes[i]);
        }

        for (int i = keepCount; i < existingPanes.Count; i++)
        {
            removedPanes.Add(existingPanes[i]);
        }

        for (int i = keepCount; i < newTotal; i++)
        {
            nextPanes.Add(createEmptyPane());
        }

        Columns = columns;
        Rows = rows;
        RebuildSlots(nextPanes);
        ResetWeights(columns, rows);

        FocusedCellIndex = Math.Clamp(FocusedCellIndex, 0, newTotal - 1);
        if (MaximizedCellIndex is int maxIdx && (maxIdx >= newTotal || Mode == ViewMode.Single))
        {
            MaximizedCellIndex = null;
        }

        bool switchedToShared = previousMode == ViewMode.Single && Mode == ViewMode.MultiView;
        return new LayoutTransitionResult(previousMode, Mode, Columns, Rows, removedPanes, switchedToShared);
    }

    public IMediaPane ReplaceCellPane(int cellIndex, IMediaPane newPane)
    {
        ArgumentNullException.ThrowIfNull(newPane);
        ValidateCellIndex(cellIndex);
        GridCellSlot current = _cells[cellIndex];
        _cells[cellIndex] = current with { Pane = newPane };
        return current.Pane;
    }

    public bool SwapCells(int indexA, int indexB)
    {
        ValidateCellIndex(indexA);
        ValidateCellIndex(indexB);
        if (indexA == indexB) return false;

        var paneA = _cells[indexA].Pane;
        var paneB = _cells[indexB].Pane;
        _cells[indexA] = _cells[indexA] with { Pane = paneB };
        _cells[indexB] = _cells[indexB] with { Pane = paneA };

        if (FocusedCellIndex == indexA) FocusedCellIndex = indexB;
        else if (FocusedCellIndex == indexB) FocusedCellIndex = indexA;

        if (MaximizedCellIndex == indexA) MaximizedCellIndex = indexB;
        else if (MaximizedCellIndex == indexB) MaximizedCellIndex = indexA;

        return true;
    }

    public LayoutTransitionResult ClearCell(int cellIndex, Func<IMediaPane> createEmptyPane)
    {
        ArgumentNullException.ThrowIfNull(createEmptyPane);
        ValidateCellIndex(cellIndex);

        var oldPane = _cells[cellIndex].Pane;
        if (oldPane.Kind == PaneKind.EmptySlot)
        {
            return new LayoutTransitionResult(Mode, Mode, Columns, Rows, [], false);
        }

        _cells[cellIndex] = _cells[cellIndex] with { Pane = createEmptyPane() };
        return new LayoutTransitionResult(Mode, Mode, Columns, Rows, [oldPane], false);
    }

    public LayoutTransitionResult CloseCell(
        int cellIndex,
        bool compactGrid,
        Func<IMediaPane> createEmptyPane)
    {
        ArgumentNullException.ThrowIfNull(createEmptyPane);
        ValidateCellIndex(cellIndex);

        if (TotalCells <= 1)
        {
            return ClearCell(0, createEmptyPane);
        }

        ViewMode previousMode = Mode;
        IMediaPane removed = _cells[cellIndex].Pane;

        var remaining = new List<IMediaPane>(_cells.Count - 1);
        for (int i = 0; i < _cells.Count; i++)
        {
            if (i != cellIndex)
            {
                remaining.Add(_cells[i].Pane);
            }
        }

        // Return rule: if only 1 cell remains, or only 1 active media cell remains when compacting, return to Single Mode.
        if (remaining.Count == 1)
        {
            Columns = 1;
            Rows = 1;
            RebuildSlots(remaining);
            ResetWeights(1, 1);
            FocusedCellIndex = 0;
            MaximizedCellIndex = null;
            return new LayoutTransitionResult(previousMode, Mode, 1, 1, [removed], false);
        }

        if (compactGrid)
        {
            var (nextCols, nextRows) = SuggestCompactDimensions(remaining.Count);
            int targetTotal = nextCols * nextRows;
            while (remaining.Count < targetTotal)
            {
                remaining.Add(createEmptyPane());
            }

            Columns = nextCols;
            Rows = nextRows;
            RebuildSlots(remaining);
            ResetWeights(nextCols, nextRows);
            FocusedCellIndex = Math.Clamp(FocusedCellIndex, 0, targetTotal - 1);
            if (MaximizedCellIndex is int m && m >= targetTotal)
            {
                MaximizedCellIndex = null;
            }
        }
        else
        {
            // Keep grid shape, fill the closed slot with an empty pane.
            _cells[cellIndex] = _cells[cellIndex] with { Pane = createEmptyPane() };

            // If all other cells except one non-empty cell are empty, stay in grid unless user compacts or returns to single.
            if (MaximizedCellIndex == cellIndex)
            {
                MaximizedCellIndex = null;
            }
        }

        return new LayoutTransitionResult(previousMode, Mode, Columns, Rows, [removed], false);
    }

    public LayoutTransitionResult ReturnToSingleMode(int keepCellIndex)
    {
        ValidateCellIndex(keepCellIndex);
        ViewMode previousMode = Mode;

        if (TotalCells == 1)
        {
            MaximizedCellIndex = null;
            FocusedCellIndex = 0;
            return new LayoutTransitionResult(previousMode, ViewMode.Single, 1, 1, [], false);
        }

        IMediaPane keeper = _cells[keepCellIndex].Pane;
        var removed = _cells
            .Where((_, idx) => idx != keepCellIndex)
            .Select(c => c.Pane)
            .ToList();

        Columns = 1;
        Rows = 1;
        RebuildSlots([keeper]);
        ResetWeights(1, 1);
        FocusedCellIndex = 0;
        MaximizedCellIndex = null;

        return new LayoutTransitionResult(previousMode, ViewMode.Single, 1, 1, removed, false);
    }

    public void SetFocus(int cellIndex)
    {
        ValidateCellIndex(cellIndex);
        FocusedCellIndex = cellIndex;
    }

    public bool ToggleMaximizeCell(int cellIndex)
    {
        ValidateCellIndex(cellIndex);
        if (Mode == ViewMode.Single)
        {
            MaximizedCellIndex = null;
            return false;
        }

        if (MaximizedCellIndex == cellIndex)
        {
            MaximizedCellIndex = null;
            return false;
        }

        MaximizedCellIndex = cellIndex;
        FocusedCellIndex = cellIndex;
        return true;
    }

    public void SetTrackWeights(IReadOnlyList<double> columnWeights, IReadOnlyList<double> rowWeights)
    {
        if (columnWeights.Count == Columns)
        {
            _columnWeights = columnWeights.Select(w => Math.Clamp(w, 0.1, 10.0)).ToArray();
        }

        if (rowWeights.Count == Rows)
        {
            _rowWeights = rowWeights.Select(w => Math.Clamp(w, 0.1, 10.0)).ToArray();
        }
    }

    public MultiViewPreset ExportPreset(string name)
    {
        var cells = _cells.Select(c => new MultiViewPresetCell(
            c.Index,
            c.Pane.Source?.Kind,
            c.Pane.Source?.Location,
            c.Pane.Source?.DisplayTitle,
            c.Pane.Source?.YouTubePreference ?? YouTubeEnginePreference.AutoYtDlpFirst,
            c.Pane.AudioState.VolumePercent,
            c.Pane.AudioState.IsMuted,
            c.Pane.AudioState.IsSolo)).ToList();

        return new MultiViewPreset(
            name,
            Columns,
            Rows,
            _columnWeights.ToArray(),
            _rowWeights.ToArray(),
            cells,
            DateTimeOffset.UtcNow);
    }

    public static (int Columns, int Rows) SuggestCompactDimensions(int count) => count switch
    {
        <= 1 => (1, 1),
        2 => (2, 1),
        3 => (3, 1),
        4 => (2, 2),
        5 or 6 => (3, 2),
        _ => (3, 3)
    };

    private void RebuildSlots(IReadOnlyList<IMediaPane> panes)
    {
        _cells.Clear();
        for (int i = 0; i < panes.Count; i++)
        {
            int row = i / Columns;
            int col = i % Columns;
            _cells.Add(new GridCellSlot(i, row, col, panes[i]));
        }
    }

    private void ResetWeights(int cols, int rows)
    {
        _columnWeights = Enumerable.Repeat(1.0, cols).ToArray();
        _rowWeights = Enumerable.Repeat(1.0, rows).ToArray();
    }

    private void ValidateCellIndex(int cellIndex)
    {
        if (cellIndex < 0 || cellIndex >= _cells.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(cellIndex), $"Cell index {cellIndex} out of range [0..{_cells.Count - 1}].");
        }
    }
}
