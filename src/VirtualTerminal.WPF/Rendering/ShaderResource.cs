using System.IO.Packaging;
using System.Windows.Media.Effects;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Loads the compiled pixel shaders that ship as pack resources of the entry application, once each,
/// and reports when they cannot be resolved.
/// </summary>
public static class ShaderResource
{
    private static readonly Lock Sync = new();
    private static readonly Dictionary<string, PixelShader?> Loaded = [];

    /// <summary>
    /// Loads the shader at <paramref name="packPath"/>, or returns <c>null</c> when the host cannot
    /// resolve pack resources.
    /// </summary>
    /// <param name="packPath">
    /// Resource path relative to the entry application, for example
    /// <c>Effects/Portal/Portal.ps</c> for a <c>Resource</c> item of that name.
    /// </param>
    /// <returns>The shader, or <c>null</c>.</returns>
    public static PixelShader? Load(string packPath)
    {
        lock (Sync)
        {
            if (Loaded.TryGetValue(packPath, out PixelShader? cached))
                return cached;

            PixelShader? shader = Create(packPath);
            Loaded[packPath] = shader;
            return shader;
        }
    }

    private static PixelShader? Create(string packPath)
    {
        try
        {
            // Touching PackUriHelper registers the "pack" scheme with System.Uri, and UriSource is
            // resolved immediately, so both steps are guarded. Without a running WPF Application
            // (designer, test host, plain console) the shader stays unavailable instead of throwing.
            _ = PackUriHelper.UriSchemePack;

            return new PixelShader
            {
                UriSource = new Uri($"pack://application:,,,/{packPath}", UriKind.Absolute),
            };
        }
        catch (Exception)
        {
            return null;
        }
    }
}