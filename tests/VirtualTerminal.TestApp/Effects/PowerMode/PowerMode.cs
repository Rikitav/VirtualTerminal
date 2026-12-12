using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Optional "Activate Power Mode" for a <see cref="TerminalControl"/>, in the spirit of the VS Code
/// extension of the same name: every keystroke shakes the terminal, throws a burst of coloured
/// particles out of the caret, stamps an explosion mark on it and bumps a combo counter that fades
/// when you stop typing. Only characters that actually write something feed the combo: a space
/// still explodes but does not count, and erasing explodes the character being removed without
/// counting either. Nothing in the control refers to this class - it is opt-in, can be detached at
/// any time, and the host may also fire it directly through <see cref="Hit"/>.
/// </summary>
/// <remarks>
/// The fireworks are drawn by an <see cref="Adorner"/> over the control, so they sit above the
/// terminal without disturbing its rendering or its <see cref="UIElement.Effect"/> (post-process
/// shaders can stay attached) and without needing an <see cref="AdornerDecorator"/> of its own - every
/// <see cref="Window"/> provides one. The shake is a <see cref="TranslateTransform"/> on the control,
/// restored to whatever the host had when the effect is detached. Simulation runs only while
/// something is alive, driven by <see cref="CompositionTarget.Rendering"/>, and stops by itself.
/// </remarks>
/// <example>
/// <code>
/// PowerMode.Attach(terminal);
/// PowerMode.Attach(terminal, new PowerModeOptions { ShakeIntensity = 6 });
/// </code>
/// </example>
public sealed class PowerMode : IDisposable
{
    private const double MinShake = 0.12;

    private readonly TerminalControl _control;
    private readonly PowerModeOptions _options;
    private readonly PowerOverlay _overlay;
    private readonly TranslateTransform _shake = new();
    private readonly Transform? _hostTransform;
    private readonly Random _random = new();
    private readonly KeyEventHandler _keyHandler;
    private readonly TextCompositionEventHandler _textHandler;

    private bool _detached;
    private bool _overlayAttached;
    private bool _animating;
    private TimeSpan _lastFrame;
    private double _shakeAmplitude;

    private PowerMode(TerminalControl control, PowerModeOptions options)
    {
        _control = control;
        _options = options;
        _overlay = new PowerOverlay(control, options);
        _hostTransform = control.RenderTransform;
        _keyHandler = OnPreviewKeyDown;
        _textHandler = OnPreviewTextInput;
    }

    /// <summary>
    /// Gets the palette used when <see cref="PowerModeOptions.Palette"/> is left alone.
    /// </summary>
    public static IReadOnlyList<Color> DefaultPalette { get; } =
    [
        Color.FromRgb(0xFF, 0x4D, 0x4D),
        Color.FromRgb(0xFF, 0xA6, 0x2B),
        Color.FromRgb(0xFF, 0xE1, 0x38),
        Color.FromRgb(0x6B, 0xE5, 0x6B),
        Color.FromRgb(0x3E, 0xD8, 0xE0),
        Color.FromRgb(0x4D, 0x8C, 0xFF),
        Color.FromRgb(0xB2, 0x6B, 0xFF),
        Color.FromRgb(0xFF, 0x5F, 0xC8),
    ];

    /// <summary>
    /// Attaches the effect to <paramref name="control"/> and returns the handle used to detach it.
    /// </summary>
    /// <param name="control">The terminal to animate.</param>
    /// <param name="options">Optional tuning; <see langword="null"/> uses every default.</param>
    /// <returns>The attached effect.</returns>
    public static PowerMode Attach(TerminalControl control, PowerModeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(control);

        PowerMode powerMode = new(control, options ?? new PowerModeOptions());
        powerMode.Hook();
        return powerMode;
    }

    /// <summary>
    /// Gets a value indicating whether the effect is still attached to its control.
    /// </summary>
    public bool IsAttached => !_detached;

    /// <summary>
    /// Fires the effect once: shake, particles, explosion mark and a combo bump. Safe to call from
    /// any thread.
    /// </summary>
    public void Hit()
    {
        if (_detached)
            return;

        if (!_control.Dispatcher.CheckAccess())
        {
            _control.Dispatcher.BeginInvoke(Hit);
            return;
        }

        HitCore(countCombo: true);
    }

