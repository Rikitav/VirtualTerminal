using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using VirtualTerminal.Enums;
using VirtualTerminal.Model;
using VirtualTerminal.Options;
using Color = VirtualTerminal.Model.TerminalColor;
using WindowsColor = System.Windows.Media.Color;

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
    private readonly Dictionary<uint, Brush> _brushes = [];
    private readonly Dictionary<PenKey, Pen> _pens = [];
    private readonly Dictionary<AlphaBrushKey, Brush> _alphaBrushes = [];
    private readonly List<char> _chars = [];
    private readonly List<ushort> _glyphIndices = [];
    private readonly List<double> _advanceWidths = [];
    private readonly List<ushort> _clusterMap = [];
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
    public void RenderRow(DrawingContext drawingContext, Span<TerminalCellInfo> row, TerminalSelection? selection, int rowIndex, float pixelsPerDip)
        => RenderRow(drawingContext, row, selection, rowIndex, pixelsPerDip, 0);

    /// <summary>
    /// Renders a single row into <paramref name="drawingContext"/> shifted down by
    /// <paramref name="yOffset"/> device-independent pixels. Painting a whole grid through this
    /// overload avoids pushing and popping a transform for every row.
    /// </summary>
    public void RenderRow(DrawingContext drawingContext, Span<TerminalCellInfo> row, TerminalSelection? selection, int rowIndex, float pixelsPerDip, double yOffset)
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

            DrawGlyphRun(drawingContext, row, runStart, runEnd, x, baselineY, yOffset, cellH, Brush(fg), style, pixelsPerDip);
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
        double x, double baselineY, double yOffset, double cellH, Brush fgBrush, CellRenderStyle style, float pixelsPerDip)
    {
        double cellW = _glyphs.CellWidth;

        GlyphTypeface? current = null;
        _chars.Clear();
        _glyphIndices.Clear();
        _advanceWidths.Clear();
        _clusterMap.Clear();

        double segX = x;
        int segCellCount = 0;
        Span<char> text = stackalloc char[2];

        void Flush()
        {
            if (current is null || _glyphIndices.Count == 0)
            {
                _chars.Clear();
                _glyphIndices.Clear();
                _advanceWidths.Clear();
                _clusterMap.Clear();
                return;
            }

            double segWidth = segCellCount * cellW;

            // WPF's GlyphRun keeps the collections it is given, so they have to be snapshotted
            // rather than handed the reusable buffers.
            GlyphRun run = new(
                glyphTypeface: current,
                bidiLevel: 0,
                isSideways: false,
                renderingEmSize: _emSize,
                pixelsPerDip: pixelsPerDip,
                glyphIndices: _glyphIndices.ToArray(),
                baselineOrigin: new Point(segX, baselineY),
                advanceWidths: _advanceWidths.ToArray(),
                glyphOffsets: null,
                characters: _chars.ToArray(),
                deviceFontName: null,
                clusterMap: _clusterMap.ToArray(),
                caretStops: null,
                language: XmlLanguage.GetLanguage("en-us"));

            drawingContext.DrawGlyphRun(fgBrush, run);
            DrawDecorations(drawingContext, style, segX, segWidth, baselineY, yOffset, cellH);

            segX += segWidth;
            _chars.Clear();
            _glyphIndices.Clear();
            _advanceWidths.Clear();
            _clusterMap.Clear();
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

            ushort glyphIndex = (ushort)_glyphIndices.Count;

            for (int c = 0; c < charsWritten; c++)
            {
                _chars.Add(text[c]);
                _clusterMap.Add(glyphIndex);
            }

            _glyphIndices.Add(glyph);
            _advanceWidths.Add(cellW);
            segCellCount++;
        }

        Flush();
    }

    private void DrawProceduralGlyph(DrawingContext dc, Rune rune, double x, double cellW, double yOffset, double cellH, Brush fgBrush)
    {
        if (BoxDrawing.TryGetBlockRects(rune, out BlockRect[] rects))
        {
            foreach (BlockRect r in rects)
            {
                Brush b = r.Alpha < 0.99 ? AlphaBrush(fgBrush, r.Alpha) : fgBrush;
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

    private Brush AlphaBrush(Brush brush, double alpha)
    {
        if (brush is not SolidColorBrush scb)
            return brush;

        WindowsColor c = scb.Color;
        byte a = (byte)Math.Clamp((int)(c.A * alpha), 0, 255);
        AlphaBrushKey key = new((uint)((c.R << 16) | (c.G << 8) | c.B), a);
        if (!_alphaBrushes.TryGetValue(key, out Brush? cached))
        {
            SolidColorBrush created = new(WindowsColor.FromArgb(a, c.R, c.G, c.B));
            created.Freeze();
            cached = created;
            _alphaBrushes[key] = cached;
        }

        return cached;
    }

    private Pen GetPen(Brush brush, double thickness, int dash = 0)
    {
        PenKey key = new(brush, thickness, dash);
        if (_pens.TryGetValue(key, out Pen? pen))
            return pen;

        Pen created = new(brush, thickness);
        if (dash == 1)
        {
            created.DashStyle = new DashStyle([1.0, 1.5], 0);
            created.DashCap = PenLineCap.Round;
        }
        else if (dash == 2)
        {
            created.DashStyle = new DashStyle([3.0, 2.0], 0);
        }

        created.Freeze();
        _pens[key] = created;
        return created;
    }

    private void DrawDecorations(DrawingContext drawingContext, CellRenderStyle style, double x, double width, double baselineY, double yOffset, double cellH)
    {
        if (style.UnderlineStyle == Underline.None && !style.DoublyUnderlined
            && !style.Strikethrough && !style.Overline && !style.Framed && !style.Encircled)
            return;

        Color fg = style.ForegroundIsDefault ? _options.DefaultForeground : style.Foreground;
        Color decoColor = style.UnderlineColorIsDefault ? fg : style.UnderlineColor;
        Brush decoBrush = Brush(decoColor);
        double thickness = Math.Max(1, _glyphs.UnderlineThickness);

        if (style.UnderlineStyle != Underline.None || style.DoublyUnderlined)
        {
            double y = baselineY - _glyphs.UnderlinePosition;

            if (style.UnderlineStyle == Underline.Double || style.DoublyUnderlined)
            {
                Pen penDbl = GetPen(decoBrush, thickness);
                drawingContext.DrawLine(penDbl, new Point(x, y), new Point(x + width, y));
                drawingContext.DrawLine(penDbl, new Point(x, y - thickness - 1), new Point(x + width, y - thickness - 1));
            }
            else switch (style.UnderlineStyle)
                {

                    case Underline.Curly:
                        StreamGeometry wave = new();
                        using (StreamGeometryContext sgc = wave.Open())
                        {
                            double waveLen = Math.Max(4, _glyphs.CellWidth / 2);
                            double amplitude = Math.Max(1.5, thickness * 1.2);
                            sgc.BeginFigure(new Point(x, y), isFilled: false, isClosed: false);
                            for (double wx = x; wx < x + width; wx += waveLen)
                            {
                                double segW = Math.Min(waveLen, x + width - wx);
                                Point p1 = new(wx + segW * 0.25, y - amplitude);
                                Point p2 = new(wx + segW * 0.75, y + amplitude);
                                Point p3 = new(wx + segW, y);
                                sgc.BezierTo(p1, p2, p3, isStroked: true, isSmoothJoin: true);
                            }
                        }
                        drawingContext.DrawGeometry(null, GetPen(decoBrush, thickness), wave);
                        break;

                    case Underline.Dotted:
                        drawingContext.DrawLine(GetPen(decoBrush, thickness, dash: 1), new Point(x, y), new Point(x + width, y));
                        break;

                    case Underline.Dashed:
                        drawingContext.DrawLine(GetPen(decoBrush, thickness, dash: 2), new Point(x, y), new Point(x + width, y));
                        break;

                    default: // Single
                        drawingContext.DrawLine(GetPen(decoBrush, thickness), new Point(x, y), new Point(x + width, y));
                        break;
                }
        }

        if (style.Strikethrough)
        {
            double y = baselineY - _glyphs.StrikethroughPosition;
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
            drawingContext.DrawRoundedRectangle(null, GetPen(decoBrush, 1.0), new Rect(x, yOffset, width, cellH), 3.0, 3.0);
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

    private Brush Brush(Color color)
    {
        uint key = (uint)((color.A << 24) | (color.R << 16) | (color.G << 8) | color.B);
        if (!_brushes.TryGetValue(key, out Brush? brush))
        {
            SolidColorBrush created = new(WindowsColor.FromArgb(color.A, color.R, color.G, color.B));
            created.Freeze();
            brush = created;
            _brushes[key] = brush;
        }

        return brush;
    }

    private readonly record struct PenKey(Brush Brush, double Thickness, int Dash);

    private readonly record struct AlphaBrushKey(uint Color, byte Alpha);

    private readonly record struct ResolvedColors(Color Foreground, Color Background);
}