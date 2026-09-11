using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace NeonShapes;

/// <summary>
/// Balancing editor for the choose-3 cards (Data/perks.json): list on the left,
/// rarity + per-effect values on the right, a template strip to add new cards.
/// Opened with the `cardedit` terminal command.
/// </summary>
public class CardEditor
{
    public bool IsOpen;

    private int _sel;
    private int _row;      // 0 = enabled, 1 = rarity, 2 = one-time, 3.. = effects
    private int _scroll;
    private string _flash = "";
    private float _flashTime;
    private Vector2 _mouse;

    // Rename mode (N, or clicking the panel header): typed text becomes the
    // card's name. Swallows all other input until enter/esc.
    private bool _renaming;
    private string _nameBuffer = "";

    private static readonly Color Magenta = new(255, 40, 200);
    private static readonly Color Cyan = new(0, 240, 255);
    private static readonly Color Lime = new(57, 255, 20);
    private static readonly Color Dim = new(170, 180, 220);
    private static readonly Color Faint = new(120, 130, 170);

    private static readonly string[] Rarities = { "common", "rare", "epic", "legendary" };

    private record CardTemplate(string Key, string Label, float Default);

    // Effect chips: click one to add that stat change to the selected card.
    private static readonly CardTemplate[] CardTemplates =
    {
        new("damage", "dmg", 0.5f),
        new("damageMult", "dmg %", 0.25f),
        new("fireRateMult", "rate", 0.15f),
        new("pierce", "pierce", 1f),
        new("bulletCount", "bolts", 1f),
        new("bulletSpeedMult", "b.speed", 0.2f),
        new("accuracy", "acc", 0.35f),
        new("bulletSizeMult", "b.size", 0.4f),
        new("bulletRangeMult", "b.range", 0.25f),
        new("moveSpeedMult", "move", 0.1f),
        new("maxHp", "hp", 10f),
        new("maxHpMult", "hp %", 0.2f),
        new("regen", "regen", 1f),
        new("critChance", "crit %", 0.05f),
        new("critDamage", "crit x", 0.5f),
        new("firstStrike", "1st hit", 1f),
        new("cullRound", "execute", 1f),
        new("homeTurf", "home", 1f),
        new("frontier", "front", 1f),
        new("nightShift", "night", 1f),
    };

    private static float StepFor(string key) => key switch
    {
        "damage" => 0.25f,
        "pierce" or "bulletCount" => 1f,
        "maxHp" => 5f,
        "regen" or "critDamage" => 0.25f,
        // Conditional rules are on/off flags, not scaling values.
        "firstStrike" or "cullRound" or "homeTurf" or "frontier" or "nightShift" => 1f,
        _ => 0.05f,
    };

    private static string FormatEffect(string key, float v) => key switch
    {
        "scatter" => "shots fire a wide 5-bolt fan",
        "backfire" => "also fires a bolt backwards",
        "ricochet" => "bolts bounce to another enemy",
        "homing" => "bolts home onto enemies",
        "explosive" => "bolts explode on impact",
        "firstStrike" => "+150% dmg to full-hp targets, -15% otherwise",
        "cullRound" => "+250% dmg below 25% hp, -10% otherwise",
        "homeTurf" => "+40% dmg near the base, -20% away from it",
        "frontier" => "+40% dmg away from the base, -20% near it",
        "nightShift" => "+50% dmg while a boss lives, -10% otherwise",
        "damage" => $"{v:+0.##;-0.##} damage",
        "damageMult" => $"{v * 100:+0;-0}% damage",
        "fireRateMult" => $"{v * 100:+0;-0}% fire rate",
        "pierce" => $"{v:+0;-0} pierce",
        "bulletCount" => $"{v:+0;-0} bolt per shot",
        "bulletSpeedMult" => $"{v * 100:+0;-0}% bullet speed",
        "accuracy" => $"{-v * 100:+0;-0}% bullet spread",
        "bulletSizeMult" => $"{v * 100:+0;-0}% bullet size",
        "bulletRangeMult" => $"{v * 100:+0;-0}% bolt range",
        "moveSpeedMult" => $"{v * 100:+0;-0}% move speed",
        "maxHp" => $"{v:+0;-0} max hp",
        "maxHpMult" => $"{v * 100:+0;-0}% max hp",
        "regen" => v <= -99f ? "regen disabled" : $"{v:+0.##;-0.##} hp per sec",
        _ => $"{v:+0.##;-0.##} {key}",
    };

