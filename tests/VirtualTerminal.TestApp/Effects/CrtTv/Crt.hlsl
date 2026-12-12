// CRT television post-process for the WPF terminal control.
//
// Compiled with: fxc /T ps_3_0 /E main /O3 /Fo Crt.ps Crt.hlsl
//
// Runs over the terminal once per frame, in a single pass because WPF allows one pixel shader per
// effect: barrel curvature with the tube edges cut off, radial chromatic aberration, a phosphor glow
// gathered from a bright pass, an aperture-grille RGB mask, scanlines that curve with the picture,
// and a tube vignette. With curvature, mask and aberration at zero it degrades to plain bloom.

sampler2D inputSampler : register(s0);

float Threshold : register(c0);
float Intensity : register(c1);
float Radius : register(c2);
float ScanlineStrength : register(c3);
float VignetteStrength : register(c4);
float2 InvSize : register(c5);
float Curvature : register(c6);
float MaskStrength : register(c7);
float MaskScale : register(c8);
float Aberration : register(c9);
float ScanBar : register(c11);
float ScanBarPhase : register(c12);

// 12-tap golden-angle spiral, radius normalised to 1.
static const float2 Taps[12] =
{
    float2(+0.2041, +0.0000),
    float2(-0.2607, +0.2388),
    float2(+0.0399, -0.4547),
    float2(+0.3286, +0.4286),
    float2(-0.6030, -0.1067),
    float2(+0.5712, -0.3634),
    float2(-0.1911, +0.7107),
    float2(-0.3644, -0.7016),
    float2(+0.7906, +0.2887),
    float2(-0.8224, +0.3395),
    float2(+0.3965, -0.8472),
    float2(+0.2930, +0.9341),
};

// Glass barrel: each axis is pushed out by the square of the other, so the picture bulges and the
// corners land outside the source, where they are cut off (the classic rounded CRT silhouette).
float2 Warp(float2 uv)
{
    float2 centered = uv * 2.0 - 1.0;
    centered *= float2(1.0 + centered.y * centered.y * Curvature,
                       1.0 + centered.x * centered.x * Curvature);
    return centered * 0.5 + 0.5;
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 warped = Warp(uv);

    if (warped.x < 0.0 || warped.x > 1.0 || warped.y < 0.0 || warped.y > 1.0)
        return float4(0.0, 0.0, 0.0, 1.0);

    float2 delta = warped - 0.5;

    // Radial convergence error: the three guns never land on exactly the same spot.
    float3 scene;
    scene.r = tex2D(inputSampler, warped + delta * Aberration).r;
    scene.g = tex2D(inputSampler, warped).g;
    scene.b = tex2D(inputSampler, warped - delta * Aberration).b;

    // Phosphor halation from the bright parts of the picture.
    float3 glow = float3(0, 0, 0);
    [unroll]
    for (int i = 0; i < 12; i++)
    {
        float3 sample = tex2D(inputSampler, warped + Taps[i] * InvSize * Radius).rgb;
        glow += max(sample - Threshold, 0.0);
    }

    glow *= Intensity / 12.0;
    float3 color = scene + glow;

    // Aperture grille: one RGB triad every MaskScale device pixels.
    float2 pixels = uv / InvSize;
    float phase = frac(pixels.x / max(1.0, MaskScale));
    float3 channel = float3(0.0, 1.0 / 3.0, 2.0 / 3.0);
    color *= lerp(1.0, 0.5 + 0.5 * cos((phase - channel) * 6.2831853), MaskStrength);

    // Scanlines follow the warped row, so they curve with the picture.
    float row = warped.y / InvSize.y;
    color *= 1.0 - ScanlineStrength * (0.5 + 0.5 * cos(row * 3.14159265));

    // Tube falloff towards the bezel.
    float2 centered = warped - 0.5;
    color *= saturate(1.0 - VignetteStrength * dot(centered, centered) * 2.0);

    // Rolling scan bar: the bright band an old tube drags down the picture.
    float barDistance = frac(uv.y - ScanBarPhase);
    color += ScanBar * exp(-barDistance * barDistance * 700.0) * float3(1.0, 0.87, 0.68);

    return float4(color, 1.0);
}