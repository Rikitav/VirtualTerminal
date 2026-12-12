// Bloom + shading post-process for the WPF terminal control.
//
// Compiled with: fxc /T ps_3_0 /E main /O3 /Fo Bloom.ps Bloom.hlsl
//
// The whole control is rendered into an intermediate surface by WPF and this shader is run over it
// once per frame: it bright-passes the scene, gathers a wide disc of that bright pass for the glow,
// adds it back over the untouched scene, then optionally applies scanlines and a vignette.

sampler2D inputSampler : register(s0);

float Threshold : register(c0);
float Intensity : register(c1);
float Radius : register(c2);
float ScanlineStrength : register(c3);
float VignetteStrength : register(c4);
float2 InvSize : register(c5);
float ScanBar : register(c11);
float ScanBarPhase : register(c12);

// 12-tap golden-angle spiral, radius normalised to 1. A disc beats a separable blur here because it
// needs one pass: WPF runs a single pixel shader per effect.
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

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float4 scene = tex2D(inputSampler, uv);

    float3 glow = float3(0, 0, 0);
    [unroll]
    for (int i = 0; i < 12; i++)
    {
        float3 sample = tex2D(inputSampler, uv + Taps[i] * InvSize * Radius).rgb;
        glow += max(sample - Threshold, 0.0);
    }

    glow = glow * (Intensity / 12.0);

    float3 color = scene.rgb + glow;

    float row = uv.y / InvSize.y;
    color *= 1.0 - ScanlineStrength * (0.5 + 0.5 * cos(row * 3.14159265));

    float2 centered = uv - 0.5;
    color *= saturate(1.0 - VignetteStrength * dot(centered, centered) * 2.0);

    // Rolling scan bar: the bright band an old tube drags down the picture.
    float barDistance = frac(uv.y - ScanBarPhase);
    color += ScanBar * exp(-barDistance * barDistance * 700.0) * float3(1.0, 0.87, 0.68);

    return float4(color, scene.a);
}