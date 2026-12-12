using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Base for the post-process pixel shaders that ship with this assembly. Holds the uniforms the
/// shaders share - a bright-pass glow, scanlines, a vignette and the render surface size - so a
/// subclass only declares what it adds. Nothing in the control refers to these effects: attach one
/// with <see cref="UIElement.Effect"/> or let <see cref="PostProcess.Attach"/> keep the size uniform
/// in sync.
/// </summary>
/// <remarks>
/// The shaders run on the GPU only when <see cref="IsSupported"/> is <c>true</c>; below that WPF
/// falls back to software rendering, which is far too slow for a live terminal. Applying an effect
/// also disables ClearType for the element's text, because the content is rasterized into a texture
/// before the shader runs.
/// </remarks>
public abstract class PostProcessEffect : ShaderEffect
{
    /// <summary>
    /// Defines the input sampler (<c>s0</c>), which is the rendered element.
    /// </summary>
    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(PostProcessEffect), 0);

    /// <summary>
    /// Defines the brightness below which a pixel does not glow (shader constant <c>c0</c>).
    /// </summary>
    public static readonly DependencyProperty ThresholdProperty =
        DependencyProperty.Register(
            nameof(Threshold), typeof(double), typeof(PostProcessEffect),
            new UIPropertyMetadata(0.45, PixelShaderConstantCallback(0)));

    /// <summary>
    /// Defines the glow strength (shader constant <c>c1</c>).
    /// </summary>
    public static readonly DependencyProperty IntensityProperty =
        DependencyProperty.Register(
            nameof(Intensity), typeof(double), typeof(PostProcessEffect),
            new UIPropertyMetadata(1.2, PixelShaderConstantCallback(1)));

    /// <summary>
    /// Defines the glow disc radius in device pixels (shader constant <c>c2</c>).
    /// </summary>
    public static readonly DependencyProperty RadiusProperty =
        DependencyProperty.Register(
            nameof(Radius), typeof(double), typeof(PostProcessEffect),
            new UIPropertyMetadata(7.0, PixelShaderConstantCallback(2)));

    /// <summary>
    /// Defines the scanline darkening, 0 = off (shader constant <c>c3</c>).
    /// </summary>
    public static readonly DependencyProperty ScanlineStrengthProperty =
        DependencyProperty.Register(
            nameof(ScanlineStrength), typeof(double), typeof(PostProcessEffect),
            new UIPropertyMetadata(0.25, PixelShaderConstantCallback(3)));

    /// <summary>
    /// Defines the corner darkening, 0 = off (shader constant <c>c4</c>).
    /// </summary>
    public static readonly DependencyProperty VignetteStrengthProperty =
        DependencyProperty.Register(
            nameof(VignetteStrength), typeof(double), typeof(PostProcessEffect),
            new UIPropertyMetadata(0.3, PixelShaderConstantCallback(4)));

    /// <summary>
    /// Defines the inverse of the render surface size in device pixels (shader constant <c>c5</c>),
    /// which turns the pixel-sized uniforms into shader coordinates. <see cref="PostProcess.Attach"/>
    /// keeps it in sync with the element's size and DPI.
    /// </summary>
    public static readonly DependencyProperty InvSizeProperty =
        DependencyProperty.Register(
            nameof(InvSize), typeof(Vector), typeof(PostProcessEffect),
            new UIPropertyMetadata(new Vector(0.001, 0.001), PixelShaderConstantCallback(5)));

    /// <summary>
    /// Defines the strength of the rolling scan bar, 0 = off (shader constant <c>c11</c>). The bar is
    /// a bright band that sweeps down the picture; on its own, without animating
    /// <see cref="ScanBarPhase"/>, it shows up as a static smear.
    /// </summary>
    public static readonly DependencyProperty ScanBarProperty =
        DependencyProperty.Register(
            nameof(ScanBar), typeof(double), typeof(PostProcessEffect),
            new UIPropertyMetadata(0.0, PixelShaderConstantCallback(11)));

    /// <summary>
    /// Defines the position of the rolling scan bar as a fraction of the height, 0..1 (shader
    /// constant <c>c12</c>). <see cref="PostProcess.Attach"/> can animate it for you.
    /// </summary>
    public static readonly DependencyProperty ScanBarPhaseProperty =
        DependencyProperty.Register(
            nameof(ScanBarPhase), typeof(double), typeof(PostProcessEffect),
            new UIPropertyMetadata(0.0, PixelShaderConstantCallback(12)));

    /// <summary>
    /// Initializes the effect with the shader at <paramref name="shaderPackPath"/>.
    /// </summary>
    /// <param name="shaderPackPath">
    /// Pack resource path relative to the entry application, for example
    /// <c>Effects/Portal/Portal.ps</c>.
    /// </param>
    /// <exception cref="InvalidOperationException">The shader could not be resolved.</exception>
    protected PostProcessEffect(string shaderPackPath)
    {
        PixelShader = ShaderResource.Load(shaderPackPath)
            ?? throw new InvalidOperationException($"The {shaderPackPath} shader could not be loaded.");

        UpdateShaderValue(InputProperty);
        UpdateShaderValue(ThresholdProperty);
        UpdateShaderValue(IntensityProperty);
        UpdateShaderValue(RadiusProperty);
        UpdateShaderValue(ScanlineStrengthProperty);
        UpdateShaderValue(VignetteStrengthProperty);
        UpdateShaderValue(InvSizeProperty);
        UpdateShaderValue(ScanBarProperty);
        UpdateShaderValue(ScanBarPhaseProperty);
    }

    /// <summary>
    /// Gets a value indicating whether pixel shaders run on the GPU (WPF render tier 2). Below that
    /// the effect still applies, but WPF runs it in software.
    /// </summary>
    public static bool IsSupported
    {
        get
        {
            try
            {
                return (RenderCapability.Tier >> 16) >= 2;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Gets or sets the rendered element used as the shader input.
    /// </summary>
    public Brush? Input
    {
        get => (Brush?)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    /// <summary>
    /// Gets or sets the brightness below which a pixel does not glow.
    /// </summary>
    public double Threshold
    {
        get => (double)GetValue(ThresholdProperty);
        set => SetValue(ThresholdProperty, value);
    }

    /// <summary>
    /// Gets or sets the glow strength.
    /// </summary>
    public double Intensity
    {
        get => (double)GetValue(IntensityProperty);
        set => SetValue(IntensityProperty, value);
    }

    /// <summary>
    /// Gets or sets the glow disc radius in device pixels.
    /// </summary>
    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    /// <summary>
    /// Gets or sets the scanline darkening, 0 = off.
    /// </summary>
    public double ScanlineStrength
    {
        get => (double)GetValue(ScanlineStrengthProperty);
        set => SetValue(ScanlineStrengthProperty, value);
    }

    /// <summary>
    /// Gets or sets the corner darkening, 0 = off.
    /// </summary>
    public double VignetteStrength
    {
        get => (double)GetValue(VignetteStrengthProperty);
        set => SetValue(VignetteStrengthProperty, value);
    }

    /// <summary>
    /// Gets or sets the inverse of the render surface size in device pixels.
    /// </summary>
    public Vector InvSize
    {
        get => (Vector)GetValue(InvSizeProperty);
        set => SetValue(InvSizeProperty, value);
    }

    /// <summary>
    /// Gets or sets the strength of the rolling scan bar, 0 = off.
    /// </summary>
    public double ScanBar
    {
        get => (double)GetValue(ScanBarProperty);
        set => SetValue(ScanBarProperty, value);
    }

    /// <summary>
    /// Gets or sets the position of the rolling scan bar as a fraction of the height, 0..1.
    /// </summary>
    public double ScanBarPhase
    {
        get => (double)GetValue(ScanBarPhaseProperty);
        set => SetValue(ScanBarPhaseProperty, value);
    }
}