using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Draws the Power Mode fireworks - particles, explosion marks and the combo counter - as a single
/// adorner covering the whole control, so a burst costs one render pass. The particle array and the
/// brushes are reused, so typing does not allocate.
/// </summary>
internal sealed class PowerOverlay : Adorner
{
    private static readonly Typeface ComboTypeface = new(
        new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private readonly Particle[] _particles;
    private readonly Blast[] _blasts = new Blast[8];
    private readonly Dictionary<Color, SolidColorBrush> _fills = [];
    private readonly Dictionary<Color, Pen> _strokes = [];
    private readonly ScaleTransform _comboScale = new();
    private readonly TranslateTransform _comboShift = new();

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

    public PowerOverlay(UIElement adornedElement, PowerModeOptions options)
        : base(adornedElement)
    {
        _particles = new Particle[Math.Max(16, options.MaxParticles)];
        _comboTimeout = options.ComboTimeout.TotalSeconds;
        IsHitTestVisible = false;
    }

    /// <summary>
    /// Gets or sets the current shake displacement, which is added to everything drawn so the
    /// fireworks travel with the terminal.
    /// </summary>
    public Vector ShakeOffset { get; set; }

    /// <summary>
    /// Spawns a burst at <paramref name="caret"/> and, when <paramref name="countCombo"/> is set,
    /// bumps the combo counter.
    /// </summary>
    /// <param name="caret">Caret cell in control coordinates, or <c>null</c> when there is none.</param>
    /// <param name="countCombo">Whether this hit feeds the combo counter.</param>
    /// <param name="random">Random source.</param>
    /// <param name="options">Effect tuning.</param>
    public void Hit(Rect? caret, bool countCombo, Random random, PowerModeOptions options)
    {
        _comboTimeout = options.ComboTimeout.TotalSeconds;

        if (caret is { } cell)
        {
            Point center = new(cell.X + (cell.Width / 2.0), cell.Y + (cell.Height / 2.0));
            _cellWidth = cell.Width;
            _cellHeight = cell.Height;

            for (int i = 0; i < options.ParticlesPerHit; i++)
                Spawn(center, random, options);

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

    /// <summary>
    /// Advances the simulation by <paramref name="dt"/> seconds.
    /// </summary>
    /// <param name="dt">Elapsed seconds since the previous frame.</param>
    /// <param name="options">Effect tuning.</param>
    /// <returns><see langword="true"/> while anything is still worth drawing.</returns>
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

    /// <inheritdoc />
    protected override void OnRender(DrawingContext drawingContext)
    {
        Vector shake = ShakeOffset;

        for (int i = 0; i < _particles.Length; i++)
        {
            ref Particle particle = ref _particles[i];
            if (particle.Life <= 0.0)
                continue;

            double fade = particle.Life / particle.MaxLife;
            double side = particle.Size * (0.35 + (0.65 * fade));
            drawingContext.PushOpacity(fade);
            drawingContext.DrawRectangle(
                Fill(particle.Color),
                null,
                new Rect(particle.X + shake.X - (side / 2.0), particle.Y + shake.Y - (side / 2.0), side, side));
            drawingContext.Pop();
        }

        for (int i = 0; i < _blasts.Length; i++)
            DrawBlast(drawingContext, in _blasts[i], shake);

        if (_comboVisible)
            DrawCombo(drawingContext, shake);
    }

    private void Spawn(Point center, Random random, PowerModeOptions options)
    {
        const double Spread = 0.65;

        double angle = random.NextDouble() * Math.PI * 2.0;
        double speed = options.ParticleSpeed * (1.0 - (Spread * random.NextDouble()));
        double life = options.ParticleLife * (0.7 + (0.3 * random.NextDouble()));

        ref Particle particle = ref _particles[_nextParticle];
        _nextParticle = (_nextParticle + 1) % _particles.Length;

        particle.X = center.X;
        particle.Y = center.Y;
        particle.Vx = Math.Cos(angle) * speed;
        particle.Vy = Math.Sin(angle) * speed;
        particle.Life = life;
        particle.MaxLife = life;
        particle.Size = options.ParticleSize * (0.6 + (0.8 * random.NextDouble()));
        particle.Color = Pick(options.Palette, random);
    }

    private void DrawBlast(DrawingContext drawingContext, in Blast blast, Vector shake)
    {
        if (blast.MaxAge <= 0.0 || blast.Age >= blast.MaxAge)
            return;

        double progress = blast.Age / blast.MaxAge;
        double radius = blast.Radius * (0.3 + (0.7 * progress));
        Point center = new(blast.X + shake.X, blast.Y + shake.Y);
        Pen pen = Stroke(blast.Color);

        drawingContext.PushOpacity((1.0 - progress) * 0.9);
        drawingContext.DrawEllipse(null, pen, center, radius, radius);
        drawingContext.DrawEllipse(null, pen, center, radius * 0.45, radius * 0.45);

        double spoke = radius * 1.3;
        drawingContext.DrawLine(pen, new Point(center.X - spoke, center.Y), new Point(center.X + spoke, center.Y));
        drawingContext.DrawLine(pen, new Point(center.X, center.Y - spoke), new Point(center.X, center.Y + spoke));
        drawingContext.Pop();
    }

    private void DrawCombo(DrawingContext drawingContext, Vector shake)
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
                Fill(Rainbow(combo * 0.07)),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        double scale = (1.0 + (Math.Min(combo, 20) * 0.025)) * (1.0 + _comboPulse);
        double fade = 1.0 - Math.Pow(Math.Clamp(_comboAge / Math.Max(_comboTimeout, 0.001), 0.0, 1.0), 3.0);

        Point origin = new(_comboAnchor.X + shake.X + _cellWidth, _comboAnchor.Y + shake.Y - (_cellHeight * 1.6));
        if (origin.Y < 2.0)
            origin.Y = _comboAnchor.Y + shake.Y + (_cellHeight * 0.6);

        double width = _comboText.Width * scale;
        Size bounds = AdornedElement.RenderSize;
        if (origin.X + width > bounds.Width)
            origin.X = Math.Max(0.0, bounds.Width - width);

        _comboShift.X = origin.X;
        _comboShift.Y = origin.Y;
        _comboScale.ScaleX = scale;
        _comboScale.ScaleY = scale;

        drawingContext.PushOpacity(Math.Clamp(fade, 0.0, 1.0));
        drawingContext.PushTransform(_comboShift);
        drawingContext.PushTransform(_comboScale);
        drawingContext.DrawText(_comboText, new Point(0.0, 0.0));
        drawingContext.Pop();
        drawingContext.Pop();
        drawingContext.Pop();
    }

    private SolidColorBrush Fill(Color color)
    {
        if (_fills.TryGetValue(color, out SolidColorBrush? brush))
            return brush;

        brush = new SolidColorBrush(color);
        brush.Freeze();
        _fills[color] = brush;
        return brush;
    }

    private Pen Stroke(Color color)
    {
        if (_strokes.TryGetValue(color, out Pen? pen))
            return pen;

        pen = new Pen(Fill(color), 1.6);
        pen.Freeze();
        _strokes[color] = pen;
        return pen;
    }

    private static Color Pick(IReadOnlyList<Color> palette, Random random)
        => palette.Count == 0 ? Colors.White : palette[random.Next(palette.Count)];

    private static Color Rainbow(double hue)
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
