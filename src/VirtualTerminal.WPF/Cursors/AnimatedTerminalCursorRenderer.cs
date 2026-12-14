using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using VirtualTerminal.Enums;
using VirtualTerminal.Rendering;

namespace VirtualTerminal.Cursors;

/// <summary>
/// Cursor visual that glides from its previous cell to the new one. Near moves (typing, arrow
/// keys) animate: the cursor shape is drawn at both the previous cell (A) and the target cell (B),
/// joined by the convex hull of both cells, and A interpolates toward B with a cosine ease-in-out
/// over <see cref="AnimationDuration"/>. Far jumps (newline, prompt redraws, absolute cursor
/// positioning) teleport, so the cursor never sweeps through transient positions. The cursor is
/// drawn in the color inverse of <see cref="TerminalCursorRenderer.BackgroundColor"/>
/// (difference-style; per-pixel invert blending is not available on <see cref="DrawingContext"/>).
/// Steady (no blink); combine with a private blink timer if wanted — see
/// <see cref="DefaultTerminalCursorRenderer"/>.
/// </summary>
public sealed class AnimatedTerminalCursorRenderer : TerminalCursorRenderer
{
    private readonly DispatcherTimer _timer;

    private Rect _start;
    private Rect _target;
    private DateTime _animationStartUtc;
    private bool _hasTarget;
    private bool _animating;

    /// <summary>
    /// How long the glide from A to B takes.
    /// </summary>
    public TimeSpan AnimationDuration { get; set; } = TimeSpan.FromMilliseconds(120);

    /// <summary>
    /// How often does timer kicks the renderer.
    /// </summary>
    public TimeSpan FrameInterval { get; set; } = TimeSpan.FromMilliseconds(32);

    /// <summary>
    /// Maximum cell distance that still glides. Moves farther than this (in cells, Manhattan
    /// metric) teleport instead: newline + prompt redraws arrive as separate decode chunks and
    /// would otherwise make the cursor sweep through transient positions (line start) on its way
    /// to the new prompt end. Typing stays a stream of small glides. No timer involved.
    /// </summary>
    public double MaxGlideCells { get; set; } = -1;

