using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using System.Text;
using VirtualTerminal.Automation;
using VirtualTerminal.Buffer;
using VirtualTerminal.Cursors;
using VirtualTerminal.Extensions;
using VirtualTerminal.Helpers;
using VirtualTerminal.Input;
using VirtualTerminal.Interfaces;
using VirtualTerminal.Model;
using VirtualTerminal.Options;
using VirtualTerminal.Rendering;
using VirtualTerminal.Vt;
using Color = VirtualTerminal.Model.TerminalColor;

namespace VirtualTerminal;

/// <summary>
/// A customizable, xterm-compatible virtual terminal control. Renders a <see cref="TerminalScreenBuffer"/>
/// via a <see cref="TerminalRenderer"/> (GlyphRun), feeds keyboard/mouse through xterm encoders, supports
/// text selection, and exposes cursor/palette/scrollback customization via StyledProperties.
/// </summary>
public partial class TerminalControl : TemplatedControl, IDisposable
{
    private const int MinimumColumns = 10;
    private const int MinimumRows = 3;
    private const int ScrollWheelLines = 3;

    private TimeSpan _resizeRenderSuppression = TimeSpan.Zero;
    private TimeSpan _resizeSettleDelay = TimeSpan.Zero;

    private readonly TerminalRenderer _renderer = new TerminalRenderer();
    private readonly TerminalOptions _options = new TerminalOptions();
    private readonly DispatcherTimer _resizeTimer;
    private readonly DispatcherTimer _deferredRenderTimer;

    private TerminalCursorRenderer _cursorRenderer = new DefaultTerminalCursorRenderer();
    private TerminalDecoder? _decoder;
    private bool _rendererConfigured;

    private int _lastCursorX = -1;
    private int _lastCursorY = -1;

    private TerminalSelection? _selection;
    private bool _isSelecting;
    private Point _selectStart;

    private TerminalMouseButton? _trackedButton;

    private int _scrollOffset;

    private DateTime _suppressRenderUntil = DateTime.MinValue;

    private int _renderPosted;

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
    /// Gets or sets the active terminal session rendered by this control.
    /// </summary>
    public ITerminalSession? CurrentSession
    {
        get => GetValue(CurrentSessionProperty);
        set => SetValue(CurrentSessionProperty, value);
    }

    /// <summary>
    /// Alias for <see cref="CurrentSession"/> providing cross-platform parity with WPF.
    /// </summary>
    public ITerminalSession? Session
    {
        get => CurrentSession;
        set => CurrentSession = value;
    }

    /// <summary>
    /// Gets or sets the terminal font size in device-independent pixels.
    /// </summary>
    public double TerminalFontSize
    {
        get => GetValue(TerminalFontSizeProperty);
        set => SetValue(TerminalFontSizeProperty, value);
    }

    /// <summary>
    /// Gets or sets the terminal font family name.
    /// </summary>
    public string TerminalFontFamily
    {
        get => GetValue(TerminalFontFamilyProperty);
        set => SetValue(TerminalFontFamilyProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the cursor is visible.
    /// </summary>
    public bool CursorVisible
    {
        get => GetValue(CursorVisibleProperty);
        set => SetValue(CursorVisibleProperty, value);
    }

    /// <summary>
    /// Gets or sets the renderer that draws the terminal cursor. Swap this to customize the
    /// cursor visual or animate its movement; defaults to <see cref="DefaultTerminalCursorRenderer"/>.
    /// </summary>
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

            InvalidateVisual();
        }
    }

    /// <summary>Gets or sets a value indicating whether keyboard input is forwarded directly to the session.
    /// When <c>false</c>, key presses and text input are not sent to <see cref="CurrentSession"/>.
    /// </summary>
    public bool AllowDirectInput
    {
        get => GetValue(AllowDirectInputProperty);
        set => SetValue(AllowDirectInputProperty, value);
    }

    /// <summary>
    /// Gets the size of one character cell in device-independent pixels, or a zero size until the
    /// renderer has been configured (font resolved and control attached).
    /// </summary>
    public Size CellSize => _rendererConfigured ? _renderer.CellSize : default;

