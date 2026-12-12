using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Optional hook-up for the post-process effects shipped in this namespace. Attaches an effect to
/// any <see cref="FrameworkElement"/>, keeps its <see cref="PostProcessEffect.InvSize"/> uniform in
/// step with the element's size and DPI, and leaves the element alone once the host calls
/// <see cref="Detach"/>. Nothing in the terminal control refers to this class: it is opt-in.
/// </summary>
/// <example>
/// <code>
/// PostProcess.Attach(terminal, new CrtEffect { Curvature = 0.05 });
/// </code>
/// </example>
public static class PostProcess
{
    private static readonly ConditionalWeakTable<FrameworkElement, PostProcessEffect> Attached = [];

    /// <summary>
    /// Applies <paramref name="effect"/> to <paramref name="element"/> and tracks the element's size.
    /// Any effect previously attached to the element is detached first.
    /// </summary>
    /// <param name="element">The element to shade.</param>
    /// <param name="effect">The effect to apply.</param>
    /// <param name="scanBarPeriod">
    /// When set, the effect's rolling scan bar is switched on at a subtle strength and its phase is
    /// animated over this period with a WPF animation clock. A moving bar keeps the element
    /// re-rendering every frame, so leave it <c>null</c> for a still picture.
    /// </param>
    public static void Attach(FrameworkElement element, PostProcessEffect effect, TimeSpan? scanBarPeriod = null)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(effect);

        Detach(element);

        Attached.Add(element, effect);

        element.Effect = effect;
        element.SizeChanged += OnElementSizeChanged;
        element.LayoutUpdated += OnElementLayoutUpdated;

        UpdateInvSize(element, effect);

        if (scanBarPeriod is { } period && period > TimeSpan.Zero)
        {
            if (effect.ScanBar <= 0)
                effect.ScanBar = 0.12;

            effect.BeginAnimation(
                PostProcessEffect.ScanBarPhaseProperty,
                new DoubleAnimation(0.0, 1.0, period) { RepeatBehavior = RepeatBehavior.Forever });
        }
    }

    /// <summary>
    /// Removes the effect attached to <paramref name="element"/>, if any.
    /// </summary>
    /// <param name="element">The element to clear.</param>
    public static void Detach(FrameworkElement element)
    {
        ArgumentNullException.ThrowIfNull(element);

        if (!Attached.TryGetValue(element, out PostProcessEffect? effect))
            return;

        Attached.Remove(element);

        element.SizeChanged -= OnElementSizeChanged;
        element.LayoutUpdated -= OnElementLayoutUpdated;
        effect.BeginAnimation(PostProcessEffect.ScanBarPhaseProperty, null);

        if (ReferenceEquals(element.Effect, effect))
            element.Effect = null;
    }

    /// <summary>
    /// Determines whether an effect attached through <see cref="Attach"/> is still on
    /// <paramref name="element"/>.
    /// </summary>
    /// <param name="element">The element to inspect.</param>
    /// <returns><see langword="true"/> when an effect is attached.</returns>
    public static bool IsAttached(FrameworkElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return Attached.TryGetValue(element, out _);
    }

    private static void OnElementSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement element)
            Refresh(element);
    }

    private static void OnElementLayoutUpdated(object? sender, EventArgs e)
    {
        if (sender is FrameworkElement element)
            Refresh(element);
    }

    private static void Refresh(FrameworkElement element)
    {
        if (Attached.TryGetValue(element, out PostProcessEffect? effect))
            UpdateInvSize(element, effect);
    }

    private static void UpdateInvSize(FrameworkElement element, PostProcessEffect effect)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(element);
        double width = Math.Max(1, element.ActualWidth * dpi.DpiScaleX);
        double height = Math.Max(1, element.ActualHeight * dpi.DpiScaleY);

        // Assignment is a no-op while the value is unchanged, so the layout hook stays cheap.
        effect.InvSize = new Vector(1.0 / width, 1.0 / height);
    }
}