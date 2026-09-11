using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace NeonShapes;

/// <summary>
/// Neon-sign UI chrome drawn with the 1x1 pixel texture: chamfered frames with
/// faked outer glow (stacked translucent outlines, since UI draws after bloom),
/// plus the little detached dash accents the neon-button look is built on.
/// </summary>
public static class NeonUI
{
    /// <summary>Corner cut in pixels for the standard chamfered frame.</summary>
    public const int Cut = 8;

    /// <summary>Neon Future, used for sign lettering. Set once at startup.</summary>
    public static SpriteFont SignFont;

    /// <summary>Compact face for dense panels. Set once at startup.</summary>
    public static SpriteFont SmallFont;

    /// <summary>Alpha Male Modern (titles) covers letters, digits and a few
    /// marks, but not the full symbol set — headlines using anything else fall
    /// back to the body font. Neuropol (signs/body) covers all of ASCII.</summary>
    private const string TitlePunctuation = " ,-./:;=+'\"";

    public static bool TitleSafe(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (char c in text)
            if (!char.IsLetterOrDigit(c) && !TitlePunctuation.Contains(c))
                return false;
        return true;
    }

    /// <summary>Sign font for labels; the caller's font if none is loaded.</summary>
    public static SpriteFont FontFor(string text, SpriteFont fallback) =>
        SignFont ?? fallback;

    private static void Rect(SpriteBatch sb, Texture2D pixel, int x, int y, int w, int h, Color c) =>
        sb.Draw(pixel, new Rectangle(x, y, w, h), c);

    /// <summary>One chamfered outline: four edges plus stepped corners.</summary>
    private static void Outline(SpriteBatch sb, Texture2D pixel, Rectangle r, int cut, Color c, int t)
    {
        cut = Math.Clamp(cut, 0, Math.Min(r.Width, r.Height) / 2);
        // Edges, pulled in by the corner cut.
        Rect(sb, pixel, r.X + cut, r.Y, r.Width - cut * 2, t, c);
        Rect(sb, pixel, r.X + cut, r.Bottom - t, r.Width - cut * 2, t, c);
        Rect(sb, pixel, r.X, r.Y + cut, t, r.Height - cut * 2, c);
        Rect(sb, pixel, r.Right - t, r.Y + cut, t, r.Height - cut * 2, c);

        // Corner diagonals as a staircase of little blocks.
        for (int i = 0; i < cut; i++)
        {
            int o = cut - i;
            Rect(sb, pixel, r.X + o - t, r.Y + i, t, t, c);                  // top-left
            Rect(sb, pixel, r.Right - o, r.Y + i, t, t, c);                  // top-right
            Rect(sb, pixel, r.X + o - t, r.Bottom - i - t, t, t, c);         // bottom-left
            Rect(sb, pixel, r.Right - o, r.Bottom - i - t, t, t, c);         // bottom-right
        }
    }

    /// <summary>Chamfered neon frame: dark interior, bright core line, and a
    /// soft outer halo. glow scales the halo, 0 = flat outline.</summary>
    public static void Frame(SpriteBatch sb, Texture2D pixel, Rectangle r, Color color,
        float glow = 1f, int cut = Cut, bool fill = true, int thickness = 2)
    {
        if (fill)
        {
            // Interior sits inside the chamfer, so corners read as cut.
            Rect(sb, pixel, r.X + cut / 2, r.Y, r.Width - cut, r.Height,
                Color.FromNonPremultiplied(8, 4, 22, 232));
            Rect(sb, pixel, r.X, r.Y + cut / 2, r.Width, r.Height - cut,
                Color.FromNonPremultiplied(8, 4, 22, 232));
        }

        // Halo first (widest and faintest), then the core line on top.
        if (glow > 0f)
            for (int layer = 3; layer >= 1; layer--)
            {
                int e = layer * 2;
                Outline(sb, pixel, new Rectangle(r.X - e, r.Y - e, r.Width + e * 2, r.Height + e * 2),
                    cut + e, color * (0.16f / layer * glow), 1);
            }
        Outline(sb, pixel, r, cut, color, thickness);
    }

    /// <summary>The detached tick marks that flank a neon button's edges.</summary>
    public static void Dashes(SpriteBatch sb, Texture2D pixel, Rectangle r, Color color, int cut = Cut)
    {
        int seg = Math.Max(10, r.Width / 8);
        int gap = 6;
        var c = color * 0.85f;
        // Two above the top edge, two below the bottom edge.
        Rect(sb, pixel, r.X + cut + gap, r.Y - 5, seg, 2, c);
        Rect(sb, pixel, r.Right - cut - gap - seg, r.Y - 5, seg, 2, c);
        Rect(sb, pixel, r.X + cut + gap, r.Bottom + 3, seg, 2, c);
        Rect(sb, pixel, r.Right - cut - gap - seg, r.Bottom + 3, seg, 2, c);
    }

