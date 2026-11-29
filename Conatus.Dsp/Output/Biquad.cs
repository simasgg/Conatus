using System.Runtime.CompilerServices;
using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Output;

/// <summary>
/// A second-order filter section (transposed direct form II) with the two shelf designs of the
/// audio EQ cookbook, which is all the output EQ needs. The coefficients are set off the
/// per-sample path, or only while a gain is moving. Both states are flushed once they are past
/// hearing: flushing only one leaves the other feeding it back, and silence would hover just
/// above zero instead of reaching it.
/// </summary>
internal sealed class Biquad
{
    private float b0 = 1f, b1, b2, a1, a2;
    private float z1, z2;

    public void SetLowShelf(double sampleRate, float frequencyHz, float gainDb)
    {
        var a = MathF.Pow(10f, gainDb / 40f);
        var w0 = DspHelper.TwoPi * frequencyHz / (float)sampleRate;
        var cos = MathF.Cos(w0);
        var root = 2f * MathF.Sqrt(a) * (MathF.Sin(w0) / MathF.Sqrt(2f));
        var a0 = (a + 1f) + (a - 1f) * cos + root;
        Set(
            a * ((a + 1f) - (a - 1f) * cos + root) / a0,
            2f * a * ((a - 1f) - (a + 1f) * cos) / a0,
            a * ((a + 1f) - (a - 1f) * cos - root) / a0,
            -2f * ((a - 1f) + (a + 1f) * cos) / a0,
            ((a + 1f) + (a - 1f) * cos - root) / a0);
    }

    public void SetHighShelf(double sampleRate, float frequencyHz, float gainDb)
    {
        var a = MathF.Pow(10f, gainDb / 40f);
        var w0 = DspHelper.TwoPi * frequencyHz / (float)sampleRate;
        var cos = MathF.Cos(w0);
        var root = 2f * MathF.Sqrt(a) * (MathF.Sin(w0) / MathF.Sqrt(2f));
        var a0 = (a + 1f) - (a - 1f) * cos + root;
        Set(
            a * ((a + 1f) + (a - 1f) * cos + root) / a0,
            -2f * a * ((a - 1f) + (a + 1f) * cos) / a0,
            a * ((a + 1f) + (a - 1f) * cos - root) / a0,
            2f * ((a - 1f) - (a + 1f) * cos) / a0,
            ((a + 1f) - (a - 1f) * cos - root) / a0);
    }

    public void CopyCoefficientsFrom(Biquad other)
    {
        b0 = other.b0;
        b1 = other.b1;
        b2 = other.b2;
        a1 = other.a1;
        a2 = other.a2;
    }

    public void Clear()
    {
        z1 = 0f;
        z2 = 0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float x)
    {
        var y = b0 * x + z1;
        z1 = DspHelper.Undenormalize(b1 * x - a1 * y + z2);
        z2 = DspHelper.Undenormalize(b2 * x - a2 * y);

        return y;
    }

    private void Set(float b0, float b1, float b2, float a1, float a2)
    {
        this.b0 = b0;
        this.b1 = b1;
        this.b2 = b2;
        this.a1 = a1;
        this.a2 = a2;
    }
}
