using System.IO;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Synthesizes the built-in sting played on BEL: a clipped noise crack, a falling low thump and an
/// inharmonic metallic ring, encoded as a 16-bit mono PCM WAV in memory.
/// </summary>
internal static class BellSting
{
    private const int SampleRate = 44100;
    private const double Duration = 0.7;
    private const double FadeOut = 0.08;

    /// <summary>
    /// Builds the sting as a complete WAV file in memory.
    /// </summary>
    /// <returns>The WAV bytes.</returns>
    public static byte[] Create()
    {
        int count = (int)(SampleRate * Duration);
        short[] samples = new short[count];
        Random random = new(0x1B07);

        for (int i = 0; i < count; i++)
        {
            double t = (double)i / SampleRate;
            double crack = (random.NextDouble() * 2.0 - 1.0) * Math.Exp(-t * 34.0);
            double thump = Math.Sin(2.0 * Math.PI * (72.0 - 34.0 * Math.Min(1.0, t / 0.5)) * t)
                * Math.Exp(-t * 7.5);
            double ring = (Math.Sin(2.0 * Math.PI * 523.25 * t) * 0.34
                + Math.Sin(2.0 * Math.PI * 784.0 * t) * 0.22
                + Math.Sin(2.0 * Math.PI * 1174.7 * t) * 0.16) * Math.Exp(-t * 5.2);
            double wobble = 1.0 + (0.08 * Math.Sin(2.0 * Math.PI * 6.5 * t));
            double fade = t > Duration - FadeOut ? (Duration - t) / FadeOut : 1.0;
            double sample = Math.Tanh((crack * 0.55 + (thump * 0.85) + (ring * 0.6)) * 1.7 * wobble);

            samples[i] = (short)(Math.Clamp(sample * fade, -1.0, 1.0) * 30000.0);
        }

        return Encode(samples);
    }

    private static byte[] Encode(short[] samples)
    {
        int dataLength = samples.Length * sizeof(short);
        using MemoryStream stream = new(44 + dataLength);
        using BinaryWriter writer = new(stream);

        writer.Write("RIFF"u8);
        writer.Write(36 + dataLength);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataLength);

        foreach (short sample in samples)
            writer.Write(sample);

        writer.Flush();
        return stream.ToArray();
    }
}
