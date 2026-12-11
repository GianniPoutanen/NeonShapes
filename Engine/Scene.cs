using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace NeonShapes;

/// <summary>Edge-detecting keyboard + mouse snapshot passed to scenes each frame.</summary>
public readonly struct InputHelper
{
    public readonly KeyboardState Current;
    public readonly KeyboardState Previous;
    public readonly MouseState Mouse;
    public readonly MouseState PreviousMouse;

    public InputHelper(KeyboardState current, KeyboardState previous, MouseState mouse, MouseState previousMouse)
    {
        Current = current;
        Previous = previous;
        Mouse = mouse;
        PreviousMouse = previousMouse;
    }

    public bool Down(Keys k) => Current.IsKeyDown(k);
    public bool Pressed(Keys k) => Current.IsKeyDown(k) && Previous.IsKeyUp(k);
    public bool MouseLeftDown => Mouse.LeftButton == ButtonState.Pressed;
    public bool MouseLeftPressed =>
        Mouse.LeftButton == ButtonState.Pressed && PreviousMouse.LeftButton == ButtonState.Released;
    public bool MouseMiddleDown => Mouse.MiddleButton == ButtonState.Pressed;
    public bool MouseMiddlePressed =>
        Mouse.MiddleButton == ButtonState.Pressed && PreviousMouse.MiddleButton == ButtonState.Released;
    public bool MouseRightPressed =>
        Mouse.RightButton == ButtonState.Pressed && PreviousMouse.RightButton == ButtonState.Released;
    public int ScrollDelta => Mouse.ScrollWheelValue - PreviousMouse.ScrollWheelValue;
    public Vector2 MousePosition => new(Mouse.X, Mouse.Y);
}

/// <summary>Shared services handed to every scene.</summary>
public class SceneContext
{
    public Game Game;
    public GraphicsDevice Device;
    public ShapeRenderer Shapes;
    /// <summary>Body text. Consolas: the Neon Future demo has no digits or
    /// punctuation (they all map to one placeholder glyph), and this game is
    /// made of numbers, so it stays on the mono face.</summary>
    public SpriteFont Font;
    /// <summary>Compact body face for dense editor and panel text.</summary>
    public SpriteFont SmallFont;
    /// <summary>Neon Future at display size, for glowing screen titles.</summary>
    public SpriteFont TitleFont;
    /// <summary>Neon Future at button size, for sign lettering.</summary>
    public SpriteFont SignFont;
    /// <summary>Explicit mono handle for the console and data editors.</summary>
    public SpriteFont MonoFont;
    public Texture2D Pixel;
    public DevConsole Console;
    public VisualSettings Settings;
    public int Width;
    public int Height;
}

/// <summary>
/// One game section (the showcase, the swarm game, ...). The engine draws the
/// grid background, runs DrawWorld inside the neon/bloom pipeline, then DrawUI
/// on top of the post-processed frame.
/// </summary>
public abstract class Scene
{
    protected readonly SceneContext Ctx;

    protected Scene(SceneContext ctx)
    {
        Ctx = ctx;
    }

    public virtual void Enter() { }

    /// <summary>Called on scene switch and game exit — persist state here.</summary>
    public virtual void Exit() { }

    /// <summary>inputEnabled is false while the terminal or shader menu is open.</summary>
    public abstract void Update(float dt, InputHelper input, bool inputEnabled);

    /// <summary>Additive neon pass; use Ctx.Shapes. Runs before bloom.</summary>
    public abstract void DrawWorld(float time);

    /// <summary>True if the scene wants the wall pipeline (mask + fill pass).</summary>
    public virtual bool HasWalls => false;

    /// <summary>Draw wall shapes into the union mask (ShapeRenderer is in mask
    /// mode; use Ctx.Shapes.Draw / DrawPolygon with any color).</summary>
    public virtual void DrawWallMask(float time) { }

    /// <summary>Post-bloom overlay pass; SpriteBatch already begun.</summary>
    public virtual void DrawUI(SpriteBatch sb) { }

    /// <summary>Return true to consume Escape (e.g. close an in-scene menu) instead of quitting.</summary>
    public virtual bool OnEscape() => false;

    public virtual Vector3 GridTint => new(0.35f, 0.2f, 0.9f);

    /// <summary>World point the camera is centered on. Default: static screen center.</summary>
    public virtual Vector2 CameraCenter => new(Ctx.Width / 2f, Ctx.Height / 2f);

    /// <summary>Fill up to target.Length grid ripples: xy = world pos, z = age, w = strength.</summary>
    public virtual void FillGridRipples(Microsoft.Xna.Framework.Vector4[] target) { }

    /// <summary>0..1 brightness surge applied to the wall fill pattern.</summary>
    public virtual float WallSurge => 0f;

    public virtual IEnumerable<string> DebugLines() { yield break; }

    public virtual IEnumerable<(Vector2 Pos, float Half, float Rotation)> DebugBounds() { yield break; }
}
