using System.Windows.Media;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Tuning for <see cref="PowerMode"/>. Every value has a usable default, so
/// <c>PowerMode.Attach(terminal)</c> is enough to arm the whole thing.
/// </summary>
public sealed record PowerModeOptions
{
    /// <summary>
    /// Gets a value indicating whether the terminal shakes on every hit. Defaults to
    /// <see langword="true"/>.
    /// </summary>
    public bool ShakeEnabled { get; init; } = true;

    /// <summary>
    /// Gets the shake amplitude added per hit, in device-independent pixels. Defaults to 3.
    /// </summary>
    public double ShakeIntensity { get; init; } = 3.0;

    /// <summary>
    /// Gets the shake amplitude ceiling, so a burst of typing stays readable. Defaults to 8.
    /// </summary>
    public double ShakeMax { get; init; } = 8.0;

    /// <summary>
    /// Gets how quickly the shake dies down, in reciprocal seconds. Defaults to 16.
    /// </summary>
    public double ShakeDecay { get; init; } = 16.0;

    /// <summary>
    /// Gets the number of particles spawned per hit. Defaults to 12.
    /// </summary>
    public int ParticlesPerHit { get; init; } = 12;

    /// <summary>
    /// Gets the particle launch speed in device-independent pixels per second. Defaults to 260.
    /// </summary>
    public double ParticleSpeed { get; init; } = 260.0;

    /// <summary>
    /// Gets the particle lifetime in seconds. Defaults to 0.5.
    /// </summary>
    public double ParticleLife { get; init; } = 0.5;

    /// <summary>
    /// Gets the downward acceleration in device-independent pixels per second squared. Defaults to
    /// 900.
    /// </summary>
    public double ParticleGravity { get; init; } = 900.0;

    /// <summary>
    /// Gets the air drag in reciprocal seconds. Defaults to 1.8.
    /// </summary>
    public double ParticleDrag { get; init; } = 1.8;

    /// <summary>
    /// Gets the particle edge length in device-independent pixels. Defaults to 5.
    /// </summary>
    public double ParticleSize { get; init; } = 5.0;

    /// <summary>
    /// Gets the particle ceiling; further hits recycle the oldest particles. Defaults to 400.
    /// </summary>
    public int MaxParticles { get; init; } = 400;

    /// <summary>
    /// Gets a value indicating whether the combo counter is drawn next to the caret. Defaults to
    /// <see langword="true"/>.
    /// </summary>
    public bool ComboEnabled { get; init; } = true;

    /// <summary>
    /// Gets how long the combo survives without a hit. Defaults to 1.2 seconds.
    /// </summary>
    public TimeSpan ComboTimeout { get; init; } = TimeSpan.FromMilliseconds(1200);

    /// <summary>
    /// Gets the particle and blast colours. Defaults to <see cref="PowerMode.DefaultPalette"/>.
    /// </summary>
    public IReadOnlyList<Color> Palette { get; init; } = PowerMode.DefaultPalette;
}
