#if OPENGL
    #define SV_POSITION POSITION
    #define VS_SHADERMODEL vs_3_0
    #define PS_SHADERMODEL ps_3_0
#else
    #define VS_SHADERMODEL vs_4_0_level_9_1
    #define PS_SHADERMODEL ps_4_0_level_9_1
#endif

float4x4 ViewProjection;
float Time;

// --- Shape params (set per draw) ---
// Quad UVs span -1..1; all distances below are in that space.
float ShapeType;      // 0=circle 1=square 2=triangle 3=hexagon 4=dart 5=line 6=pentagon
float Radius;         // shape radius
float Thickness;      // core line half-width
float GlowRadius;     // how far the glow reaches from the line
float GlowPower;      // falloff sharpness
float FlickerAmount;  // 0 = steady tube, higher = faulty tube
float FlickerPhase;

// --- Grid params (fullscreen background) ---
float2 Resolution;
float3 GridColor;
float2 CameraOffset;   // world-space scroll so the grid moves with the camera
float4 Ripples[4];     // xy = world pos, z = age, w = strength (0 = inactive)
float BgStyle;         // 0 grid 1 dots 2 hex 3 scan 4 circuit 5 stars 6 waves 7 void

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

// --- Signed distance functions (Inigo Quilez) ---

float SdCircle(float2 p, float r)
{
    return length(p) - r;
}

float SdBox(float2 p, float2 b)
{
    float2 d = abs(p) - b;
    return length(max(d, 0.0)) + min(max(d.x, d.y), 0.0);
}

float SdEquilateralTriangle(float2 p, float r)
{
    const float k = sqrt(3.0);
    p.x = abs(p.x) - r;
    p.y = p.y + r / k;
    if (p.x + k * p.y > 0.0)
        p = float2(p.x - k * p.y, -k * p.x - p.y) / 2.0;
    p.x -= clamp(p.x, -2.0 * r, 0.0);
    return -length(p) * sign(p.y);
}

// Isosceles triangle: apex at origin, base at y = q.y, half-width q.x.
float SdTriangleIsosceles(float2 p, float2 q)
{
    p.x = abs(p.x);
    float2 a = p - q * clamp(dot(p, q) / dot(q, q), 0.0, 1.0);
    float2 b = p - q * float2(clamp(p.x / q.x, 0.0, 1.0), 1.0);
    float s = -sign(q.y);
    float2 d = min(float2(dot(a, a), s * (p.x * q.y - p.y * q.x)),
                   float2(dot(b, b), s * (p.y - q.y)));
    return -sqrt(d.x) * sign(d.y);
}

float SdPentagon(float2 p, float r)
{
    const float3 k = float3(0.809016994, 0.587785252, 0.726542528);
    p.x = abs(p.x);
    p -= 2.0 * min(dot(float2(-k.x, k.y), p), 0.0) * float2(-k.x, k.y);
    p -= 2.0 * min(dot(float2(k.x, k.y), p), 0.0) * float2(k.x, k.y);
    p -= float2(clamp(p.x, -r * k.z, r * k.z), r);
    return length(p) * sign(p.y);
}

float SdHexagon(float2 p, float r)
{
    const float3 k = float3(-0.866025404, 0.5, 0.577350269);
    p = abs(p);
    p -= 2.0 * min(dot(k.xy, p), 0.0) * k.xy;
    p -= float2(clamp(p.x, -k.z * r, k.z * r), r);
    return length(p) * sign(p.y);
}

float ShapeSd(float2 p)
{
    if (ShapeType < 0.5)
        return SdCircle(p, Radius);
    else if (ShapeType < 1.5)
        return SdBox(p, float2(Radius, Radius));
    else if (ShapeType < 2.5)
        return SdEquilateralTriangle(p, Radius);
    else if (ShapeType < 3.5)
        return SdHexagon(p, Radius);
    else if (ShapeType < 4.5)
    {
        // Dart: slim isosceles triangle, tip pointing +y (screen down) at rot 0
        // — matches the equilateral triangle's apex so the same aim math works.
        // Keep it visibly elongated (~2:1) or it reads as equilateral under glow.
        float2 pp = float2(p.x, -p.y) + float2(0.0, 0.85 * Radius);
        return SdTriangleIsosceles(pp, float2(0.42 * Radius, 1.7 * Radius));
    }
    else if (ShapeType < 5.5)
    {
        // Line: segment along the local y axis; the core width comes from
        // Thickness like every other shape.
        float l = 0.8 * Radius;
        return length(float2(p.x, p.y - clamp(p.y, -l, l)));
    }
    // Pentagon: y-flipped so its point is at +y (screen down) at rot 0,
    // matching the triangle/dart convention for aim math.
    return SdPentagon(float2(p.x, -p.y), 0.78 * Radius);
}

