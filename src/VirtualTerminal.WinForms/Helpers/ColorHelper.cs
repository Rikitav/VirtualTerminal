using VirtualTerminal.Model;
using DrawingColor = System.Drawing.Color;

namespace VirtualTerminal.Helpers;

/// <summary>
/// Conversion helpers between GDI+ <see cref="DrawingColor"/> and the core <see cref="TerminalColor"/>.
/// </summary>
public static class ColorHelper
{
    /// <summary>
    /// Converts a core <see cref="TerminalColor"/> to a GDI+ <see cref="DrawingColor"/>.
    /// </summary>
    /// <param name="color">The terminal color.</param>
    /// <returns>The equivalent GDI+ color.</returns>
    public static DrawingColor ToDrawingColor(this TerminalColor color)
        => DrawingColor.FromArgb(color.A, color.R, color.G, color.B);

    /// <summary>
    /// Converts a GDI+ <see cref="DrawingColor"/> to a core <see cref="TerminalColor"/>.
    /// </summary>
    /// <param name="color">The GDI+ color.</param>
    /// <returns>The equivalent terminal color.</returns>
    public static TerminalColor ToTerminalColor(this DrawingColor color)
        => TerminalColor.FromArgb(color.A, color.R, color.G, color.B);
}