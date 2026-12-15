using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using VirtualTerminal;

namespace VirtualTerminal.AvaloniaTestApp.Effects;

/// <summary>
/// Optional "Activate Power Mode" for the Avalonia <see cref="TerminalControl"/>, in the spirit of
/// the VS Code extension: a keystroke shakes the terminal, throws particles and an explosion mark
/// out of the caret and bumps a combo counter. Only characters that write something feed the combo;
/// whitespace explodes without counting, and erasing explodes the character being removed.
/// </summary>
/// <example>
/// <code>
/// PowerMode.Attach(terminal);
/// </code>
/// </example>
public sealed class PowerMode : IDisposable
{
    private const double MinShake = 0.12;

    private readonly TerminalControl _control;
    private readonly PowerModeOptions _options;
    private readonly PowerOverlay _overlay;
    private readonly TranslateTransform _shake = new();
    private readonly ITransform? _hostTransform;
    private readonly Random _random = new();
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer;
    private readonly EventHandler<KeyEventArgs> _keyHandler;
    private readonly EventHandler<TextInputEventArgs> _textHandler;

    private OverlayLayer? _layer;
    private bool _attached;
    private bool _animating;
    private double _shakeAmplitude;

    private PowerMode(TerminalControl control, PowerModeOptions options)
    {
        _control = control;
        _options = options;
        _overlay = new PowerOverlay(control, options);
        _hostTransform = control.RenderTransform;
        _keyHandler = OnKeyDown;
        _textHandler = OnTextInput;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => OnFrame());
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
    public bool IsAttached => _attached;

