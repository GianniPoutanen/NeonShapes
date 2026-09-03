using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace NeonShapes;

public class NeonShape
{
    public ShapeKind Kind;
    public Vector2 Position;
    public float Size = 60f;           // visual radius in pixels
    public Color Color = Color.Cyan;
    public float Rotation;
    public float RotationSpeed;
    public float Thickness = 3f;       // core line half-width in pixels
    public float Glow = 70f;           // glow reach in pixels
    public float BobAmplitude;
    public float BobSpeed = 1f;
    public float Phase;
    public float PulseAmount = 0.15f;
    public float PulseSpeed = 1.5f;
    public float FlickerAmount = 0.04f;
    public float OrbitRadius;          // > 0: circle around Position instead of bobbing
    public float OrbitSpeed = 0.5f;
}

/// <summary>The original look demo — a still life of animated neon shapes.</summary>
public class ShowcaseScene : Scene
{
    private readonly List<NeonShape> _shapes = new();
    private float _time;

    public ShowcaseScene(SceneContext ctx) : base(ctx)
    {
        // Centerpiece: hexagon with a counter-rotating triangle inside.
        _shapes.Add(new NeonShape
        {
            Kind = ShapeKind.Hexagon, Position = new Vector2(640, 320), Size = 150, Glow = 130,
            Color = new Color(0, 240, 255), RotationSpeed = 0.25f, Thickness = 3.5f,
            BobAmplitude = 6, BobSpeed = 0.7f, PulseAmount = 0.12f, PulseSpeed = 1.1f,
        });
        _shapes.Add(new NeonShape
        {
            Kind = ShapeKind.Triangle, Position = new Vector2(640, 330), Size = 85, Glow = 90,
            Color = new Color(255, 40, 200), RotationSpeed = -0.45f, Thickness = 3f,
            BobAmplitude = 6, BobSpeed = 0.7f, Phase = 0.5f, PulseAmount = 0.18f, PulseSpeed = 1.6f,
        });

        // Supporting row along the bottom.
        _shapes.Add(new NeonShape
        {
            Kind = ShapeKind.Triangle, Position = new Vector2(400, 570), Size = 55, Glow = 60,
            Color = new Color(57, 255, 20), RotationSpeed = 0.6f,
            BobAmplitude = 10, BobSpeed = 1.2f, Phase = 1.3f,
        });
        _shapes.Add(new NeonShape
        {
            Kind = ShapeKind.Square, Position = new Vector2(640, 585), Size = 48, Glow = 55,
            Color = new Color(255, 170, 0), RotationSpeed = -0.4f,
            BobAmplitude = 8, BobSpeed = 1.5f, Phase = 2.7f, FlickerAmount = 0.15f,
        });
        _shapes.Add(new NeonShape
        {
            Kind = ShapeKind.Circle, Position = new Vector2(880, 570), Size = 52, Glow = 60,
            Color = new Color(160, 90, 255),
            BobAmplitude = 10, BobSpeed = 1.1f, Phase = 4.1f, PulseAmount = 0.2f,
        });

        // A dot orbiting the hexagon, plus a couple of drifting sparks.
        _shapes.Add(new NeonShape
        {
            Kind = ShapeKind.Circle, Position = new Vector2(640, 320), Size = 7, Thickness = 7, Glow = 50,
            Color = new Color(57, 255, 20), OrbitRadius = 230, OrbitSpeed = 0.5f, PulseAmount = 0.1f,
        });
        _shapes.Add(new NeonShape
        {
            Kind = ShapeKind.Circle, Position = new Vector2(190, 200), Size = 5, Thickness = 5, Glow = 40,
            Color = new Color(0, 240, 255), BobAmplitude = 18, BobSpeed = 0.6f, Phase = 0.9f,
        });
        _shapes.Add(new NeonShape
        {
            Kind = ShapeKind.Circle, Position = new Vector2(1090, 170), Size = 5, Thickness = 5, Glow = 40,
            Color = new Color(255, 40, 200), BobAmplitude = 14, BobSpeed = 0.8f, Phase = 3.8f,
        });
    }

    public override void Update(float dt, InputHelper input, bool inputEnabled)
    {
        _time += dt;
        foreach (var shape in _shapes)
            shape.Rotation += shape.RotationSpeed * dt;
    }

    private Vector2 ShapePosition(NeonShape shape)
    {
        Vector2 pos = shape.Position;
        if (shape.OrbitRadius > 0f)
        {
            float a = _time * MathHelper.TwoPi * shape.OrbitSpeed + shape.Phase;
            pos += new Vector2(MathF.Cos(a), MathF.Sin(a)) * shape.OrbitRadius;
        }
        else if (shape.BobAmplitude > 0f)
        {
            pos.Y += MathF.Sin(_time * shape.BobSpeed + shape.Phase) * shape.BobAmplitude;
        }
        return pos;
    }

    public override void DrawWorld(float time)
    {
        foreach (var shape in _shapes)
        {
            float pulse = 1f - shape.PulseAmount *
                (0.5f + 0.5f * MathF.Sin(_time * shape.PulseSpeed + shape.Phase));
            Ctx.Shapes.Draw(shape.Kind, ShapePosition(shape), shape.Size, shape.Rotation, shape.Color,
                shape.Thickness, shape.Glow, pulse, shape.FlickerAmount, shape.Phase * 7.3f);
        }
    }

    public override IEnumerable<string> DebugLines()
    {
        yield return $"shapes   {_shapes.Count}";
    }

    public override IEnumerable<(Vector2 Pos, float Half, float Rotation)> DebugBounds()
    {
        foreach (var shape in _shapes)
            yield return (ShapePosition(shape), Ctx.Shapes.QuadHalf(shape.Size, shape.Glow), shape.Rotation);
    }
}
