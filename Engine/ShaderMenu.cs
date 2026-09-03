using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace NeonShapes;

public class ShaderSlider
{
    public string Name;
    public System.Func<float> Get;
    public System.Action<float> Set;
    public float Min;
    public float Max;
    public float Step;
    public float Default;

    public ShaderSlider(string name, System.Func<float> get, System.Action<float> set,
        float min, float max, float step)
    {
        Name = name;
        Get = get;
        Set = set;
        Min = min;
        Max = max;
        Step = step;
        Default = get();
    }
}

/// <summary>Keyboard-driven panel for tweaking shader parameters live.</summary>
public class ShaderMenu
{
    public bool IsOpen;

    private readonly List<ShaderSlider> _sliders;
    private int _selected;
    private KeyboardState _prev;
    private float _repeat;

    private static readonly Color Cyan = new(0, 240, 255);
    private static readonly Color Magenta = new(255, 40, 200);
    private static readonly Color Dim = new(170, 180, 220);
    private static readonly Color Faint = new(140, 150, 190);

    public ShaderMenu(List<ShaderSlider> sliders)
    {
        _sliders = sliders;
    }

    public void Update(float dt, bool inputEnabled)
    {
        var keys = Keyboard.GetState();
        if (!IsOpen || !inputEnabled)
        {
            _prev = keys;
            return;
        }

        bool Pressed(Keys k) => keys.IsKeyDown(k) && _prev.IsKeyUp(k);

        if (Pressed(Keys.Escape)) IsOpen = false;
        if (Pressed(Keys.Up)) _selected = (_selected + _sliders.Count - 1) % _sliders.Count;
        if (Pressed(Keys.Down)) _selected = (_selected + 1) % _sliders.Count;

        var s = _sliders[_selected];
        int dir = (keys.IsKeyDown(Keys.Right) ? 1 : 0) - (keys.IsKeyDown(Keys.Left) ? 1 : 0);
        if (dir != 0)
        {
            float mult = keys.IsKeyDown(Keys.LeftShift) || keys.IsKeyDown(Keys.RightShift) ? 5f : 1f;
            bool fresh = _prev.IsKeyUp(Keys.Right) && _prev.IsKeyUp(Keys.Left);
            if (fresh)
            {
                Apply(s, dir * s.Step * mult);
                _repeat = -0.35f;   // initial delay before auto-repeat kicks in
            }
            else
            {
                _repeat += dt;
                while (_repeat > 0f)
                {
                    Apply(s, dir * s.Step * mult);
                    _repeat -= 0.04f;
                }
            }
        }

        if (Pressed(Keys.Home)) s.Set(s.Default);
        if (Pressed(Keys.R))
            foreach (var slider in _sliders)
                slider.Set(slider.Default);

        _prev = keys;
    }

    private static void Apply(ShaderSlider s, float delta) =>
        s.Set(MathHelper.Clamp(s.Get() + delta, s.Min, s.Max));

    public void Draw(SpriteBatch sb, SpriteFont font, Texture2D pixel, int screenWidth)
    {
        if (!IsOpen)
            return;

        int w = 470;
        int x = screenWidth - w - 20;
        int y = 30;
        int rowH = font.LineSpacing + 8;
        int h = rowH * (_sliders.Count + 1) + 20 + font.LineSpacing * 2 + 16;

        sb.Draw(pixel, new Rectangle(x, y, w, h), Color.FromNonPremultiplied(8, 4, 20, 230));
        sb.Draw(pixel, new Rectangle(x, y, 2, h), Cyan);
        sb.DrawString(font, "SHADER PARAMETERS", new Vector2(x + 14, y + 10), Magenta);

        int ry = y + 10 + rowH;
        for (int i = 0; i < _sliders.Count; i++)
        {
            var s = _sliders[i];
            bool sel = i == _selected;
            var c = sel ? Cyan : Dim;

            sb.DrawString(font, (sel ? "> " : "  ") + s.Name, new Vector2(x + 14, ry), c);

            int bx = x + 214, bw = 150, bh = 8;
            int by = ry + font.LineSpacing / 2 - bh / 2;
            float t = MathHelper.Clamp((s.Get() - s.Min) / (s.Max - s.Min), 0f, 1f);
            sb.Draw(pixel, new Rectangle(bx, by, bw, bh), new Color(35, 30, 60));
            sb.Draw(pixel, new Rectangle(bx, by, (int)(bw * t), bh), sel ? Cyan : new Color(120, 80, 200));
            sb.DrawString(font, s.Get().ToString("0.00"), new Vector2(bx + bw + 14, ry), c);

            ry += rowH;
        }

        sb.DrawString(font, "arrows: select/adjust   shift: x5", new Vector2(x + 14, ry + 8), Faint);
        sb.DrawString(font, "home/R: reset   esc: close", new Vector2(x + 14, ry + 8 + font.LineSpacing), Faint);
    }
}
