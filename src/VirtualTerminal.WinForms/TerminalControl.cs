using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using VirtualTerminal.Buffer;
using VirtualTerminal.Cursors;
using VirtualTerminal.Helpers;
using VirtualTerminal.Input;
using VirtualTerminal.Interfaces;
using VirtualTerminal.Model;
using VirtualTerminal.Options;
using VirtualTerminal.Rendering;
using DrawingColor = System.Drawing.Color;
using Point = System.Drawing.Point;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace VirtualTerminal;

/// <summary>
/// A customizable, xterm-compatible virtual terminal control for WinForms. Renders a
/// <see cref="TerminalScreenBuffer"/> with GDI+, feeds keyboard and mouse through the xterm encoders,
/// supports text selection, and exposes cursor, palette and scrollback customization through
/// properties.
/// </summary>
public partial class TerminalControl : Control
{
    private const int MinimumColumns = 10;
    private const int MinimumRows = 3;
    private const int ScrollWheelLines = 3;

    private readonly TerminalRenderer _renderer = new();
    private readonly TerminalOptions _options = new();
    private readonly object _invalidateLock = new();
    private readonly WinFormsTimer _resizeTimer;
    private readonly WinFormsTimer _deferredRenderTimer;

    private SolidBrush _backgroundBrush = new(DrawingColor.Black);
    private TerminalCursorRenderer _cursorRenderer = new DefaultTerminalCursorRenderer();
    private TerminalDecoder? _decoder;
    private ITerminalSession? _session;

    private TimeSpan _resizeRenderSuppression = TimeSpan.Zero;
    private TimeSpan _resizeSettleDelay = TimeSpan.Zero;

    private DateTime _suppressRenderUntil = DateTime.MinValue;
    private bool _invalidatePending;
    private bool _rendererConfigured;
    private Point _contentOffset;
    private bool _disposed;

    private int _lastCursorX = -1;
    private int _lastCursorY = -1;

    private TerminalSelection? _selection;
    private bool _isSelecting;
    private Point _selectStart;

    private TerminalMouseButton? _trackedButton;
    private int _scrollOffset;

    /// <summary>
    /// Initializes a new instance of the <see cref="TerminalControl"/> class.
    /// </summary>
    public TerminalControl()
    {
        SetStyle(
            ControlStyles.UserPaint
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.Opaque
            | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable,
            true);

        TabStop = true;
        BackColor = DrawingColor.Black;
        ForeColor = DrawingColor.White;

        _resizeTimer = new WinFormsTimer { Interval = ToTimerInterval(_resizeSettleDelay) };
        _resizeTimer.Tick += OnResizeTimerTick;

        _deferredRenderTimer = new WinFormsTimer { Interval = ToTimerInterval(_resizeRenderSuppression) };
        _deferredRenderTimer.Tick += OnDeferredRenderTimerTick;
    }

    /// <summary>
    /// Raised when the connected program changes the title (OSC 0/1/2).
    /// </summary>
    public event EventHandler<string>? TitleChanged;

    /// <summary>
    /// Raised on BEL.
    /// </summary>
    public event EventHandler? Bell;

    /// <summary>
    /// Raised when an OSC 9 desktop notification is received.
    /// </summary>
    public event EventHandler<string>? NotificationReceived;

    /// <summary>
    /// Raised when an OSC 133 shell-integration mark is received.
    /// </summary>
    public event EventHandler<string>? ShellIntegrationMark;

    /// <summary>
    /// Raised when an OSC 1337 iTerm2 annotation is received.
    /// </summary>
    public event EventHandler<string>? Iterm2Annotation;

    /// <summary>
    /// Raised after a repaint so a host can read the updated screen.
    /// </summary>
    public event EventHandler? ScreenUpdated;

    /// <summary>
    /// Gets or sets the active terminal session rendered by this control.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ITerminalSession? Session
    {
        get => _session;
        set
        {
            if (ReferenceEquals(_session, value))
                return;

            DetachSession();
            _session = value;
            AttachSession();

            SyncOptionsToDecoder();
            ResizeSessionToBounds();
            Invalidate();
        }
    }

