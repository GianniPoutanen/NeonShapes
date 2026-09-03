namespace NeonShapes;

/// <summary>Global knobs applied on top of per-shape values; edited live by the shader menu.</summary>
public class VisualSettings
{
    public float GlowPower = 2.2f;
    public float GlowScale = 1f;
    public float ThicknessScale = 1f;
    public float FlickerScale = 1f;
    public float GridBrightness = 1f;

    /// <summary>Backdrop variant; index into <see cref="BackgroundNames"/>.</summary>
    public float BackgroundStyle;

    public static readonly string[] BackgroundNames =
        { "grid", "dots", "hex", "scan", "circuit", "stars", "waves", "void" };

    public string BackgroundName => BackgroundNames[
        System.Math.Clamp((int)BackgroundStyle, 0, BackgroundNames.Length - 1)];
}
