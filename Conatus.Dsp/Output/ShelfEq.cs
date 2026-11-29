using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Output;

/// <summary>
/// The two-band EQ behind the reverb: a low shelf at <see cref="LowShelfHz"/> and a high shelf at
/// <see cref="HighShelfHz"/>, each lifting or cutting its end of the sound by up to
/// <see cref="MaxGainDb"/>. A gain glides to where it is set and its filter is redesigned only
/// while it moves. A shelf at exactly 0 dB is not in the path at all, so the default passes the
/// sound bit for bit, and a shelf that comes back into the path starts from a cleared filter.
/// </summary>
public sealed class ShelfEq
{
    public const float LowShelfHz = 200f;
    public const float HighShelfHz = 4000f;
    public const float MaxGainDb = 24f;

    private const float SmoothSeconds = 0.02f;

    private readonly Biquad lowLeft = new();
    private readonly Biquad lowRight = new();
    private readonly Biquad highLeft = new();
    private readonly Biquad highRight = new();
    private readonly Smoother lowGain = new();
    private readonly Smoother highGain = new();

    private double sampleRate = 48000.0;
    private float lastLow = float.NaN;
    private float lastHigh = float.NaN;
    private bool lowOut = true;
    private bool highOut = true;

    public ShelfEq() => Prepare(sampleRate);

    public void SetLow(float db) => lowGain.Target = DspHelper.Clamp(db, -MaxGainDb, MaxGainDb);

    public void SetHigh(float db) => highGain.Target = DspHelper.Clamp(db, -MaxGainDb, MaxGainDb);

    public void Prepare(double sampleRate)
    {
        this.sampleRate = sampleRate <= 0 ? 48000.0 : sampleRate;
        lowGain.SetTime(this.sampleRate, SmoothSeconds);
        highGain.SetTime(this.sampleRate, SmoothSeconds);
        Reset();
    }

    public void Reset()
    {
        lowGain.Snap();
        highGain.Snap();
        lowLeft.Clear();
        lowRight.Clear();
        highLeft.Clear();
        highRight.Clear();
        lastLow = float.NaN;
        lastHigh = float.NaN;
        lowOut = true;
        highOut = true;
    }

    /// <summary>Filters <paramref name="count"/> stereo samples in place, starting at <paramref name="offset"/>.</summary>
    public void Process(float[] left, float[] right, int offset, int count)
    {
        // Both shelves at rest on 0 dB: nothing to do, and nothing done.
        if (lowGain.Current == 0f && lowGain.Target == 0f && highGain.Current == 0f && highGain.Target == 0f)
        {
            lowOut = true;
            highOut = true;
            return;
        }

        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            var low = lowGain.Next();
            if (low == 0f)
            {
                lowOut = true;
            }
            else
            {
                if (lowOut)
                {
                    lowLeft.Clear();
                    lowRight.Clear();
                    lowOut = false;
                }

                if (low != lastLow)
                {
                    lowLeft.SetLowShelf(sampleRate, LowShelfHz, low);
                    lowRight.CopyCoefficientsFrom(lowLeft);
                    lastLow = low;
                }

                left[i] = lowLeft.Process(left[i]);
                right[i] = lowRight.Process(right[i]);
            }

            var high = highGain.Next();
            if (high == 0f)
            {
                highOut = true;
            }
            else
            {
                if (highOut)
                {
                    highLeft.Clear();
                    highRight.Clear();
                    highOut = false;
                }

                if (high != lastHigh)
                {
                    highLeft.SetHighShelf(sampleRate, HighShelfHz, high);
                    highRight.CopyCoefficientsFrom(highLeft);
                    lastHigh = high;
                }

                left[i] = highLeft.Process(left[i]);
                right[i] = highRight.Process(right[i]);
            }
        }
    }
}