    /// <summary>Swap an effect with its neighbour, keeping the dictionary's
    /// order (which drives both the description and the row list).</summary>
    private static bool MoveEffect(PerkDef card, int index, int dir)
    {
        var keys = card.Effects.Keys.ToList();
        int to = index + dir;
        if (index < 0 || index >= keys.Count || to < 0 || to >= keys.Count)
            return false;
        (keys[index], keys[to]) = (keys[to], keys[index]);
        var values = keys.ToDictionary(k => k, k => card.Effects[k]);
        card.Effects.Clear();
        foreach (var k in keys)
            card.Effects[k] = values[k];
        RefreshDesc(card);
        return true;
    }

    private static void RefreshDesc(PerkDef card) =>
        card.Desc = card.Effects.Count == 0
            ? "no effects yet"
            : string.Join(", ", card.Effects.Select(e => FormatEffect(e.Key, e.Value)));

    private PerkDef Selected =>
        Perks.All.Count == 0 ? null : Perks.All[Math.Clamp(_sel, 0, Perks.All.Count - 1)];

    // The list is grouped by how the card enters play, derived from its fields.
    private static readonly string[] CategoryOrder =
    {
        "PLAYER", "PLAYER LEGENDARY", "ARSENAL", "CANNON SYNERGY", "LASER SYNERGY",
        "GRENADE SYNERGY", "BLADE SYNERGY", "SHREDDER SYNERGY", "TOWER",
    };

    private static string CategoryOf(PerkDef p)
    {
        if (p.Pool == "start")
            return "ARSENAL";
        if (!string.IsNullOrEmpty(p.RequiresPerk))
            return p.RequiresPerk switch
            {
                "weaponCannon" => "CANNON SYNERGY",
                "weaponLaser" => "LASER SYNERGY",
                "weaponGrenade" => "GRENADE SYNERGY",
                "weaponMelee" => "BLADE SYNERGY",
                "weaponSmg" => "SHREDDER SYNERGY",
                _ => "SYNERGY: " + p.RequiresPerk.ToUpperInvariant(),
            };
        if (p.UnlockKey == "unlockTowerCards")
            return "TOWER";
        return p.Rarity == "legendary" ? "PLAYER LEGENDARY" : "PLAYER";
    }

    private static int RarityRank(string rarity)
    {
        int r = Array.IndexOf(Rarities, rarity);
        return r < 0 ? Rarities.Length : r;
    }

    /// <summary>Display rows: header rows carry Card = -1; card rows index
    /// into Perks.All. Category order is fixed; within a category cards sort
    /// common -> legendary, keeping file order inside each rarity.</summary>
    private static List<(int Card, string Header)> BuildRows()
    {
        var rows = new List<(int, string)>();
        var cats = Perks.All.Select(CategoryOf).ToList();
        var order = CategoryOrder
            .Concat(cats.Distinct().Where(c => !CategoryOrder.Contains(c)));
        foreach (var cat in order)
        {
            var members = Enumerable.Range(0, Perks.All.Count)
                .Where(i => cats[i] == cat)
                .OrderBy(i => RarityRank(Perks.All[i].Rarity))   // stable sort
                .ToList();
            if (members.Count == 0)
                continue;
            rows.Add((-1, cat));
            foreach (int i in members)
                rows.Add((i, null));
        }
        return rows;
    }

    private const int ListX = 20, ListY = 52, ListW = 330;
    private const int ChipCols = 11;
    private int RowH(SpriteFont font) => font.LineSpacing + 6;

    // The list stops short of the two-row chip strip at the bottom.
    private int ListVisible(int screenH, SpriteFont font) =>
        (screenH - ListY - RowH(font) * 6) / RowH(font);

    /// <summary>Chip 0 is the new-card button; 1.. are the effect templates,
    /// laid out in two rows across the bottom.</summary>
    private Rectangle Chip(int i, SpriteFont font, int screenH)
    {
        int w = 108, h = font.LineSpacing + 8;
        int row = i / ChipCols, col = i % ChipCols;
        int bottom = screenH - h - 14;
        return new Rectangle(20 + col * (w + 4), bottom - (1 - row) * (h + 5), w, h);
    }

    private int ChipCount => CardTemplates.Length + 1;

    private void Flash(string message)
    {
        _flash = message;
        _flashTime = 1.8f;
    }

