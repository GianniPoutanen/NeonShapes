using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace NeonShapes;

/// <summary>
/// Live balance menu (`balance` terminal command): every base parameter of the
/// sim — player, base, towers — plus every numeric stat of every enemy type.
/// Arrows adjust, ctrl+S writes balance.json AND enemies.json.
/// </summary>
public class BalanceEditor
{
    public bool IsOpen;

    private class Row
    {
        public string Header;    // section divider rows have only this
        public string Label;
        public Func<float> Get;
        public Action<float> Set;
        public float Step;
    }

    private readonly List<Row> _rows = new();
    private SwarmData _data;
    private int _sel;
    private int _scroll;
    private string _flash = "";
    private float _flashTime;
    private Vector2 _mouse;

    private static readonly Color Magenta = new(255, 40, 200);
    private static readonly Color Cyan = new(0, 240, 255);
    private static readonly Color Lime = new(57, 255, 20);
    private static readonly Color Gold = new(255, 200, 40);
    private static readonly Color Dim = new(170, 180, 220);
    private static readonly Color Faint = new(120, 130, 170);

    /// <summary>Rebuilds the row list from the current data (call on open).</summary>
    public void Open(SwarmData data)
    {
        _data = data;
        _rows.Clear();
        _sel = 0;
        _scroll = 0;

        string section = null;
        foreach (var p in Balance.Schema)
        {
            string group = p.Key.Split('.')[0].ToUpperInvariant();
            if (group != section)
            {
                section = group;
                _rows.Add(new Row { Header = group });
            }
            string key = p.Key;
            _rows.Add(new Row
            {
                Label = p.Key,
                Get = () => Balance.Get(key),
                Set = v => Balance.Set(key, MathF.Round(MathF.Max(0f, v), 3)),
                Step = p.Step,
            });
        }

        // Every numeric property of every enemy type, via reflection so new
        // fields show up here automatically.
        var props = typeof(EnemyTypeDef).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && (p.PropertyType == typeof(float) || p.PropertyType == typeof(long)))
            .ToList();
        foreach (var (id, def) in data.Enemies.OrderBy(kv => kv.Key))
        {
            _rows.Add(new Row { Header = $"ENEMY: {id.ToUpperInvariant()}" });
            foreach (var prop in props)
            {
                var d = def;
                var pr = prop;
                _rows.Add(new Row
                {
                    Label = $"{id}.{prop.Name}",
                    Get = () => Convert.ToSingle(pr.GetValue(d)),
                    Set = v =>
                    {
                        v = MathF.Round(MathF.Max(0f, v), 3);
                        pr.SetValue(d, pr.PropertyType == typeof(long) ? (object)(long)v : v);
                    },
                    Step = StepFor(prop.Name),
                });
            }
        }