    private Color _brushSource;
    private SolidColorBrush? _brush;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnimatedTerminalCursorRenderer"/> class.
    /// </summary>
    public AnimatedTerminalCursorRenderer()
    {
        _timer = new DispatcherTimer(FrameInterval, DispatcherPriority.Background, OnTick, Dispatcher.CurrentDispatcher);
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
    public override void MoveTo(Rect cellRect)
    {
        if (!_hasTarget)
        {
            // First positioning: snap, nothing to glide from.
            _start = _target = cellRect;
            _hasTarget = true;
            return;
        }

        if (MaxGlideCells > 0)
        {
            // Far jump (newline, prompt redraw, absolute cursor positioning): teleport straight to
            // the destination instead of sweeping through transient intermediate positions.
            double cellW = _target.Width;
            double cellH = _target.Height;
            double dxCells = cellW > 0 ? Math.Abs(cellRect.X - _target.X) / cellW : double.MaxValue;
            double dyCells = cellH > 0 ? Math.Abs(cellRect.Y - _target.Y) / cellH : double.MaxValue;

            if (dxCells + dyCells > MaxGlideCells)
            {
                _timer.Stop();
                _start = _target = cellRect;
                _animating = false;
                TerminalControl?.InvalidateVisual();
                return;
            }
        }

        // Chained move mid-glide: start the new animation from the current interpolated
        // position so the cursor never jumps backwards.
        _start = _animating ? Interpolate(_start, _target, Ease(Progress())) : _target;
        _target = cellRect;
        _animationStartUtc = DateTime.UtcNow;
        _animating = true;
        _timer.Start();

        // Draw A, B and the swept region immediately rather than waiting for the next tick.
        TerminalControl?.InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void RenderCore(DrawingContext context)
    {
        if (!_hasTarget)
            return;

        Brush brush = CursorBrush();

        if (_animating)
        {
            Rect current = Interpolate(_start, _target, Ease(Progress()));
            Rect a = GetShapeRect(current, Shape);
            Rect b = GetShapeRect(_target, Shape);
            DrawSweptRegion(context, a, b, brush);
            DrawShape(context, a, brush);
            DrawShape(context, b, brush);
        }
        else
        {
            DrawShape(context, GetShapeRect(_target, Shape), brush);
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
            TerminalControl?.InvalidateVisual();
    }


    private double Progress() =>
        _animating ? Math.Min(1.0, (DateTime.UtcNow - _animationStartUtc) / AnimationDuration) : 1.0;

    private static double Ease(double t) =>
        (1 - Math.Cos(Math.PI * t)) / 2;

    private static Rect Interpolate(Rect a, Rect b, double t) => new(
        a.X + (b.X - a.X) * t,
        a.Y + (b.Y - a.Y) * t,
        a.Width + (b.Width - a.Width) * t,
        a.Height + (b.Height - a.Height) * t);

    private Brush CursorBrush()
    {
        if (_brush is null || _brushSource != BackgroundColor)
        {
            _brushSource = BackgroundColor;
            _brush = new SolidColorBrush(Invert(BackgroundColor));
        }

        return _brush;
    }

    private static Color Invert(Color c) =>
        Color.FromArgb(255, (byte)~c.R, (byte)~c.G, (byte)~c.B);

    private static Rect GetShapeRect(Rect cell, CursorShape shape) => shape switch
    {
        CursorShape.Block => cell,
        CursorShape.Underline => new Rect(
            cell.X,
            cell.Y + cell.Height - Math.Max(2, cell.Height * 0.15),
            cell.Width,
            Math.Max(2, cell.Height * 0.15)),
        CursorShape.Bar => new Rect(
            cell.X,
            cell.Y,
            Math.Max(2, cell.Width * 0.15),
            cell.Height),
        _ => cell,
    };

    private static void DrawShape(DrawingContext context, Rect shapeRect, Brush brush)
    {
        context.DrawRectangle(brush, null, shapeRect);
    }

    /// <summary>
    /// Fills the quadrilateral swept between the A and B cursor rectangles.
    /// </summary>
    private static void DrawSweptRegion(DrawingContext context, Rect from, Rect to, Brush brush)
    {
        // Fill the convex hull of both cells' corners. Coupling only the facing edges leaves gaps for
        // diagonal and vertical moves, so all eight corners go in and the hull covers the whole path.
        Span<Point> points = stackalloc Point[8];
        AddCorners(points[..4], from);
        AddCorners(points[4..], to);
        SortByXThenY(points);

        Span<Point> hull = stackalloc Point[16];
        int count = BuildConvexHull(points, hull);
        if (count < 3)
            return;

        StreamGeometry geometry = new StreamGeometry();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            ctx.BeginFigure(hull[0], isFilled: true, isClosed: true);
            for (int i = 1; i < count; i++)
                ctx.LineTo(hull[i], isStroked: false, isSmoothJoin: false);
        }

        context.DrawGeometry(brush, null, geometry);
    }

    private static void AddCorners(Span<Point> target, Rect rect)
    {
        target[0] = new Point(rect.X, rect.Y);
        target[1] = new Point(rect.Right, rect.Y);
        target[2] = new Point(rect.Right, rect.Bottom);
        target[3] = new Point(rect.X, rect.Bottom);
    }

    private static void SortByXThenY(Span<Point> points)
    {
        for (int i = 1; i < points.Length; i++)
        {
            Point key = points[i];
            int j = i - 1;
            while (j >= 0 && (points[j].X > key.X || (points[j].X == key.X && points[j].Y > key.Y)))
            {
                points[j + 1] = points[j];
                j--;
            }

            points[j + 1] = key;
        }
    }

    private static int BuildConvexHull(ReadOnlySpan<Point> points, Span<Point> hull)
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

    private static double Cross(Point origin, Point a, Point b)
        => (a.X - origin.X) * (b.Y - origin.Y) - (a.Y - origin.Y) * (b.X - origin.X);
}
