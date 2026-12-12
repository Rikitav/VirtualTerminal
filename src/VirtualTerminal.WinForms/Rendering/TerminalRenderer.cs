using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using VirtualTerminal.Enums;
using VirtualTerminal.Helpers;
using VirtualTerminal.Model;
using VirtualTerminal.Options;
using DrawingColor = System.Drawing.Color;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Paints terminal rows with GDI+: coalesces same-style cells into runs, resolves default, inverse
/// and concealed colors, draws backgrounds, rich underlines (single, double, curly, dotted and
/// dashed), strikethrough, overline, framed, encircled, and procedural box/block vectors.
/// Positioning is column-based (monospace advance assumption).
/// </summary>
public sealed class TerminalRenderer : IDisposable
{
    private readonly GlyphCache _glyphs = new();
    private readonly Dictionary<uint, SolidBrush> _brushes = [];
    private readonly Dictionary<PenKey, Pen> _pens = [];
    private readonly Dictionary<AlphaBrushKey, SolidBrush> _alphaBrushes = [];
    private readonly StringBuilder _run = new();
    private readonly StringFormat _format;
    private TerminalOptions _options = new();
    private double _lightLineThickness = 1;
    private double _heavyLineThickness = 2;

    /// <summary>
    /// Initializes a new instance of the <see cref="TerminalRenderer"/> class.
    /// </summary>
    public TerminalRenderer()
    {
        _format = (StringFormat)StringFormat.GenericTypographic.Clone();
        _format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip | StringFormatFlags.MeasureTrailingSpaces;
        _format.Trimming = StringTrimming.None;
    }

    /// <summary>
    /// Gets a value indicating whether the renderer has been configured with a valid font.
    /// </summary>
    public bool IsValid => _glyphs.IsValid;

    /// <summary>
    /// Gets the size of one terminal cell in pixels.
    /// </summary>
    public SizeF CellSize => new((float)_glyphs.CellWidth, (float)_glyphs.CellHeight);

    /// <summary>
    /// Gets the baseline offset within a cell.
    /// </summary>
    public double Baseline => _glyphs.Ascent;

    /// <summary>
    /// Gets the width of one terminal cell.
    /// </summary>
    public float CellWidth => (float)_glyphs.CellWidth;

    /// <summary>
    /// Gets the height of one terminal cell.
    /// </summary>
    public float CellHeight => (float)_glyphs.CellHeight;

    /// <summary>
    /// Configures the renderer with the specified font family, size, and terminal options.
    /// </summary>
    /// <param name="family">Preferred font family.</param>
    /// <param name="emSize">Em size in pixels.</param>
    /// <param name="options">Terminal options carrying the line height and default colors.</param>
    public void Configure(string family, double emSize, TerminalOptions options)
    {
        _options = options;

        _glyphs.Configure(family, emSize, options.LineHeight);

        foreach (SolidBrush brush in _brushes.Values)
            brush.Dispose();
        foreach (Pen pen in _pens.Values)
            pen.Dispose();
        foreach (SolidBrush brush in _alphaBrushes.Values)
            brush.Dispose();

        _brushes.Clear();
        _pens.Clear();
        _alphaBrushes.Clear();

        _lightLineThickness = Math.Max(1.0, Math.Round(_glyphs.CellWidth / 10.0));
        _heavyLineThickness = Math.Max(2.0, _lightLineThickness * 2.0);
    }

    /// <summary>
    /// Releases the renderer resources.
    /// </summary>
    public void Dispose()
    {
        foreach (SolidBrush brush in _brushes.Values)
            brush.Dispose();
        foreach (Pen pen in _pens.Values)
            pen.Dispose();
        foreach (SolidBrush brush in _alphaBrushes.Values)
            brush.Dispose();

        _brushes.Clear();
        _pens.Clear();
        _alphaBrushes.Clear();
        _format.Dispose();
        _glyphs.Dispose();
    }

