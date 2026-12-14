using System.Drawing;
using VirtualTerminal.Enums;
using DrawingColor = System.Drawing.Color;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Pluggable cursor visual for <see cref="TerminalControl"/>. The control drives the renderer: it
/// notifies the target cell rectangle via <see cref="MoveTo"/> whenever the cursor position changes,
/// and calls <see cref="Render"/> once per paint with the current state in
/// <see cref="IsCursorVisible"/>. The renderer owns its own visual behaviour - blinking,
/// animation, transition effects. The default implementation blinks on a private timer.
/// </summary>
public abstract class TerminalCursorRenderer
{
    /// <summary>
    /// Gets the control this renderer is attached to, or <c>null</c> when detached.
    /// </summary>
    public TerminalControl? TerminalControl { get; protected set; }

    /// <summary>
    /// Gets or sets whether the cursor would be visible this frame (control focused, scrolled to
    /// the bottom, cursor enabled). Set by the owning control immediately before each
    /// <see cref="Render"/> call.
    /// </summary>
    public bool IsCursorVisible { get; set; }

    /// <summary>
    /// Gets or sets whether the application enabled the DEC ?12 cursor-blink mode. Set by the
    /// owning control immediately before each <see cref="Render"/> call.
    /// </summary>
    public bool CursorBlinkMode { get; set; }

    /// <summary>
    /// Gets or sets the active cursor shape (Block, Underline or Bar) according to DECSCUSR.
    /// </summary>
    public CursorShape Shape { get; set; } = CursorShape.Block;

    /// <summary>
    /// Gets or sets the control's current screen background color. Set by the owning control
    /// immediately before each <see cref="Render"/> call; renderers that draw a difference-style
    /// cursor use it to pick a contrasting (inverted) color.
    /// </summary>
    public DrawingColor BackgroundColor { get; set; } = DrawingColor.Black;

    /// <summary>
    /// Called when the renderer is attached to a control.
    /// </summary>
    /// <param name="control">The owning terminal control.</param>
    public virtual void Attach(TerminalControl control) => TerminalControl = control;

    /// <summary>
    /// Called when the renderer is detached from its control.
    /// </summary>
    public virtual void Detach() => TerminalControl = null;

    /// <summary>
    /// Notifies the renderer that the cursor target cell changed to <paramref name="cellRect"/>.
    /// </summary>
    /// <param name="cellRect">The cursor cell rectangle in control coordinates.</param>
    public abstract void MoveTo(RectangleF cellRect);

    /// <summary>
    /// Draws the cursor for the current state. Does nothing while <see cref="IsCursorVisible"/> is
    /// <see langword="false"/>, so a renderer cannot draw a cursor the terminal has hidden.
    /// </summary>
    /// <param name="graphics">The graphics to paint into, in control coordinates.</param>
    public void Render(Graphics graphics)
    {
        if (IsCursorVisible)
            RenderCore(graphics);
    }

    /// <summary>
    /// Draws the visible cursor. <see cref="Render"/> calls this only while the cursor is visible;
    /// override it when deriving a custom cursor.
    /// </summary>
    /// <param name="graphics">The graphics to paint into, in control coordinates.</param>
    protected abstract void RenderCore(Graphics graphics);
}