float4 NeonPS(VSOut i) : COLOR
{
    float2 p = i.UV;
    float sd = ShapeSd(p);
    float d = abs(sd);

    // White-hot tube core with a soft colored halo around it.
    float core = 1.0 - smoothstep(0.0, Thickness, d);
    float glow = pow(saturate(1.0 - d / GlowRadius), GlowPower);

    // Neon tubes never sit perfectly still.
    float flicker = 1.0 - FlickerAmount *
        (0.5 + 0.5 * sin(Time * 17.0 + FlickerPhase) * sin(Time * 5.3 + FlickerPhase * 1.7));

    float3 col = i.Color.rgb * glow * 0.85;
    col += lerp(i.Color.rgb, float3(1.0, 1.0, 1.0), 0.75) * core;
    col *= flicker * i.Color.a;

    return float4(col, 1.0);
}

// --- Background: dark gradient + faint pulsing grid ---

// Cheap hash/noise for the scattered styles.
float Hash21(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float4 GridPS(VSOut i) : COLOR
{
    float2 px = i.UV * Resolution + CameraOffset;

    float2 c = i.UV - 0.5;
    c.x *= Resolution.x / Resolution.y;
    float r2 = dot(c, c);
    float vig = saturate(1.0 - r2 * 0.9);
    float pulse = 0.8 + 0.2 * sin(Time * 0.7);

    // Each style fills `pattern` (brightness) and `lines` (what ripples light up).
    float pattern = 0.0;
    float lines = 0.0;

    if (BgStyle < 0.5)
    {
        // 0 - GRID: minor (40px) and major (160px) rules.
        float2 g1 = abs(frac(px / 40.0) - 0.5) * 40.0;
        float2 g2 = abs(frac(px / 160.0) - 0.5) * 160.0;
        float minor = saturate(1.0 - min(g1.x, g1.y) / 1.2);
        float major = saturate(1.0 - min(g2.x, g2.y) / 1.6);
        pattern = minor * 0.10 + major * 0.22;
        lines = saturate(minor + major * 1.5);
    }
    else if (BgStyle < 1.5)
    {
        // 1 - DOTS: glowing lattice points, larger every fourth node.
        float2 cell = frac(px / 48.0) - 0.5;
        float d = length(cell) * 48.0;
        float dot1 = exp(-d * d * 0.10);
        float2 id = floor(px / 48.0);
        float big = (frac((id.x + id.y) / 4.0) < 0.01) ? 1.0 : 0.0;
        pattern = dot1 * (0.16 + big * 0.42);
        lines = saturate(dot1 * (1.0 + big * 2.0));
    }
    else if (BgStyle < 2.5)
    {
        // 2 - HEX: distance to the nearest hexagonal cell edge.
        float2 h = px / 56.0;
        h.x *= 0.8660254;
        float2 a = frac(h) - 0.5;
        float2 b = frac(h + float2(0.5, 0.5)) - 0.5;
        float2 g = dot(a, a) < dot(b, b) ? a : b;
        float edge = abs(max(abs(g.x) * 1.1547 + abs(g.y) * 0.5, abs(g.y)) - 0.5);
        float rib = saturate(1.0 - edge * 26.0);
        pattern = rib * 0.18;
        lines = rib;
    }
    else if (BgStyle < 3.5)
    {
        // 3 - SCAN: drifting CRT bands, no camera parallax on the sweep.
        float band = 0.5 + 0.5 * sin(px.y * 0.10 - Time * 1.4);
        float fine = 0.5 + 0.5 * sin(i.UV.y * Resolution.y * 1.6);
        pattern = pow(band, 4.0) * 0.20 + fine * 0.04;
        lines = pow(band, 3.0);
    }
    else if (BgStyle < 4.5)
    {
        // 4 - CIRCUIT: sparse orthogonal traces with lit junction nodes.
        float2 id = floor(px / 90.0);
        float2 f = frac(px / 90.0) - 0.5;
        float rnd = Hash21(id);
        float trace = rnd > 0.5
            ? saturate(1.0 - abs(f.y) * 34.0)
            : saturate(1.0 - abs(f.x) * 34.0);
        float node = exp(-dot(f, f) * 260.0) * step(0.78, rnd);
        float blink = 0.6 + 0.4 * sin(Time * 2.0 + rnd * 30.0);
        pattern = trace * 0.10 + node * 0.55 * blink;
        lines = saturate(trace + node * 2.0);
    }
    else if (BgStyle < 5.5)
    {
        // 5 - STARS: sparse twinkling field, drifts slowly with the camera.
        float2 id = floor(px / 26.0);
        float rnd = Hash21(id);
        float2 f = frac(px / 26.0) - float2(Hash21(id + 3.7), Hash21(id + 9.1));
        float star = exp(-dot(f, f) * 220.0) * step(0.955, rnd);
        float twinkle = 0.45 + 0.55 * sin(Time * 3.0 + rnd * 60.0);
        pattern = star * twinkle * 1.4;
        lines = star;
    }
    else if (BgStyle < 6.5)
    {
        // 6 - WAVES: flowing diagonal energy bands (matches the wall pattern).
        float w1 = 0.5 + 0.5 * sin((px.x + px.y) * 0.010 - Time * 0.9);
        float w2 = 0.5 + 0.5 * sin((px.x - px.y) * 0.014 + Time * 0.6);
        pattern = pow(w1, 3.0) * 0.16 + pow(w2, 4.0) * 0.10;
        lines = pow(w1, 2.0);
    }
    // 7 - VOID: pattern stays 0, just the gradient and vignette.

    float3 grid = GridColor * pattern * vig * pulse;

    // Expanding brightness waves radiating from explosions.
    for (int ri = 0; ri < 4; ri++)
    {
        float str = Ripples[ri].w;
        if (str <= 0.0)
            continue;
        float age = Ripples[ri].z;
        float d = distance(px, Ripples[ri].xy);
        float wave = exp(-abs(d - age * 420.0) * 0.018) * exp(-age * 2.2) * str;
        // The void has no lattice to light, so the wave itself shows.
        grid += GridColor * wave * (BgStyle > 6.5 ? 0.5 : lines * 1.6);
    }

    float3 bg = lerp(float3(0.010, 0.004, 0.028), float3(0.043, 0.016, 0.078), i.UV.y);
    bg += float3(0.10, 0.03, 0.16) * exp(-r2 * 2.5) * 0.6;

    return float4(bg + grid, 1.0);
}

technique Neon
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL MainVS();
        PixelShader = compile PS_SHADERMODEL NeonPS();
    }
}

