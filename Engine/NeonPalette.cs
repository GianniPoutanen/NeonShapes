using System;
using System.Linq;
using Microsoft.Xna.Framework;

namespace NeonShapes;

/// <summary>
/// The game's neon colour palette. Use these instead of ad-hoc Color literals
/// so shapes, UI chrome and effects stay in the same family.
/// Reference: NeonPalette.Cyan, NeonPalette.All[i], NeonPalette.ByName("lime").
/// </summary>
public static class NeonPalette
{
    // --- Violets and blues ---
    public static readonly Color Magenta = new(255, 0, 229);
    public static readonly Color Violet = new(166, 77, 255);
    public static readonly Color Indigo = new(108, 77, 255);
    public static readonly Color Azure = new(0, 168, 255);

    // --- Cyans and greens ---
    public static readonly Color Cyan = new(0, 224, 255);
    public static readonly Color Aqua = new(0, 255, 224);
    public static readonly Color Spring = new(0, 255, 163);
    public static readonly Color Green = new(0, 255, 110);

    // --- Warm accents ---
    public static readonly Color Lime = new(174, 255, 0);
    public static readonly Color Yellow = new(255, 230, 0);
    public static readonly Color Pink = new(255, 0, 144);
    public static readonly Color Blue = new(0, 102, 255);

    // --- Backdrop / chrome tones (not neon, but part of the look) ---
    public static readonly Color Panel = new(8, 4, 22);
    public static readonly Color PanelLit = new(16, 10, 38);
    public static readonly Color Ink = new(4, 2, 12);
    public static readonly Color Muted = new(120, 130, 170);

    public record Swatch(string Name, Color Color);

    /// <summary>The twelve neon hues, in palette order.</summary>
    public static readonly Swatch[] All =
    {
        new("magenta", Magenta),
        new("violet", Violet),
        new("indigo", Indigo),
        new("azure", Azure),
        new("cyan", Cyan),
        new("aqua", Aqua),
        new("spring", Spring),
        new("green", Green),
        new("lime", Lime),
        new("yellow", Yellow),
        new("pink", Pink),
        new("blue", Blue),
    };

    /// <summary>Palette colour by name, or null if there's no such swatch.</summary>
    public static Color? ByName(string name) =>
        All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))?.Color;

    /// <summary>Index into the palette, wrapping — handy for "colour per item".</summary>
    public static Color At(int index) =>
        All[((index % All.Length) + All.Length) % All.Length].Color;

    /// <summary>Smooth trip around the whole palette; t is in turns.</summary>
    public static Color Cycle(float t)
    {
        float f = (t - MathF.Floor(t)) * All.Length;
        int i = (int)f;
        return Color.Lerp(At(i), At(i + 1), f - i);
    }
}
