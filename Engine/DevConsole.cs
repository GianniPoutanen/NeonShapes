using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace NeonShapes;

/// <summary>
/// Quake-style drop-down terminal. Toggle handled by the game (` key);
/// characters arrive through HandleTextInput (hooked to Window.TextInput).
/// </summary>
public class DevConsole
{
    private const int PanelHeight = 320;
    private const int Pad = 12;
    private const int MaxLines = 400;

    public bool IsOpen { get; private set; }

    private static readonly Color TextColor = new(190, 210, 255);
    private static readonly Color PromptColor = new(0, 240, 255);
    private static readonly Color ErrorColor = new(255, 90, 130);
    private static readonly Color AccentColor = new(255, 40, 200);
    public static readonly Color SuccessColor = new(57, 255, 20);

    private readonly SpriteFont _font;
    private readonly Texture2D _pixel;
    private readonly int _screenWidth;
    private readonly int _lineHeight;
    private readonly int _maxChars;

    private readonly List<(string Text, Color Color)> _lines = new();
    private readonly Dictionary<string, (string Help, Action<string[]> Action)> _commands = new();
    private readonly List<string> _history = new();
    private int _historyIndex = -1;
    private string _draft = "";
    private string _input = "";
    private int _scroll;          // lines scrolled up from the bottom
    private float _slide;         // 0 = closed, 1 = fully open
    private float _blink;
    private KeyboardState _prev;
    private int _prevWheel;

    private int VisibleLines => (PanelHeight - Pad * 2 - _lineHeight - 6) / _lineHeight;

    public DevConsole(SpriteFont font, Texture2D pixel, int screenWidth)
    {
        _font = font;
        _pixel = pixel;
        _screenWidth = screenWidth;
        _lineHeight = font.LineSpacing;
        _maxChars = (int)((screenWidth - Pad * 2) / font.MeasureString("M").X);

        Register("help", "list available commands", _ =>
        {
            foreach (var kv in _commands.OrderBy(k => k.Key))
                Print($"  {kv.Key,-10} {kv.Value.Help}");
        });
        Register("clear", "clear the terminal", _ => _lines.Clear());

        Print("NEONSHAPES TERMINAL", AccentColor);
        Print("type 'help' for a list of commands");
    }

    public void Register(string name, string help, Action<string[]> action) =>
        _commands[name.ToLowerInvariant()] = (help, action);

    public void Toggle() => IsOpen = !IsOpen;

    public void Close() => IsOpen = false;

    public void Print(string text) => Print(text, TextColor);

    public void Print(string text, Color color)
    {
        foreach (var raw in text.Split('\n'))
        {
            var s = raw;
            do
            {
                int take = Math.Min(s.Length, _maxChars);
                _lines.Add((s[..take], color));
                s = s[take..];
            } while (s.Length > 0);
        }
        if (_lines.Count > MaxLines)
            _lines.RemoveRange(0, _lines.Count - MaxLines);
        _scroll = 0;
    }

    public void HandleTextInput(char c)
    {
        if (!IsOpen || c == '`' || c == '~')
            return;

        _blink = 0f;
        if (c == '\b')
        {
            if (_input.Length > 0)
                _input = _input[..^1];
        }
        else if (c == '\r' || c == '\n')
        {
            Execute(_input);
            _input = "";
        }
        else if (c >= 32 && c < 127 && _input.Length < _maxChars - 3)
        {
            _input += c;
        }
    }

    public void Update(float dt)
    {
        _slide = MathHelper.Clamp(_slide + (IsOpen ? dt : -dt) * 5f, 0f, 1f);
        _blink += dt;

        var keys = Keyboard.GetState();
        var mouse = Mouse.GetState();
        if (IsOpen)
        {
            bool Pressed(Keys k) => keys.IsKeyDown(k) && _prev.IsKeyUp(k);

            if (Pressed(Keys.Escape)) IsOpen = false;
            if (Pressed(Keys.Up)) NavigateHistory(-1);
            if (Pressed(Keys.Down)) NavigateHistory(1);
            if (Pressed(Keys.PageUp))
                _scroll = Math.Min(_scroll + VisibleLines - 1, Math.Max(0, _lines.Count - VisibleLines));
            if (Pressed(Keys.PageDown))
                _scroll = Math.Max(0, _scroll - (VisibleLines - 1));

            // Mouse wheel scrolls the scrollback, 3 lines per notch.
            int wheel = mouse.ScrollWheelValue - _prevWheel;
            if (wheel != 0)
                _scroll = Math.Clamp(_scroll + wheel / 120 * 3, 0, Math.Max(0, _lines.Count - VisibleLines));
        }
        _prev = keys;
        _prevWheel = mouse.ScrollWheelValue;
    }

    private void Execute(string line)
    {
        Print("> " + line, PromptColor);
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return;

        _history.Add(line);
        _historyIndex = -1;
        _draft = "";

        if (_commands.TryGetValue(parts[0].ToLowerInvariant(), out var cmd))
        {
            try { cmd.Action(parts.Skip(1).ToArray()); }
            catch (Exception ex) { Print("error: " + ex.Message, ErrorColor); }
        }
        else
        {
            Print($"unknown command '{parts[0]}' - type 'help'", ErrorColor);
        }
    }

    private void NavigateHistory(int dir)
    {
        if (_history.Count == 0)
            return;

        if (_historyIndex == -1)
        {
            if (dir > 0) return;
            _draft = _input;
            _historyIndex = _history.Count - 1;
        }
        else
        {
            _historyIndex += dir;
            if (_historyIndex >= _history.Count)
            {
                _historyIndex = -1;
                _input = _draft;
                return;
            }
            _historyIndex = Math.Max(0, _historyIndex);
        }
        _input = _history[_historyIndex];
    }

    public void Draw(SpriteBatch sb)
    {
        if (_slide <= 0f)
            return;

        float ease = _slide * _slide * (3f - 2f * _slide);
        int y0 = (int)(-PanelHeight * (1f - ease));

        sb.Draw(_pixel, new Rectangle(0, y0, _screenWidth, PanelHeight), Color.FromNonPremultiplied(8, 4, 20, 235));
        sb.Draw(_pixel, new Rectangle(0, y0 + PanelHeight - 2, _screenWidth, 2), PromptColor);

        int inputY = y0 + PanelHeight - Pad - _lineHeight;
        int windowEnd = _lines.Count - _scroll;
        int start = Math.Max(0, windowEnd - VisibleLines);
        int ly = inputY - 4 - _lineHeight * (windowEnd - start);
        for (int i = start; i < windowEnd; i++)
        {
            sb.DrawString(_font, _lines[i].Text, new Vector2(Pad, ly), _lines[i].Color);
            ly += _lineHeight;
        }

        string cursor = _blink % 1f < 0.5f ? "_" : " ";
        sb.DrawString(_font, "> " + _input + cursor, new Vector2(Pad, inputY), PromptColor);

        if (_scroll > 0)
            sb.DrawString(_font, $"-- scrolled up {_scroll} --", new Vector2(_screenWidth - 220, y0 + Pad), AccentColor);
    }
}