    /// <summary>Full neon button: frame, dashes, centred label. Hover brightens
    /// the whole sign. Returns the label colour used.</summary>
    public static Color Button(SpriteBatch sb, SpriteFont font, Texture2D pixel, Rectangle r,
        string label, Color color, bool hover, float scale = 1f, bool dashes = true)
    {
        var lit = hover ? Color.Lerp(color, Color.White, 0.55f) : color;
        Frame(sb, pixel, r, lit, hover ? 1.8f : 1f, Cut, true, hover ? 3 : 2);
        if (dashes)
            Dashes(sb, pixel, r, lit * (hover ? 1f : 0.7f));

        font = FontFor(label, font);
        Vector2 size = font.MeasureString(label) * scale;
        var pos = new Vector2(r.X + (r.Width - size.X) / 2f, r.Y + (r.Height - size.Y) / 2f);
        // Dark backing makes the glyphs read against the halo.
        sb.DrawString(font, label, pos + new Vector2(1, 1), Color.Black * 0.7f,
            0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        sb.DrawString(font, label, pos, hover ? Color.White : lit,
            0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        return lit;
    }

    /// <summary>Left-aligned menu row with a right-aligned key hint.</summary>
    public static void Row(SpriteBatch sb, SpriteFont font, Texture2D pixel, Rectangle r,
        string label, string hint, Color color, bool hover)
    {
        var lit = hover ? Color.Lerp(color, Color.White, 0.5f) : color;
        Frame(sb, pixel, r, lit, hover ? 1.6f : 0.8f, Cut, true, hover ? 3 : 2);
        var labelFont = FontFor(label, font);
        int ty = r.Y + (r.Height - labelFont.LineSpacing) / 2;
        sb.DrawString(labelFont, label, new Vector2(r.X + Cut + 8, ty), hover ? Color.White : lit);
        if (!string.IsNullOrEmpty(hint))
        {
            Vector2 hs = font.MeasureString(hint);
            sb.DrawString(font, hint, new Vector2(r.Right - hs.X - Cut - 8, ty),
                NeonPalette.Muted);
        }
    }

    /// <summary>Small HUD chip: a compact framed readout (icon-ish label + value).</summary>
    public static void Chip(SpriteBatch sb, SpriteFont font, Texture2D pixel, Rectangle r,
        string text, Color color, float glow = 0.9f)
    {
        Frame(sb, pixel, r, color, glow, 6);
        Vector2 s = font.MeasureString(text);
        var pos = new Vector2(r.X + (r.Width - s.X) / 2f, r.Y + (r.Height - s.Y) / 2f);
        sb.DrawString(font, text, pos + new Vector2(1, 1), Color.Black * 0.7f);
        sb.DrawString(font, text, pos, color);
    }

    // ------------------------------------------------------------ card frames

    /// <summary>How many border designs exist for a rarity.</summary>
    public static int CardVariants(string rarity) => 2;

    /// <summary>Stable per-card design pick, so a card always wears the same
    /// border across drafts.</summary>
    public static int VariantFor(string id, string rarity)
    {
        int h = 17;
        foreach (char c in id ?? "")
            h = h * 31 + c;
        return Math.Abs(h) % CardVariants(rarity);
    }

    /// <summary>Draft-card border. Rarity sets the vocabulary — commons are a
    /// bare tube, rares gain a second line, epics get cut corners and studs,
    /// legendaries a full ornate double frame that breathes — and variant
    /// picks between two designs within that rarity.</summary>
    public static void CardFrame(SpriteBatch sb, Texture2D pixel, Rectangle r, Color color,
        string rarity, int variant, bool selected, float time)
    {
        var lit = selected ? Color.Lerp(color, Color.White, 0.45f) : color;
        float glow = selected ? 1.9f : 1f;
        int t = selected ? 3 : 2;

        switch (rarity)
        {
            case "legendary":
            {
                // Breathing halo on both designs: legendaries are alive.
                float pulse = 0.75f + 0.25f * MathF.Sin(time * 2.4f);
                if (variant == 0)
                {
                    Frame(sb, pixel, r, lit, glow * (1.3f + pulse), 12, true, t);
                    Outline(sb, pixel, Inset(r, 5), 8, lit * 0.55f, 1);
                    Corners(sb, pixel, r, lit, 14, 3);      // spikes at the cuts
                }
                else
                {
                    Frame(sb, pixel, r, lit, glow * (1.3f + pulse), 4, true, t);
                    Outline(sb, pixel, Inset(r, 6), 2, lit * 0.5f, 1);
                    Outline(sb, pixel, Inset(r, 10), 2, lit * 0.3f, 1);
                    Dashes(sb, pixel, r, lit, 4);
                }
                Dashes(sb, pixel, Inset(r, -6), lit * (0.4f + 0.3f * pulse), 12);
                break;
            }

            case "epic":
                if (variant == 0)
                {
                    Frame(sb, pixel, r, lit, glow * 1.2f, 14, true, t);   // deep cuts
                    Corners(sb, pixel, r, lit * 0.8f, 16, 2);
                }
                else
                {
                    Frame(sb, pixel, r, lit, glow * 1.2f, 6, true, t);
                    Dashes(sb, pixel, r, lit * 0.9f, 6);
                    // Studs down both flanks.
                    for (int s = 1; s <= 3; s++)
                    {
                        int y = r.Y + r.Height * s / 4;
                        sb.Draw(pixel, new Rectangle(r.X - 4, y - 1, 3, 3), lit * 0.85f);
                        sb.Draw(pixel, new Rectangle(r.Right + 1, y - 1, 3, 3), lit * 0.85f);
                    }
                }
                break;

            case "rare":
                if (variant == 0)
                {
                    Frame(sb, pixel, r, lit, glow, 8, true, t);
                    Outline(sb, pixel, Inset(r, 5), 5, lit * 0.45f, 1);   // double line
                }
                else
                {
                    Frame(sb, pixel, r, lit, glow, 2, true, t);
                    Corners(sb, pixel, r, lit, 18, 2);                    // brackets
                }
                break;

            default:   // common: the plainest tube there is
                if (variant == 0)
                    Frame(sb, pixel, r, lit, glow * 0.7f, 0, true, t);
                else
                {
                    Frame(sb, pixel, r, lit, glow * 0.7f, 6, true, t);
                    sb.Draw(pixel, new Rectangle(r.X + 18, r.Y - 4, r.Width - 36, 2), lit * 0.6f);
                }
                break;
        }
    }

    private static Rectangle Inset(Rectangle r, int by) =>
        new(r.X + by, r.Y + by, r.Width - by * 2, r.Height - by * 2);

    /// <summary>L-shaped corner brackets, drawn just inside the frame.</summary>
    private static void Corners(SpriteBatch sb, Texture2D pixel, Rectangle r, Color c, int len, int t)
    {
        Rect(sb, pixel, r.X - t, r.Y - t, len, t, c);
        Rect(sb, pixel, r.X - t, r.Y - t, t, len, c);
        Rect(sb, pixel, r.Right - len + t, r.Y - t, len, t, c);
        Rect(sb, pixel, r.Right, r.Y - t, t, len, c);
        Rect(sb, pixel, r.X - t, r.Bottom, len, t, c);
        Rect(sb, pixel, r.X - t, r.Bottom - len + t, t, len, c);
        Rect(sb, pixel, r.Right - len + t, r.Bottom, len, t, c);
        Rect(sb, pixel, r.Right, r.Bottom - len + t, t, len, c);
    }

    /// <summary>Text with a neon-tube halo: the colour smeared outward in
    /// fading rings, then a near-white core, the way a lit sign reads.</summary>
    public static void GlowText(SpriteBatch sb, SpriteFont font, string text, Vector2 pos,
        Color color, float scale = 1f, float glow = 1f)
    {
        // Eight-way smear per ring; wider rings are fainter.
        for (int ring = 3; ring >= 1; ring--)
        {
            float o = ring * 2f * scale;
            var tint = color * (0.20f / ring * glow);
            for (int a = 0; a < 8; a++)
            {
                float ang = a * MathHelper.PiOver4;
                var off = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * o;
                sb.DrawString(font, text, pos + off, tint, 0f, Vector2.Zero, scale,
                    SpriteEffects.None, 0f);
            }
        }
        sb.DrawString(font, text, pos, color, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        // Hot core: the filament inside the tube.
        sb.DrawString(font, text, pos, Color.Lerp(color, Color.White, 0.65f) * 0.75f,
            0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
    }

    /// <summary>Framed progress bar with a glowing fill (base hp, charges...).</summary>
    public static void Bar(SpriteBatch sb, Texture2D pixel, Rectangle r, float frac,
        Color color, Color frame)
    {
        Frame(sb, pixel, r, frame, 0.8f, 4);
        frac = MathHelper.Clamp(frac, 0f, 1f);
        int inner = r.Width - 8;
        int w = (int)(inner * frac);
        if (w <= 0)
            return;
        var fill = new Rectangle(r.X + 4, r.Y + 4, w, r.Height - 8);
        sb.Draw(pixel, fill, color * 0.9f);
        // Hot leading edge so the bar reads as energised.
        sb.Draw(pixel, new Rectangle(fill.Right - 2, fill.Y, 2, fill.Height), Color.White * 0.8f);
    }
}
