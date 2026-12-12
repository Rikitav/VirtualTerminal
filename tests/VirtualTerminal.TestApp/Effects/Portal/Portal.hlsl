// Portal-style amber post-process for the WPF terminal control.
//
// Compiled with: fxc /T ps_3_0 /E main /O3 /Fo Portal.ps Portal.hlsl
//
// The palette comes from a Portal 2 ending-credits still: a low-exposure warm scene where the average
// colour measures R79 G50 B16, the shadow clusters sit around #321, the lit bronze around #641 and
// nothing in frame reaches white. Blue is essentially absent. So the grade maps luminance onto that
// ramp - deep brown shadows, bronze mid-tones, warm amber highlights - with a phosphor glow, a heavy
// tube vignette and the gentle top-down falloff the reference frame has.

sampler2D inputSampler : register(s0);

float Threshold : register(c0);
float Intensity : register(c1);
float Radius : register(c2);
float ScanlineStrength : register(c3);
float VignetteStrength : register(c4);
float2 InvSize : register(c5);
float Amber : register(c6);
float Exposure : register(c7);
float Falloff : register(c8);
float4 ShadowColor : register(c9);
float4 HighlightColor : register(c10);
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

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float3 scene = tex2D(inputSampler, uv).rgb;

    // Phosphor halation, gathered before the grade so the glow itself turns amber with everything else.
    float3 glow = float3(0, 0, 0);
    [unroll]
    for (int i = 0; i < 12; i++)
    {
        float3 sample = tex2D(inputSampler, uv + Taps[i] * InvSize * Radius).rgb;
        glow += max(sample - Threshold, 0.0);
    }

    glow *= Intensity / 12.0;
    float3 color = scene + glow;

    // The reference has no white and no blue: collapse the picture onto its luminance ramp, then lift
    // the exposure so terminal text still reads as light rather than mid bronze.
    float luminance = saturate(dot(color, float3(0.2126, 0.7152, 0.0722)) * Exposure);
    float3 graded = lerp(ShadowColor.rgb, HighlightColor.rgb, luminance);
    color = lerp(color, graded, Amber);

    float row = uv.y / InvSize.y;
    color *= 1.0 - ScanlineStrength * (0.5 + 0.5 * cos(row * 3.14159265));

    float2 centered = uv - 0.5;
    color *= saturate(1.0 - VignetteStrength * dot(centered, centered) * 2.0);

    // The frame is brighter towards the bottom of the lit wall, so darken the top a little.
    color *= 1.0 - Falloff * (1.0 - uv.y);

    // Rolling scan bar: the bright band an old tube drags down the picture.
    float barDistance = frac(uv.y - ScanBarPhase);
    color += ScanBar * exp(-barDistance * barDistance * 700.0) * float3(1.0, 0.87, 0.68);

    return float4(color, 1.0);
}