    /// <summary>
    /// Gets the caret (terminal cursor) cell as a rectangle in control coordinates, including
    /// <see cref="TemplatedControl.Padding"/>, or <see langword="null"/> when there is no session,
    /// the view is scrolled back, or the renderer is not configured yet. Effects that want to spawn
    /// something at the caret anchor on this.
    /// </summary>
    public Rect? CaretBounds
    {
        get
        {
            if (_decoder is null || !_rendererConfigured || _scrollOffset > 0)
                return null;

            Size cell = _renderer.CellSize;
            if (cell.Width <= 0 || cell.Height <= 0)
                return null;

            TerminalState state = _decoder.State;
            return new Rect(
                Padding.Left + (state.CursorX * cell.Width),
                Padding.Top + (state.CursorY * cell.Height),
                cell.Width,
                cell.Height);
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of scrollback lines retained.
    /// </summary>
    public int ScrollbackLines
    {
        get => GetValue(ScrollbackLinesProperty);
        set => SetValue(ScrollbackLinesProperty, value);
    }

    /// <summary>
    /// Gets or sets the line height multiplier (1.0 = default).
    /// </summary>
    public double LineHeight
    {
        get => GetValue(LineHeightProperty);
        set => SetValue(LineHeightProperty, value);
    }

    /// <summary>
    /// Gets the terminal options instance used by the underlying decoder.
    /// </summary>
    public TerminalOptions Options => _options;

    /// <summary>
    /// Gets or sets how long the control waits after the last size change before resizing the
    /// session. The session repaints its whole viewport for every resize it is given, so a value
    /// below the gap between two size events of a drag (roughly 8-16 ms of pointer movement, and
    /// unbounded whenever the pointer pauses) lets resizes land mid-drag: the content strobes and
    /// the cursor appears to jump to its home cell. <see cref="TimeSpan.Zero"/> resizes on the next
    /// dispatcher turn, which is a live resize.
    /// </summary>
    public TimeSpan ResizeSettleDelay
    {
        get => _resizeSettleDelay;
        set
        {
            _resizeSettleDelay = value;
            _resizeTimer.Interval = value;
        }
    }

    /// <summary>
    /// Gets or sets how long the control keeps the settled frame on screen while the session emits
    /// the reflow for a new size, so a repaint arriving in several chunks is shown finished instead
    /// of half drawn. It has to cover roughly how long the session takes to repaint its viewport
    /// (tens of milliseconds); <see cref="TimeSpan.Zero"/> paints every chunk as it arrives.
    /// </summary>
    public TimeSpan ResizeRenderSuppression
    {
        get => _resizeRenderSuppression;
        set
        {
            _resizeRenderSuppression = value;
            _deferredRenderTimer.Interval = value;
        }
    }

    /// <summary>
    /// Gets the current screen buffer, or <c>null</c> if no session is attached.
    /// </summary>
    public TerminalScreenBuffer? CurrentBuffer => _decoder?.Buffer;

    /// <summary>
    /// Gets the current cursor position in buffer coordinates.
    /// </summary>
    public Point CursorPosition => _decoder is null ? default : new Point(_decoder.State.CursorX, _decoder.State.CursorY);

    /// <summary>
    /// Copies the current selection to the clipboard.
    /// </summary>
    public static readonly TerminalCommand CopyCommand = new(
        "Copy",
        static c => _ = c.CopySelectionToClipboardAsync(),
        static c => c._selection is not null);

    /// <summary>
    /// Pastes the clipboard content into the session.
    /// </summary>
    public static readonly TerminalCommand PasteCommand = new(
        "Paste",
        static c => _ = c.PasteFromClipboardAsync(),
        static c => c.CurrentSession is not null);

    /// <summary>
    /// Selects the whole visible screen.
    /// </summary>
    public static readonly TerminalCommand SelectAllCommand = new(
        "Select All",
        static c => c.SelectAll(),
        static c => c._decoder is not null);

    /// <summary>
    /// Clears the terminal screen and scrollback.
    /// </summary>
    public static readonly TerminalCommand ClearCommand = new(
        "Clear",
        static c => c.Clear(),
        static c => c._decoder is not null);

    /// <summary>
    /// Clears the terminal screen and scrollback.
    /// </summary>
    public static readonly TerminalCommand ScrollToBottomCommand = new(
        "ScrollToBottom",
        static c => c.ScrollToBottom(),
        static c => c._decoder is not null);

    private static void InvalidateCommandState()
    {
        CopyCommand.InvalidateCanExecute();
        PasteCommand.InvalidateCanExecute();
        SelectAllCommand.InvalidateCanExecute();
        ClearCommand.InvalidateCanExecute();
        ScrollToBottomCommand.InvalidateCanExecute();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TerminalControl"/> class and creates render and resize timers.
    /// </summary>
    public TerminalControl()
    {
        _resizeTimer = new DispatcherTimer(_resizeSettleDelay, DispatcherPriority.Default, Dispatcher.CurrentDispatcher, OnResizeTimerTick);
        _deferredRenderTimer = new DispatcherTimer(_resizeRenderSuppression, DispatcherPriority.Default, Dispatcher.CurrentDispatcher, OnDeferredRenderTimerTick);

        Focusable = true;
    }

    /// <inheritdoc/>
    protected override AutomationPeer OnCreateAutomationPeer()
        => new TerminalControlAutomationPeer(this);

    /// <summary>
    /// Sends a clear-screen + home escape sequence to the active session.
    /// </summary>
    public void Clear()
    {
        // Standard "clear screen + home" via escape sequences (decoded, not a direct buffer wipe).
        _decoder?.Write("\x1b[2J\x1b[H"u8);
    }

    /// <summary>
    /// Selects the entire visible screen.
    /// </summary>
    public void SelectAll()
    {
        if (_decoder is null)
            return;

        _selection = new TerminalSelection(0, 0, _decoder.Buffer.Columns - 1, _decoder.Buffer.Rows - 1);
        InvalidateCommandState();
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == CurrentSessionProperty)
        {
            if (change.OldValue is ITerminalSession oldSession)
            {
                oldSession.BufferUpdated -= OnSessionBufferUpdated;

                try
                {
                    if (oldSession.Decoder is TerminalDecoder oldDec)
                    {
                        oldDec.Buffer.DirtyRowsChanged -= OnBufferDirtyRowsChanged;
                        oldDec.TitleChanged -= OnDecoderTitleChanged;
                        oldDec.Bell -= OnDecoderBell;
                        oldDec.NotificationReceived -= OnDecoderNotification;
                        oldDec.ShellIntegrationMark -= OnDecoderShellIntegrationMark;
                        oldDec.Iterm2Annotation -= OnDecoderIterm2Annotation;
                        oldDec.ClipboardRequested -= OnDecoderClipboardRequested;
                    }
                }
                catch (ObjectDisposedException)
                {
                }
            }

            ITerminalSession? newSession = change.NewValue as ITerminalSession;
            _decoder = newSession?.Decoder as TerminalDecoder;
            if (newSession is not null)
                newSession.BufferUpdated += OnSessionBufferUpdated;

            if (_decoder is { } dec)
            {
                dec.Options = _options;
                dec.Buffer.DirtyRowsChanged += OnBufferDirtyRowsChanged;
                dec.TitleChanged += OnDecoderTitleChanged;
                dec.Bell += OnDecoderBell;
                dec.NotificationReceived += OnDecoderNotification;
                dec.ShellIntegrationMark += OnDecoderShellIntegrationMark;
                dec.Iterm2Annotation += OnDecoderIterm2Annotation;
                dec.ClipboardRequested += OnDecoderClipboardRequested;
            }

            SyncOptionsToDecoder();
            ResizeSessionToBounds();
            InvalidateVisual();
        }
        else if (change.Property == TerminalFontSizeProperty
            || change.Property == TerminalFontFamilyProperty
            || change.Property == LineHeightProperty
            || change.Property == ScrollbackLinesProperty)
        {
            SyncOptionsToDecoder();
            ReconfigureRenderer();
        }
        else if (change.Property == ForegroundProperty || change.Property == BackgroundProperty)
        {
            SyncOptionsToDecoder();
            InvalidateVisual();
        }
        else if (change.Property == PaddingProperty)
        {
            InvalidateVisual();
        }
    }

    private void SyncOptionsToDecoder()
    {
        _options.ScrollbackMaxLines = ScrollbackLines;
        _options.LineHeight = LineHeight;
        _options.DefaultForeground = Foreground is SolidColorBrush fb ? fb.Color.ToTerminalColor() : Color.White;
        _options.DefaultBackground = Background is SolidColorBrush bb ? bb.Color.ToTerminalColor() : Color.Black;

        if (_decoder?.Buffer is { } buf)
            buf.SetScrollbackMax(_options.ScrollbackMaxLines);
    }

    private void OnDecoderTitleChanged(object? sender, string title)
        => TitleChanged?.Invoke(this, title);

    private void OnDecoderBell(object? sender, EventArgs e)
        => Bell?.Invoke(this, e);

    private void OnDecoderNotification(object? sender, string message)
        => NotificationReceived?.Invoke(this, message);

    private void OnDecoderShellIntegrationMark(object? sender, string arguments)
        => ShellIntegrationMark?.Invoke(this, arguments);

    private void OnDecoderIterm2Annotation(object? sender, string arguments)
        => Iterm2Annotation?.Invoke(this, arguments);

    private async void OnDecoderClipboardRequested(object? sender, ClipboardRequestEventArgs e)
    {
        try
        {
            IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
                return;

            if (e.IsQuery)
            {
                string? text = await clipboard.TryGetTextAsync();
                if (text is null)
                    return;

                string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
                CurrentSession?.Append($"\x1b]52;{e.Selection};{b64}\x07");
            }
            else
            {
                byte[] bytes = Convert.FromBase64String(e.Data!);
                string text = Encoding.UTF8.GetString(bytes);
                await clipboard.SetTextAsync(text);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[{GetType().Name}] Clipboard request failed: {ex}");
        }
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ReconfigureRenderer();
        _cursorRenderer.Attach(this);
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _deferredRenderTimer.Stop();
        _cursorRenderer.Detach();
    }

    private void ReconfigureRenderer()
    {
        try
        {
            SyncOptionsToDecoder();
            _renderer.Configure(TerminalFontFamily, TerminalFontSize, _options);

            _rendererConfigured = true;

            ResizeSessionToBounds();
            InvalidateVisual();
        }
        catch
        {
            // Font not yet available; will retry on the next layout pass.
            _rendererConfigured = false;
        }
    }

    /// <inheritdoc/>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);

        // A zero settle delay means "no settling": apply the size right here. Routing it through the
        // timer would still cost a dispatcher turn, and timer jobs are not re-entrant with the layout
        // pass this is raised from, so "zero" would not actually mean instant.
        if (_resizeSettleDelay <= TimeSpan.Zero)
        {
            _resizeTimer.Stop();
            ResizeSessionToBounds();
            return;
        }

        // Otherwise restart the settle timer instead of resizing per step. The session answers a
        // resize by repainting its whole visible area (erase, redraw, and the cursor back to home
        // first), so driving it once per cell the drag passes through strobes the content and makes
        // the cursor jump between its real cell and the home cell. The grid is resized once the drag
        // settles. The timer runs at Default rather than Background: Background jobs are only
        // processed "after other non-idle operations have completed", so during a drag - where input,
        // layout and rendering never go quiet - they are starved and the interval is meaningless.
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    private void OnResizeTimerTick(object? sender, EventArgs e)
    {
        _resizeTimer.Stop();
        ResizeSessionToBounds();
    }

    private void OnDeferredRenderTimerTick(object? sender, EventArgs e)
    {
        _deferredRenderTimer.Stop();

        // The suppression window is over: paint whatever the session settled on, including the
        // frames it emitted while the window was open.
        _suppressRenderUntil = DateTime.MinValue;
        RequestRender();
    }

    private void ResizeSessionToBounds()
    {
        if (_decoder is null || !_rendererConfigured)
            return;

        if (Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        Size cell = _renderer.CellSize;
        if (cell.Width <= 0 || cell.Height <= 0)
            return;

        double availW = Math.Max(0, Bounds.Width - Padding.Left - Padding.Right);
        double availH = Math.Max(0, Bounds.Height - Padding.Top - Padding.Bottom);
        ushort cols = (ushort)Math.Max(MinimumColumns, Math.Floor(availW / cell.Width));
        ushort rows = (ushort)Math.Max(MinimumRows, Math.Floor(availH / cell.Height));

        if (_decoder.Buffer.Columns != cols || _decoder.Buffer.Rows != rows)
        {
            int oldRows = _decoder.Buffer.Rows;
            CurrentSession?.Resize(cols, rows);

            // If the user is scrolled back and the height shrank, keep the same logical line
            // at the top of the viewport instead of jumping down. Expansion leaves offset unchanged.
            if (_scrollOffset > 0 && rows < oldRows)
            {
                int lost = oldRows - rows;
                _scrollOffset = Math.Clamp(_scrollOffset + lost, 0, _decoder.Buffer.ScrollbackCount);
            }

            // Suppress the intermediate frames the session emits while it settles into the new
            // size, so the control paints the finished reflow instead of a half-drawn one. The
            // window is not extended while it is already running, or a burst of resizes would keep
            // rendering switched off for its whole duration.
            if (_suppressRenderUntil <= DateTime.UtcNow)
            {
                _suppressRenderUntil = DateTime.UtcNow + _resizeRenderSuppression;

                // The session emits its reflow in several chunks and every one of them is dropped
                // while the window is open, so a single deferred repaint is owed at the end of it.
                _deferredRenderTimer.Stop();
                _deferredRenderTimer.Start();
            }

            InvalidateVisual();
        }
    }

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        // Do not call base.Render: TemplatedControl may apply a default template/background
        // transform that would shift our custom content by one row. WPF skips base.OnRender too.

        if (_decoder is null || !_rendererConfigured)
        {
            if (Background is not null)
                context.DrawRectangle(Background, null, new Rect(Bounds.Size));

            return;
        }

        TerminalScreenBuffer buf = _decoder.Buffer;
        IReadOnlyList<TerminalRow>? scrollback = _scrollOffset > 0 ? buf.GetScrollback() : null;
        TerminalSelection? sel = _scrollOffset > 0 ? null : _selection;

        double padLeft = Padding.Left;
        double padTop = Padding.Top;

        // Padding only moves the text; the background fills the whole control.
        if (Background is not null)
            context.DrawRectangle(Background, null, new Rect(Bounds.Size));

        Size cell = _renderer.CellSize;

        // Clipping to the control keeps a grid that is momentarily larger than the control
        // (between a window resize and the debounced reflow) from bleeding into siblings, and
        // lets the compositor cull everything outside. The grid is painted under a single
        // padding transform rather than a transform push/pop per row.
        using DrawingContext.PushedState clip = context.PushClip(new Rect(Bounds.Size));
        using DrawingContext.PushedState transform = context.PushTransform(Matrix.CreateTranslation(padLeft, padTop));

        lock (buf.SyncRoot)
        {
            int rows = buf.Rows;
            double rowHeight = cell.Height;

            for (int y = 0; y < rows; y++)
            {
                Span<TerminalCellInfo> cells = GetRowCells(buf, scrollback, y);
                _renderer.RenderRow(context, cells, sel, y, y * rowHeight);
            }

            RenderCursorVisual(context);

            for (int i = 0; i < rows; i++)
                buf.MarkRowClean(i);
        }
    }

    /// <summary>
    /// Queues a redraw on the UI thread, coalescing bursts of buffer updates into a single render
    /// pass. Safe to call from any thread; both the redraw and the automation text notification
    /// run on the UI thread.
    /// </summary>
    private void OnBufferDirtyRowsChanged(object? sender, EventArgs e) => RequestRender();

    private void RequestRender()
    {
        if (DateTime.UtcNow < _suppressRenderUntil)
            return;

        if (Interlocked.Exchange(ref _renderPosted, 1) != 0)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _renderPosted, 0);

            InvalidateVisual();

            if (ControlAutomationPeer.FromElement(this) is TerminalControlAutomationPeer peer)
                peer.NotifyTextChanged();
        }, DispatcherPriority.Render);
    }

