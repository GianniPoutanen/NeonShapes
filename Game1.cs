using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace NeonShapes;

/// <summary>
/// Engine host: owns the neon render pipeline (grid -> shapes -> bloom), the
/// terminal, the shader menu and the debug overlay. Game logic lives in Scenes;
/// switch with the `scene` terminal command.
/// </summary>
public class Game1 : Game
{
    public const int Width = 1280;
    public const int Height = 720;

    private readonly GraphicsDeviceManager _graphics;
    private readonly string _screenshotPath;
    private readonly float _screenshotAt = 2f;
    private readonly string _startScene = "swarm";
    private readonly bool _openConsoleAtStart;
    private readonly bool _openMenuAtStart;
    private readonly bool _openUpgradesAtStart;
    private readonly bool _aimTestAtStart;
    private readonly bool _autoFireAtStart;
    private readonly int? _playLevelAtStart;
    private readonly int? _editLevelAtStart;

    private QuadRenderer _quads;
    private ShapeRenderer _shapes;
    private Effect _neon;
    private BloomFilter _bloom;
    private RenderTarget2D _sceneTarget;
    private RenderTarget2D _wallTarget;
    private Matrix _viewProjection;

    private SpriteBatch _spriteBatch;
    private SpriteFont _font;
    private SpriteFont _smallFont;
    private SpriteFont _titleFont;
    private SpriteFont _signFont;
    private SpriteFont _monoFont;
    private Texture2D _pixel;
    private DevConsole _console;
    private ShaderMenu _shaderMenu;
    private readonly VisualSettings _settings = new();
    private bool _debug;
    private KeyboardState _prevKeys;
    private MouseState _prevMouse;
    private readonly Vector4[] _rippleData = new Vector4[4];
    private readonly Stopwatch _frameWatch = new();
    private float _fps;
    private float _time;

    private SceneContext _ctx;
    private Dictionary<string, Func<Scene>> _sceneFactories;
    private Scene _scene;
    private string _sceneName = "";

    public Game1(string[] args = null)
    {
        _graphics = new GraphicsDeviceManager(this);
        _graphics.PreferredBackBufferWidth = Width;
        _graphics.PreferredBackBufferHeight = Height;
        Content.RootDirectory = "Content";
        IsMouseVisible = true;
        Window.Title = "NeonShapes";

        // Dev harness: `dotnet run -- --screenshot out.png [--at 6] [--scene swarm]
        // [--console] [--menu] [--upgrades] [--debug]` for headless-ish captures.
        if (args != null)
        {
            int i = Array.IndexOf(args, "--screenshot");
            if (i >= 0 && i + 1 < args.Length)
                _screenshotPath = args[i + 1];
            i = Array.IndexOf(args, "--at");
            if (i >= 0 && i + 1 < args.Length && float.TryParse(args[i + 1], out float at))
                _screenshotAt = at;
            i = Array.IndexOf(args, "--scene");
            if (i >= 0 && i + 1 < args.Length)
                _startScene = args[i + 1];
            _openConsoleAtStart = Array.IndexOf(args, "--console") >= 0;
            _openMenuAtStart = Array.IndexOf(args, "--menu") >= 0;
            _openUpgradesAtStart = Array.IndexOf(args, "--upgrades") >= 0;
            _aimTestAtStart = Array.IndexOf(args, "--aimtest") >= 0;
            _autoFireAtStart = Array.IndexOf(args, "--autofire") >= 0;
            i = Array.IndexOf(args, "--play");
            if (i >= 0)
                _playLevelAtStart = i + 1 < args.Length && int.TryParse(args[i + 1], out int lv) ? lv : 1;
            i = Array.IndexOf(args, "--edit");
            if (i >= 0)
                _editLevelAtStart = i + 1 < args.Length && int.TryParse(args[i + 1], out int el) ? el : 1;
            _debug = Array.IndexOf(args, "--debug") >= 0;
        }
    }

    protected override void Initialize()
    {
        _viewProjection = Matrix.CreateOrthographicOffCenter(0, Width, Height, 0, 0, 1);
        base.Initialize();
    }

