using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Stylizes an element into the amber look of the Portal 2 ending credits: deep brown shadows, bronze
/// mid-tones, warm amber highlights, a phosphor glow, a heavy tube vignette, a gentle top-down
/// falloff and the rolling scan bar shared with the other effects. The default palette is measured
/// from a credits still - average colour <c>R79 G50 B16</c>, shadows around <c>#321</c>, lit bronze
/// around <c>#641</c>, nothing reaching white.
/// </summary>
/// <example>
/// <code>
/// PostProcess.Attach(terminal, new PortalEffect(), scanBarPeriod: TimeSpan.FromSeconds(6));
/// </code>
/// </example>
public sealed class PortalEffect : PostProcessEffect
{
    private const string ShaderPath = "Effects/Portal/Portal.ps";

    /// <summary>
    /// Defines how far the picture is collapsed onto the amber ramp, 0 = untouched colour
    /// (shader constant <c>c6</c>).
    /// </summary>
    public static readonly DependencyProperty AmberProperty =
        DependencyProperty.Register(
            nameof(Amber), typeof(double), typeof(PortalEffect),
            new UIPropertyMetadata(0.9, PixelShaderConstantCallback(6)));

    /// <summary>
    /// Defines the exposure applied before the ramp, which lifts terminal text out of the reference's
    /// own low key (shader constant <c>c7</c>).
    /// </summary>
    public static readonly DependencyProperty ExposureProperty =
        DependencyProperty.Register(
            nameof(Exposure), typeof(double), typeof(PortalEffect),
            new UIPropertyMetadata(1.15, PixelShaderConstantCallback(7)));

    /// <summary>
    /// Defines how much the top of the frame is darkened, 0 = even (shader constant <c>c8</c>).
    /// </summary>
    public static readonly DependencyProperty FalloffProperty =
        DependencyProperty.Register(
            nameof(Falloff), typeof(double), typeof(PortalEffect),
            new UIPropertyMetadata(0.25, PixelShaderConstantCallback(8)));

    /// <summary>
    /// Defines the colour black maps onto: the reference's shadow cluster <c>#321</c> scaled down to
    /// what a fully unlit pixel looks like in frame (shader constant <c>c9</c>).
    /// </summary>
    public static readonly DependencyProperty ShadowColorProperty =
        DependencyProperty.Register(
            nameof(ShadowColor), typeof(Color), typeof(PortalEffect),
            new UIPropertyMetadata(Color.FromRgb(0x0D, 0x07, 0x03), PixelShaderConstantCallback(9)));

    /// <summary>
    /// Defines the colour white maps onto: the reference's lit bronze <c>#641</c> extrapolated to full
    /// brightness along its own hue, <c>#FFB342</c> (shader constant <c>c10</c>).
    /// </summary>
    public static readonly DependencyProperty HighlightColorProperty =
        DependencyProperty.Register(
            nameof(HighlightColor), typeof(Color), typeof(PortalEffect),
            new UIPropertyMetadata(Color.FromRgb(0xFF, 0xB3, 0x42), PixelShaderConstantCallback(10)));

    /// <summary>
    /// Initializes a new instance of the <see cref="PortalEffect"/> class with the glow, vignette and
    /// falloff the reference frame has.
    /// </summary>
    public PortalEffect()
        : base(ShaderPath)
    {
        Intensity = 1.8;
        Radius = 10.0;
        Threshold = 0.35;
        ScanlineStrength = 0.0;
        VignetteStrength = 0.6;

        UpdateShaderValue(AmberProperty);
        UpdateShaderValue(ExposureProperty);
        UpdateShaderValue(FalloffProperty);
        UpdateShaderValue(ShadowColorProperty);
        UpdateShaderValue(HighlightColorProperty);
    }

    /// <summary>
    /// Gets a value indicating whether the compiled shader resource could be resolved.
    /// </summary>
    public static bool IsAvailable => ShaderResource.Load(ShaderPath) is not null;

    /// <summary>
    /// Gets or sets how far the picture is collapsed onto the amber ramp, 0 = untouched colour.
    /// </summary>
    public double Amber
    {
        get => (double)GetValue(AmberProperty);
        set => SetValue(AmberProperty, value);
    }

    /// <summary>
    /// Gets or sets the exposure applied before the ramp.
    /// </summary>
    public double Exposure
    {
        get => (double)GetValue(ExposureProperty);
        set => SetValue(ExposureProperty, value);
    }

    /// <summary>
    /// Gets or sets how much the top of the frame is darkened, 0 = even.
    /// </summary>
    public double Falloff
    {
        get => (double)GetValue(FalloffProperty);
        set => SetValue(FalloffProperty, value);
    }

    /// <summary>
    /// Gets or sets the colour black maps onto.
    /// </summary>
    public Color ShadowColor
    {
        get => (Color)GetValue(ShadowColorProperty);
        set => SetValue(ShadowColorProperty, value);
    }

    /// <summary>
    /// Gets or sets the colour white maps onto.
    /// </summary>
    public Color HighlightColor
    {
        get => (Color)GetValue(HighlightColorProperty);
        set => SetValue(HighlightColorProperty, value);
    }
}