using System.Drawing;
using VirtualTerminal.Enums;
using VirtualTerminal.Rendering;
using DrawingColor = System.Drawing.Color;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace VirtualTerminal.Cursors;

/// <summary>
/// Default cursor visual: renders the active <see cref="TerminalCursorRenderer.Shape"/> (Block,
/// Underline, Bar) that snaps instantly to the target cell and blinks on a private 530 ms timer when
/// blinking is enabled. Replaceable via <see cref="TerminalControl.CursorRenderer"/>.
/// </summary>
public sealed class DefaultTerminalCursorRenderer : TerminalCursorRenderer
{
    private readonly SolidBrush _brush = new(DrawingColor.White);
    private readonly WinFormsTimer _blinkTimer;
    private RectangleF _currentRect;
    private bool _blinkOn = true;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultTerminalCursorRenderer"/> class.
    /// </summary>
    public DefaultTerminalCursorRenderer()
    {
        _blinkTimer = new WinFormsTimer { Interval = 530 };
        _blinkTimer.Tick += OnBlinkTick;
    }

    /// <inheritdoc/>
    public override void Attach(TerminalControl control)
    {
        base.Attach(control);
        _blinkOn = true;
        _blinkTimer.Start();
    }

    /// <inheritdoc/>
    public override void Detach()
    {
        _blinkTimer.Stop();
        base.Detach();
    }

    /// <inheritdoc/>
    public override void MoveTo(RectangleF cellRect) => _currentRect = cellRect;

    /// <inheritdoc/>
    public override void Render(Graphics graphics)
    {
        if (!IsCursorVisible || (CursorBlinkMode && !_blinkOn))
            return;

        graphics.FillRectangle(_brush, GetShapeRect(_currentRect, Shape));
    }

    private void OnBlinkTick(object? sender, EventArgs e)
    {
        _blinkOn = !_blinkOn;
        if (IsCursorVisible && CursorBlinkMode)
            TerminalControl?.Invalidate();
    }

    private static RectangleF GetShapeRect(RectangleF cell, CursorShape shape) => shape switch
    {
        CursorShape.Block => cell,
        CursorShape.Underline => new RectangleF(
            cell.X,
            cell.Y + cell.Height - Math.Max(2, cell.Height * 0.15f),
            cell.Width,
            Math.Max(2, cell.Height * 0.15f)),
        CursorShape.Bar => new RectangleF(
            cell.X,
            cell.Y,
            Math.Max(2, cell.Width * 0.15f),
            cell.Height),
        _ => cell,
    };
}