    public void Update(float dt, InputHelper input, int screenW, int screenH, SpriteFont font)
    {
        _flashTime -= dt;
        if (!IsOpen)
        {
            _renaming = false;   // don't resume a stale rename on reopen
            return;
        }

        _mouse = input.MousePosition;
        int rowH = RowH(font);
        int visible = ListVisible(screenH, font);

        // Naming swallows everything else so letters type instead of acting.
        if (_renaming)
        {
            HandleRename(input);
            return;
        }

        if (input.Pressed(Keys.F5) || (input.Pressed(Keys.S) && input.Down(Keys.LeftControl)))
        {
            Perks.Save();
            Flash("perks.json saved");
        }

        var listRows = BuildRows();

        // Wheel scrolls the card list.
        if (input.ScrollDelta != 0 && _mouse.X < ListX + ListW)
            _scroll = Math.Clamp(_scroll - input.ScrollDelta / 120 * 3, 0,
                Math.Max(0, listRows.Count - visible));

        // Chip 0 creates a card; the rest add stat changes to the selected one.
        if (input.MouseLeftPressed)
        {
            for (int i = 0; i < ChipCount; i++)
            {
                if (!Chip(i, font, screenH).Contains(_mouse))
                    continue;

                if (i == 0)
                {
                    string id = "card";
                    int n = 1;
                    while (Perks.All.Any(p => p.Id == id + n))
                        n++;
                    var card = new PerkDef
                    {
                        Id = id + n,
                        Name = "New Card",
                        Rarity = "common",
                        Effects = new Dictionary<string, float>(),
                    };
                    RefreshDesc(card);
                    Perks.Add(card);
                    _sel = Perks.All.Count - 1;
                    _row = 0;
                    ScrollToSelected(visible);
                    // Straight into naming: type the name, enter to commit.
                    _renaming = true;
                    _nameBuffer = "";
                    Flash($"new card {card.Id} - type a name");
                    return;
                }

                var target = Selected;
                if (target == null)
                    return;
                var t = CardTemplates[i - 1];
                if (target.Effects.ContainsKey(t.Key))
                {
                    Flash($"{target.Name} already has {t.Label}");
                    return;
                }
                target.Effects[t.Key] = t.Default;
                RefreshDesc(target);
                _row = 2 + target.Effects.Count;   // select the new effect row
                Flash($"added {t.Label} to {target.Name}");
                return;
            }

            // Clicking the panel header renames the card.
            if (Selected != null && HeaderRect(font, screenW).Contains(_mouse))
            {
                _renaming = true;
                _nameBuffer = Selected.Name;
                return;
            }

            // List clicks select a card (header rows don't select).
            for (int i = 0; i < visible; i++)
            {
                int idx = _scroll + i;
                if (idx >= listRows.Count)
                    break;
                if (listRows[idx].Card >= 0 &&
                    new Rectangle(ListX, ListY + 26 + i * rowH, ListW, rowH).Contains(_mouse))
                {
                    _sel = listRows[idx].Card;
                    _row = 0;
                }
            }
        }

        var card2 = Selected;
        if (card2 == null)
            return;

        // N renames the selected card.
        if (input.Pressed(Keys.N))
        {
            _renaming = true;
            _nameBuffer = card2.Name;
            return;
        }

        if (input.Pressed(Keys.Delete))
        {
            if (Perks.All.Count <= 1)
            {
                Flash("can't delete the last card");
            }
            else
            {
                Flash($"deleted {card2.Id}");
                Perks.Remove(card2);
                _sel = Math.Clamp(_sel, 0, Perks.All.Count - 1);
                _row = 0;
            }
            return;
        }

        int rows = 3 + card2.Effects.Count;
        bool shift = input.Down(Keys.LeftShift) || input.Down(Keys.RightShift);
        // Shift + up/down reorders the effects, which is the order they read
        // in on the card.
        if (shift && _row >= 3 && (input.Pressed(Keys.Up) || input.Pressed(Keys.Down)))
        {
            int step = input.Pressed(Keys.Up) ? -1 : 1;
            if (MoveEffect(card2, _row - 3, step))
            {
                _row += step;
                Flash("reordered");
            }
            return;
        }
        if (input.Pressed(Keys.Up)) _row = (_row + rows - 1) % rows;
        if (input.Pressed(Keys.Down)) _row = (_row + 1) % rows;
        _row = Math.Clamp(_row, 0, rows - 1);

        // Hovering an edit row selects it.
        for (int i = 0; i < rows; i++)
            if (EditRowRect(i, font, screenW).Contains(_mouse))
                _row = i;

        // E toggles the selected card without needing the row.
        if (input.Pressed(Keys.E))
        {
            card2.Enabled = !card2.Enabled;
            return;
        }

        // X removes the effect the cursor/selection is on.
        if (input.Pressed(Keys.X) && _row >= 3)
        {
            string gone = card2.Effects.Keys.ElementAt(_row - 3);
            card2.Effects.Remove(gone);
            RefreshDesc(card2);
            _row = Math.Clamp(_row, 0, 2 + card2.Effects.Count);
            Flash($"removed {gone}");
            return;
        }

        int dir = (input.Pressed(Keys.Right) ? 1 : 0) - (input.Pressed(Keys.Left) ? 1 : 0);
        // Mouse wheel over an edit row adjusts it in place (shift still x5);
        // each notch is one step, so fast scrolls take multiple steps.
        if (input.ScrollDelta != 0 && EditRowRect(_row, font, screenW).Contains(_mouse))
            dir += input.ScrollDelta / 120;
        bool toggleRow = input.Pressed(Keys.Enter) || input.Pressed(Keys.Space);
        if (dir == 0 && !toggleRow)
            return;
        bool big = input.Down(Keys.LeftShift) || input.Down(Keys.RightShift) ||
            input.Down(Keys.LeftControl) || input.Down(Keys.RightControl);

        if (_row == 0)
        {
            if (dir != 0 || toggleRow)
                card2.Enabled = !card2.Enabled;
        }
        else if (_row == 1)
        {
            int r = Array.IndexOf(Rarities, card2.Rarity);
            if (r < 0) r = 0;
            // Arrows/wheel step and stop at the ends; enter/space cycles around.
            card2.Rarity = toggleRow && dir == 0
                ? Rarities[(r + 1) % Rarities.Length]
                : Rarities[Math.Clamp(r + dir, 0, Rarities.Length - 1)];
        }
        else if (_row == 2)
        {
            if (dir != 0 || toggleRow)
                card2.OneTime = !card2.OneTime;
        }
        else
        {
            string key = card2.Effects.Keys.ElementAt(_row - 3);
            float step = StepFor(key) * (big ? 5f : 1f);
            card2.Effects[key] = MathF.Round(
                MathHelper.Clamp(card2.Effects[key] + dir * step, -10000f, 10000f), 3);
            RefreshDesc(card2);
        }
    }

