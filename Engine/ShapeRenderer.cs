using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace NeonShapes;

public enum ShapeKind
{
    Circle = 0,
    Square = 1,
    Triangle = 2,
    Hexagon = 3,
    Dart = 4,      // slim isosceles triangle — unambiguous pointer
    Line = 5,      // segment along local y; rotate to orient
    Pentagon = 6,  // point at +y (screen down) at rot 0, like triangle/dart
}

/// <summary>
/// Draws neon SDF shapes with the Neon effect. Call Begin once per frame
/// (additive blend expected), then Draw per shape. Global VisualSettings
/// (glow scale, thickness, flicker...) are applied here so every scene
/// shares the same look and responds to the shader menu.
/// </summary>
public class ShapeRenderer
{
    private readonly Effect _effect;
    private readonly QuadRenderer _quads;
    private readonly VisualSettings _settings;

    private readonly EffectParameter _pViewProjection;
    private readonly EffectParameter _pTime;
    private readonly EffectParameter _pShapeType;
    private readonly EffectParameter _pRadius;
    private readonly EffectParameter _pThickness;
    private readonly EffectParameter _pGlowRadius;
    private readonly EffectParameter _pGlowPower;
    private readonly EffectParameter _pFlickerAmount;
    private readonly EffectParameter _pFlickerPhase;

    public ShapeRenderer(Effect neonEffect, QuadRenderer quads, VisualSettings settings)
    {
        _effect = neonEffect;
        _quads = quads;
        _settings = settings;

        _pViewProjection = neonEffect.Parameters["ViewProjection"];
        _pTime = neonEffect.Parameters["Time"];
        _pShapeType = neonEffect.Parameters["ShapeType"];
        _pRadius = neonEffect.Parameters["Radius"];
        _pThickness = neonEffect.Parameters["Thickness"];
        _pGlowRadius = neonEffect.Parameters["GlowRadius"];
        _pGlowPower = neonEffect.Parameters["GlowPower"];
        _pFlickerAmount = neonEffect.Parameters["FlickerAmount"];
        _pFlickerPhase = neonEffect.Parameters["FlickerPhase"];
    }

    private EffectTechnique _active;

    public void Begin(Matrix viewProjection, float time)
    {
        _active = _effect.Techniques["Neon"];
        _pViewProjection.SetValue(viewProjection);
        _pTime.SetValue(time);
    }

    /// <summary>Solid-fill mode for the wall mask pass (use additive blend).</summary>
    public void BeginMask(Matrix viewProjection, float time)
    {
        _active = _effect.Techniques["Fill"];
        _pViewProjection.SetValue(viewProjection);
        _pTime.SetValue(time);
    }

    /// <summary>Filled polygon through the Flat technique; usable mid-batch.</summary>
    public void DrawPolygon(System.Collections.Generic.IReadOnlyList<Vector2> points, Color color)
    {
        _effect.CurrentTechnique = _effect.Techniques["Flat"];
        _effect.CurrentTechnique.Passes[0].Apply();
        _quads.DrawPolygon(points, color);
    }

    /// <summary>Quad half-extent a shape occupies, including glow — useful for debug bounds.</summary>
    public float QuadHalf(float size, float glow) =>
        size + MathF.Max(1f, glow * _settings.GlowScale);

    public void Draw(ShapeKind kind, Vector2 position, float size, float rotation, Color color,
        float thickness = 3f, float glow = 60f, float intensity = 1f,
        float flicker = 0.03f, float flickerPhase = 0f)
    {
        float scaledGlow = MathF.Max(1f, glow * _settings.GlowScale);
        float half = size + scaledGlow;

        _pShapeType.SetValue((float)(int)kind);
        _pRadius.SetValue(size / half);
        _pThickness.SetValue(thickness * _settings.ThicknessScale / half);
        _pGlowRadius.SetValue(scaledGlow / half);
        _pGlowPower.SetValue(_settings.GlowPower);
        _pFlickerAmount.SetValue(flicker * _settings.FlickerScale);
        _pFlickerPhase.SetValue(flickerPhase);

        _effect.CurrentTechnique = _active;
        _effect.CurrentTechnique.Passes[0].Apply();
        _quads.DrawQuad(position, new Vector2(half), rotation, new Color(color, intensity));
    }
}
