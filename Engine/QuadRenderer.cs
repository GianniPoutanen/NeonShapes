using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace NeonShapes;

/// <summary>
/// Draws single textured quads with DrawUserIndexedPrimitives.
/// Apply an effect pass before calling Draw*.
/// </summary>
public class QuadRenderer
{
    private readonly GraphicsDevice _device;
    private readonly VertexPositionColorTexture[] _v = new VertexPositionColorTexture[4];
    private static readonly short[] Indices = { 0, 1, 2, 0, 2, 3 };

    public QuadRenderer(GraphicsDevice device)
    {
        _device = device;
    }

    /// <summary>Rotated quad centered on a point, UVs spanning -uvExtent..uvExtent.</summary>
    public void DrawQuad(Vector2 center, Vector2 halfSize, float rotation, Color color, float uvExtent = 1f)
    {
        float c = MathF.Cos(rotation), s = MathF.Sin(rotation);
        Vector2 ax = new(c * halfSize.X, s * halfSize.X);
        Vector2 ay = new(-s * halfSize.Y, c * halfSize.Y);

        _v[0] = new(new Vector3(center - ax - ay, 0f), color, new Vector2(-uvExtent, -uvExtent));
        _v[1] = new(new Vector3(center + ax - ay, 0f), color, new Vector2(uvExtent, -uvExtent));
        _v[2] = new(new Vector3(center + ax + ay, 0f), color, new Vector2(uvExtent, uvExtent));
        _v[3] = new(new Vector3(center - ax + ay, 0f), color, new Vector2(-uvExtent, uvExtent));

        _device.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _v, 0, 4, Indices, 0, 2);
    }

    /// <summary>Filled simple polygon (ear-clipping triangulation).</summary>
    public void DrawPolygon(IReadOnlyList<Vector2> points, Color color)
    {
        int n = points.Count;
        if (n < 3)
            return;

        var tris = Triangulate(points);
        if (tris.Count < 3)
            return;

        var verts = new VertexPositionColorTexture[n];
        for (int i = 0; i < n; i++)
            verts[i] = new VertexPositionColorTexture(new Vector3(points[i], 0f), color, Vector2.Zero);
        var indices = new short[tris.Count];
        for (int i = 0; i < tris.Count; i++)
            indices[i] = (short)tris[i];

        _device.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, verts, 0, n, indices, 0, tris.Count / 3);
    }

    /// <summary>Ear-clipping for simple polygons, either winding; fan fallback on degenerates.</summary>
    public static List<int> Triangulate(IReadOnlyList<Vector2> points)
    {
        var result = new List<int>();
        int n = points.Count;
        if (n < 3)
            return result;

        var idx = new List<int>(n);
        // Work in counter-clockwise order (positive signed area in y-down coords is CW,
        // so flip when the area is positive).
        float area = 0f;
        for (int i = 0; i < n; i++)
        {
            Vector2 a = points[i], b = points[(i + 1) % n];
            area += a.X * b.Y - b.X * a.Y;
        }
        if (area < 0f)
            for (int i = 0; i < n; i++) idx.Add(i);
        else
            for (int i = n - 1; i >= 0; i--) idx.Add(i);

        int guard = n * n + 10;
        while (idx.Count > 3 && guard-- > 0)
        {
            bool clipped = false;
            for (int i = 0; i < idx.Count; i++)
            {
                int i0 = idx[(i + idx.Count - 1) % idx.Count];
                int i1 = idx[i];
                int i2 = idx[(i + 1) % idx.Count];
                Vector2 a = points[i0], b = points[i1], c = points[i2];

                if (Cross(b - a, c - b) >= -0.0001f)
                    continue;   // reflex in this winding: not an ear

                bool contains = false;
                foreach (int j in idx)
                {
                    if (j == i0 || j == i1 || j == i2)
                        continue;
                    if (PointInTriangle(points[j], a, b, c))
                    {
                        contains = true;
                        break;
                    }
                }
                if (contains)
                    continue;

                result.Add(i0);
                result.Add(i1);
                result.Add(i2);
                idx.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped)
                break;   // degenerate: fall through to fan the rest
        }

        if (idx.Count >= 3)
            for (int i = 1; i < idx.Count - 1; i++)
            {
                result.Add(idx[0]);
                result.Add(idx[i]);
                result.Add(idx[i + 1]);
            }
        return result;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float d1 = Cross(b - a, p - a);
        float d2 = Cross(c - b, p - b);
        float d3 = Cross(a - c, p - c);
        bool hasNeg = d1 < 0 || d2 < 0 || d3 < 0;
        bool hasPos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(hasNeg && hasPos);
    }

    /// <summary>Screen-covering quad in pixel coordinates, UVs 0..1.</summary>
    public void DrawFullscreen(float width, float height)
    {
        _v[0] = new(new Vector3(0f, 0f, 0f), Color.White, new Vector2(0f, 0f));
        _v[1] = new(new Vector3(width, 0f, 0f), Color.White, new Vector2(1f, 0f));
        _v[2] = new(new Vector3(width, height, 0f), Color.White, new Vector2(1f, 1f));
        _v[3] = new(new Vector3(0f, height, 0f), Color.White, new Vector2(0f, 1f));

        _device.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _v, 0, 4, Indices, 0, 2);
    }
}