    private void RenderCursorVisual(DrawingContext context)
    {
        if (_decoder is null)
            return;

        try
        {
            TerminalState state = _decoder.State;
            Size cell = _renderer.CellSize;

            if (state.CursorX != _lastCursorX || state.CursorY != _lastCursorY)
            {
                _lastCursorX = state.CursorX;
                _lastCursorY = state.CursorY;

                // Grid coordinates: the padding translation is already on the drawing context.
                _cursorRenderer.MoveTo(new Rect(
                    state.CursorX * cell.Width,
                    state.CursorY * cell.Height,
                    cell.Width,
                    cell.Height));
            }

            _cursorRenderer.IsCursorVisible = IsFocused && _scrollOffset == 0
                && state.Modes.CursorVisible && CursorVisible;

            _cursorRenderer.CursorBlinkMode = state.Modes.CursorBlink;
            _cursorRenderer.Shape = state.Modes.CursorShape;
            _cursorRenderer.BackgroundColor = Background is SolidColorBrush scb ? scb.Color : Colors.Black;
            _cursorRenderer.Render(context);
        }
        catch
        {
            // ignore transient cursor render failures
        }
    }

    /// <inheritdoc/>
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (_decoder?.State.Modes.FocusReporting == true)
            CurrentSession?.Append("\x1b[I");

        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (_decoder?.State.Modes.FocusReporting == true)
            CurrentSession?.Append("\x1b[O");

        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_decoder is null || e.Handled)
            return;

        KeyModifiers mods = e.KeyModifiers;

        if (e.Key == Key.C && (mods & KeyModifiers.Control) != 0 && (mods & KeyModifiers.Shift) != 0)
        {
            _ = CopySelectionToClipboardAsync();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.V && (mods & KeyModifiers.Control) != 0)
        {
            _ = PasteFromClipboardAsync();
            e.Handled = true;
            return;
        }

        if (!AllowDirectInput)
            return;

        // Any other input clears the selection.
        if (_selection is not null)
        {
            _selection = null;
            InvalidateCommandState();
            InvalidateVisual();
        }

        // Typing snaps the viewport back to the live bottom.
        if (_scrollOffset > 0)
            ScrollToBottom();

        TerminalKey terminalKey = ToTerminalKey(e.Key);
        TerminalModifier terminalMods = ToTerminalModifier(mods);

        // Ctrl+<key> never arrives through the text input path (Avalonia suppresses TextInput while Ctrl
        // is held), so the base character is resolved here and handed to the encoder, which turns it into
        // the C0 control code (Ctrl+C -> 0x03). Alt is excluded so AltGr (Ctrl+Alt) keeps producing text.
        char? text = terminalKey == TerminalKey.None ? GetControlChar(e, mods) : null;

        string? seq = KeyboardEncoder.Encode(terminalKey, terminalMods, in _decoder.State.Modes,
            TerminalKeyEventType.Press, text);
        if (seq is not null)
        {
            CurrentSession?.Append(seq);
            e.Handled = true;
        }
    }

    private static char? GetControlChar(KeyEventArgs e, KeyModifiers mods)
    {
        if ((mods & KeyModifiers.Control) == 0 || (mods & KeyModifiers.Alt) != 0)
            return null;

        PhysicalKey physical = e.PhysicalKey;
        if (physical is >= PhysicalKey.A and <= PhysicalKey.Z)
            return (char)('a' + (physical - PhysicalKey.A));

        return physical switch
        {
            PhysicalKey.BracketLeft => '[',
            PhysicalKey.Backslash => '\\',
            PhysicalKey.BracketRight => ']',
            PhysicalKey.Slash => '/',
            PhysicalKey.Space => ' ',
            _ => null,
        };
    }

    private static TerminalKey ToTerminalKey(Key key) => key switch
    {
        Key.Enter => TerminalKey.Enter,
        Key.Back => TerminalKey.Back,
        Key.Tab => TerminalKey.Tab,
        Key.Escape => TerminalKey.Escape,
        Key.Up => TerminalKey.Up,
        Key.Down => TerminalKey.Down,
        Key.Right => TerminalKey.Right,
        Key.Left => TerminalKey.Left,
        Key.Home => TerminalKey.Home,
        Key.Insert => TerminalKey.Insert,
        Key.Delete => TerminalKey.Delete,
        Key.End => TerminalKey.End,
        Key.PageUp => TerminalKey.PageUp,
        Key.PageDown => TerminalKey.PageDown,
        Key.F1 => TerminalKey.F1,
        Key.F2 => TerminalKey.F2,
        Key.F3 => TerminalKey.F3,
        Key.F4 => TerminalKey.F4,
        Key.F5 => TerminalKey.F5,
        Key.F6 => TerminalKey.F6,
        Key.F7 => TerminalKey.F7,
        Key.F8 => TerminalKey.F8,
        Key.F9 => TerminalKey.F9,
        Key.F10 => TerminalKey.F10,
        Key.F11 => TerminalKey.F11,
        Key.F12 => TerminalKey.F12,
        _ => TerminalKey.None,
    };

    private static TerminalModifier ToTerminalModifier(KeyModifiers modifiers)
    {
        TerminalModifier result = TerminalModifier.None;
        if ((modifiers & KeyModifiers.Shift) != 0)
            result |= TerminalModifier.Shift;
        
        if ((modifiers & KeyModifiers.Alt) != 0)
            result |= TerminalModifier.Alt;
        
        if ((modifiers & KeyModifiers.Control) != 0)
            result |= TerminalModifier.Control;
        
        if ((modifiers & KeyModifiers.Meta) != 0)
            result |= TerminalModifier.Meta;
        
        return result;
    }

    /// <inheritdoc/>
    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);

        if (string.IsNullOrEmpty(e.Text) || _decoder is null || !AllowDirectInput)
            return;

        if (_selection is not null)
        {
            _selection = null;
            InvalidateCommandState();
            InvalidateVisual();
        }

        if (_scrollOffset > 0)
            ScrollToBottom();

        CurrentSession?.Append(e.Text);
        e.Handled = true;
    }

    /// <summary>
    /// Gets the cell position under the specified pointer event, or (-1,-1) if outside the terminal surface.
    /// </summary>
    private Point GetCellPosition(PointerEventArgs e)
    {
        if (_decoder is null || !_rendererConfigured)
            return new Point(-1, -1);

        Size cell = _renderer.CellSize;
        if (cell.Width <= 0 || cell.Height <= 0)
            return new Point(-1, -1);

        Point pt = e.GetPosition(this);
        double x = (pt.X - Padding.Left) / cell.Width;
        double y = (pt.Y - Padding.Top) / cell.Height;
        int col = (int)Math.Clamp(Math.Floor(x), 0, _decoder.Buffer.Columns - 1);
        int row = (int)Math.Clamp(Math.Floor(y), 0, _decoder.Buffer.Rows - 1);
        return new Point(col, row);
    }

    private bool IsMouseReporting()
        => _decoder is not null && _decoder.State.Modes.MouseTracking != MouseTrackingMode.Off;

    private static bool ShouldForwardToApp(bool reporting, KeyModifiers modifiers)
        => reporting && (modifiers & KeyModifiers.Shift) == 0;

    private static TerminalMouseButton MapMouseButton(PointerUpdateKind kind) => kind switch
    {
        PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => TerminalMouseButton.Left,
        PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => TerminalMouseButton.Middle,
        PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => TerminalMouseButton.Right,
        PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton1Released => TerminalMouseButton.XButton1,
        PointerUpdateKind.XButton2Pressed or PointerUpdateKind.XButton2Released => TerminalMouseButton.XButton2,
        _ => TerminalMouseButton.None,
    };

    private bool ShouldReportMotion()
    {
        if (_decoder is null)
            return false;

        MouseTrackingMode mode = _decoder.State.Modes.MouseTracking;
        return mode == MouseTrackingMode.AnyEvent || (mode == MouseTrackingMode.ButtonEvent && _trackedButton is not null);
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        // Ensure the terminal surface has focus so keyboard input is routed here.
        Focus();

        if (_decoder is null)
            return;

        PointerUpdateKind update = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        KeyModifiers modifiers = e.KeyModifiers;
        TerminalMouseButton mappedButton = MapMouseButton(update);

        if (ShouldForwardToApp(IsMouseReporting(), modifiers) && mappedButton != TerminalMouseButton.None)
        {
            Point cell = GetCellPosition(e);
            if (cell.X < 0)
                return;

            _trackedButton = mappedButton;
            CurrentSession?.Append(MouseEncoder.EncodeButton(mappedButton, pressed: true, (int)cell.X, (int)cell.Y,
                ToTerminalModifier(modifiers), _decoder.State.Modes.SgrMouseEncoding));

            e.Handled = true;
            return;
        }

        if (update == PointerUpdateKind.LeftButtonPressed)
        {
            Point p = GetCellPosition(e);
            if (p.X < 0)
                return;

            _isSelecting = true;
            _selectStart = p;
            _selection = new TerminalSelection((int)p.X, (int)p.Y, (int)p.X, (int)p.Y);

            InvalidateCommandState();
            InvalidateVisual();
            e.Pointer.Capture(this);
        }
        else if (update == PointerUpdateKind.RightButtonPressed)
        {
            // If a context menu is explicitly assigned, let the framework open it.
            if (ContextMenu is not null)
                return;

            e.Handled = true;

            // Terminal-style right click: copy if something is selected, otherwise paste.
            if (_selection is not null)
            {
                _ = CopySelectionToClipboardAsync();
                _selection = null;
                InvalidateCommandState();
                InvalidateVisual();
            }
            else
            {
                _ = PasteFromClipboardAsync();
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_decoder is null)
            return;

        KeyModifiers modifiers = e.KeyModifiers;
        if (ShouldForwardToApp(IsMouseReporting(), modifiers) && ShouldReportMotion())
        {
            Point cell = GetCellPosition(e);
            if (cell.X < 0)
                return;

            CurrentSession?.Append(MouseEncoder.EncodeMotion(_trackedButton, (int)cell.X, (int)cell.Y,
                ToTerminalModifier(modifiers), _decoder.State.Modes.SgrMouseEncoding));

            e.Handled = true;
            return;
        }

        if (!_isSelecting)
            return;

        Point p = GetCellPosition(e);
        if (p.X < 0)
            return;

        _selection = new TerminalSelection((int)_selectStart.X, (int)_selectStart.Y, (int)p.X, (int)p.Y);
        InvalidateCommandState();
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_trackedButton is { } releasedButton)
        {
            // X10 only reports presses, never releases.
            if (_decoder is not null && _decoder.State.Modes.MouseTracking != MouseTrackingMode.X10)
            {
                Point cell = GetCellPosition(e);
                int x = cell.X < 0 ? 0 : (int)cell.X;
                int y = cell.Y < 0 ? 0 : (int)cell.Y;
                CurrentSession?.Append(MouseEncoder.EncodeButton(releasedButton, pressed: false, x, y,
                    ToTerminalModifier(e.KeyModifiers), _decoder.State.Modes.SgrMouseEncoding));
            }

            _trackedButton = null;
            e.Handled = true;
            return;
        }

        if (!_isSelecting)
            return;

        _isSelecting = false;
        e.Pointer.Capture(null);

        if (_selection is { } sel && (sel.StartY != sel.EndY || sel.StartX != sel.EndX))
        {
            _ = CopySelectionToClipboardAsync();
            InvalidateCommandState();
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_decoder is null || e.Handled)
            return;

        // Ctrl+wheel is zoom (handled by TerminalZoomBehavior); leave it alone.
        if ((e.KeyModifiers & KeyModifiers.Control) != 0)
            return;

        int direction = e.Delta.Y > 0 ? 1 : (e.Delta.Y < 0 ? -1 : 0);
        if (direction == 0)
            return;

        // When the app tracks the mouse, the wheel scrolls its content instead of the
        // local scrollback.
        if (ShouldForwardToApp(IsMouseReporting(), e.KeyModifiers))
        {
            Point cell = GetCellPosition(e);
            if (cell.X >= 0)
            {
                CurrentSession?.Append(MouseEncoder.EncodeWheel(up: direction > 0, (int)cell.X, (int)cell.Y,
                    ToTerminalModifier(e.KeyModifiers), _decoder.State.Modes.SgrMouseEncoding));
            }

            e.Handled = true;
            return;
        }

        ScrollBy(direction * ScrollWheelLines);
        e.Handled = true;
    }

    /// <summary>
    /// Scrolls the viewport by <paramref name="lines"/> (positive = up into history).
    /// </summary>
    /// <param name="lines">Number of lines to scroll. Positive values scroll up into history, negative scroll down toward the live bottom.</param>
    public void ScrollBy(int lines)
    {
        if (_decoder is null)
            return;

        int max = _decoder.Buffer.ScrollbackCount;
        int next = Math.Clamp(_scrollOffset + lines, 0, max);

        if (next == _scrollOffset)
            return;

        _scrollOffset = next;
        InvalidateVisual();
    }

    /// <summary>
    /// Snaps the viewport back to the live bottom of the buffer.
    /// </summary>
    public void ScrollToBottom()
    {
        if (_scrollOffset == 0)
            return;

        _scrollOffset = 0;
        InvalidateVisual();
    }

    /// <summary>
    /// Current scrollback offset (0 = live). Exposed for future scrollbar UI.
    /// </summary>
    public int ScrollOffset => _scrollOffset;

    private Span<TerminalCellInfo> GetRowCells(TerminalScreenBuffer buf, IReadOnlyList<TerminalRow>? scrollback, int viewportRow)
    {
        if (scrollback is null || scrollback.Count == 0)
            return buf.GetRow(viewportRow);

        int streamLen = scrollback.Count + buf.Rows;
        int top = scrollback.Count - _scrollOffset;
        int idx = top + viewportRow;

        if (idx < 0 || idx >= streamLen)
            return [];

        return idx < scrollback.Count ? scrollback[idx].AsSpan() : buf.GetRow(idx - scrollback.Count);
    }

    private string? BuildSelectedText()
    {
        if (_decoder is null || _selection is not { } sel)
            return null;

        StringBuilder sb = new StringBuilder();
        TerminalScreenBuffer buf = _decoder.Buffer;
        IReadOnlyList<TerminalRow>? scrollback = _scrollOffset > 0 ? buf.GetScrollback() : null;

        for (int y = sel.StartY; y <= sel.EndY; y++)
        {
            if (y < 0 || y >= buf.Rows)
                continue;

            int x0 = y == sel.StartY ? sel.StartX : 0;
            int x1 = y == sel.EndY ? sel.EndX : buf.Columns - 1;
            Span<TerminalCellInfo> row = GetRowCells(buf, scrollback, y);

            for (int x = x0; x <= x1 && x < row.Length; x++)
            {
                if (row[x].Style.Continuation)
                    continue;

                sb.Append(row[x].Character.ToString());
            }

            sb.Append('\n');
        }

        return sb.Length > 0 ? sb.ToString().TrimEnd('\n') : null;
    }

    private async Task CopySelectionToClipboardAsync()
    {
        string? text = BuildSelectedText();
        if (string.IsNullOrEmpty(text))
            return;

        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(text);
    }

    private async Task PasteFromClipboardAsync()
    {
        if (CurrentSession is null)
            return;

        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
            return;

        string? text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrEmpty(text))
            return;

        // Normalize line endings and wrap with bracketed-paste envelope if the
        // terminal requested it (?2004h).
        text = text.ReplaceLineEndings("\r");
        bool bracketed = _decoder?.State.Modes.BracketedPaste == true;
        CurrentSession.Append(KeyboardEncoder.WrapBracketedPaste(text, bracketed));
    }

    private void OnSessionBufferUpdated(object? sender, EventArgs e)
        => RequestRender();

    /// <summary>
    /// Returns the full accessible text (scrollback + visible screen) for UI Automation.
    /// </summary>
    internal string GetAccessibleText()
    {
        if (_decoder is null)
            return string.Empty;

        TerminalScreenBuffer buf = _decoder.Buffer;
        lock (buf.SyncRoot)
            return buf.GetAllText();
    }

    /// <summary>
    /// Stops timers, detaches from the decoder and releases rendering resources.
    /// </summary>
    public void Dispose()
    {
        _resizeTimer.Stop();
        _deferredRenderTimer.Stop();
        _cursorRenderer.Detach();

        if (CurrentSession is { } session)
            session.BufferUpdated -= OnSessionBufferUpdated;

        if (_decoder is { } dec)
        {
            dec.Buffer.DirtyRowsChanged -= OnBufferDirtyRowsChanged;
            dec.TitleChanged -= OnDecoderTitleChanged;
            dec.Bell -= OnDecoderBell;
            dec.NotificationReceived -= OnDecoderNotification;
            dec.ShellIntegrationMark -= OnDecoderShellIntegrationMark;
            dec.Iterm2Annotation -= OnDecoderIterm2Annotation;
            dec.ClipboardRequested -= OnDecoderClipboardRequested;
        }

        _renderer.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Defines the <see cref="CurrentSession"/> styled property.
    /// </summary>
    public static readonly StyledProperty<ITerminalSession?> CurrentSessionProperty =
        AvaloniaProperty.Register<TerminalControl, ITerminalSession?>(nameof(CurrentSession), null);

    /// <summary>
    /// Defines the <see cref="TerminalFontSize"/> styled property.
    /// </summary>
    public static readonly StyledProperty<double> TerminalFontSizeProperty =
        AvaloniaProperty.Register<TerminalControl, double>(nameof(TerminalFontSize), 14);

    /// <summary>
    /// Defines the <see cref="TerminalFontFamily"/> styled property.
    /// </summary>
    public static readonly StyledProperty<string> TerminalFontFamilyProperty =
        AvaloniaProperty.Register<TerminalControl, string>(nameof(TerminalFontFamily), "Cascadia Code");

    /// <summary>
    /// Defines the <see cref="CursorVisible"/> styled property.
    /// </summary>
    public static readonly StyledProperty<bool> CursorVisibleProperty =
        AvaloniaProperty.Register<TerminalControl, bool>(nameof(CursorVisible), true);

    /// <summary>
    /// Defines the <see cref="AllowDirectInput"/> styled property.
    /// </summary>
    public static readonly StyledProperty<bool> AllowDirectInputProperty =
        AvaloniaProperty.Register<TerminalControl, bool>(nameof(AllowDirectInput), true);

    /// <summary>
    /// Defines the <see cref="ScrollbackLines"/> styled property.
    /// </summary>
    public static readonly StyledProperty<int> ScrollbackLinesProperty =
        AvaloniaProperty.Register<TerminalControl, int>(nameof(ScrollbackLines), 10000);

    /// <summary>
    /// Defines the <see cref="LineHeight"/> styled property.
    /// </summary>
    public static readonly StyledProperty<double> LineHeightProperty =
        AvaloniaProperty.Register<TerminalControl, double>(nameof(LineHeight), 1.0);
}
