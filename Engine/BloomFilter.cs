using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace NeonShapes;

/// <summary>
/// Classic threshold + gaussian blur bloom, run at half resolution.
/// Draw() composites the scene plus bloom onto the currently bound target.
/// </summary>
public class BloomFilter : IDisposable
{
    private const int KernelSize = 15;

    public float BlurAmount = 3f;
    public float Threshold = 0.25f;
    public float BloomIntensity = 1.6f;
    public float BaseIntensity = 1f;
    public float BloomSaturation = 1.2f;
    public float BaseSaturation = 1f;
    public float ScanlineIntensity = 0.08f;
    public float Exposure = 1.25f;   // tone-map rolloff; higher = brighter

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly QuadRenderer _quads;
    private readonly RenderTarget2D _rtA;
    private readonly RenderTarget2D _rtB;
    private readonly int _halfWidth;
    private readonly int _halfHeight;
    private readonly Matrix _halfViewProjection;

    private readonly EffectParameter _pViewProjection;
    private readonly EffectParameter _pSource;
    private readonly EffectParameter _pBloom;
    private readonly EffectParameter _pOffsets;
    private readonly EffectParameter _pWeights;

    public BloomFilter(GraphicsDevice device, Effect effect, QuadRenderer quads, int width, int height)
    {
        _device = device;
        _effect = effect;
        _quads = quads;
        _halfWidth = width / 2;
        _halfHeight = height / 2;
        // Half-float targets so extracted highlight energy above 1.0 survives
        // the blur passes instead of clipping per-pass.
        _rtA = new RenderTarget2D(device, _halfWidth, _halfHeight, false,
            SurfaceFormat.HdrBlendable, DepthFormat.None);
        _rtB = new RenderTarget2D(device, _halfWidth, _halfHeight, false,
            SurfaceFormat.HdrBlendable, DepthFormat.None);
        _halfViewProjection = Matrix.CreateOrthographicOffCenter(0, _halfWidth, _halfHeight, 0, 0, 1);

        _pViewProjection = effect.Parameters["ViewProjection"];
        _pSource = effect.Parameters["SourceTexture"];
        _pBloom = effect.Parameters["BloomTexture"];
        _pOffsets = effect.Parameters["SampleOffsets"];
        _pWeights = effect.Parameters["SampleWeights"];
    }

    /// <summary>Composites scene + bloom to targetWidth x targetHeight on the current render target.</summary>
    public void Draw(Texture2D scene, RenderTarget2D destination, int targetWidth, int targetHeight)
    {
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;

        // 1) Extract bright areas into half-res target A.
        _device.SetRenderTarget(_rtA);
        _pViewProjection.SetValue(_halfViewProjection);
        _effect.Parameters["BloomThreshold"].SetValue(Threshold);
        _pSource.SetValue(scene);
        _effect.CurrentTechnique = _effect.Techniques["Extract"];
        _effect.CurrentTechnique.Passes[0].Apply();
        _quads.DrawFullscreen(_halfWidth, _halfHeight);

        // 2) Two widening horizontal/vertical blur rounds, ping-ponging A <-> B.
        _effect.CurrentTechnique = _effect.Techniques["Blur"];
        for (int i = 0; i < 2; i++)
        {
            float scale = 1f + i;

            _device.SetRenderTarget(_rtB);
            _pSource.SetValue(_rtA);
            SetBlurParameters(scale / _halfWidth, 0f);
            _effect.CurrentTechnique.Passes[0].Apply();
            _quads.DrawFullscreen(_halfWidth, _halfHeight);

            _device.SetRenderTarget(_rtA);
            _pSource.SetValue(_rtB);
            SetBlurParameters(0f, scale / _halfHeight);
            _effect.CurrentTechnique.Passes[0].Apply();
            _quads.DrawFullscreen(_halfWidth, _halfHeight);
        }

        // 3) Combine scene + bloom onto the destination (null = back buffer).
        _device.SetRenderTarget(destination);
        _pViewProjection.SetValue(Matrix.CreateOrthographicOffCenter(0, targetWidth, targetHeight, 0, 0, 1));
        _effect.Parameters["BloomIntensity"].SetValue(BloomIntensity);
        _effect.Parameters["BaseIntensity"].SetValue(BaseIntensity);
        _effect.Parameters["BloomSaturation"].SetValue(BloomSaturation);
        _effect.Parameters["BaseSaturation"].SetValue(BaseSaturation);
        _effect.Parameters["ScanlineIntensity"].SetValue(ScanlineIntensity);
        _effect.Parameters["Exposure"].SetValue(Exposure);
        _effect.Parameters["Resolution"].SetValue(new Vector2(targetWidth, targetHeight));
        _pSource.SetValue(scene);
        _pBloom.SetValue(_rtA);
        _effect.CurrentTechnique = _effect.Techniques["Combine"];
        _effect.CurrentTechnique.Passes[0].Apply();
        _quads.DrawFullscreen(targetWidth, targetHeight);
    }

    private void SetBlurParameters(float dx, float dy)
    {
        var weights = new float[KernelSize];
        var offsets = new Vector2[KernelSize];

        weights[0] = ComputeGaussian(0);
        offsets[0] = Vector2.Zero;
        float total = weights[0];

        for (int i = 0; i < KernelSize / 2; i++)
        {
            float weight = ComputeGaussian(i + 1);
            weights[i * 2 + 1] = weight;
            weights[i * 2 + 2] = weight;
            total += weight * 2;

            // Sample between texels so linear filtering averages two for free.
            Vector2 delta = new Vector2(dx, dy) * (i * 2 + 1.5f);
            offsets[i * 2 + 1] = delta;
            offsets[i * 2 + 2] = -delta;
        }

        for (int i = 0; i < KernelSize; i++)
            weights[i] /= total;

        _pOffsets.SetValue(offsets);
        _pWeights.SetValue(weights);
    }

    private float ComputeGaussian(float n) =>
        (float)(1.0 / Math.Sqrt(2 * Math.PI * BlurAmount) * Math.Exp(-(n * n) / (2 * BlurAmount * BlurAmount)));

    public void Dispose()
    {
        _rtA.Dispose();
        _rtB.Dispose();
    }
}
