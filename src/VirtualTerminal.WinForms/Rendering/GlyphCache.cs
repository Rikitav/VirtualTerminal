using System.Drawing;
using System.Drawing.Text;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Resolves the terminal font for GDI+ rendering and exposes the cell metrics the grid layout
/// needs. A single family is used for the whole grid: GDI+ links missing glyphs to a fallback
/// font itself, so no explicit fallback chain is walked here.
/// </summary>
public sealed class GlyphCache : IDisposable
{
    private readonly Bitmap _measureBitmap = new(1, 1);
    private readonly Graphics _measureGraphics;
    private readonly StringFormat _measureFormat;

    private Font? _font;
    private double _cellWidth;
    private double _cellHeight;
    private double _ascent;
    private double _underlinePosition;
    private double _underlineThickness;
    private double _strikethroughPosition;
    private double _strikethroughThickness;

    /// <summary>
    /// Initializes a new instance of the <see cref="GlyphCache"/> class.
    /// </summary>
    public GlyphCache()
    {
        _measureGraphics = Graphics.FromImage(_measureBitmap);
        _measureFormat = (StringFormat)StringFormat.GenericTypographic.Clone();
        _measureFormat.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip | StringFormatFlags.MeasureTrailingSpaces;
        _measureFormat.Trimming = StringTrimming.None;
    }

    /// <summary>
    /// Gets a value indicating whether the cache has been configured with a usable font.
    /// </summary>
    public bool IsValid => _font is not null;

    /// <summary>
    /// Gets the configured terminal font.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the cache has not been configured.</exception>
    public Font Font => _font ?? throw new InvalidOperationException("GlyphCache not configured.");

    /// <summary>
    /// Gets the width of a single terminal cell in pixels.
    /// </summary>
    public double CellWidth => _cellWidth;

    /// <summary>
    /// Gets the height of a single terminal cell in pixels.
    /// </summary>
    public double CellHeight => _cellHeight;

    /// <summary>
    /// Gets the font ascent above the baseline in pixels.
    /// </summary>
    public double Ascent => _ascent;

    /// <summary>
    /// Gets the underline offset below the baseline in pixels.
    /// </summary>
    public double UnderlinePosition => _underlinePosition;

    /// <summary>
    /// Gets the underline thickness in pixels.
    /// </summary>
    public double UnderlineThickness => _underlineThickness;

    /// <summary>
    /// Gets the strikethrough offset above the baseline in pixels.
    /// </summary>
    public double StrikethroughPosition => _strikethroughPosition;

    /// <summary>
    /// Rebuilds the font and metrics for the given family, size and line-height multiplier.
    /// </summary>
    /// <param name="family">Preferred font family; a comma-separated list picks the first installed entry.</param>
    /// <param name="emSize">Em size in pixels.</param>
    /// <param name="lineHeight">Line height multiplier applied to the measured line spacing.</param>
    public void Configure(string family, double emSize, double lineHeight)
    {
        double em = Math.Max(1, emSize);

        _font?.Dispose();
        _font = new Font(ResolveFamilyName(family), (float)em, FontStyle.Regular, GraphicsUnit.Pixel);

        FontFamily fontFamily = _font.FontFamily;
        int designEmHeight = Math.Max(1, fontFamily.GetEmHeight(_font.Style));

        const int probeLength = 20;
        string probe = new('M', probeLength);
        _cellWidth = _measureGraphics.MeasureString(probe, _font, PointF.Empty, _measureFormat).Width / probeLength;

        double ascent = fontFamily.GetCellAscent(_font.Style) * em / designEmHeight;
        double descent = fontFamily.GetCellDescent(_font.Style) * em / designEmHeight;
        double lineSpacing = _measureGraphics.MeasureString("Mg", _font, PointF.Empty, _measureFormat).Height;

        _ascent = ascent;
        _cellHeight = Math.Ceiling(Math.Max(ascent + descent, lineSpacing * Math.Max(0.5, lineHeight)));

        _underlinePosition = Math.Max(1, ascent * 0.08);
        _underlineThickness = Math.Max(1, em * 0.06);
        _strikethroughPosition = ascent * 0.36;
        _strikethroughThickness = Math.Max(1, em * 0.06);
    }

    private static string ResolveFamilyName(string family)
    {
        if (!string.IsNullOrWhiteSpace(family))
        {
            foreach (string candidate in family.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    using FontFamily probe = new(candidate);
                    return probe.Name;
                }
                catch (ArgumentException)
                {
                }
            }
        }

        return FontFamily.GenericMonospace.Name;
    }

    /// <summary>
    /// Releases the font and the measurement surface.
    /// </summary>
    public void Dispose()
    {
        _font?.Dispose();
        _measureFormat.Dispose();
        _measureGraphics.Dispose();
        _measureBitmap.Dispose();
    }
}