using VirtualTerminal.Model;

namespace VirtualTerminal.Buffer;

/// <summary>A single grid line: a cell array plus wrap/dirty metadata.</summary>
public sealed class TerminalRow
{
    /// <summary>
    /// The cell array for this row. The array length is an allocation capacity that may exceed
    /// <see cref="Length"/>; only the first <see cref="Length"/> cells belong to the row.
    /// </summary>
    public TerminalCellInfo[] Cells;

    /// <summary>
    /// Whether this row wraps onto the next line.
    /// </summary>
    public bool Wrapped;

    private int _length;
    private TerminalScreenBuffer? _owner;
    private bool _dirty = true;

    /// <summary>
    /// Whether this row has changed and needs to be redrawn. Marking a clean row dirty notifies the
    /// owning <see cref="TerminalScreenBuffer"/>, so a renderer can react to changes instead of
    /// polling for them.
    /// </summary>
    public bool Dirty
    {
        get => _dirty;
        set
        {
            if (value && !_dirty)
                _owner?.OnRowDirtied();

            _dirty = value;
        }
    }

    /// <summary>
    /// Initializes a new row with the specified number of blank columns.
    /// </summary>
    /// <param name="columns">The number of columns in the row.</param>
    public TerminalRow(int columns)
    {
        _length = Math.Max(0, columns);
        Cells = new TerminalCellInfo[CapacityFor(_length)];
        Clear();
    }

    /// <summary>
    /// Gets the number of columns in this row.
    /// </summary>
    public int Length => _length;

    internal void AttachTo(TerminalScreenBuffer owner) => _owner = owner;

    /// <summary>
    /// Blanks every cell and clears the wrap flag.
    /// </summary>
    public void Clear()
    {
        Cells.AsSpan(0, _length).Fill(TerminalCellInfo.Blank);
        Wrapped = false;
        Dirty = true;
    }

    /// <summary>
    /// Blanks <paramref name="count"/> cells starting at <paramref name="start"/>.
    /// </summary>
    public void ClearRange(int start, int count)
    {
        int end = Math.Min(start + count, _length);
        int actual = end - start;
        if (actual <= 0)
            return;

        Cells.AsSpan(start, actual).Fill(TerminalCellInfo.Blank);
        Dirty = true;
    }

    /// <summary>
    /// Returns the row cells as a span.
    /// </summary>
    /// <returns>A span over the row's cells.</returns>
    public Span<TerminalCellInfo> AsSpan() => Cells.AsSpan(0, _length);

    /// <summary>
    /// Gets a reference to the cell at the specified column.
    /// </summary>
    public ref TerminalCellInfo this[int x] => ref Cells[x];

    /// <summary>
    /// Changes the row width. The backing array only ever grows, so a grid resize stops
    /// reallocating once a row is as wide as the widest it has been. Newly exposed cells are
    /// blanked, so the row reads exactly like a freshly sized one.
    /// </summary>
    public void Resize(int newColumns)
    {
        newColumns = Math.Max(0, newColumns);
        if (newColumns == _length)
            return;

        if (newColumns > _length)
        {
            if (newColumns > Cells.Length)
                Array.Resize(ref Cells, CapacityFor(newColumns));

            Cells.AsSpan(_length, newColumns - _length).Fill(TerminalCellInfo.Blank);
        }

        _length = newColumns;
        Dirty = true;
    }

    private static int CapacityFor(int columns)
    {
        if (columns <= 0)
            return 0;

        return Math.Max(columns + (columns >> 2), 32);
    }
}