    /// <summary>Escape while naming cancels the rename instead of closing the
    /// editor. True = consumed.</summary>
    public bool ConsumeEscape()
    {
        if (!_renaming)
            return false;
        _renaming = false;
        return true;
    }

    private void ScrollToSelected(int visible)
    {
        int di = BuildRows().FindIndex(r => r.Card == _sel);
        if (di >= 0)
            _scroll = Math.Max(0, di - visible / 2);
    }

    /// <summary>Name typing: letters/digits/space/dash/apostrophe, backspace
    /// deletes, enter commits, esc cancels.</summary>
    private void HandleRename(InputHelper input)
    {
        if (input.Pressed(Keys.Escape))
        {
            _renaming = false;
            return;
        }
        if (input.Pressed(Keys.Enter))
        {
            _renaming = false;
            string text = _nameBuffer.Trim();
            if (text.Length == 0)
                return;
            var card = Selected;
            if (card == null)
                return;
            card.Name = text;
            Flash($"named {text}");
            return;
        }
        if (input.Pressed(Keys.Back) && _nameBuffer.Length > 0)
            _nameBuffer = _nameBuffer[..^1];

        bool shift = input.Down(Keys.LeftShift) || input.Down(Keys.RightShift);
        for (Keys k = Keys.A; k <= Keys.Z; k++)
            if (input.Pressed(k))
            {
                char c = (char)('a' + (k - Keys.A));
                _nameBuffer += shift ? char.ToUpperInvariant(c) : c;
            }
        for (Keys k = Keys.D0; k <= Keys.D9; k++)
            if (input.Pressed(k))
                _nameBuffer += (char)('0' + (k - Keys.D0));
        if (input.Pressed(Keys.Space)) _nameBuffer += ' ';
        if (input.Pressed(Keys.OemMinus)) _nameBuffer += '-';
        if (input.Pressed(Keys.OemQuotes)) _nameBuffer += '\'';
    }

