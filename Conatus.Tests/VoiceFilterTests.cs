using Conatus.Dsp.Shared;
using Conatus.Dsp.Voices;

namespace Conatus.Tests;

/// <summary>
/// The voice filter's promises: a 12 dB/octave lowpass whose cutoff means the same at every
/// sample rate, a resonance that adds equal decibels per step, no blow-up at any setting, and a
/// cutoff that glides when it is moved.
/// </summary>
public class VoiceFilterTests
{
    private const int SampleRate = 48000;

    private static VoiceFilter Make(float cutoff, float resonance, int sampleRate = SampleRate)
    {
        var filter = new VoiceFilter();
        filter.SetCutoff(cutoff);
        filter.SetResonance(resonance);
        filter.Prepare(sampleRate);
        filter.Reset();

        return filter;
    }

    /// <summary>The gain a steady sine comes out with, measured over the second half of a second.</summary>
    private static double Gain(VoiceFilter filter, float hz, int sampleRate = SampleRate)
    {
        var sum = 0.0;
        var count = 0;
        for (var i = 0; i < sampleRate; i++)
        {
            var y = filter.Process(MathF.Sin(DspHelper.TwoPi * hz * i / sampleRate));
            if (i >= sampleRate / 2)
            {
                sum += (double)y * y;
                count++;
            }
        }

        return Math.Sqrt(2.0 * sum / count);
    }

    private static double Db(double gain) => 20.0 * Math.Log10(gain);

    [Fact]
    public void Keeps_The_Lows_And_Drops_The_Highs_At_12_dB_Per_Octave()
    {
        Assert.InRange(Gain(Make(1000f, 0f), 50f), 0.97, 1.03);
        Assert.InRange(Gain(Make(1000f, 0f), 4000f), 0.04, 0.09);   // two octaves up: -24 dB is 0.063
        Assert.True(Gain(Make(1000f, 0f), 12000f) < 0.012);
        Assert.InRange(Db(Gain(Make(500f, 0f), 4000f)) - Db(Gain(Make(500f, 0f), 2000f)), -13.5, -11.0);
    }

    [Fact]
    public void Resonance_Adds_Equal_Decibels_Per_Step()
    {
        // At the cutoff the gain is one over the damping: -6 dB with no resonance, +34 dB with all of it.
        var none = Db(Gain(Make(1000f, 0f), 1000f));
        var quarter = Db(Gain(Make(1000f, 0.25f), 1000f));
        var half = Db(Gain(Make(1000f, 0.5f), 1000f));
        var full = Db(Gain(Make(1000f, 1f), 1000f));

        Assert.Equal(-6.0, none, 0.3);
        Assert.Equal(4.0, quarter, 0.3);
        Assert.Equal(14.0, half, 0.3);
        Assert.Equal(34.0, full, 0.5);
    }

    [Fact]
    public void Resonance_Is_Held_To_Its_Range()
    {
        Assert.Equal(VoiceFilter.MaxDamping, VoiceFilter.DampingFor(0f), 1e-5f);
        Assert.Equal(VoiceFilter.MinDamping, VoiceFilter.DampingFor(1f), 1e-5f);
        Assert.Equal(VoiceFilter.MaxDamping, VoiceFilter.DampingFor(-3f), 1e-5f);
        Assert.Equal(VoiceFilter.MinDamping, VoiceFilter.DampingFor(7f), 1e-5f);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(96000)]
    public void A_Cutoff_Means_The_Same_At_Every_Rate(int sampleRate)
    {
        // Set before the rate is known, as the engine does when a host changes its rate.
        Assert.Equal(-6.0, Db(Gain(Make(1000f, 0f, sampleRate), 1000f, sampleRate)), 0.3);
        Assert.Equal(14.0, Db(Gain(Make(3000f, 0.5f, sampleRate), 3000f, sampleRate)), 0.3);
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(5f, 1f)]
    [InlineData(40f, 0f)]
    [InlineData(18000f, 1f)]
    [InlineData(30000f, 1f)]
    [InlineData(float.NaN, 1f)]
    public void Stays_Finite_At_Extreme_Settings(float cutoff, float resonance)
    {
        var filter = Make(cutoff, resonance);
        var rng = new Xoshiro128(5);
        for (var i = 0; i < SampleRate; i++)
        {
            var y = filter.Process(rng.NextBipolar());
            Assert.True(float.IsFinite(y) && MathF.Abs(y) < 200f, $"sample {i} = {y}");
        }
    }

    [Fact]
    public void A_Cutoff_Jump_Glides()
    {
        const float hz = 200f;
        var filter = Make(8000f, 0f);
        var previous = 0f;
        var position = 0;
        for (; position < 4800; position++)
            previous = filter.Process(MathF.Sin(DspHelper.TwoPi * hz * position / SampleRate));

        filter.SetCutoff(100f);
        var largestStep = 0f;
        for (; position < 9600; position++)
        {
            var y = filter.Process(MathF.Sin(DspHelper.TwoPi * hz * position / SampleRate));
            largestStep = MathF.Max(largestStep, MathF.Abs(y - previous));
            previous = y;
        }

        // The sine itself moves 0.026 a sample; closing the filter adds next to nothing to that.
        Assert.True(largestStep < 0.04f, $"largest step {largestStep}");

        // Two-pole, no resonance, one octave above the cutoff: 1 / (1 + 4).
        Assert.InRange(Gain(filter, hz), 0.18, 0.22);
    }
}
