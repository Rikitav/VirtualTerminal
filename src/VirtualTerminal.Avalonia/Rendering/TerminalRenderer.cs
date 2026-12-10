using Avalonia;
using Avalonia.Media;
using System.Diagnostics;
using System.Text;
using VirtualTerminal.Model;
using VirtualTerminal.Options;
using AvaloniaColor = Avalonia.Media.Color;
using Color = VirtualTerminal.Model.TerminalColor;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Paints terminal rows using <see cref="GlyphRun"/> and procedural box-drawing:
/// coalesces same-style cells into runs, resolves default/inverse/conceal colors,
/// draws backgrounds, rich underlines (single/double/curly/dotted/dashed),
/// strikethrough, overline, framed, encircled, and procedural box/block vectors.
/// Positioning is column-based (monospace advance assumption).
/// </summary>
public sealed class TerminalRenderer : IDisposable
{
    private readonly GlyphCache _glyphs = new();
    private readonly Dictionary<uint, IBrush> _brushes = [];
    private readonly Dictionary<PenKey, Pen> _pens = [];
    private readonly Dictionary<AlphaBrushKey, IBrush> _alphaBrushes = [];
    private readonly StringBuilder _chars = new();
    private readonly List<ushort> _glyphList = [];
    private TerminalOptions _options = new();
    private double _emSize = 14;
    private double _lightLineThickness = 1;
    private double _heavyLineThickness = 2;

    /// <summary>
    /// Gets a value indicating whether the renderer has been configured with a valid font.
    /// </summary>
    public bool IsValid => _glyphs.IsValid;

    /// <summary>
    /// Gets the size of one terminal cell in device-independent pixels.
    /// </summary>
    public Size CellSize => new Size(_glyphs.CellWidth, _glyphs.CellHeight);

    /// <summary>
    /// Gets the baseline offset within a cell.
    /// </summary>
    public double Baseline => _glyphs.Ascent;

    /// <summary>
    /// Gets the width of one terminal cell.
    /// </summary>
    public double CellWidth => _glyphs.CellWidth;

    /// <summary>
    /// Gets the height of one terminal cell.
    /// </summary>
    public double CellHeight => _glyphs.CellHeight;

    /// <summary>
    /// Configures the renderer with the specified font family, size, and terminal options.
    /// </summary>
    public void Configure(string family, double emSize, TerminalOptions options)
    {
        _options = options;
        _emSize = emSize;

        _glyphs.Configure(family, emSize, options.LineHeight, options.FontFallback);
        _brushes.Clear();
        _pens.Clear();
        _alphaBrushes.Clear();

        // Box-drawing arm weights only depend on the cell width, so they are resolved once.
        _lightLineThickness = Math.Max(1.0, Math.Round(_glyphs.CellWidth / 10.0));
        _heavyLineThickness = Math.Max(2.0, _lightLineThickness * 2.0);
    }

    /// <summary>
    /// Releases the renderer resources.
    /// </summary>
    public void Dispose()
        => _glyphs.Dispose();

    /// <summary>
    /// Renders a single row into <paramref name="drawingContext"/> (local origin = row top-left).
    /// </summary>
    public void RenderRow(DrawingContext drawingContext, Span<TerminalCellInfo> row, TerminalSelection? selection, int rowIndex)
        => RenderRow(drawingContext, row, selection, rowIndex, 0);