    /// <summary>
    /// Gets or sets the terminal font family name.
    /// </summary>
    [DefaultValue("Cascadia Mono, Consolas, Courier New")]
    public string TerminalFontFamily { get; set; } = "Cascadia Mono, Consolas, Courier New";

    /// <summary>
    /// Gets or sets the terminal font size in pixels.
    /// </summary>
    [DefaultValue(14.0)]
    public double TerminalFontSize { get; set; } = 14;

    /// <summary>
    /// Gets or sets a value indicating whether the cursor is drawn.
    /// </summary>
    [DefaultValue(true)]
    public bool CursorVisible { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether keyboard input is forwarded directly to the session.
    /// </summary>
    [DefaultValue(true)]
    public bool AllowDirectInput { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum number of scrollback lines retained.
    /// </summary>
    [DefaultValue(10000)]
    public int ScrollbackLines { get; set; } = 10000;

    /// <summary>
    /// Gets or sets the line height multiplier (1.0 = default).
    /// </summary>
    [DefaultValue(1.0)]
    public double LineHeight { get; set; } = 1.0;

    /// <summary>
    /// Gets the size of one character cell in pixels, or a zero size until the renderer has been
    /// configured (font resolved and control created).
    /// </summary>
    public SizeF CellSize => _rendererConfigured ? _renderer.CellSize : default;

    /// <summary>
    /// Gets the caret (terminal cursor) cell as a rectangle in control coordinates, including
    /// <see cref="Control.Padding"/>, or <see langword="null"/> when there is no session, the view
    /// is scrolled back, or the renderer is not configured yet. Effects that want to spawn
    /// something at the caret anchor on this.
    /// </summary>
    public RectangleF? CaretBounds
    {
        get
        {
            if (_decoder is null || !_rendererConfigured || _scrollOffset > 0)
                return null;

            SizeF cell = _renderer.CellSize;
            if (cell.Width <= 0 || cell.Height <= 0)
                return null;

            TerminalState state = _decoder.State;
            return new RectangleF(
                Padding.Left + (state.CursorX * cell.Width),
                Padding.Top + (state.CursorY * cell.Height),
                cell.Width,
                cell.Height);
        }
    }

    /// <summary>
    /// Gets or sets the offset applied to the rendered terminal content, in pixels. Shifting it
    /// shakes the view without touching the layout; the uncovered strip is filled with the
    /// terminal background.
    /// </summary>
    [DefaultValue(typeof(Point), "0, 0")]
    public Point ContentOffset
    {
        get => _contentOffset;
        set
        {
            if (_contentOffset == value)
                return;

            _contentOffset = value;
            Invalidate();
        }
    }

    /// <summary>
    /// Raised after the terminal content has been painted, so a host can draw over it: a flash, a
    /// particle burst, a caret popup. The <see cref="PaintEventArgs.Graphics"/> already carries
    /// <see cref="ContentOffset"/>, and its coordinates are the control's client coordinates, so
    /// <see cref="CaretBounds"/> and <see cref="CellSize"/> can be used directly.
    /// </summary>
    public event PaintEventHandler? OverlayPaint;

    /// <summary>
    /// Gets or sets how long the control waits after the last size change before it resizes the
    /// session. The session repaints its whole viewport for every resize it is given, so a value
    /// below the gap between two size events of a drag lets resizes land mid-drag and the content
    /// strobes. <see cref="TimeSpan.Zero"/> applies the resize synchronously in
    /// <see cref="OnResize"/>.
    /// </summary>
    [DefaultValue(typeof(TimeSpan), "00:00:00")]
    public TimeSpan ResizeSettleDelay
    {
        get => _resizeSettleDelay;
        set
        {
            _resizeSettleDelay = value;
            _resizeTimer.Interval = ToTimerInterval(value);
        }
    }

    /// <summary>
    /// Gets or sets how long the control keeps the settled frame on screen while the session emits
    /// the reflow for a new size. <see cref="TimeSpan.Zero"/> paints every chunk as it arrives.
    /// </summary>
    [DefaultValue(typeof(TimeSpan), "00:00:00")]
    public TimeSpan ResizeRenderSuppression
    {
        get => _resizeRenderSuppression;
        set
        {
            _resizeRenderSuppression = value;
            _deferredRenderTimer.Interval = ToTimerInterval(value);
        }
    }

    /// <summary>
    /// Gets or sets the renderer that draws the terminal cursor. Swap this to customize the cursor
    /// visual; defaults to <see cref="DefaultTerminalCursorRenderer"/>.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public TerminalCursorRenderer CursorRenderer
    {
        get => _cursorRenderer;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_cursorRenderer, value))
                return;

            bool attached = _cursorRenderer.TerminalControl is not null;
            _cursorRenderer.Detach();
            _cursorRenderer = value;
            if (attached)
                _cursorRenderer.Attach(this);

            Invalidate();
        }
    }

    /// <summary>
    /// Gets the terminal options instance used by the underlying decoder.
    /// </summary>
    public TerminalOptions Options => _options;

    /// <summary>
    /// Gets the current screen buffer, or <c>null</c> if no session is attached.
    /// </summary>
    public TerminalScreenBuffer? CurrentBuffer => _decoder?.Buffer;

    /// <summary>
    /// Gets the current cursor position in buffer coordinates.
    /// </summary>
    public Point CursorPosition => _decoder is null ? Point.Empty : new Point(_decoder.State.CursorX, _decoder.State.CursorY);

    /// <summary>
    /// Gets the current scrollback offset (0 = live).
    /// </summary>
    public int ScrollOffset => _scrollOffset;

    /// <summary>
    /// Sends a clear-screen + home escape sequence to the active session.
    /// </summary>
    public void Clear() => _decoder?.Write("\x1b[2J\x1b[H"u8);

    /// <summary>
    /// Selects the entire visible screen.
    /// </summary>
    public void SelectAll()
    {
        if (_decoder is null)
            return;

        _selection = new TerminalSelection(0, 0, _decoder.Buffer.Columns - 1, _decoder.Buffer.Rows - 1);
        Invalidate();
    }

    /// <summary>
    /// Scrolls the viewport by <paramref name="lines"/> (positive scrolls up into history).
    /// </summary>
    /// <param name="lines">Number of lines to scroll.</param>
    public void ScrollBy(int lines)
    {
        if (_decoder is null)
            return;

        int max = _decoder.Buffer.ScrollbackCount;
        int next = Math.Clamp(_scrollOffset + lines, 0, max);
        if (next == _scrollOffset)
            return;

        _scrollOffset = next;
        Invalidate();
    }

    /// <summary>
    /// Snaps the viewport back to the live bottom of the buffer.
    /// </summary>
    public void ScrollToBottom()
    {
        if (_scrollOffset == 0)
            return;

        _scrollOffset = 0;
        Invalidate();
    }

    /// <inheritdoc/>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ReconfigureRenderer();
        _cursorRenderer.Attach(this);
    }

    /// <inheritdoc/>
    protected override void OnHandleDestroyed(EventArgs e)
    {
        _resizeTimer.Stop();
        _deferredRenderTimer.Stop();
        _cursorRenderer.Detach();
        base.OnHandleDestroyed(e);
    }

    private void AttachSession()
    {
        _decoder = _session?.Decoder as TerminalDecoder;
        _decoder?.Options = _options;

        if (_session is { } session)
            session.BufferUpdated += OnSessionBufferUpdated;

        if (_decoder is { } decoder)
        {
            decoder.Buffer.DirtyRowsChanged += OnBufferDirtyRowsChanged;
            decoder.TitleChanged += OnDecoderTitleChanged;
            decoder.Bell += OnDecoderBell;
            decoder.NotificationReceived += OnDecoderNotification;
            decoder.ShellIntegrationMark += OnDecoderShellIntegrationMark;
            decoder.Iterm2Annotation += OnDecoderIterm2Annotation;
            decoder.ClipboardRequested += OnDecoderClipboardRequested;
        }
    }

    private void DetachSession()
    {
        if (_session is { } session)
        {
            session.BufferUpdated -= OnSessionBufferUpdated;

            try
            {
                if (_session.Decoder is TerminalDecoder decoder)
                {
                    decoder.Buffer.DirtyRowsChanged -= OnBufferDirtyRowsChanged;
                    decoder.TitleChanged -= OnDecoderTitleChanged;
                    decoder.Bell -= OnDecoderBell;
                    decoder.NotificationReceived -= OnDecoderNotification;
                    decoder.ShellIntegrationMark -= OnDecoderShellIntegrationMark;
                    decoder.Iterm2Annotation -= OnDecoderIterm2Annotation;
                    decoder.ClipboardRequested -= OnDecoderClipboardRequested;
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }

        _decoder = null;
    }

    private void SyncOptionsToDecoder()
    {
        _options.ScrollbackMaxLines = ScrollbackLines;
        _options.LineHeight = LineHeight;
        _options.DefaultForeground = ForeColor.ToTerminalColor();
        _options.DefaultBackground = BackColor.ToTerminalColor();

        if (_decoder?.Buffer is { } buffer)
            buffer.SetScrollbackMax(_options.ScrollbackMaxLines);
    }

    private void ReconfigureRenderer()
    {
        try
        {
            SyncOptionsToDecoder();
            _renderer.Configure(TerminalFontFamily, TerminalFontSize, _options);
            _rendererConfigured = true;
            ResizeSessionToBounds();
            Invalidate();
        }
        catch (Exception)
        {
            _rendererConfigured = false;
        }
    }

    /// <inheritdoc/>
    protected override void OnBackColorChanged(EventArgs e)
    {
        base.OnBackColorChanged(e);

        _backgroundBrush.Dispose();
        _backgroundBrush = new SolidBrush(BackColor);
        SyncOptionsToDecoder();
        Invalidate();
    }

    /// <inheritdoc/>
    protected override void OnForeColorChanged(EventArgs e)
    {
        base.OnForeColorChanged(e);
        SyncOptionsToDecoder();
        Invalidate();
    }

    /// <inheritdoc/>
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);

        // A zero settle delay means "no settling": apply the size right here. Routing it through the
        // timer would cost a message-loop turn, so zero would not mean instant.
        if (_resizeSettleDelay <= TimeSpan.Zero)
        {
            _resizeTimer.Stop();
            ResizeSessionToBounds();
            return;
        }

        // Otherwise restart the settle timer instead of resizing per step. The session answers a
        // resize by repainting its whole visible area (erase, redraw, and the cursor back to home
        // first), so driving it once per cell the drag passes through strobes the content and makes
        // the cursor jump between its real cell and the home cell.
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    private void OnResizeTimerTick(object? sender, EventArgs e)
    {
        _resizeTimer.Stop();
        ResizeSessionToBounds();
    }

    private void ResizeSessionToBounds()
    {
        if (_decoder is null || !_rendererConfigured)
            return;

        Size clientSize = ClientSize;
        if (clientSize.Width <= 0 || clientSize.Height <= 0)
            return;

        SizeF cell = _renderer.CellSize;
        if (cell.Width <= 0 || cell.Height <= 0)
            return;

        double availableWidth = Math.Max(0, clientSize.Width - Padding.Left - Padding.Right);
        double availableHeight = Math.Max(0, clientSize.Height - Padding.Top - Padding.Bottom);
        ushort columns = (ushort)Math.Max(MinimumColumns, Math.Floor(availableWidth / cell.Width));
        ushort rows = (ushort)Math.Max(MinimumRows, Math.Floor(availableHeight / cell.Height));

        if (_decoder.Buffer.Columns == columns && _decoder.Buffer.Rows == rows)
            return;

        int oldRows = _decoder.Buffer.Rows;
        _session?.Resize(columns, rows);

        if (_scrollOffset > 0 && rows < oldRows)
        {
            int lost = oldRows - rows;
            _scrollOffset = Math.Clamp(_scrollOffset + lost, 0, _decoder.Buffer.ScrollbackCount);
        }

        if (_suppressRenderUntil <= DateTime.UtcNow)
        {
            _suppressRenderUntil = DateTime.UtcNow + _resizeRenderSuppression;

            // The session emits its reflow in several chunks and every one of them is dropped while
            // the window is open, so a single deferred repaint is owed at the end of it.
            _deferredRenderTimer.Stop();
            _deferredRenderTimer.Start();
        }

        Invalidate();
    }

    private void OnDeferredRenderTimerTick(object? sender, EventArgs e)
    {
        _deferredRenderTimer.Stop();
        _suppressRenderUntil = DateTime.MinValue;
        RequestRender();
    }

    /// <inheritdoc/>
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.None;
        graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        // Clear the whole client area before the content is shifted, so an offset cannot leave stale pixels.
        graphics.FillRectangle(_backgroundBrush, ClientRectangle);

        GraphicsState state = graphics.Save();
        Point offset = _contentOffset;
        if (offset != Point.Empty)
            graphics.TranslateTransform(offset.X, offset.Y);

        DrawTerminal(graphics);
        OverlayPaint?.Invoke(this, e);

        graphics.Restore(state);
    }

    private void DrawTerminal(Graphics graphics)
    {
        graphics.FillRectangle(_backgroundBrush, ClientRectangle);

        if (_decoder is null || !_rendererConfigured)
            return;

        TerminalScreenBuffer buffer = _decoder.Buffer;
        IReadOnlyList<TerminalRow>? scrollback = _scrollOffset > 0 ? buffer.GetScrollback() : null;
        TerminalSelection? selection = _scrollOffset > 0 ? null : _selection;
        SizeF cell = _renderer.CellSize;
        float left = Padding.Left;
        float top = Padding.Top;

        lock (buffer.SyncRoot)
        {
            int rows = buffer.Rows;
            for (int y = 0; y < rows; y++)
            {
                PointF origin = new(left, top + y * cell.Height);
                _renderer.RenderRow(graphics, GetRowCells(buffer, scrollback, y), selection, y, origin);
            }

            RenderCursorVisual(graphics, cell, left, top);

            for (int i = 0; i < rows; i++)
                buffer.MarkRowClean(i);
        }
    }

    private Span<TerminalCellInfo> GetRowCells(TerminalScreenBuffer buffer, IReadOnlyList<TerminalRow>? scrollback, int viewportRow)
    {
        if (scrollback is null || scrollback.Count == 0)
            return buffer.GetRow(viewportRow);

        int streamLength = scrollback.Count + buffer.Rows;
        int top = scrollback.Count - _scrollOffset;
        int index = top + viewportRow;

        if (index < 0 || index >= streamLength)
            return [];

        return index < scrollback.Count ? scrollback[index].AsSpan() : buffer.GetRow(index - scrollback.Count);
    }

    private void RenderCursorVisual(Graphics graphics, SizeF cell, float left, float top)
    {
        if (_decoder is null)
            return;

        TerminalState state = _decoder.State;

        if (state.CursorX != _lastCursorX || state.CursorY != _lastCursorY)
        {
            _lastCursorX = state.CursorX;
            _lastCursorY = state.CursorY;
            _cursorRenderer.MoveTo(new RectangleF(
                left + state.CursorX * cell.Width,
                top + state.CursorY * cell.Height,
                cell.Width,
                cell.Height));
        }

        _cursorRenderer.IsCursorVisible = Focused && _scrollOffset == 0 && state.Modes.CursorVisible && CursorVisible;
        _cursorRenderer.CursorBlinkMode = state.Modes.CursorBlink;
        _cursorRenderer.Shape = state.Modes.CursorShape;
        _cursorRenderer.BackgroundColor = BackColor;
        _cursorRenderer.Render(graphics);
    }

    private void OnSessionBufferUpdated(object? sender, EventArgs e) => RequestRender();

    private void OnBufferDirtyRowsChanged(object? sender, EventArgs e) => RequestRender();

    private void RequestRender()
    {
        if (_disposed || DateTime.UtcNow < _suppressRenderUntil)
            return;

        lock (_invalidateLock)
        {
            if (_invalidatePending)
                return;

            _invalidatePending = true;
        }

        if (!IsHandleCreated)
            return;

        try
        {
            BeginInvoke(() =>
            {
                lock (_invalidateLock)
                    _invalidatePending = false;

                if (_disposed)
                    return;

                Invalidate();
                ScreenUpdated?.Invoke(this, EventArgs.Empty);
            });
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static int ToTimerInterval(TimeSpan value)
    {
        // A WinForms timer rejects an interval of zero; one millisecond is the closest it gets to
        // "as soon as possible", which is what a zero suppression window asks for.
        double milliseconds = Math.Round(value.TotalMilliseconds);
        return milliseconds <= 0 ? 1 : (int)Math.Min(int.MaxValue, milliseconds);
    }
}