    /// <summary>
    /// Renders a single row at <paramref name="origin"/>, which is the top-left of the row in
    /// graphics coordinates.
    /// </summary>
    /// <param name="graphics">The graphics to paint into.</param>
    /// <param name="row">The row's cells.</param>
    /// <param name="selection">The active selection, or <c>null</c>.</param>
    /// <param name="rowIndex">The row index used for selection lookups.</param>
    /// <param name="origin">The top-left corner of the row.</param>
    public void RenderRow(Graphics graphics, ReadOnlySpan<TerminalCellInfo> row, TerminalSelection? selection, int rowIndex, PointF origin)
    {
        if (selection is null && IsBlankRow(row))
            return;

        float cellW = CellWidth;
        float cellH = CellHeight;
        float baselineY = origin.Y + (float)_glyphs.Ascent;
        int len = row.Length;

        int col = 0;
        while (col < len)
        {
            CellRenderStyle style = row[col].Style;
            bool selected = selection?.Contains(rowIndex, col) ?? false;
            int runStart = col;

            while (col < len && row[col].Style == style
                && ((selection?.Contains(rowIndex, col) ?? false) == selected))
                col++;

            int runEnd = col;
            float x = origin.X + runStart * cellW;
            float width = (runEnd - runStart) * cellW;

            ResolvedColors colors = ResolveColors(style, selected);
            if (!style.BackgroundIsDefault || style.Inverse || selected)
                graphics.FillRectangle(Brush(colors.Background), x, origin.Y, width, cellH);

            if (style.Continuation)
                continue;

            if (style == CellRenderStyle.Default && !selected && IsSpaceRun(row, runStart, runEnd))
                continue;

            DrawTextRun(graphics, row, runStart, runEnd, x, origin.Y, baselineY, cellH, Brush(colors.Foreground), style);
        }
    }

    private static bool IsBlankRow(ReadOnlySpan<TerminalCellInfo> row)
    {
        for (int i = 0; i < row.Length; i++)
        {
            if (row[i].Character.Value != ' ' || row[i].Style != CellRenderStyle.Default)
                return false;
        }

        return true;
    }

    private static bool IsSpaceRun(ReadOnlySpan<TerminalCellInfo> row, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (row[i].Character.Value != ' ')
                return false;
        }