technique Grid
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL MainVS();
        PixelShader = compile PS_SHADERMODEL GridPS();
    }
}

// --- Wall rendering ---------------------------------------------------------
// Walls draw in two stages: shapes/polygons accumulate into a white mask
// (techniques Fill/Flat, additive blend), then WallRender turns the mask into
// a filled wall with a world-space animated pattern and an edge-detected rim.
// Because the pattern is world-space and the rim comes from the union mask,
// overlapping or adjacent shapes merge seamlessly.

float3 WallColor;
float WallSurge;       // 0..1: brief brightness surge (turret fire etc.)

Texture2D WallMask;
sampler2D WallMaskSampler = sampler_state
{
    Texture = <WallMask>;
    MinFilter = Linear;
    MagFilter = Linear;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

// Solid SDF fill (slightly expanded so touching shapes fuse without a seam).
float4 FillPS(VSOut i) : COLOR
{
    float sd = ShapeSd(i.UV);
    float fill = 1.0 - smoothstep(0.0, 0.02, sd - 0.008);
    return float4(fill, fill, fill, fill);
}

// Plain vertex color — used for triangulated polygons.
float4 FlatPS(VSOut i) : COLOR
{
    return i.Color;
}

float4 WallRenderPS(VSOut i) : COLOR
{
    float2 texel = 1.0 / Resolution;
    float m = tex2D(WallMaskSampler, i.UV).r;
    float mr = tex2D(WallMaskSampler, i.UV + float2(texel.x * 1.5, 0)).r;
    float ml = tex2D(WallMaskSampler, i.UV - float2(texel.x * 1.5, 0)).r;
    float md = tex2D(WallMaskSampler, i.UV + float2(0, texel.y * 1.5)).r;
    float mu = tex2D(WallMaskSampler, i.UV - float2(0, texel.y * 1.5)).r;
    float edge = saturate((abs(mr - ml) + abs(md - mu)) * 1.1);

    if (m < 0.01 && edge < 0.01)
        return float4(0, 0, 0, 0);

    // World-space pattern so it flows continuously across merged shapes:
    // drifting energy bands with a counter-diagonal shimmer.
    float2 wp = i.UV * Resolution + CameraOffset;
    float band = 0.5 + 0.5 * sin((wp.x + wp.y) * 0.055 - Time * 2.2);
    band = pow(band, 3.0);
    float shimmer = 0.5 + 0.5 * sin((wp.x - wp.y) * 0.021 + Time * 1.1);
    float3 interior = WallColor * (0.13 + 0.24 * band + 0.07 * shimmer) * (1.0 + WallSurge * 0.9);

    float3 rim = WallColor * 0.9 + float3(0.18, 0.18, 0.25);
    float3 col = interior * m + rim * edge;
    float alpha = saturate(max(m * 0.94, edge));
    return float4(col, alpha);
}

technique Fill
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL MainVS();
        PixelShader = compile PS_SHADERMODEL FillPS();
    }
}

technique Flat
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL MainVS();
        PixelShader = compile PS_SHADERMODEL FlatPS();
    }
}

technique WallRender
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL MainVS();
        PixelShader = compile PS_SHADERMODEL WallRenderPS();
    }
}
