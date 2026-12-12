using System.Windows.Media.Effects;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Bloom and shading post-process. WPF renders the element into an intermediate surface and runs
/// <c>Bloom.ps</c> over it: the scene is bright-passed, a 12-tap golden-angle disc gathers the glow,
/// the glow is added back over the untouched scene, and optional scanlines and a vignette are applied.
/// </summary>
/// <example>
/// <code>
/// terminal.Effect = new BloomEffect { Intensity = 1.5 };
/// PostProcess.Attach(terminal, effect);   // keeps the size uniform in sync
/// </code>
/// </example>
public sealed class BloomEffect : PostProcessEffect
{
    private const string ShaderPath = "Effects/Bloom/Bloom.ps";

    /// <summary>
    /// Initializes a new instance of the <see cref="BloomEffect"/> class.
    /// </summary>
    public BloomEffect()
        : base(ShaderPath)
    {
    }

    /// <summary>
    /// Gets a value indicating whether the compiled shader resource could be resolved.
    /// </summary>
    public static bool IsAvailable => ShaderResource.Load(ShaderPath) is not null;
}