        return true;
    }

    private void DrawTextRun(Graphics graphics, ReadOnlySpan<TerminalCellInfo> row, int start, int end,
        float x, float y, float baselineY, float cellH, SolidBrush brush, CellRenderStyle style)
    {
        float cellW = CellWidth;
        int segmentStart = start;
        _run.Clear();
        Span<char> text = stackalloc char[2];

        void Flush(int segmentEnd)
        {
            if (_run.Length == 0)
            {
                segmentStart = segmentEnd;
                return;
            }

            float segmentX = x + (segmentStart - start) * cellW;
            float segmentWidth = (segmentEnd - segmentStart) * cellW;

            graphics.DrawString(_run.ToString(), _glyphs.Font, brush, new PointF(segmentX, y), _format);
            DrawDecorations(graphics, style, segmentX, y, segmentWidth, baselineY, cellH);

            _run.Clear();
            segmentStart = segmentEnd;
        }

        for (int i = start; i < end; i++)
        {
            ref readonly TerminalCellInfo cell = ref row[i];
            if (cell.Style.Continuation)
                continue;

            Rune rune = cell.Character;
            if (BoxDrawing.IsProcedural(rune))
            {
                Flush(i);
                float cellX = x + (i - start) * cellW;
                DrawProceduralGlyph(graphics, rune, cellX, y, cellW, cellH, brush);
                DrawDecorations(graphics, cell.Style, cellX, y, cellW, baselineY, cellH);
                segmentStart = i + 1;
                continue;
            }

            bool encoded = rune.TryEncodeToUtf16(text, out int charsWritten);
            for (int c = 0; c < charsWritten; c++)
                _run.Append(text[c]);
        }

        Flush(end);
    }

    private void DrawProceduralGlyph(Graphics graphics, Rune rune, float x, float y, float cellW, float cellH, SolidBrush brush)
    {
        if (BoxDrawing.TryGetBlockRects(rune, out BlockRect[] rects))
        {
            foreach (BlockRect r in rects)
            {
                Brush b = r.Alpha < 0.99 ? AlphaBrush(brush, r.Alpha) : brush;
                graphics.FillRectangle(b, x + (float)(r.X * cellW), y + (float)(r.Y * cellH), (float)(r.Width * cellW), (float)(r.Height * cellH));
            }

            return;
        }

        if (BoxDrawing.TryGetBoxArms(rune, out BoxArms arms))
        {
            float cx = x + MathF.Floor(cellW / 2);
            float cy = y + MathF.Floor(cellH / 2);
            DrawingColor color = brush.Color;

            Pen light = GetPen(color, (float)_lightLineThickness);
            Pen heavy = GetPen(color, (float)_heavyLineThickness);

            if (arms.Left != BoxLineStyle.None)
                graphics.DrawLine(arms.Left == BoxLineStyle.Heavy ? heavy : light, x, cy, cx, cy);

            if (arms.Right != BoxLineStyle.None)
                graphics.DrawLine(arms.Right == BoxLineStyle.Heavy ? heavy : light, cx, cy, x + cellW, cy);

            if (arms.Top != BoxLineStyle.None)
                graphics.DrawLine(arms.Top == BoxLineStyle.Heavy ? heavy : light, cx, y, cx, cy);

            if (arms.Bottom != BoxLineStyle.None)
                graphics.DrawLine(arms.Bottom == BoxLineStyle.Heavy ? heavy : light, cx, cy, cx, y + cellH);

            if (arms.DiagonalSlash)
                graphics.DrawLine(light, x, y + cellH, x + cellW, y);

            if (arms.DiagonalBackslash)
                graphics.DrawLine(light, x, y, x + cellW, y + cellH);
        }
    }

    private void DrawDecorations(Graphics graphics, CellRenderStyle style, float x, float y, float width, float baselineY, float cellH)
    {
        if (style.UnderlineStyle == Underline.None && !style.DoublyUnderlined
            && !style.Strikethrough && !style.Overline && !style.Framed && !style.Encircled)
            return;

        TerminalColor fg = style.ForegroundIsDefault ? _options.DefaultForeground : style.Foreground;
        TerminalColor decoColor = style.UnderlineColorIsDefault ? fg : style.UnderlineColor;
        float thickness = (float)Math.Max(1, _glyphs.UnderlineThickness);
        DrawingColor color = decoColor.ToDrawingColor();

        if (style.UnderlineStyle != Underline.None || style.DoublyUnderlined)
        {
            float underlineY = baselineY + (float)_glyphs.UnderlinePosition;

            if (style.UnderlineStyle == Underline.Double || style.DoublyUnderlined)
            {
                Pen doublePen = GetPen(color, thickness);
                graphics.DrawLine(doublePen, x, underlineY, x + width, underlineY);
                graphics.DrawLine(doublePen, x, underlineY - thickness - 1, x + width, underlineY - thickness - 1);
            }
            else switch (style.UnderlineStyle)
                {
                    case Underline.Curly:
                        DrawCurlyUnderline(graphics, color, thickness, x, underlineY, width);
                        break;

                    case Underline.Dotted:
                        graphics.DrawLine(GetPen(color, thickness, dash: 1), x, underlineY, x + width, underlineY);
                        break;

                    case Underline.Dashed:
                        graphics.DrawLine(GetPen(color, thickness, dash: 2), x, underlineY, x + width, underlineY);
                        break;

                    default:
                        graphics.DrawLine(GetPen(color, thickness), x, underlineY, x + width, underlineY);
                        break;
                }
        }

        if (style.Strikethrough)
        {
            float strikeY = baselineY - (float)_glyphs.StrikethroughPosition;
            graphics.DrawLine(GetPen(color, thickness), x, strikeY, x + width, strikeY);
        }

        if (style.Overline)
            graphics.DrawLine(GetPen(color, thickness), x, y, x + width, y);

        if (style.Framed)
            graphics.DrawRectangle(GetPen(color, 1), x, y, width, cellH);

        if (style.Encircled)
        {
            using GraphicsPath path = RoundedRectangle(new RectangleF(x, y, width, cellH), Math.Min(3f, cellH / 3f));
            graphics.DrawPath(GetPen(color, 1), path);
        }
    }

    private void DrawCurlyUnderline(Graphics graphics, DrawingColor color, float thickness, float x, float y, float width)
    {
        float step = Math.Max(4, (float)_glyphs.CellWidth / 2);
        float amplitude = Math.Max(1.5f, thickness * 1.2f);
        using GraphicsPath path = new();

        PointF previous = new(x, y);
        bool started = false;
        for (float wx = x; wx < x + width; wx += step)
        {
            float segmentWidth = Math.Min(step, x + width - wx);
            PointF p1 = new(wx + segmentWidth * 0.25f, y - amplitude);
            PointF p2 = new(wx + segmentWidth * 0.75f, y + amplitude);
            PointF p3 = new(wx + segmentWidth, y);

            path.AddBezier(previous, p1, p2, p3);
            previous = p3;
            started = true;
        }

        if (started)
            graphics.DrawPath(GetPen(color, thickness), path);
    }

    private static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        float diameter = radius * 2;
        GraphicsPath path = new();

        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();

        return path;
    }

    private SolidBrush AlphaBrush(SolidBrush brush, double alpha)
    {
        DrawingColor color = brush.Color;
        byte a = (byte)Math.Clamp((int)(color.A * alpha), 0, 255);
        AlphaBrushKey key = new((uint)((color.R << 16) | (color.G << 8) | color.B), a);
        if (!_alphaBrushes.TryGetValue(key, out SolidBrush? cached))
        {
            cached = new SolidBrush(DrawingColor.FromArgb(a, color.R, color.G, color.B));
            _alphaBrushes[key] = cached;
        }

        return cached;
    }

    private Pen GetPen(DrawingColor color, float thickness, int dash = 0)
    {
        PenKey key = new(color, thickness, dash);
        if (_pens.TryGetValue(key, out Pen? pen))
            return pen;

        pen = new Pen(color, thickness);
        if (dash == 1)
            pen.DashStyle = DashStyle.Dot;
        else if (dash == 2)
            pen.DashStyle = DashStyle.Dash;

        _pens[key] = pen;
        return pen;
    }

    private ResolvedColors ResolveColors(CellRenderStyle style, bool selected)
    {
        TerminalColor foreground = style.ForegroundIsDefault ? _options.DefaultForeground : style.Foreground;
        TerminalColor background = style.BackgroundIsDefault ? _options.DefaultBackground : style.Background;

        if (style.Inverse)
            (foreground, background) = (background, foreground);

        if (style.Conceal)
            foreground = background;

        if (selected && style.ForegroundIsDefault && style.BackgroundIsDefault && !style.Inverse)
            (foreground, background) = (_options.DefaultBackground, _options.DefaultForeground);

        return new ResolvedColors(foreground, background);
    }

    private SolidBrush Brush(TerminalColor color)
    {
        uint key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        if (!_brushes.TryGetValue(key, out SolidBrush? brush))
        {
            brush = new SolidBrush(color.ToDrawingColor());
            _brushes[key] = brush;
        }

        return brush;
    }

    private readonly record struct PenKey(DrawingColor Color, float Thickness, int Dash);

    private readonly record struct AlphaBrushKey(uint Color, byte Alpha);

    private readonly record struct ResolvedColors(TerminalColor Foreground, TerminalColor Background);
}