    protected override void LoadContent()
    {
        _quads = new QuadRenderer(GraphicsDevice);
        _neon = Content.Load<Effect>("Neon");
        _shapes = new ShapeRenderer(_neon, _quads, _settings);
        _bloom = new BloomFilter(GraphicsDevice, Content.Load<Effect>("Bloom"), _quads, Width, Height);
        // HDR scene target: overlapping additive glow accumulates past 1.0
        // instead of clipping to flat white; bloom tone-maps it back down.
        _sceneTarget = new RenderTarget2D(GraphicsDevice, Width, Height, false,
            SurfaceFormat.HdrBlendable, DepthFormat.None);
        _wallTarget = new RenderTarget2D(GraphicsDevice, Width, Height);

        _spriteBatch = new SpriteBatch(GraphicsDevice);
        // Alpha Male Modern for screen titles, Neuropol X for buttons and body
        // text; Consolas stays for the console and data editors, whose columns
        // need fixed-width glyphs.
        _monoFont = Content.Load<SpriteFont>("Console");
        _font = Content.Load<SpriteFont>("NeonBody");
        _smallFont = Content.Load<SpriteFont>("NeonSmall");
        _signFont = Content.Load<SpriteFont>("NeonSign");
        _titleFont = Content.Load<SpriteFont>("NeonTitle");
        NeonUI.SignFont = _signFont;
        NeonUI.SmallFont = _smallFont;
        // Neuropol's own vertical metrics run tight for stacked UI lines, so
        // open them up once here — every `font.LineSpacing` reader benefits.
        _font.LineSpacing += 5;
        _smallFont.LineSpacing += 4;
        _signFont.LineSpacing += 3;
        _pixel = new Texture2D(GraphicsDevice, 1, 1);
        _pixel.SetData(new[] { Color.White });

        _console = new DevConsole(_monoFont, _pixel, Width);
        Window.TextInput += (_, e) => _console.HandleTextInput(e.Character);

        _shaderMenu = new ShaderMenu(new List<ShaderSlider>
        {
            new("Glow Power", () => _settings.GlowPower, v => _settings.GlowPower = v, 0.5f, 6f, 0.1f),
            new("Glow Reach", () => _settings.GlowScale, v => _settings.GlowScale = v, 0f, 3f, 0.05f),
            new("Core Thickness", () => _settings.ThicknessScale, v => _settings.ThicknessScale = v, 0f, 4f, 0.05f),
            new("Flicker", () => _settings.FlickerScale, v => _settings.FlickerScale = v, 0f, 6f, 0.1f),
            new("Grid Brightness", () => _settings.GridBrightness, v => _settings.GridBrightness = v, 0f, 3f, 0.05f),
            new("Background", () => _settings.BackgroundStyle, v => _settings.BackgroundStyle = v,
                0f, VisualSettings.BackgroundNames.Length - 1, 1f),
            new("Bloom Threshold", () => _bloom.Threshold, v => _bloom.Threshold = v, 0f, 0.99f, 0.01f),
            new("Bloom Intensity", () => _bloom.BloomIntensity, v => _bloom.BloomIntensity = v, 0f, 4f, 0.05f),
            new("Base Intensity", () => _bloom.BaseIntensity, v => _bloom.BaseIntensity = v, 0f, 2f, 0.05f),
            new("Bloom Saturation", () => _bloom.BloomSaturation, v => _bloom.BloomSaturation = v, 0f, 3f, 0.05f),
            new("Base Saturation", () => _bloom.BaseSaturation, v => _bloom.BaseSaturation = v, 0f, 3f, 0.05f),
            new("Blur Amount", () => _bloom.BlurAmount, v => _bloom.BlurAmount = v, 0.5f, 8f, 0.1f),
            new("Scanlines", () => _bloom.ScanlineIntensity, v => _bloom.ScanlineIntensity = v, 0f, 0.5f, 0.01f),
            new("Exposure", () => _bloom.Exposure, v => _bloom.Exposure = v, 0.5f, 3f, 0.05f),
        });

        _ctx = new SceneContext
        {
            Game = this,
            Device = GraphicsDevice,
            Shapes = _shapes,
            Font = _font,
            SmallFont = _smallFont,
            TitleFont = _titleFont,
            SignFont = _signFont,
            MonoFont = _monoFont,
            Pixel = _pixel,
            Console = _console,
            Settings = _settings,
            Width = Width,
            Height = Height,
        };
        _sceneFactories = new Dictionary<string, Func<Scene>>(StringComparer.OrdinalIgnoreCase)
        {
            ["showcase"] = () => new ShowcaseScene(_ctx),
            ["swarm"] = () => new SwarmScene(_ctx),
        };

        RegisterCommands();
        SwitchScene(_sceneFactories.ContainsKey(_startScene) ? _startScene : "swarm");

        if (_openConsoleAtStart)
        {
            _console.Toggle();
            foreach (char c in "help\r")
                _console.HandleTextInput(c);
        }
        if (_openMenuAtStart)
            _shaderMenu.IsOpen = true;
        // --bg <name>: pick the backdrop variant at launch.
        var startArgs = Environment.GetCommandLineArgs();
        int bgArg = Array.IndexOf(startArgs, "--bg");
        if (bgArg >= 0 && bgArg + 1 < startArgs.Length)
        {
            int bi = Array.FindIndex(VisualSettings.BackgroundNames, n =>
                n.Equals(startArgs[bgArg + 1], StringComparison.OrdinalIgnoreCase));
            if (bi >= 0)
                _settings.BackgroundStyle = bi;
        }
        if (_openUpgradesAtStart && _scene is SwarmScene swarm)
            swarm.OpenUpgrades();
        if (_scene is SwarmScene sw)
        {
            if (_playLevelAtStart is int play)
                sw.StartLevel(play - 1);
            if (_editLevelAtStart is int edit)
            {
                sw.OpenEditorOnLevel(edit - 1);
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "--waves") >= 0)
                    sw.OpenWaveEditor();
            }
            if (_aimTestAtStart)
                sw.StartAimTest();
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--towers") >= 0)
                sw.DebugTowers();
            int draftArg = Array.IndexOf(Environment.GetCommandLineArgs(), "--draft");
            if (draftArg >= 0)
                sw.DebugDraft(draftArg + 1 < Environment.GetCommandLineArgs().Length
                    ? Environment.GetCommandLineArgs()[draftArg + 1]
                    : null);
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--build") >= 0)
                sw.DebugBuild();
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--alltowers") >= 0)
                sw.DebugAllTowers();
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--treeedit") >= 0)
                sw.OpenTreeEditor();
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--cardedit") >= 0)
                sw.OpenCardEditor();
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--cardtest") >= 0)
                sw.OpenCardTester();
            var cliArgs = Environment.GetCommandLineArgs();
            int spawnArg = Array.IndexOf(cliArgs, "--spawn");
            if (spawnArg >= 0 && spawnArg + 1 < cliArgs.Length)
                sw.DebugSpawn(cliArgs[spawnArg + 1], 8,
                    Array.IndexOf(cliArgs, "--elite") >= 0);
            int weaponArg = Array.IndexOf(cliArgs, "--weapon");
            if (weaponArg >= 0 && weaponArg + 1 < cliArgs.Length)
                sw.DebugWeapon(cliArgs[weaponArg + 1]);
            if (Array.IndexOf(cliArgs, "--ascedit") >= 0)
                sw.OpenAscEditor();
            if (Array.IndexOf(cliArgs, "--balance") >= 0)
                sw.OpenBalanceEditor();
            if (Array.IndexOf(cliArgs, "--asc") >= 0)
                sw.OpenAscension();
            if (_autoFireAtStart)
                sw.EnableAutoFire();
        }
    }

    private void RegisterCommands()
    {
        _console.Register("debug", "toggle the debug overlay", _ =>
        {
            _debug = !_debug;
            _console.Print("debug mode " + (_debug ? "ON" : "OFF"), DevConsole.SuccessColor);
        });
        _console.Register("shaders", "open the shader parameter menu", _ =>
        {
            _shaderMenu.IsOpen = true;
            _console.Print("shader menu opened", DevConsole.SuccessColor);
            _console.Close();
        });
        _console.Register("bg", "background: bg [name|next] (grid dots hex scan circuit stars waves void)", args =>
        {
            var names = VisualSettings.BackgroundNames;
            if (args.Length == 0)
            {
                _console.Print($"background: {_settings.BackgroundName}");
                _console.Print("available: " + string.Join(", ", names));
                return;
            }
            int idx;
            if (args[0] is "next" or "cycle")
                idx = ((int)_settings.BackgroundStyle + 1) % names.Length;
            else
                idx = Array.FindIndex(names, n =>
                    n.Equals(args[0], StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                _console.Print("unknown background: " + args[0], new Color(255, 90, 130));
                _console.Print("available: " + string.Join(", ", names));
                return;
            }
            _settings.BackgroundStyle = idx;
            _console.Print($"background: {names[idx]}", DevConsole.SuccessColor);
            _console.Close();
        });
        _console.Register("palette", "list the neon palette colours", _ =>
        {
            foreach (var s in NeonPalette.All)
                _console.Print($"  {s.Name,-8} {s.Color.R,3},{s.Color.G,3},{s.Color.B,3}", s.Color);
        });
        _console.Register("scene", "list scenes or switch: scene <name>", args =>
        {
            if (args.Length == 0)
            {
                _console.Print($"current: {_sceneName}");
                _console.Print("available: " + string.Join(", ", _sceneFactories.Keys.OrderBy(k => k)));
            }
            else if (_sceneFactories.ContainsKey(args[0]))
            {
                SwitchScene(args[0]);
                _console.Close();
            }
            else
            {
                _console.Print($"no scene named '{args[0]}'", new Color(255, 90, 130));
            }
        });
        _console.Register("give", "swarm cheat: give <shards>", args =>
        {
            if (_scene is not SwarmScene swarm)
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
            else if (args.Length > 0 && long.TryParse(args[0], out long amount))
            {
                swarm.GiveShards(amount);
                _console.Print($"granted {amount} shards", DevConsole.SuccessColor);
            }
            else
                _console.Print("usage: give <amount>", new Color(255, 90, 130));
        });
        _console.Register("spawn", "swarm cheat: spawn <type> [count] [elite]", args =>
        {
            if (_scene is not SwarmScene swarm)
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
            else if (args.Length > 0)
            {
                int count = args.Length > 1 && int.TryParse(args[1], out int n) ? n : 5;
                bool elite = args.Contains("elite");
                string result = swarm.DebugSpawn(args[0], Math.Clamp(count, 1, 100), elite);
                _console.Print(result, result.StartsWith("unknown")
                    ? new Color(255, 90, 130) : DevConsole.SuccessColor);
                _console.Close();
            }
            else
                _console.Print("usage: spawn <type> [count]", new Color(255, 90, 130));
        });
        _console.Register("treeedit", "swarm: open the skill tree editor", _ =>
        {
            if (_scene is SwarmScene swarm)
            {
                swarm.OpenTreeEditor();
                _console.Close();
            }
            else
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
        });
        _console.Register("asc", "swarm: open the ascension tree", _ =>
        {
            if (_scene is not SwarmScene swarm)
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
            else if (swarm.OpenAscension())
                _console.Close();
            else
                _console.Print("locked - the ascension tree opens after your first ascension",
                    new Color(255, 170, 60));
        });
        _console.Register("ascedit", "swarm: open the ascension tree editor", _ =>
        {
            if (_scene is SwarmScene swarm)
            {
                swarm.OpenAscEditor();
                _console.Close();
            }
            else
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
        });
        _console.Register("balance", "swarm: live editor for base parameters (player/towers/enemies)", _ =>
        {
            if (_scene is SwarmScene swarm)
            {
                swarm.OpenBalanceEditor();
                _console.Close();
            }
            else
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
        });
        _console.Register("cards", "swarm: card tester - add/remove card effects on the run", _ =>
        {
            if (_scene is SwarmScene swarm)
            {
                swarm.OpenCardTester();
                _console.Close();
            }
            else
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
        });
        _console.Register("cardedit", "swarm: open the choose-3 card editor", _ =>
        {
            if (_scene is SwarmScene swarm)
            {
                swarm.OpenCardEditor();
                _console.Close();
            }
            else
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
        });
        _console.Register("respec", "swarm: reset the skill tree, refund shards", _ =>
        {
            if (_scene is SwarmScene swarm)
                _console.Print($"tree reset - refunded {swarm.RespecTree()} shards", DevConsole.SuccessColor);
            else
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
        });
        _console.Register("wipe", "swarm: reset ALL progress (type: wipe confirm)", args =>
        {
            if (_scene is not SwarmScene swarm)
            {
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
            }
            else if (args.Length > 0 && args[0] == "confirm")
            {
                swarm.WipeSave();
                _console.Print("all progress wiped - shards, trees, essence, lives, stats",
                    DevConsole.SuccessColor);
            }
            else
            {
                _console.Print("this erases EVERYTHING: shards, both trees, essence, lives, stats",
                    new Color(255, 170, 60));
                _console.Print("type 'wipe confirm' to proceed", new Color(255, 170, 60));
            }
        });
        _console.Register("reload", "swarm: re-read Data/*.json (enemies, skills, perks)", _ =>
        {
            if (_scene is SwarmScene swarm)
            {
                swarm.ReloadData();
                _console.Print("swarm data reloaded", DevConsole.SuccessColor);
            }
            else
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
        });
        _console.Register("wave", "swarm cheat: jump to wave <n>", args =>
        {
            if (_scene is not SwarmScene swarm)
                _console.Print("only works in the swarm scene", new Color(255, 90, 130));
            else if (args.Length > 0 && int.TryParse(args[0], out int n) && n >= 1)
            {
                swarm.JumpToWave(n - 1);
                _console.Print($"jumped to wave {n}", DevConsole.SuccessColor);
                _console.Close();
            }
            else
                _console.Print("usage: wave <number>", new Color(255, 90, 130));
        });
        _console.Register("quit", "exit the game", _ => Exit());
    }

    private void SwitchScene(string name)
    {
        _scene?.Exit();
        _sceneName = name.ToLowerInvariant();
        _scene = _sceneFactories[_sceneName]();
        _scene.Enter();
        _console.Print($"scene: {_sceneName}", DevConsole.SuccessColor);
    }

    protected override void UnloadContent()
    {
        _scene?.Exit();   // persist saves on shutdown
        base.UnloadContent();
    }

    protected override void Update(GameTime gameTime)
    {
        float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
        _time = (float)gameTime.TotalGameTime.TotalSeconds;

        var keys = Keyboard.GetState();
        var mouse = Mouse.GetState();
        var input = new InputHelper(keys, _prevKeys, mouse, _prevMouse);

        if (input.Pressed(Keys.OemTilde))
            _console.Toggle();

        // Escape: console/menu absorb it internally; then the scene gets a
        // chance to consume it; only then does it quit the game.
        bool uiOpen = _console.IsOpen || _shaderMenu.IsOpen;
        if (GamePad.GetState(PlayerIndex.One).Buttons.Back == ButtonState.Pressed ||
            (!uiOpen && input.Pressed(Keys.Escape) && !_scene.OnEscape()))
            Exit();

        _console.Update(dt);
        _shaderMenu.Update(dt, !_console.IsOpen);

        bool inputEnabled = !_console.IsOpen && !_shaderMenu.IsOpen;
        _scene.Update(dt, input, inputEnabled);

        _prevKeys = keys;
        _prevMouse = mouse;
        base.Update(gameTime);
    }

    protected override void Draw(GameTime gameTime)
    {
        float real = (float)_frameWatch.Elapsed.TotalSeconds;
        _frameWatch.Restart();
        if (real > 0f)
            _fps = _fps <= 0f ? 1f / real : MathHelper.Lerp(_fps, 1f / real, 0.05f);

        GraphicsDevice.DepthStencilState = DepthStencilState.None;
        GraphicsDevice.RasterizerState = RasterizerState.CullNone;

        Vector2 camOffset = _scene.CameraCenter - new Vector2(Width / 2f, Height / 2f);
        Matrix worldVP = Matrix.CreateTranslation(-camOffset.X, -camOffset.Y, 0f) * _viewProjection;

        // --- Wall mask pass first: union of all wall shapes in white ---
        bool walls = _scene.HasWalls;
        if (walls)
        {
            GraphicsDevice.SetRenderTarget(_wallTarget);
            GraphicsDevice.Clear(Color.Transparent);
            GraphicsDevice.BlendState = BlendState.Additive;
            _shapes.BeginMask(worldVP, _time);
            _scene.DrawWallMask(_time);
        }

        // --- Scene pass: grid background, walls, then additive neon shapes ---
        GraphicsDevice.SetRenderTarget(_sceneTarget);
        GraphicsDevice.Clear(Color.Black);

        GraphicsDevice.BlendState = BlendState.Opaque;
        _neon.Parameters["ViewProjection"].SetValue(_viewProjection);
        _neon.Parameters["Time"].SetValue(_time);
        _neon.Parameters["Resolution"].SetValue(new Vector2(Width, Height));
        _neon.Parameters["CameraOffset"].SetValue(camOffset);
        _neon.Parameters["GridColor"].SetValue(_scene.GridTint * _settings.GridBrightness);
        _neon.Parameters["BgStyle"].SetValue(_settings.BackgroundStyle);
        Array.Clear(_rippleData, 0, _rippleData.Length);
        _scene.FillGridRipples(_rippleData);
        _neon.Parameters["Ripples"].SetValue(_rippleData);
        _neon.CurrentTechnique = _neon.Techniques["Grid"];
        _neon.CurrentTechnique.Passes[0].Apply();
        _quads.DrawFullscreen(Width, Height);

        // --- Wall fill pass: mask -> patterned interior + rim, over the grid ---
        if (walls)
        {
            GraphicsDevice.BlendState = BlendState.AlphaBlend;
            _neon.Parameters["WallMask"].SetValue(_wallTarget);
            _neon.Parameters["WallColor"].SetValue(new Vector3(0.45f, 0.35f, 0.95f));
            _neon.Parameters["WallSurge"].SetValue(_scene.WallSurge);
            _neon.CurrentTechnique = _neon.Techniques["WallRender"];
            _neon.CurrentTechnique.Passes[0].Apply();
            _quads.DrawFullscreen(Width, Height);
        }

        GraphicsDevice.BlendState = BlendState.Additive;
        _shapes.Begin(worldVP, _time);
        _scene.DrawWorld(_time);

        // --- Post pass: bloom + scanlines to the back buffer ---
        _bloom.Draw(_sceneTarget, null, Width, Height);

        // --- UI pass: scene HUD, debug overlay, shader menu, terminal ---
        _spriteBatch.Begin();
        _scene.DrawUI(_spriteBatch);
        if (_debug)
            DrawDebugOverlay(_spriteBatch);
        _shaderMenu.Draw(_spriteBatch, _monoFont, _pixel, Width);
        _console.Draw(_spriteBatch);
        _spriteBatch.End();

        base.Draw(gameTime);

        if (_screenshotPath != null && _time >= _screenshotAt)
        {
            SaveScreenshot(_screenshotPath);
            Exit();
        }
    }

    private void DrawDebugOverlay(SpriteBatch sb)
    {
        var boundsColor = Color.FromNonPremultiplied(0, 240, 255, 140);
        Vector2 camOffset = _scene.CameraCenter - new Vector2(Width / 2f, Height / 2f);
        foreach ((Vector2 worldPos, float half, float rot) in _scene.DebugBounds())
        {
            Vector2 pos = worldPos - camOffset;
            float c = MathF.Cos(rot), s = MathF.Sin(rot);
            Vector2 ax = new(c * half, s * half);
            Vector2 ay = new(-s * half, c * half);
            Vector2 a = pos - ax - ay, b = pos + ax - ay, d = pos + ax + ay, e = pos - ax + ay;
            DrawLine(sb, a, b, boundsColor);
            DrawLine(sb, b, d, boundsColor);
            DrawLine(sb, d, e, boundsColor);
            DrawLine(sb, e, a, boundsColor);
        }

        var lines = new List<string>
        {
            $"fps      {_fps:0}",
            $"frame    {(_fps > 0 ? 1000f / _fps : 0):0.0} ms",
            $"scene    {_sceneName}",
            $"time     {_time:0.0}s",
        };
        lines.AddRange(_scene.DebugLines());

        int w = 230, h = lines.Count * _font.LineSpacing + 16;
        int y0 = Height - h - 8;
        sb.Draw(_pixel, new Rectangle(8, y0, w, h), Color.FromNonPremultiplied(8, 4, 20, 200));
        sb.Draw(_pixel, new Rectangle(8, y0, 2, h), new Color(57, 255, 20));
        for (int i = 0; i < lines.Count; i++)
            sb.DrawString(_font, lines[i], new Vector2(20, y0 + 8 + i * _font.LineSpacing), new Color(57, 255, 20));
    }

    private void DrawLine(SpriteBatch sb, Vector2 a, Vector2 b, Color color)
    {
        Vector2 d = b - a;
        sb.Draw(_pixel, a, null, color, MathF.Atan2(d.Y, d.X), new Vector2(0f, 0.5f),
            new Vector2(d.Length(), 1f), SpriteEffects.None, 0f);
    }

    private void SaveScreenshot(string path)
    {
        var data = new Color[Width * Height];
        GraphicsDevice.GetBackBufferData(data);
        using var tex = new Texture2D(GraphicsDevice, Width, Height);
        tex.SetData(data);
        using var fs = File.Create(path);
        tex.SaveAsPng(fs, Width, Height);
        Console.WriteLine($"Saved screenshot to {path}");
    }
}