    private Rectangle HeaderRect(SpriteFont font, int screenW) =>
        new(screenW - 440, ListY, 420, font.LineSpacing + 8);

    /// <summary>Roughly the text column a draft card gives the description, so
    /// the preview here stacks the same way it will in game.</summary>
    private const int DescWrapW = 210;

    private List<string> DescLines(SpriteFont font)
    {
        var card = Selected;
        return card == null
            ? new List<string>()
            : Wrap(card.Desc, font, DescWrapW);
    }

    private static List<string> Wrap(string text, SpriteFont font, float width)
    {
        var lines = new List<string>();
        string line = "";
        foreach (var w in (text ?? "").Split(' '))
        {
            string next = line.Length == 0 ? w : line + " " + w;
            if (font.MeasureString(next).X <= width || line.Length == 0)
            {
                line = next;
                continue;
            }
            lines.Add(line);
            line = w;
        }
        if (line.Length > 0)
            lines.Add(line);
        return lines.Count == 0 ? new List<string> { "" } : lines;
    }

    /// <summary>Rows start below the header plus however many lines the
    /// description currently wraps to.</summary>
    private Rectangle EditRowRect(int i, SpriteFont font, int screenW)
    {
        int lh = font.LineSpacing;
        int top = ListY + 26 + lh * (1 + DescLines(font).Count);
        return new Rectangle(screenW - 420, top + i * (lh + 6) - 2, 400, lh + 6);
    }

