#if OPENGL
    #define SV_POSITION POSITION
    #define VS_SHADERMODEL vs_3_0
    #define PS_SHADERMODEL ps_3_0
#else
    #define VS_SHADERMODEL vs_4_0_level_9_1
    #define PS_SHADERMODEL ps_4_0_level_9_1
#endif

#define KERNEL_SIZE 15

float4x4 ViewProjection;

float BloomThreshold;
float BloomIntensity;
float BaseIntensity;
float BloomSaturation;
float BaseSaturation;
float ScanlineIntensity;
float Exposure;
float2 Resolution;

float2 SampleOffsets[KERNEL_SIZE];
float SampleWeights[KERNEL_SIZE];

Texture2D SourceTexture;
sampler2D SourceSampler = sampler_state
{
    Texture = <SourceTexture>;
    MinFilter = Linear;
    MagFilter = Linear;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

Texture2D BloomTexture;
sampler2D BloomSampler = sampler_state
{
    Texture = <BloomTexture>;
    MinFilter = Linear;
    MagFilter = Linear;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

struct VSIn
{
    float4 Position : POSITION0;
    float4 Color : COLOR0;
    float2 UV : TEXCOORD0;
};

struct VSOut
{
    float4 Position : SV_POSITION;
    float4 Color : COLOR0;
    float2 UV : TEXCOORD0;
};

VSOut MainVS(VSIn v)
{
    VSOut o;
    o.Position = mul(v.Position, ViewProjection);
    o.Color = v.Color;
    o.UV = v.UV;
    return o;
}

// Keep only the bright parts of the scene. The scene target is HDR, so
// stacked glow carries energy above 1.0 — keep it (capped) rather than
// clipping, and let the combine pass tone-map it back down.
float4 ExtractPS(VSOut i) : COLOR
{
    float4 c = tex2D(SourceSampler, i.UV);
    return min(max((c - BloomThreshold) / (1.0 - BloomThreshold), 0.0), 3.0);
}

// One-directional gaussian blur; offsets/weights are set from C#.
float4 BlurPS(VSOut i) : COLOR
{
    float4 c = 0;
    for (int k = 0; k < KERNEL_SIZE; k++)
        c += tex2D(SourceSampler, i.UV + SampleOffsets[k]) * SampleWeights[k];
    return c;
}

float4 AdjustSaturation(float4 color, float saturation)
{
    float grey = dot(color.rgb, float3(0.3, 0.59, 0.11));
    return lerp(float4(grey, grey, grey, color.a), color, saturation);
}

float4 CombinePS(VSOut i) : COLOR
{
    float4 baseColor = AdjustSaturation(tex2D(SourceSampler, i.UV), BaseSaturation) * BaseIntensity;
    float4 bloom = AdjustSaturation(tex2D(BloomSampler, i.UV), BloomSaturation) * BloomIntensity;

    // Darken the base where bloom is strong so highlights don't burn out.
    baseColor *= (1.0 - saturate(bloom));
    float4 final = baseColor + bloom;

    // Exposure tone-map: brightness rolls off smoothly toward white instead
    // of hard-clipping, so dense clumps stay colored with a hot core rather
    // than washing the whole area out.
    final.rgb = 1.0 - exp(-final.rgb * Exposure);

    // Cheap CRT dressing: scanlines + vignette.
    float scan = 1.0 - ScanlineIntensity * (0.5 + 0.5 * sin(i.UV.y * Resolution.y * 3.14159));
    float2 v = i.UV - 0.5;
    float vig = 1.0 - dot(v, v) * 0.55;

    return final * scan * vig;
}

technique Extract
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL MainVS();
        PixelShader = compile PS_SHADERMODEL ExtractPS();
    }
}

technique Blur
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL MainVS();
        PixelShader = compile PS_SHADERMODEL BlurPS();
    }
}

technique Combine
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL MainVS();
        PixelShader = compile PS_SHADERMODEL CombinePS();
    }
}