    /// <summary>
    /// Renders a single row into <paramref name="drawingContext"/> shifted down by
    /// <paramref name="yOffset"/> device-independent pixels. Painting a whole grid through this
    /// overload avoids pushing and popping a transform for every row.
    /// </summary>
    public void RenderRow(DrawingContext drawingContext, Span<TerminalCellInfo> row, TerminalSelection? selection, int rowIndex, double yOffset)
    {
        // A row of default-styled spaces paints nothing: no background rect is emitted for a
        // default background, and glyph runs made of spaces are invisible. Rows past the end of
        // the program's output are almost always in this state, so skipping them avoids building
        // a glyph run per empty row.
        if (selection is null && IsBlankRow(row))
            return;

        double cellW = _glyphs.CellWidth;
        double cellH = _glyphs.CellHeight;
        double baselineY = yOffset + _glyphs.Ascent;
        int len = row.Length;

        int col = 0;
        while (col < len)
        {
            CellRenderStyle style = row[col].Style;
            bool selected = selection?.Contains(rowIndex, col) ?? false;
            int runStart = col;

            // Coalesce by both style and selection state so selected cells get the
            // highlight colors without bleeding into unselected neighbors.
            while (col < len && row[col].Style == style
                && ((selection?.Contains(rowIndex, col) ?? false) == selected))
                col++;

            int runEnd = col;
            double x = runStart * cellW;
            double width = (runEnd - runStart) * cellW;

            (Color fg, Color bg) = ResolveColors(style, selected);
            if (!style.BackgroundIsDefault || style.Inverse || selected)
                drawingContext.DrawRectangle(Brush(bg), null, new Rect(x, yOffset, width, cellH));

            if (style.Continuation)
                continue;

            // Trailing blanks carry the default style and background, so they contribute no
            // background rect and no visible glyphs; emitting their glyph run is pure overhead.
            if (style == CellRenderStyle.Default && !selected && IsSpaceRun(row, runStart, runEnd))
                continue;

            DrawGlyphRun(drawingContext, row, runStart, runEnd, x, baselineY, yOffset, cellH, Brush(fg), style);
        }
    }

    private static bool IsBlankRow(Span<TerminalCellInfo> row)
    {
        for (int i = 0; i < row.Length; i++)
        {
            if (row[i].Character.Value != ' ' || row[i].Style != CellRenderStyle.Default)
                return false;
        }

        return true;
    }

    private static bool IsSpaceRun(Span<TerminalCellInfo> row, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (row[i].Character.Value != ' ')
                return false;
        }

