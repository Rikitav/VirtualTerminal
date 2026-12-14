using System.Drawing;
using VirtualTerminal.Enums;
using VirtualTerminal.Rendering;
using DrawingColor = System.Drawing.Color;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace VirtualTerminal.Cursors;

/// <summary>
/// Cursor visual that glides from its previous cell to the new one. Near moves (typing, arrow keys)
/// animate: the cursor shape is drawn at both the previous cell (A) and the target cell (B), joined
/// by the convex hull of both cells, and A interpolates toward B with a cosine ease-in-out over
/// <see cref="AnimationDuration"/>. Far jumps (newline, prompt redraws, absolute cursor positioning)
/// can teleport instead via <see cref="MaxGlideCells"/>, so the cursor never sweeps through transient
/// positions. The cursor is drawn in the color inverse of
/// <see cref="TerminalCursorRenderer.BackgroundColor"/>. Steady (no blink); combine with a private
/// blink timer if wanted - see <see cref="DefaultTerminalCursorRenderer"/>.
/// </summary>
public sealed class AnimatedTerminalCursorRenderer : TerminalCursorRenderer
{
    private readonly WinFormsTimer _timer;

    private RectangleF _start;
    private RectangleF _target;
    private DateTime _animationStartUtc;
    private bool _hasTarget;
    private bool _animating;

    private DrawingColor _brushSource;
    private SolidBrush? _brush;

    /// <summary>
    /// How long the glide from A to B takes.
    /// </summary>
    public TimeSpan AnimationDuration { get; set; } = TimeSpan.FromMilliseconds(120);

    /// <summary>
    /// How often the frame timer kicks the renderer.
    /// </summary>
    public TimeSpan FrameInterval { get; set; } = TimeSpan.FromMilliseconds(32);

    /// <summary>
    /// Maximum cell distance that still glides. Moves farther than this (in cells, Manhattan metric)
    /// teleport instead: newline + prompt redraws arrive as separate decode chunks and would otherwise
    /// make the cursor sweep through transient positions (line start) on its way to the new prompt end.
    /// Typing stays a stream of small glides. Negative disables the limit.
    /// </summary>
    public double MaxGlideCells { get; set; } = -1;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnimatedTerminalCursorRenderer"/> class.
    /// </summary>
    public AnimatedTerminalCursorRenderer()
    {
        _timer = new WinFormsTimer { Interval = (int)FrameInterval.TotalMilliseconds };
        _timer.Tick += OnTick;
    }

    /// <inheritdoc/>
    public override void Attach(TerminalControl control)
    {
        base.Attach(control);
        _hasTarget = false;
        _animating = false;
    }

    /// <inheritdoc/>
    public override void Detach()
    {
        _timer.Stop();
        base.Detach();
    }

    /// <inheritdoc/>
    public override void MoveTo(RectangleF cellRect)
    {
        if (!_hasTarget)
        {
            _start = _target = cellRect;
            _hasTarget = true;
            return;
        }

        if (MaxGlideCells > 0)
        {
            float cellW = _target.Width;
            float cellH = _target.Height;
            double dxCells = cellW > 0 ? Math.Abs(cellRect.X - _target.X) / cellW : double.MaxValue;
            double dyCells = cellH > 0 ? Math.Abs(cellRect.Y - _target.Y) / cellH : double.MaxValue;

            if (dxCells + dyCells > MaxGlideCells)
            {
                _timer.Stop();
                _start = _target = cellRect;
                _animating = false;
                TerminalControl?.Invalidate();
                return;
            }
        }

        _start = _animating ? Interpolate(_start, _target, Ease(Progress())) : _target;
        _target = cellRect;
        _animationStartUtc = DateTime.UtcNow;
        _animating = true;
        _timer.Start();

        TerminalControl?.Invalidate();
    }

