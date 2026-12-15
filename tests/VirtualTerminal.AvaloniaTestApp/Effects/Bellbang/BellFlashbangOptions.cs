using Avalonia.Media;

namespace VirtualTerminal.AvaloniaTestApp.Effects;

/// <summary>
/// Tuning for <see cref="BellFlashbang"/>. Every value has a usable default, so
/// <c>BellFlashbang.Attach(terminal)</c> is enough.
/// </summary>
public sealed record BellFlashbangOptions
{
    /// <summary>
    /// Gets the colour of the flash. Defaults to white.
    /// </summary>
    public Color FlashColor { get; init; } = Colors.White;

    /// <summary>
    /// Gets how long the flash stays at full brightness before it starts fading. Defaults to 40 ms.
    /// </summary>
    public TimeSpan FlashHold { get; init; } = TimeSpan.FromMilliseconds(40);

    /// <summary>
    /// Gets how long the flash takes to fade out after the hold. Defaults to 320 ms.
    /// </summary>
    public TimeSpan FlashDuration { get; init; } = TimeSpan.FromMilliseconds(320);

    /// <summary>
    /// Gets the opacity at the peak of the flash. Defaults to 0.92.
    /// </summary>
    public double PeakOpacity { get; init; } = 0.92;

    /// <summary>
    /// Gets a value indicating whether a WAV file is played together with the flash. Defaults to
    /// <see langword="true"/>.
    /// </summary>
    public bool SoundEnabled { get; init; } = true;

    /// <summary>
    /// Gets the path of the WAV file to play. <see langword="null"/> makes the effect silent.
    /// </summary>
    public string? SoundFilePath { get; init; }
}