    /// <summary>
    /// Stops listening, removes the fireworks and hands the control's render transform back. Idempotent.
    /// </summary>
    public void Detach()
    {
        if (_detached)
            return;

        _detached = true;

        CompositionTarget.Rendering -= OnFrame;
        _animating = false;

        _control.RemoveHandler(UIElement.PreviewKeyDownEvent, _keyHandler);
        _control.RemoveHandler(UIElement.PreviewTextInputEvent, _textHandler);
        _control.Loaded -= OnLoaded;
        _control.Unloaded -= OnUnloaded;

        RemoveOverlay();

        _shake.X = 0.0;
        _shake.Y = 0.0;
        _control.RenderTransform = _hostTransform;
    }

    /// <inheritdoc />
    public void Dispose() => Detach();

    private void Hook()
    {
        TransformGroup group = new();
        if (_hostTransform is { } host && !host.Value.IsIdentity)
            group.Children.Add(host);
        group.Children.Add(_shake);
        _control.RenderTransform = group;

        _control.AddHandler(UIElement.PreviewKeyDownEvent, _keyHandler, handledEventsToo: true);
        _control.AddHandler(UIElement.PreviewTextInputEvent, _textHandler, handledEventsToo: true);
        _control.Loaded += OnLoaded;
        _control.Unloaded += OnUnloaded;

        if (_control.IsLoaded)
            AddOverlay();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Back:
                HitCore(countCombo: false, target: ErasedCell());
                break;
            case Key.Delete:
                HitCore(countCombo: false);
                break;
            case Key.Enter:
                HitCore(countCombo: true);
                break;
        }
    }

    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text))
            return;

        foreach (char character in e.Text)
        {
            if (char.IsControl(character))
                continue;

            HitCore(countCombo: !IsEmptySymbol(character));
            return;
        }
    }

    private static bool IsEmptySymbol(char character)
        => char.IsWhiteSpace(character) || char.IsControl(character);

    private Rect? ErasedCell()
    {
        if (_control.CaretBounds is not { } caret)
            return null;

        Size cell = _control.CellSize;
        double column = caret.X - _control.Padding.Left;
        return cell.Width > 0.0 && column >= cell.Width
            ? new Rect(caret.X - cell.Width, caret.Y, caret.Width, caret.Height)
            : caret;
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => AddOverlay();

    private void OnUnloaded(object sender, RoutedEventArgs e) => RemoveOverlay();

    private void HitCore(bool countCombo, Rect? target = null)
    {
        if (_detached)
            return;

        if (_options.ShakeEnabled)
            _shakeAmplitude = Math.Min(_options.ShakeMax, _shakeAmplitude + _options.ShakeIntensity);

        AddOverlay();
        _overlay.Hit(target ?? _control.CaretBounds, countCombo, _random, _options);

        if (_animating)
            return;

        _animating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double dt = 0.0;
        if (e is RenderingEventArgs args)
        {
            if (_lastFrame != TimeSpan.Zero)
                dt = Math.Clamp((args.RenderingTime - _lastFrame).TotalSeconds, 0.0, 0.1);

            _lastFrame = args.RenderingTime;
        }

        bool alive = _overlay.Update(dt, _options);
        alive |= UpdateShake(dt);

        if (alive)
        {
            _overlay.InvalidateVisual();
            return;
        }

        CompositionTarget.Rendering -= OnFrame;
        _animating = false;
        _lastFrame = TimeSpan.Zero;
        _overlay.InvalidateVisual();
    }

    private bool UpdateShake(double dt)
    {
        if (_shakeAmplitude <= 0.0)
            return false;

        _shakeAmplitude *= Math.Exp(-_options.ShakeDecay * dt);

        if (_shakeAmplitude < MinShake)
        {
            _shakeAmplitude = 0.0;
            _shake.X = 0.0;
            _shake.Y = 0.0;
            _overlay.ShakeOffset = default;
            return false;
        }

        _shake.X = ((_random.NextDouble() * 2.0) - 1.0) * _shakeAmplitude;
        _shake.Y = ((_random.NextDouble() * 2.0) - 1.0) * _shakeAmplitude;
        _overlay.ShakeOffset = new Vector(_shake.X, _shake.Y);
        return true;
    }

    private void AddOverlay()
    {
        if (_overlayAttached)
            return;

        AdornerLayer? layer = AdornerLayer.GetAdornerLayer(_control);
        if (layer is null)
            return;

        layer.Add(_overlay);
        _overlayAttached = true;
    }

    private void RemoveOverlay()
    {
        if (!_overlayAttached)
            return;

        AdornerLayer.GetAdornerLayer(_control)?.Remove(_overlay);
        _overlayAttached = false;
    }
}