    /// <inheritdoc/>
    protected override void RenderCore(Graphics graphics)
    {
        if (!_hasTarget)
            return;

        SolidBrush brush = CursorBrush();

        if (_animating)
        {
            RectangleF current = Interpolate(_start, _target, Ease(Progress()));
            RectangleF a = GetShapeRect(current, Shape);
            RectangleF b = GetShapeRect(_target, Shape);
            FillSweptRegion(graphics, a, b, brush);
            graphics.FillRectangle(brush, a);
            graphics.FillRectangle(brush, b);
        }
        else
        {
            graphics.FillRectangle(brush, GetShapeRect(_target, Shape));
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (Progress() >= 1.0)
        {
            _animating = false;
            _timer.Stop();
        }

        // A hidden cursor is not drawn, so there is nothing to repaint while it glides.
        if (IsCursorVisible)
            TerminalControl?.Invalidate();
    }

    private double Progress() =>
        _animating ? Math.Min(1.0, (DateTime.UtcNow - _animationStartUtc) / AnimationDuration) : 1.0;

    private static double Ease(double t) =>
        (1 - Math.Cos(Math.PI * t)) / 2;

    private static RectangleF Interpolate(RectangleF a, RectangleF b, double t) => new(
        a.X + (b.X - a.X) * (float)t,
        a.Y + (b.Y - a.Y) * (float)t,
        a.Width + (b.Width - a.Width) * (float)t,
        a.Height + (b.Height - a.Height) * (float)t);

    private SolidBrush CursorBrush()
    {
        if (_brush is null || _brushSource != BackgroundColor)
        {
            _brushSource = BackgroundColor;
            _brush?.Dispose();
            _brush = new SolidBrush(Invert(BackgroundColor));
        }

        return _brush;
    }

    private static DrawingColor Invert(DrawingColor c) =>
        DrawingColor.FromArgb(255, (byte)~c.R, (byte)~c.G, (byte)~c.B);

    private static void FillSweptRegion(Graphics graphics, RectangleF from, RectangleF to, SolidBrush brush)
    {
        Span<PointF> points = stackalloc PointF[8];
        AddCorners(points[..4], from);
        AddCorners(points[4..], to);
        SortByXThenY(points);

        Span<PointF> hull = stackalloc PointF[16];
        int count = BuildConvexHull(points, hull);
        if (count < 3)
            return;

        PointF[] polygon = new PointF[count];
        hull[..count].CopyTo(polygon);
        graphics.FillPolygon(brush, polygon);
    }

    private static void AddCorners(Span<PointF> target, RectangleF rect)
    {
        target[0] = new PointF(rect.X, rect.Y);
        target[1] = new PointF(rect.Right, rect.Y);
        target[2] = new PointF(rect.Right, rect.Bottom);
        target[3] = new PointF(rect.X, rect.Bottom);
    }

    private static void SortByXThenY(Span<PointF> points)
    {
        for (int i = 1; i < points.Length; i++)
        {
            PointF key = points[i];
            int j = i - 1;
            while (j >= 0 && (points[j].X > key.X || (points[j].X == key.X && points[j].Y > key.Y)))
            {
                points[j + 1] = points[j];
                j--;
            }

            points[j + 1] = key;
        }
    }

    private static int BuildConvexHull(ReadOnlySpan<PointF> points, Span<PointF> hull)
    {
        int k = 0;
        for (int i = 0; i < points.Length; i++)
        {
            while (k >= 2 && Cross(hull[k - 2], hull[k - 1], points[i]) <= 0)
                k--;

            hull[k++] = points[i];
        }

        int lower = k + 1;
        for (int i = points.Length - 2; i >= 0; i--)
        {
            while (k >= lower && Cross(hull[k - 2], hull[k - 1], points[i]) <= 0)
                k--;

            hull[k++] = points[i];
        }

        return k - 1;
    }

    private static double Cross(PointF origin, PointF a, PointF b)
        => (a.X - origin.X) * (b.Y - origin.Y) - (a.Y - origin.Y) * (b.X - origin.X);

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