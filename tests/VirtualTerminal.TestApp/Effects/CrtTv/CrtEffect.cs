using System.Windows;
using System.Windows.Media.Effects;

namespace VirtualTerminal.Rendering;

/// <summary>
/// CRT television post-process. On top of the glow, scanline, vignette and rolling scan bar knobs
/// inherited from <see cref="PostProcessEffect"/> it adds barrel curvature with the tube edges cut off, an
/// aperture-grille RGB mask and radial chromatic aberration. With curvature, mask and aberration at
/// zero it degrades to plain bloom.
/// </summary>
/// <example>
/// <code>
/// PostProcess.Attach(terminal, new CrtEffect { Curvature = 0.05, MaskStrength = 0.25 });
/// </code>
/// </example>
public sealed class CrtEffect : PostProcessEffect
{
    private const string ShaderPath = "Effects/CrtTv/Crt.ps";

    /// <summary>
    /// Defines the glass barrel curvature, 0 = flat (shader constant <c>c6</c>). The picture bulges
    /// and the corners fall outside the source, where they are cut off, so anything drawn hard into
    /// the corners of the element disappears behind the tube edge.
    /// </summary>
    public static readonly DependencyProperty CurvatureProperty =
        DependencyProperty.Register(
            nameof(Curvature), typeof(double), typeof(CrtEffect),
            new UIPropertyMetadata(0.05, PixelShaderConstantCallback(6)));

    /// <summary>
    /// Defines the aperture-grille mask depth, 0 = off (shader constant <c>c7</c>).
    /// </summary>
    public static readonly DependencyProperty MaskStrengthProperty =
        DependencyProperty.Register(
            nameof(MaskStrength), typeof(double), typeof(CrtEffect),
            new UIPropertyMetadata(0.25, PixelShaderConstantCallback(7)));

    /// <summary>
    /// Defines how many device pixels one RGB triad covers (shader constant <c>c8</c>).
    /// </summary>
    public static readonly DependencyProperty MaskScaleProperty =
        DependencyProperty.Register(
            nameof(MaskScale), typeof(double), typeof(CrtEffect),
            new UIPropertyMetadata(3.0, PixelShaderConstantCallback(8)));

    /// <summary>
    /// Defines the radial channel split, in UV units, 0 = off (shader constant <c>c9</c>).
    /// </summary>
    public static readonly DependencyProperty AberrationProperty =
        DependencyProperty.Register(
            nameof(Aberration), typeof(double), typeof(CrtEffect),
            new UIPropertyMetadata(0.0015, PixelShaderConstantCallback(9)));

    /// <summary>
    /// Initializes a new instance of the <see cref="CrtEffect"/> class.
    /// </summary>
    public CrtEffect()
        : base(ShaderPath)
    {
        UpdateShaderValue(CurvatureProperty);
        UpdateShaderValue(MaskStrengthProperty);
        UpdateShaderValue(MaskScaleProperty);
        UpdateShaderValue(AberrationProperty);
    }

    /// <summary>
    /// Gets a value indicating whether the compiled shader resource could be resolved.
    /// </summary>
    public static bool IsAvailable => ShaderResource.Load(ShaderPath) is not null;

    /// <summary>
    /// Gets or sets the glass barrel curvature, 0 = flat.
    /// </summary>
    public double Curvature
    {
        get => (double)GetValue(CurvatureProperty);
        set => SetValue(CurvatureProperty, value);
    }

    /// <summary>
    /// Gets or sets the aperture-grille mask depth, 0 = off.
    /// </summary>
    public double MaskStrength
    {
        get => (double)GetValue(MaskStrengthProperty);
        set => SetValue(MaskStrengthProperty, value);
    }

    /// <summary>
    /// Gets or sets how many device pixels one RGB triad covers.
    /// </summary>
    public double MaskScale
    {
        get => (double)GetValue(MaskScaleProperty);
        set => SetValue(MaskScaleProperty, value);
    }

    /// <summary>
    /// Gets or sets the radial channel split in UV units, 0 = off.
    /// </summary>
    public double Aberration
    {
        get => (double)GetValue(AberrationProperty);
        set => SetValue(AberrationProperty, value);
    }
}