    /// <summary>
    /// Fires the effect once: shake, particles, explosion mark and a combo bump. Safe to call from
    /// any thread.
    /// </summary>
    public void Hit()
    {
        if (!_attached)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Hit);
            return;
        }

        HitCore(_control.CaretBounds, countCombo: true);
    }

    /// <summary>
    /// Stops listening, removes the fireworks and hands the control's render transform back.
    /// Idempotent.
    /// </summary>
    public void Detach()
    {
        if (!_attached)
            return;

        _attached = false;
        _timer.Stop();

        _control.RemoveHandler(InputElement.KeyDownEvent, _keyHandler);
        _control.RemoveHandler(InputElement.TextInputEvent, _textHandler);
        _control.LayoutUpdated -= OnLayoutUpdated;

        RemoveOverlay();
        _shake.X = 0.0;
        _shake.Y = 0.0;
        _control.RenderTransform = _hostTransform;
    }

    /// <inheritdoc />
    public void Dispose() => Detach();

    private void Hook()
    {
        _attached = true;

        TransformGroup group = new();
        if (_hostTransform is { } host && !host.Value.IsIdentity)
            group.Children.Add(host as Transform ?? new MatrixTransform(host.Value));
        group.Children.Add(_shake);
        _control.RenderTransform = group;

        _control.AddHandler(InputElement.KeyDownEvent, _keyHandler, RoutingStrategies.Tunnel, handledEventsToo: true);
        _control.AddHandler(InputElement.TextInputEvent, _textHandler, RoutingStrategies.Tunnel, handledEventsToo: true);
        _control.LayoutUpdated += OnLayoutUpdated;
        AddOverlay();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Back:
                HitCore(ErasedCell(), countCombo: false);
                break;
            case Key.Delete:
                HitCore(_control.CaretBounds, countCombo: false);
                break;
            case Key.Enter:
                HitCore(_control.CaretBounds, countCombo: true);
                break;
        }
    }

    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text))
            return;

        foreach (char character in e.Text)
        {
            if (char.IsControl(character))
                continue;

            HitCore(_control.CaretBounds, !char.IsWhiteSpace(character));
            return;
        }
    }

    private Avalonia.Rect? ErasedCell()
    {
        if (_control.CaretBounds is not { } caret)
            return null;

        Size cell = _control.CellSize;
        double column = caret.X - _control.Padding.Left;
        return cell.Width > 0.0 && column >= cell.Width
            ? new Avalonia.Rect(caret.X - cell.Width, caret.Y, caret.Width, caret.Height)
            : caret;
    }

    private void HitCore(Avalonia.Rect? caret, bool countCombo)
    {
        if (!_attached)
            return;

        if (_options.ShakeEnabled)
            _shakeAmplitude = Math.Min(_options.ShakeMax, _shakeAmplitude + _options.ShakeIntensity);

        AddOverlay();
        _overlay.Hit(caret, countCombo, _options);

        if (_animating)
            return;

        _animating = true;
        _clock.Restart();
        _timer.Start();
    }

    private void OnFrame()
    {
        double dt = _clock.Elapsed.TotalSeconds;
        _clock.Restart();

        if (dt is < 0.0 or > 0.1)
            dt = Math.Clamp(dt, 0.0, 0.1);

        bool alive = _overlay.Update(dt, _options);
        alive |= UpdateShake(dt);

        if (alive)
        {
            _overlay.InvalidateVisual();
            return;
        }

        _timer.Stop();
        _animating = false;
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
        if (_layer is not null)
            return;

        _layer = OverlayLayer.GetOverlayLayer(_control);
        if (_layer is null)
            return;

        _layer.Children.Add(_overlay);
        PositionOverlay();
    }

    private void RemoveOverlay()
    {
        if (_layer is null)
            return;

        _layer.Children.Remove(_overlay);
        _layer = null;
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (_layer is null)
            AddOverlay();

        PositionOverlay();
    }

    private void PositionOverlay()
    {
        if (_layer is null)
            return;

        Size size = _control.Bounds.Size;
        Point offset = _control.TranslatePoint(default, _layer) ?? default;

        if (_overlay.Width != size.Width)
            _overlay.Width = size.Width;
        if (_overlay.Height != size.Height)
            _overlay.Height = size.Height;

        Canvas.SetLeft(_overlay, offset.X);
        Canvas.SetTop(_overlay, offset.Y);
    }

    private sealed class PowerOverlay : Control
    {
        private static readonly Typeface ComboTypeface = new("Segoe UI", FontStyle.Normal, FontWeight.Bold);

        private readonly TerminalControl _control;
        private readonly Particle[] _particles;
        private readonly Blast[] _blasts = new Blast[8];
        private readonly Dictionary<Color, IBrush> _fills = [];
        private readonly Dictionary<Color, IPen> _strokes = [];
        private readonly Random _random = new();

        private FormattedText? _comboText;
        private int _comboTextValue = -1;
        private double _comboTextSize;
        private double _comboTimeout = 1.2;
        private int _nextParticle;
        private int _nextBlast;
        private int _combo;
        private double _comboAge;
        private double _comboPulse;
        private bool _comboVisible;
        private Point _comboAnchor;
        private double _cellWidth = 8.0;
        private double _cellHeight = 16.0;

        public PowerOverlay(TerminalControl control, PowerModeOptions options)
        {
            _control = control;
            _particles = new Particle[Math.Max(16, options.MaxParticles)];
            IsHitTestVisible = false;
        }

        public Vector ShakeOffset { get; set; }

        public void Hit(Avalonia.Rect? caret, bool countCombo, PowerModeOptions options)
        {
            _comboTimeout = options.ComboTimeout.TotalSeconds;

            if (caret is { } cell)
            {
                Point center = new(cell.X + (cell.Width / 2.0), cell.Y + (cell.Height / 2.0));
                _cellWidth = cell.Width;
                _cellHeight = cell.Height;

                for (int i = 0; i < options.ParticlesPerHit; i++)
                    Spawn(center, options);

                _blasts[_nextBlast] = new Blast
                {
                    X = center.X,
                    Y = center.Y,
                    Radius = Math.Max(12.0, cell.Width * 2.2),
                    MaxAge = 0.3,
                    Color = Color.FromRgb(0xFF, 0xF3, 0xD0),
                };
                _nextBlast = (_nextBlast + 1) % _blasts.Length;

                if (options.ComboEnabled && countCombo)
                {
                    _combo++;
                    _comboAge = 0.0;
                    _comboPulse = 0.45;
                    _comboAnchor = center;
                    _comboVisible = true;
                }
            }

            InvalidateVisual();
        }

        public bool Update(double dt, PowerModeOptions options)
        {
            bool alive = false;
            double damp = Math.Exp(-options.ParticleDrag * dt);
            double gravity = options.ParticleGravity * dt;

            for (int i = 0; i < _particles.Length; i++)
            {
                ref Particle particle = ref _particles[i];
                if (particle.Life <= 0.0)
                    continue;

                particle.Life -= dt;
                if (particle.Life <= 0.0)
                {
                    particle.Life = 0.0;
                    continue;
                }

                particle.Vx *= damp;
                particle.Vy = (particle.Vy + gravity) * damp;
                particle.X += particle.Vx * dt;
                particle.Y += particle.Vy * dt;
                alive = true;
            }

            for (int i = 0; i < _blasts.Length; i++)
            {
                ref Blast blast = ref _blasts[i];
                if (blast.MaxAge <= 0.0 || blast.Age >= blast.MaxAge)
                    continue;

                blast.Age += dt;
                if (blast.Age < blast.MaxAge)
                    alive = true;
            }

            if (_comboVisible)
            {
                _comboAge += dt;
                _comboPulse *= Math.Clamp(1.0 - (14.0 * dt), 0.0, 1.0);

                if (_comboAge >= _comboTimeout)
                {
                    _comboVisible = false;
                    _combo = 0;
                    _comboPulse = 0.0;
                }
                else
                {
                    alive = true;
                }
            }

            return alive;
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);

            Vector shake = ShakeOffset;

            for (int i = 0; i < _particles.Length; i++)
            {
                ref Particle particle = ref _particles[i];
                if (particle.Life <= 0.0)
                    continue;

                double fade = particle.Life / particle.MaxLife;
                double side = particle.Size * (0.35 + (0.65 * fade));
                using (context.PushOpacity(fade))
                {
                    context.DrawRectangle(
                        Fill(particle.Color),
                        null,
                        new Avalonia.Rect(particle.X + shake.X - (side / 2.0), particle.Y + shake.Y - (side / 2.0), side, side));
                }
            }

            for (int i = 0; i < _blasts.Length; i++)
                DrawBlast(context, in _blasts[i], shake);

            if (_comboVisible)
                DrawCombo(context, shake);
        }

        private void Spawn(Point center, PowerModeOptions options)
        {
            const double Spread = 0.65;

            double angle = _random.NextDouble() * Math.PI * 2.0;
            double speed = options.ParticleSpeed * (1.0 - (Spread * (_random.NextDouble())));
            double life = options.ParticleLife * (0.7 + (0.3 * _random.NextDouble()));

            ref Particle particle = ref _particles[_nextParticle];
            _nextParticle = (_nextParticle + 1) % _particles.Length;

            particle.X = center.X;
            particle.Y = center.Y;
            particle.Vx = Math.Cos(angle) * speed;
            particle.Vy = Math.Sin(angle) * speed;
            particle.Life = life;
            particle.MaxLife = life;
            particle.Size = options.ParticleSize * (0.6 + (0.8 * _random.NextDouble()));
            particle.Color = Pick(options.Palette);
        }

        private void DrawBlast(DrawingContext context, in Blast blast, Vector shake)
        {
            if (blast.MaxAge <= 0.0 || blast.Age >= blast.MaxAge)
                return;

            double progress = blast.Age / blast.MaxAge;
            double radius = blast.Radius * (0.3 + (0.7 * progress));
            Point center = new(blast.X + shake.X, blast.Y + shake.Y);
            IPen pen = Stroke(blast.Color);

            using (context.PushOpacity((1.0 - progress) * 0.9))
            {
                context.DrawEllipse(null, pen, center, radius, radius);
                context.DrawEllipse(null, pen, center, radius * 0.45, radius * 0.45);

                double spoke = radius * 1.3;
                context.DrawLine(pen, new Point(center.X - spoke, center.Y), new Point(center.X + spoke, center.Y));
                context.DrawLine(pen, new Point(center.X, center.Y - spoke), new Point(center.X, center.Y + spoke));
            }
        }

        private void DrawCombo(DrawingContext context, Vector shake)
        {
            int combo = Math.Max(1, _combo);
            double size = Math.Max(11.0, _cellHeight * 0.95);

            if (_comboText is null || _comboTextValue != combo || Math.Abs(_comboTextSize - size) > 0.01)
            {
                _comboTextValue = combo;
                _comboTextSize = size;
                _comboText = new FormattedText(
                    $"COMBO x{combo}",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    ComboTypeface,
                    size,
                    Fill(Rainbow(combo * 0.07)));
            }

            double scale = (1.0 + (Math.Min(combo, 20) * 0.025)) * (1.0 + _comboPulse);
            double fade = 1.0 - Math.Pow(Math.Clamp(_comboAge / Math.Max(_comboTimeout, 0.001), 0.0, 1.0), 3.0);

            double originX = _comboAnchor.X + shake.X + _cellWidth;
            double originY = _comboAnchor.Y + shake.Y - (_cellHeight * 1.6);
            if (originY < 2.0)
                originY = _comboAnchor.Y + shake.Y + (_cellHeight * 0.6);

            double width = _comboText.Width * scale;
            Size bounds = _control.Bounds.Size;
            if (originX + width > bounds.Width)
                originX = Math.Max(0.0, bounds.Width - width);

            Point origin = new(originX, originY);

            using (context.PushOpacity(Math.Clamp(fade, 0.0, 1.0)))
            using (context.PushTransform(Matrix.CreateTranslation(origin.X, origin.Y)))
            using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            {
                context.DrawText(_comboText, default);
            }
        }

        private IBrush Fill(Color color)
        {
            if (_fills.TryGetValue(color, out IBrush? brush))
                return brush;

            brush = new SolidColorBrush(color);
            _fills[color] = brush;
            return brush;
        }

        private IPen Stroke(Color color)
        {
            if (_strokes.TryGetValue(color, out IPen? pen))
                return pen;

            pen = new Pen(Fill(color), 1.6);
            _strokes[color] = pen;
            return pen;
        }

        private Color Pick(IReadOnlyList<Color> palette)
            => palette.Count == 0 ? Colors.White : palette[_random.Next(palette.Count)];

        private Color Rainbow(double hue)
        {
            double sector = (hue - Math.Floor(hue)) * 6.0;
            int index = (int)sector;
            double fraction = sector - index;
            byte up = 255;
            byte down = (byte)(255.0 * (1.0 - fraction));
            byte rising = (byte)(255.0 * fraction);

            return index switch
            {
                0 => Color.FromRgb(up, rising, 0),
                1 => Color.FromRgb(down, up, 0),
                2 => Color.FromRgb(0, up, rising),
                3 => Color.FromRgb(0, down, up),
                4 => Color.FromRgb(rising, 0, up),
                _ => Color.FromRgb(up, 0, down),
            };
        }

        private struct Particle
        {
            public double X;
            public double Y;
            public double Vx;
            public double Vy;
            public double Life;
            public double MaxLife;
            public double Size;
            public Color Color;
        }

        private struct Blast
        {
            public double X;
            public double Y;
            public double Age;
            public double MaxAge;
            public double Radius;
            public Color Color;
        }
    }
}