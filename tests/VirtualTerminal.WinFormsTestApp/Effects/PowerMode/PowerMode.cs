using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using VirtualTerminal;

namespace VirtualTerminal.WinFormsTestApp.Effects;

/// <summary>
/// Optional "Activate Power Mode" for the WinForms <see cref="TerminalControl"/>, in the spirit of
/// the VS Code extension: a keystroke shakes the terminal, throws particles and an explosion mark
/// out of the caret and bumps a combo counter. The shake shifts
/// <see cref="TerminalControl.ContentOffset"/>; the fireworks are painted through
/// <see cref="TerminalControl.OverlayPaint"/>. Only characters that write something feed the combo;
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
    private readonly Particle[] _particles;
    private readonly Blast[] _blasts = new Blast[8];
    private readonly Random _random = new();
    private readonly Stopwatch _clock = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private readonly SolidBrush _brush = new(Color.White);
    private readonly Pen _pen = new(Color.White, 1.6f);

    private Font? _comboFont;
    private string _comboText = string.Empty;
    private int _comboTextValue = -1;
    private double _comboTextSize;
    private double _comboTimeout = 1.2;
    private int _nextParticle;
    private int _nextBlast;
    private int _combo;
    private double _comboAge;
    private double _comboPulse;
    private bool _comboVisible;
    private PointF _comboAnchor;
    private double _cellWidth = 8.0;
    private double _cellHeight = 16.0;

    private bool _attached;
    private bool _animating;
    private double _shakeAmplitude;

    private PowerMode(TerminalControl control, PowerModeOptions options)
    {
        _control = control;
        _options = options;
        _particles = new Particle[Math.Max(16, options.MaxParticles)];
        _timer.Tick += OnFrame;
    }

    /// <summary>
    /// Gets the palette used when <see cref="PowerModeOptions.Palette"/> is left alone.
    /// </summary>
    public static IReadOnlyList<Color> DefaultPalette { get; } =
    [
        Color.FromArgb(0xFF, 0x4D, 0x4D),
        Color.FromArgb(0xFF, 0xA6, 0x2B),
        Color.FromArgb(0xFF, 0xE1, 0x38),
        Color.FromArgb(0x6B, 0xE5, 0x6B),
        Color.FromArgb(0x3E, 0xD8, 0xE0),
        Color.FromArgb(0x4D, 0x8C, 0xFF),
        Color.FromArgb(0xB2, 0x6B, 0xFF),
        Color.FromArgb(0xFF, 0x5F, 0xC8),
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

        if (_control.InvokeRequired)
        {
            _control.BeginInvoke((Action)Hit);
            return;
        }

        HitCore(_control.CaretBounds, countCombo: true);
    }

    /// <summary>
    /// Stops listening, removes the fireworks and resets the content offset. Idempotent.
    /// </summary>
    public void Detach()
    {
        if (!_attached)
            return;

        _attached = false;
        _timer.Stop();
        _timer.Dispose();

        _control.KeyDown -= OnKeyDown;
        _control.KeyPress -= OnKeyPress;
        _control.OverlayPaint -= OnOverlayPaint;

        _control.ContentOffset = Point.Empty;
        _comboFont?.Dispose();
        _comboFont = null;
        _brush.Dispose();
        _pen.Dispose();
        _control.Invalidate();
    }

    /// <inheritdoc />
    public void Dispose() => Detach();

    private void Hook()
    {
        _attached = true;
        _control.KeyDown += OnKeyDown;
        _control.KeyPress += OnKeyPress;
        _control.OverlayPaint += OnOverlayPaint;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Back:
                HitCore(ErasedCell(), countCombo: false);
                break;
            case Keys.Delete:
                HitCore(_control.CaretBounds, countCombo: false);
                break;
            case Keys.Enter:
                HitCore(_control.CaretBounds, countCombo: true);
                break;
        }
    }

    private void OnKeyPress(object? sender, KeyPressEventArgs e)
    {
        if (char.IsControl(e.KeyChar))
            return;

        HitCore(_control.CaretBounds, !char.IsWhiteSpace(e.KeyChar));
    }

    private RectangleF? ErasedCell()
    {
        if (_control.CaretBounds is not { } caret)
            return null;

        SizeF cell = _control.CellSize;
        float column = caret.X - _control.Padding.Left;
        return cell.Width > 0.0f && column >= cell.Width
            ? new RectangleF(caret.X - cell.Width, caret.Y, caret.Width, caret.Height)
            : caret;
    }

    private void HitCore(RectangleF? caret, bool countCombo)
    {
        if (!_attached)
            return;

        if (_options.ShakeEnabled)
            _shakeAmplitude = Math.Min(_options.ShakeMax, _shakeAmplitude + _options.ShakeIntensity);

        SpawnBurst(caret, countCombo, _options);

        if (_animating)
            return;

        _animating = true;
        _clock.Restart();
        _timer.Start();
        _control.Invalidate();
    }

    private void SpawnBurst(RectangleF? caret, bool countCombo, PowerModeOptions options)
    {
        _comboTimeout = options.ComboTimeout.TotalSeconds;

        if (caret is not { } cell)
            return;

        PointF center = new(cell.X + (cell.Width / 2.0f), cell.Y + (cell.Height / 2.0f));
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
            Color = Color.FromArgb(0xFF, 0xF3, 0xD0),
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

    private void Spawn(PointF center, PowerModeOptions options)
    {
        const double Spread = 0.65;

        double angle = _random.NextDouble() * Math.PI * 2.0;
        double speed = options.ParticleSpeed * (1.0 - (Spread * _random.NextDouble()));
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

    private void OnFrame(object? sender, EventArgs e)
    {
        double dt = _clock.Elapsed.TotalSeconds;
        _clock.Restart();
        dt = Math.Clamp(dt, 0.0, 0.1);

        bool alive = UpdateParticles(dt, _options);
        alive |= UpdateShake(dt);

        if (alive)
        {
            _control.Invalidate();
            return;
        }

        _timer.Stop();
        _animating = false;
        _control.Invalidate();
    }

    private bool UpdateParticles(double dt, PowerModeOptions options)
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

    private bool UpdateShake(double dt)
    {
        if (_shakeAmplitude <= 0.0)
            return false;

        _shakeAmplitude *= Math.Exp(-_options.ShakeDecay * dt);

        if (_shakeAmplitude < MinShake)
        {
            _shakeAmplitude = 0.0;
            _control.ContentOffset = Point.Empty;
            return false;
        }

        int x = (int)Math.Round(((_random.NextDouble() * 2.0) - 1.0) * _shakeAmplitude);
        int y = (int)Math.Round(((_random.NextDouble() * 2.0) - 1.0) * _shakeAmplitude);
        _control.ContentOffset = new Point(x, y);
        return true;
    }

    private void OnOverlayPaint(object? sender, PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;

        for (int i = 0; i < _particles.Length; i++)
        {
            ref Particle particle = ref _particles[i];
            if (particle.Life <= 0.0)
                continue;

            double fade = particle.Life / particle.MaxLife;
            double side = particle.Size * (0.35 + (0.65 * fade));
            int alpha = (int)Math.Round(Math.Clamp(fade, 0.0, 1.0) * 255.0);
            _brush.Color = Color.FromArgb(alpha, particle.Color);
            graphics.FillRectangle(
                _brush,
                (float)(particle.X - (side / 2.0)),
                (float)(particle.Y - (side / 2.0)),
                (float)side,
                (float)side);
        }

        for (int i = 0; i < _blasts.Length; i++)
            DrawBlast(graphics, in _blasts[i]);

        if (_comboVisible)
            DrawCombo(graphics);
    }

    private void DrawBlast(Graphics graphics, in Blast blast)
    {
        if (blast.MaxAge <= 0.0 || blast.Age >= blast.MaxAge)
            return;

        double progress = blast.Age / blast.MaxAge;
        double radius = blast.Radius * (0.3 + (0.7 * progress));
        int alpha = (int)Math.Round((1.0 - progress) * 0.9 * 255.0);
        _pen.Color = Color.FromArgb(alpha, blast.Color);

        float x = (float)blast.X;
        float y = (float)blast.Y;
        graphics.DrawEllipse(_pen, x - (float)radius, y - (float)radius, (float)(radius * 2.0), (float)(radius * 2.0));
        graphics.DrawEllipse(
            _pen,
            x - (float)(radius * 0.45),
            y - (float)(radius * 0.45),
            (float)(radius * 0.9),
            (float)(radius * 0.9));

        float spoke = (float)(radius * 1.3);
        graphics.DrawLine(_pen, x - spoke, y, x + spoke, y);
        graphics.DrawLine(_pen, x, y - spoke, x, y + spoke);
    }

    private void DrawCombo(Graphics graphics)
    {
        int combo = Math.Max(1, _combo);
        double size = Math.Max(11.0, _cellHeight * 0.95);

        if (_comboFont is null || _comboTextValue != combo || Math.Abs(_comboTextSize - size) > 0.01)
        {
            _comboTextValue = combo;
            _comboTextSize = size;
            _comboText = $"COMBO x{combo}";
            _comboFont?.Dispose();
            _comboFont = new Font("Segoe UI", (float)size, FontStyle.Bold, GraphicsUnit.Pixel);
        }

        if (_comboFont is null)
            return;

        double scale = (1.0 + (Math.Min(combo, 20) * 0.025)) * (1.0 + _comboPulse);
        double fade = 1.0 - Math.Pow(Math.Clamp(_comboAge / Math.Max(_comboTimeout, 0.001), 0.0, 1.0), 3.0);

        float originX = (float)(_comboAnchor.X + _cellWidth);
        float originY = (float)(_comboAnchor.Y - (_cellHeight * 1.6));
        if (originY < 2.0f)
            originY = (float)(_comboAnchor.Y + (_cellHeight * 0.6));

        Size textSize = TextRenderer.MeasureText(_comboText, _comboFont);
        float width = (float)(textSize.Width * scale);
        Size bounds = _control.ClientSize;
        if (originX + width > bounds.Width)
            originX = Math.Max(0.0f, bounds.Width - width);

        _brush.Color = Color.FromArgb((int)Math.Round(Math.Clamp(fade, 0.0, 1.0) * 255.0), Rainbow(combo * 0.07));

        GraphicsState state = graphics.Save();
        graphics.TranslateTransform(originX, originY);
        graphics.ScaleTransform((float)scale, (float)scale);
        TextRenderer.DrawText(
            graphics,
            _comboText,
            _comboFont,
            Point.Empty,
            Color.FromArgb((int)Math.Round(Math.Clamp(fade, 0.0, 1.0) * 255.0), Rainbow(combo * 0.07)),
            Color.Transparent,
            TextFormatFlags.NoPadding);
        graphics.Restore(state);
    }

    private Color Pick(IReadOnlyList<Color> palette)
        => palette.Count == 0 ? Color.White : palette[_random.Next(palette.Count)];

    private static Color Rainbow(double hue)
    {
        double sector = (hue - Math.Floor(hue)) * 6.0;
        int index = (int)sector;
        double fraction = sector - index;
        int up = 255;
        int down = (int)(255.0 * (1.0 - fraction));
        int rising = (int)(255.0 * fraction);

        return index switch
        {
            0 => Color.FromArgb(up, rising, 0),
            1 => Color.FromArgb(down, up, 0),
            2 => Color.FromArgb(0, up, rising),
            3 => Color.FromArgb(0, down, up),
            4 => Color.FromArgb(rising, 0, up),
            _ => Color.FromArgb(up, 0, down),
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