        IsOpen = true;
    }

    private static float StepFor(string prop)
    {
        if (prop.Contains("Radius") || prop.Contains("Range")) return 10f;
        if (prop.Contains("Arc")) return 5f;
        if (prop.Contains("Health") || prop.Contains("Speed")) return 5f;
        if (prop.Contains("Interval") || prop.Contains("Duration") ||
            prop.Contains("Regen") || prop.Contains("Reboot")) return 0.1f;
        if (prop.Contains("Knockback") || prop.Contains("Swerve")) return 0.1f;
        if (prop.Contains("Bounty")) return 1f;
        return 0.5f;
    }

    private const int RowH = 22;
    private int Visible(int screenH) => (screenH - 96 - 40) / RowH;

    private Rectangle RowRect(int visIndex, int screenW) =>
        new(40, 96 + visIndex * RowH, screenW / 2 + 60, RowH - 2);

    private void Flash(string message)
    {
        _flash = message;
        _flashTime = 1.8f;
    }

    public void Update(float dt, InputHelper input, int screenW, int screenH)
    {
        _flashTime -= dt;
        if (!IsOpen)
            return;

        _mouse = input.MousePosition;
        int visible = Visible(screenH);

        if (input.Pressed(Keys.F5) || (input.Pressed(Keys.S) && input.Down(Keys.LeftControl)))
        {
            Balance.Save();
            _data.SaveEnemies();
            Flash("balance.json + enemies.json saved");
        }

        if (input.Pressed(Keys.Up)) _sel = Math.Max(0, _sel - 1);
        if (input.Pressed(Keys.Down)) _sel = Math.Min(_rows.Count - 1, _sel + 1);
        // Skip headers when stepping with the keyboard.
        while (_sel > 0 && _rows[_sel].Header != null && input.Pressed(Keys.Up)) _sel--;
        while (_sel < _rows.Count - 1 && _rows[_sel].Header != null) _sel++;

        if (input.ScrollDelta != 0)
            _scroll -= Math.Sign(input.ScrollDelta) * 4;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _rows.Count - visible));
        if (_sel < _scroll) _scroll = _sel;
        if (_sel >= _scroll + visible) _scroll = _sel - visible + 1;

        for (int i = 0; i < visible; i++)
        {
            int idx = _scroll + i;
            if (idx >= _rows.Count || _rows[idx].Header != null)
                continue;
            if (RowRect(i, screenW).Contains(_mouse))
                _sel = idx;
        }

        var row = _rows[Math.Clamp(_sel, 0, _rows.Count - 1)];
        if (row.Header != null)
            return;
        int dir = (input.Pressed(Keys.Right) ? 1 : 0) - (input.Pressed(Keys.Left) ? 1 : 0);
        if (dir == 0)
            return;
        bool big = input.Down(Keys.LeftShift) || input.Down(Keys.RightShift) ||
            input.Down(Keys.LeftControl) || input.Down(Keys.RightControl);
        row.Set(row.Get() + dir * row.Step * (big ? 5f : 1f));
    }

    public void Draw(SpriteBatch sb, SpriteFont font, Texture2D pixel, int screenW, int screenH)
    {
        if (!IsOpen)
            return;

        int lh = font.LineSpacing;
        int visible = Visible(screenH);

        sb.Draw(pixel, new Rectangle(0, 0, screenW, screenH), Color.FromNonPremultiplied(2, 1, 8, 235));
        sb.DrawString(font, "BALANCE", new Vector2(40, 20), Magenta, 0f, Vector2.Zero, 1.4f, SpriteEffects.None, 0f);
        sb.DrawString(font, "base parameters of the sim - live, applies instantly",
            new Vector2(40, 20 + lh + 10), Faint);

        for (int i = 0; i < visible; i++)
        {
            int idx = _scroll + i;
            if (idx >= _rows.Count)
                break;
            var row = _rows[idx];
            var rect = RowRect(i, screenW);

            if (row.Header != null)
            {
                sb.DrawString(font, row.Header, new Vector2(rect.X + 4, rect.Y), Magenta);
                sb.Draw(pixel, new Rectangle(rect.X, rect.Bottom - 3, rect.Width, 1),
                    Color.FromNonPremultiplied(255, 40, 200, 90));
                continue;
            }

            bool sel = idx == _sel;
            if (sel)
                sb.Draw(pixel, rect, Color.FromNonPremultiplied(0, 240, 255, 24));
            sb.DrawString(font, (sel ? "> " : "  ") + row.Label,
                new Vector2(rect.X + 8, rect.Y), sel ? Cyan : Dim);
            sb.DrawString(font, $"{row.Get():0.###}",
                new Vector2(rect.X + 420, rect.Y), sel ? Gold : Lime);
        }

        if (_rows.Count > visible)
            sb.DrawString(font, $"wheel: scroll ({_scroll + 1}-{Math.Min(_rows.Count, _scroll + visible)}/{_rows.Count})",
                new Vector2(40, screenH - lh * 2 - 14), Faint);
        sb.DrawString(font, "arrows: adjust (shift x5)   ctrl+S/F5: save   esc: close",
            new Vector2(40, screenH - lh - 12), Faint);
        if (_flashTime > 0f)
            sb.DrawString(font, _flash, new Vector2(screenW - 360, screenH - lh - 12), Lime);
    }
}