        return true;
    }

    private void DrawGlyphRun(DrawingContext drawingContext, Span<TerminalCellInfo> row, int start, int end,
        double x, double baselineY, double yOffset, double cellH, IBrush fgBrush, CellRenderStyle style)
    {
        double cellW = _glyphs.CellWidth;

        GlyphTypeface? current = null;
        _chars.Clear();
        _glyphList.Clear();

        double segX = x;
        int segCellCount = 0;
        Span<char> text = stackalloc char[2];

        void Flush()
        {
            if (current is null || _glyphList.Count == 0)
            {
                _chars.Clear();
                _glyphList.Clear();
                return;
            }

            string text = _chars.ToString();
            double segWidth = segCellCount * cellW;

            // GlyphRun copies the glyph indices into its own glyph infos during construction, so
            // the reusable list can be handed over directly instead of being copied to an array.
            GlyphRun run = new(current, _emSize, text.AsMemory(), _glyphList, new Point(segX, baselineY), 0);
            drawingContext.DrawGlyphRun(fgBrush, run);
            DrawDecorations(drawingContext, style, segX, segWidth, baselineY, yOffset, cellH);

            segX += segWidth;
            _chars.Clear();
            _glyphList.Clear();
            segCellCount = 0;
        }

        for (int i = start; i < end; i++)
        {
            ref readonly TerminalCellInfo cell = ref row[i];
            if (cell.Style.Continuation)
                continue;

            Rune rune = cell.Character;
            double cellPosX = x + (i - start) * cellW;

            // Procedural synthesis for box-drawing and block elements: zero font gaps
            if (BoxDrawing.IsProcedural(rune))
            {
                Flush();
                DrawProceduralGlyph(drawingContext, rune, cellPosX, cellW, yOffset, cellH, fgBrush);
                DrawDecorations(drawingContext, cell.Style, cellPosX, cellW, baselineY, yOffset, cellH);
                segX = cellPosX + cellW;
                continue;
            }

            (GlyphTypeface tf, ushort glyph) = _glyphs.GetGlyph(rune);

            if (current is not null && !ReferenceEquals(tf, current))
                Flush();

            current = tf;
            bool encoded = rune.TryEncodeToUtf16(text, out int charsWritten);
            Debug.Assert(encoded && charsWritten > 0);

            for (int c = 0; c < charsWritten; c++)
                _chars.Append(text[c]);

            _glyphList.Add(glyph);
            segCellCount++;
        }

        Flush();
    }

    private void DrawProceduralGlyph(DrawingContext dc, Rune rune, double x, double cellW, double yOffset, double cellH, IBrush fgBrush)
    {
        if (BoxDrawing.TryGetBlockRects(rune, out BlockRect[] rects))
        {
            foreach (BlockRect r in rects)
            {
                IBrush b = r.Alpha < 0.99 ? BrushWithAlpha(fgBrush, r.Alpha) : fgBrush;
                dc.DrawRectangle(b, null, new Rect(x + r.X * cellW, yOffset + r.Y * cellH, r.Width * cellW, r.Height * cellH));
            }
            return;
        }

        if (BoxDrawing.TryGetBoxArms(rune, out BoxArms arms))
        {
            double cx = x + Math.Floor(cellW / 2.0);
            double cy = yOffset + Math.Floor(cellH / 2.0);

            Pen lightPen = GetPen(fgBrush, _lightLineThickness);
            Pen heavyPen = GetPen(fgBrush, _heavyLineThickness);

            // Left arm
            if (arms.Left != BoxLineStyle.None)
                dc.DrawLine(arms.Left == BoxLineStyle.Heavy ? heavyPen : lightPen, new Point(x, cy), new Point(cx, cy));

            // Right arm
            if (arms.Right != BoxLineStyle.None)
                dc.DrawLine(arms.Right == BoxLineStyle.Heavy ? heavyPen : lightPen, new Point(cx, cy), new Point(x + cellW, cy));

            // Top arm
            if (arms.Top != BoxLineStyle.None)
                dc.DrawLine(arms.Top == BoxLineStyle.Heavy ? heavyPen : lightPen, new Point(cx, yOffset), new Point(cx, cy));

            // Bottom arm
            if (arms.Bottom != BoxLineStyle.None)
                dc.DrawLine(arms.Bottom == BoxLineStyle.Heavy ? heavyPen : lightPen, new Point(cx, cy), new Point(cx, yOffset + cellH));

            // Diagonals
            if (arms.DiagonalSlash)
                dc.DrawLine(lightPen, new Point(x, yOffset + cellH), new Point(x + cellW, yOffset));

            if (arms.DiagonalBackslash)
                dc.DrawLine(lightPen, new Point(x, yOffset), new Point(x + cellW, yOffset + cellH));
        }
    }

    private IBrush BrushWithAlpha(IBrush brush, double alpha)
    {
        if (brush is ISolidColorBrush scb)
        {
            AvaloniaColor c = scb.Color;
            byte a = (byte)Math.Clamp((int)(c.A * alpha), 0, 255);
            AlphaBrushKey key = new(c.ToUInt32(), a);
            if (!_alphaBrushes.TryGetValue(key, out IBrush? cached))
            {
                cached = new SolidColorBrush(new AvaloniaColor(a, c.R, c.G, c.B));
                _alphaBrushes[key] = cached;
            }

            return cached;
        }

        return brush;
    }

    private Pen GetPen(IBrush brush, double thickness, int dash = 0, int cap = 0)
    {
        PenKey key = new(brush, thickness, dash, cap);
        if (_pens.TryGetValue(key, out Pen? pen))
            return pen;

        IDashStyle? dashStyle = dash switch
        {
            1 => DashStyle.Dot,
            2 => DashStyle.Dash,
            _ => null,
        };

        pen = new Pen(brush, thickness, dashStyle, cap == 1 ? PenLineCap.Round : PenLineCap.Flat);
        _pens[key] = pen;
        return pen;
    }

    private void DrawDecorations(DrawingContext drawingContext, CellRenderStyle style, double x, double width, double baselineY, double yOffset, double cellH)
    {
        if (style.UnderlineStyle == Enums.Underline.None && !style.DoublyUnderlined
            && !style.Strikethrough && !style.Overline && !style.Framed && !style.Encircled)
            return;

        Color fg = style.ForegroundIsDefault ? _options.DefaultForeground : style.Foreground;
        Color decoColor = style.UnderlineColorIsDefault ? fg : style.UnderlineColor;
        IBrush decoBrush = Brush(decoColor);
        double thickness = Math.Max(1, _glyphs.UnderlineThickness);

        if (style.UnderlineStyle != Enums.Underline.None || style.DoublyUnderlined)
        {
            double y = baselineY + _glyphs.UnderlinePosition;

            if (style.UnderlineStyle == Enums.Underline.Double || style.DoublyUnderlined)
            {
                Pen penDbl = GetPen(decoBrush, thickness);
                drawingContext.DrawLine(penDbl, new Point(x, y), new Point(x + width, y));
                drawingContext.DrawLine(penDbl, new Point(x, y - thickness - 1), new Point(x + width, y - thickness - 1));
            }
            else switch (style.UnderlineStyle)
                {

                    case Enums.Underline.Curly:
                        PathGeometry wave = new();
                        PathFigure fig = new() { StartPoint = new Point(x, y), IsClosed = false };
                        double waveLen = Math.Max(4, _glyphs.CellWidth / 2);
                        double amplitude = Math.Max(1.5, thickness * 1.2);
                        for (double wx = x; wx < x + width; wx += waveLen)
                        {
                            double segW = Math.Min(waveLen, x + width - wx);
                            Point p1 = new(wx + segW * 0.25, y - amplitude);
                            Point p2 = new(wx + segW * 0.75, y + amplitude);
                            Point p3 = new(wx + segW, y);
                            fig.Segments?.Add(new BezierSegment { Point1 = p1, Point2 = p2, Point3 = p3 });
                        }
                        wave.Figures?.Add(fig);
                        drawingContext.DrawGeometry(null, GetPen(decoBrush, thickness), wave);
                        break;

                    case Enums.Underline.Dotted:
                        drawingContext.DrawLine(GetPen(decoBrush, thickness, dash: 1, cap: 1), new Point(x, y), new Point(x + width, y));
                        break;

                    case Enums.Underline.Dashed:
                        drawingContext.DrawLine(GetPen(decoBrush, thickness, dash: 2), new Point(x, y), new Point(x + width, y));
                        break;

                    default: // Single
                        drawingContext.DrawLine(GetPen(decoBrush, thickness), new Point(x, y), new Point(x + width, y));
                        break;
                }
        }

        if (style.Strikethrough)
        {
            double y = baselineY + _glyphs.StrikethroughPosition;
            drawingContext.DrawLine(GetPen(decoBrush, thickness), new Point(x, y), new Point(x + width, y));
        }

        if (style.Overline)
        {
            drawingContext.DrawLine(GetPen(decoBrush, thickness), new Point(x, yOffset), new Point(x + width, yOffset));
        }

        if (style.Framed)
        {
            drawingContext.DrawRectangle(null, GetPen(decoBrush, 1.0), new Rect(x, yOffset, width, cellH));
        }

        if (style.Encircled)
        {
            drawingContext.DrawRectangle(null, GetPen(decoBrush, 1.0), new RoundedRect(new Rect(x, yOffset, width, cellH), 3.0, 3.0));
        }
    }

    private ResolvedColors ResolveColors(CellRenderStyle style, bool selected)
    {
        Color fg = style.ForegroundIsDefault ? _options.DefaultForeground : style.Foreground;
        Color bg = style.BackgroundIsDefault ? _options.DefaultBackground : style.Background;

        if (style.Inverse)
            (fg, bg) = (bg, fg);

        if (style.Conceal)
            fg = bg;

        if (selected && style.ForegroundIsDefault && style.BackgroundIsDefault && !style.Inverse)
            (fg, bg) = (_options.DefaultBackground, _options.DefaultForeground);

        return new ResolvedColors(fg, bg);
    }

    private IBrush Brush(Color color)
    {
        AvaloniaColor aColor = new AvaloniaColor(color.A, color.R, color.G, color.B);
        if (!_brushes.TryGetValue(aColor.ToUInt32(), out IBrush? brush))
        {
            brush = new SolidColorBrush(aColor);
            _brushes[aColor.ToUInt32()] = brush;
        }

        return brush;
    }

    private readonly record struct PenKey(IBrush Brush, double Thickness, int Dash, int Cap);

    private readonly record struct AlphaBrushKey(uint Color, byte Alpha);

    private readonly record struct ResolvedColors(Color Foreground, Color Background);
}