    public void Draw(SpriteBatch sb, SpriteFont font, Texture2D pixel, int screenW, int screenH)
    {
        if (!IsOpen)
            return;

        int lh = font.LineSpacing;
        int rowH = RowH(font);
        int visible = ListVisible(screenH, font);

        sb.Draw(pixel, new Rectangle(0, 0, screenW, screenH), Color.FromNonPremultiplied(2, 1, 8, 225));
        sb.DrawString(font, "CARD EDITOR", new Vector2(20, 14), Magenta);
        sb.DrawString(font, "N: rename  X: drop effect  shift+up/down: reorder  E: on/off  del: delete  ctrl+S: save",
            new Vector2(screenW - 940, 14), Faint);

        // Card list, grouped by category with header rows.
        var listRows = BuildRows();
        int listH = 26 + visible * rowH + 8;
        sb.Draw(pixel, new Rectangle(ListX, ListY, ListW, listH), Color.FromNonPremultiplied(8, 4, 20, 242));
        sb.Draw(pixel, new Rectangle(ListX, ListY, 2, listH), Magenta);
        sb.DrawString(font, $"CARDS ({Perks.All.Count})", new Vector2(ListX + 12, ListY + 4), Magenta);
        for (int i = 0; i < visible; i++)
        {
            int idx = _scroll + i;
            if (idx >= listRows.Count)
                break;
            int y = ListY + 28 + i * rowH;
            if (listRows[idx].Card < 0)
            {
                // Category header: dim rule line with the group name.
                sb.Draw(pixel, new Rectangle(ListX + 8, y + rowH / 2, ListW - 20, 1),
                    Color.FromNonPremultiplied(255, 40, 200, 60));
                sb.Draw(pixel, new Rectangle(ListX + 8, y - 1, 150, rowH - 4),
                    Color.FromNonPremultiplied(2, 1, 8, 255));
                sb.DrawString(font, listRows[idx].Header, new Vector2(ListX + 10, y), Magenta);
                continue;
            }
            var p = Perks.All[listRows[idx].Card];
            bool sel = listRows[idx].Card == _sel;
            var rc = SwarmScene.RarityColor(p.Rarity);
            var offColor = new Color(85, 90, 115);
            if (sel)
                sb.Draw(pixel, new Rectangle(ListX + 4, ListY + 26 + i * rowH, ListW - 8, rowH - 2),
                    Color.FromNonPremultiplied(0, 240, 255, 26));
            sb.DrawString(font, (sel ? "> " : "  ") + p.Name,
                new Vector2(ListX + 22, y),
                !p.Enabled ? offColor : sel ? Cyan : rc);
            if (!p.Enabled)
                sb.DrawString(font, "off", new Vector2(ListX + ListW - 62, y),
                    new Color(255, 90, 130));
            string tag = p.Rarity[..1].ToUpperInvariant();
            sb.DrawString(font, tag, new Vector2(ListX + ListW - 26, y),
                p.Enabled ? rc : offColor);
        }
        if (listRows.Count > visible)
            sb.DrawString(font, $"wheel: scroll ({_scroll + 1}-{Math.Min(_scroll + visible, listRows.Count)})",
                new Vector2(ListX + 10, ListY + listH + 4), Faint);

        // Edit panel.
        var card = Selected;
        if (card != null)
        {
            int px = screenW - 440, pw = 420;
            int rows = 3 + card.Effects.Count;
            var descLines = DescLines(font);
            int ph = 26 + lh * (1 + descLines.Count) + rows * (lh + 6) + lh * 2 + 16;
            sb.Draw(pixel, new Rectangle(px, ListY, pw, ph), Color.FromNonPremultiplied(8, 4, 20, 242));
            sb.Draw(pixel, new Rectangle(px, ListY, 2, ph), _renaming ? Lime : Cyan);
            // Header doubles as the rename field (click it, or press N).
            if (_renaming)
                sb.Draw(pixel, HeaderRect(font, screenW), Color.FromNonPremultiplied(57, 255, 20, 22));
            sb.DrawString(font,
                _renaming ? $"name: {_nameBuffer}_" : $"{card.Name}  ({card.Id})",
                new Vector2(px + 14, ListY + 6), _renaming ? Lime : Cyan);
            // The description stacks exactly as the card will wrap it.
            for (int d = 0; d < descLines.Count; d++)
                sb.DrawString(font, descLines[d], new Vector2(px + 14, ListY + 6 + lh * (1 + d)), Dim);

            void Row(int i, string label, string value, Color valueColor)
            {
                bool sel = i == _row;
                var rect = EditRowRect(i, font, screenW);
                if (sel)
                    sb.Draw(pixel, rect, Color.FromNonPremultiplied(0, 240, 255, 24));
                sb.DrawString(font, (sel ? "> " : "  ") + label, new Vector2(px + 14, rect.Y + 2),
                    sel ? Cyan : Dim);
                sb.DrawString(font, value, new Vector2(px + 240, rect.Y + 2), valueColor);
            }

            Row(0, "enabled", card.Enabled ? "yes" : "no",
                card.Enabled ? Lime : new Color(255, 90, 130));
            Row(1, "rarity", card.Rarity, SwarmScene.RarityColor(card.Rarity));
            Row(2, "one-time", card.OneTime ? "yes" : "no",
                card.OneTime ? Lime : Faint);
            int e = 3;
            foreach (var kv in card.Effects)
                Row(e++, kv.Key, $"{kv.Value:0.###}", _row == e - 1 ? Cyan : Dim);
        }

        // Chip strip: new-card button, then stat changes to add to the selection.
        sb.DrawString(font, "new card / add stat change to selected:",
            new Vector2(20, Chip(0, font, screenH).Y - lh - 4), Faint);
        for (int i = 0; i < ChipCount; i++)
        {
            var chip = Chip(i, font, screenH);
            bool hover = chip.Contains(_mouse);
            bool isNew = i == 0;
            bool has = !isNew && Selected != null &&
                Selected.Effects.ContainsKey(CardTemplates[i - 1].Key);
            sb.Draw(pixel, chip, isNew
                ? Color.FromNonPremultiplied(10, 26, 12, 245)
                : Color.FromNonPremultiplied(10, 6, 24, 245));
            var border = hover ? (isNew ? Lime : Cyan)
                : isNew ? new Color(57, 255, 20) * 0.7f
                : has ? new Color(60, 66, 96) : new Color(90, 100, 150);
            sb.Draw(pixel, new Rectangle(chip.X, chip.Y, chip.Width, 1), border);
            sb.Draw(pixel, new Rectangle(chip.X, chip.Bottom - 1, chip.Width, 1), border);
            sb.Draw(pixel, new Rectangle(chip.X, chip.Y, 1, chip.Height), border);
            sb.Draw(pixel, new Rectangle(chip.Right - 1, chip.Y, 1, chip.Height), border);
            // Effects already on the card dim out; they can't be added twice.
            sb.DrawString(font, isNew ? "+ NEW" : CardTemplates[i - 1].Label,
                new Vector2(chip.X + 6, chip.Y + 3),
                isNew ? Lime : hover ? Cyan : has ? new Color(70, 76, 104) : Dim);
        }

        if (_flashTime > 0f)
            sb.DrawString(font, _flash, new Vector2(20, ListY + listH + rowH),
                _flash.StartsWith("can't") ? new Color(255, 90, 130) : Lime);
    }
}
