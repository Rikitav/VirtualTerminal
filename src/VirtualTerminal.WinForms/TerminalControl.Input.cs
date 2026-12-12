using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using VirtualTerminal.Buffer;
using VirtualTerminal.Extensions;
using VirtualTerminal.Input;
using VirtualTerminal.Model;
using VirtualTerminal.Rendering;
using VirtualTerminal.Vt;
using Point = System.Drawing.Point;

namespace VirtualTerminal;

public partial class TerminalControl
{
    /// <inheritdoc/>
    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        if (_decoder?.State.Modes.FocusReporting == true)
            _session?.Append("\x1b[I");

        Invalidate();
    }

    /// <inheritdoc/>
    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        if (_decoder?.State.Modes.FocusReporting == true)
            _session?.Append("\x1b[O");

        Invalidate();
    }

    /// <inheritdoc/>
    protected override bool IsInputKey(Keys keyData)
    {
        switch (keyData & Keys.KeyCode)
        {
            case Keys.Up:
            case Keys.Down:
            case Keys.Left:
            case Keys.Right:
            case Keys.Home:
            case Keys.End:
            case Keys.PageUp:
            case Keys.PageDown:
            case Keys.Insert:
            case Keys.Delete:
            case Keys.Tab:
            case Keys.Enter:
            case Keys.Escape:
                return true;
        }

        if ((keyData & Keys.KeyCode) is >= Keys.F1 and <= Keys.F24)
            return true;

        return base.IsInputKey(keyData);
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_decoder is null || e.Handled || e.SuppressKeyPress || !AllowDirectInput)
            return;

        if (e.KeyCode == Keys.C && e.Control && e.Shift)
        {
            Copy();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        if (e.KeyCode == Keys.V && e.Control)
        {
            Paste();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        if (_selection is not null)
        {
            _selection = null;
            Invalidate();
        }

        if (_scrollOffset > 0)
            ScrollToBottom();

        TerminalKey key = ToTerminalKey(e.KeyCode);
        TerminalModifier modifiers = ToTerminalModifier(ModifierKeys);
        char? text = key == TerminalKey.None && e.Control && !e.Alt ? (char)e.KeyCode : null;
        string? sequence = KeyboardEncoder.Encode(key, modifiers, in _decoder.State.Modes,
            TerminalKeyEventType.Press, text);

        if (sequence is null)
            return;

        _session?.Append(sequence);
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    /// <inheritdoc/>
    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (e.Handled || _decoder is null || !AllowDirectInput)
            return;

        char character = e.KeyChar;
        if (character == '\0')
            return;

        if (_selection is not null)
        {
            _selection = null;
            Invalidate();
        }

        if (_scrollOffset > 0)
            ScrollToBottom();

        _session?.Append(character.ToString());
        e.Handled = true;
    }

    private static TerminalKey ToTerminalKey(Keys key) => key switch
    {
        Keys.Enter => TerminalKey.Enter,
        Keys.Back => TerminalKey.Back,
        Keys.Tab => TerminalKey.Tab,
        Keys.Escape => TerminalKey.Escape,
        Keys.Up => TerminalKey.Up,
        Keys.Down => TerminalKey.Down,
        Keys.Right => TerminalKey.Right,
        Keys.Left => TerminalKey.Left,
        Keys.Home => TerminalKey.Home,
        Keys.Insert => TerminalKey.Insert,
        Keys.Delete => TerminalKey.Delete,
        Keys.End => TerminalKey.End,
        Keys.PageUp => TerminalKey.PageUp,
        Keys.PageDown => TerminalKey.PageDown,
        Keys.F1 => TerminalKey.F1,
        Keys.F2 => TerminalKey.F2,
        Keys.F3 => TerminalKey.F3,
        Keys.F4 => TerminalKey.F4,
        Keys.F5 => TerminalKey.F5,
        Keys.F6 => TerminalKey.F6,
        Keys.F7 => TerminalKey.F7,
        Keys.F8 => TerminalKey.F8,
        Keys.F9 => TerminalKey.F9,
        Keys.F10 => TerminalKey.F10,
        Keys.F11 => TerminalKey.F11,
        Keys.F12 => TerminalKey.F12,
        _ => TerminalKey.None,
    };

    private static TerminalModifier ToTerminalModifier(Keys modifiers)
    {
        TerminalModifier result = TerminalModifier.None;
        if ((modifiers & Keys.Shift) != 0)
            result |= TerminalModifier.Shift;

        if ((modifiers & Keys.Alt) != 0)
            result |= TerminalModifier.Alt;

        if ((modifiers & Keys.Control) != 0)
            result |= TerminalModifier.Control;

        return result;
    }

    /// <inheritdoc/>
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();

        if (_decoder is null)
            return;

        Keys modifiers = ModifierKeys;
        TerminalMouseButton button = MapMouseButton(e.Button);

        if (ShouldForwardToApp(IsMouseReporting(), modifiers) && button != TerminalMouseButton.None)
        {
            Point cell = GetCellPosition(e);
            if (cell.X < 0)
                return;

            _trackedButton = button;
            _session?.Append(MouseEncoder.EncodeButton(button, pressed: true, cell.X, cell.Y,
                ToTerminalModifier(modifiers), _decoder.State.Modes.SgrMouseEncoding));
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            Point cell = GetCellPosition(e);
            if (cell.X < 0)
                return;

            _isSelecting = true;
            _selectStart = cell;
            _selection = new TerminalSelection(cell.X, cell.Y, cell.X, cell.Y);
            Capture = true;
            Invalidate();
        }
        else if (e.Button == MouseButtons.Right)
        {
            if (ContextMenuStrip is not null)
                return;

            if (_selection is not null)
            {
                Copy();
                _selection = null;
                Invalidate();
            }
            else
            {
                Paste();
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_decoder is null)
            return;

        Keys modifiers = ModifierKeys;

        if (ShouldForwardToApp(IsMouseReporting(), modifiers) && ShouldReportMotion())
        {
            Point cell = GetCellPosition(e);
            if (cell.X < 0)
                return;

            _session?.Append(MouseEncoder.EncodeMotion(_trackedButton, cell.X, cell.Y,
                ToTerminalModifier(modifiers), _decoder.State.Modes.SgrMouseEncoding));
            return;
        }

        if (!_isSelecting)
            return;

        Point position = GetCellPosition(e);
        if (position.X < 0)
            return;

        _selection = new TerminalSelection(_selectStart.X, _selectStart.Y, position.X, position.Y);
        Invalidate();
    }

    /// <inheritdoc/>
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);

        if (_trackedButton is { } releasedButton)
        {
            if (_decoder is { } decoder && decoder.State.Modes.MouseTracking != MouseTrackingMode.X10)
            {
                Point cell = GetCellPosition(e);
                int x = cell.X < 0 ? 0 : cell.X;
                int y = cell.Y < 0 ? 0 : cell.Y;
                _session?.Append(MouseEncoder.EncodeButton(releasedButton, pressed: false, x, y,
                    ToTerminalModifier(ModifierKeys), decoder.State.Modes.SgrMouseEncoding));
            }

            _trackedButton = null;
            return;
        }

        if (!_isSelecting)
            return;

        _isSelecting = false;
        Capture = false;

        if (_selection is { } selection && (selection.StartY != selection.EndY || selection.StartX != selection.EndX))
            Copy();
    }

    /// <inheritdoc/>
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_decoder is null)
            return;

        if ((ModifierKeys & Keys.Control) != 0)
            return;

        int direction = e.Delta > 0 ? 1 : (e.Delta < 0 ? -1 : 0);
        if (direction == 0)
            return;

        if (ShouldForwardToApp(IsMouseReporting(), ModifierKeys))
        {
            Point cell = GetCellPosition(e);
            if (cell.X >= 0)
            {
                _session?.Append(MouseEncoder.EncodeWheel(up: direction > 0, cell.X, cell.Y,
                    ToTerminalModifier(ModifierKeys), _decoder.State.Modes.SgrMouseEncoding));
            }

            return;
        }

        ScrollBy(direction * ScrollWheelLines);
    }

    private Point GetCellPosition(MouseEventArgs e)
    {
        if (_decoder is null || !_rendererConfigured)
            return new Point(-1, -1);

        SizeF cell = _renderer.CellSize;
        if (cell.Width <= 0 || cell.Height <= 0)
            return new Point(-1, -1);

        double x = (e.X - Padding.Left) / cell.Width;
        double y = (e.Y - Padding.Top) / cell.Height;
        int column = (int)Math.Clamp(Math.Floor(x), 0, _decoder.Buffer.Columns - 1);
        int row = (int)Math.Clamp(Math.Floor(y), 0, _decoder.Buffer.Rows - 1);
        return new Point(column, row);
    }

    private bool IsMouseReporting()
        => _decoder is not null && _decoder.State.Modes.MouseTracking != MouseTrackingMode.Off;

    private static bool ShouldForwardToApp(bool reporting, Keys modifiers)
        => reporting && (modifiers & Keys.Shift) == 0;

    private static TerminalMouseButton MapMouseButton(MouseButtons buttons) => buttons switch
    {
        MouseButtons.Left => TerminalMouseButton.Left,
        MouseButtons.Middle => TerminalMouseButton.Middle,
        MouseButtons.Right => TerminalMouseButton.Right,
        MouseButtons.XButton1 => TerminalMouseButton.XButton1,
        MouseButtons.XButton2 => TerminalMouseButton.XButton2,
        _ => TerminalMouseButton.None,
    };

    private bool ShouldReportMotion()
    {
        if (_decoder is null)
            return false;

        MouseTrackingMode mode = _decoder.State.Modes.MouseTracking;
        return mode == MouseTrackingMode.AnyEvent || (mode == MouseTrackingMode.ButtonEvent && _trackedButton is not null);
    }

    /// <summary>
    /// Copies the current selection to the clipboard.
    /// </summary>
    public void Copy()
    {
        string? text = BuildSelectedText();
        if (string.IsNullOrEmpty(text))
            return;

        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
        }
    }

    /// <summary>
    /// Pastes the clipboard content into the session, honouring bracketed-paste mode.
    /// </summary>
    public void Paste()
    {
        if (_session is null)
            return;

        string? text;
        try
        {
            text = Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (ExternalException)
        {
            return;
        }

        if (string.IsNullOrEmpty(text))
            return;

        text = text.ReplaceLineEndings("\r");
        bool bracketed = _decoder?.State.Modes.BracketedPaste == true;
        _session.Append(KeyboardEncoder.WrapBracketedPaste(text, bracketed));
    }

    private string? BuildSelectedText()
    {
        if (_decoder is null || _selection is not { } selection)
            return null;

        StringBuilder builder = new();
        TerminalScreenBuffer buffer = _decoder.Buffer;
        IReadOnlyList<TerminalRow>? scrollback = _scrollOffset > 0 ? buffer.GetScrollback() : null;

        for (int y = selection.StartY; y <= selection.EndY; y++)
        {
            if (y < 0 || y >= buffer.Rows)
                continue;

            int first = y == selection.StartY ? selection.StartX : 0;
            int last = y == selection.EndY ? selection.EndX : buffer.Columns - 1;
            Span<TerminalCellInfo> row = GetRowCells(buffer, scrollback, y);

            for (int x = first; x <= last && x < row.Length; x++)
            {
                if (row[x].Style.Continuation)
                    continue;

                builder.Append(row[x].Character.ToString());
            }

            builder.Append('\n');
        }

        return builder.Length > 0 ? builder.ToString().TrimEnd('\n') : null;
    }

    private void OnDecoderTitleChanged(object? sender, string title) => TitleChanged?.Invoke(this, title);

    private void OnDecoderBell(object? sender, EventArgs e) => Bell?.Invoke(this, e);

    private void OnDecoderNotification(object? sender, string message) => NotificationReceived?.Invoke(this, message);

    private void OnDecoderShellIntegrationMark(object? sender, string arguments) => ShellIntegrationMark?.Invoke(this, arguments);

    private void OnDecoderIterm2Annotation(object? sender, string arguments) => Iterm2Annotation?.Invoke(this, arguments);

    private void OnDecoderClipboardRequested(object? sender, ClipboardRequestEventArgs e)
    {
        try
        {
            if (e.IsQuery)
            {
                string? text = Clipboard.ContainsText() ? Clipboard.GetText() : null;
                if (text is null)
                    return;

                string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
                _session?.Append($"\x1b]52;{e.Selection};{encoded}\x07");
            }
            else
            {
                string text = Encoding.UTF8.GetString(Convert.FromBase64String(e.Data!));
                Clipboard.SetText(text);
            }
        }
        catch (Exception)
        {
        }
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            _rendererConfigured = false;

            _resizeTimer.Stop();
            _resizeTimer.Dispose();
            _deferredRenderTimer.Stop();
            _deferredRenderTimer.Dispose();

            _cursorRenderer.Detach();
            DetachSession();

            _backgroundBrush.Dispose();
            _renderer.Dispose();
        }

        base.Dispose(disposing);
    }
}