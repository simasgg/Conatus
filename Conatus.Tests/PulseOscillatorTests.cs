using Conatus.Dsp.Shared;
using Conatus.Dsp.Voices;
using Xunit.Abstractions;

namespace Conatus.Tests;

/// <summary>
/// The pulse oscillator's promises: its aliases stay far under the tone, its output is exactly the
/// ideal pulse smoothed by a cubic B-spline however its frequency is modulated, it carries no DC
/// and never overshoots its two levels, and nothing that is set or fed into it can make a bare,
/// unsmoothed step.
/// </summary>
public class PulseOscillatorTests(ITestOutputHelper output)
{
    private const int SampleRate = 48000;
    private const int FftSize = 32768;
    private const double BinHz = (double)SampleRate / FftSize;

    private static PulseOscillator Make(float hz, float width = 0.5f, double phase = 0.137)
    {
        var osc = new PulseOscillator();
        osc.Prepare(SampleRate);
        osc.SetFrequency(hz);
        osc.SetWidth(width);
        osc.Reset(phase);

        return osc;
    }

    private static float[] Render(PulseOscillator osc, int n)
    {
        var y = new float[n];
        for (var i = 0; i < n; i++)
            y[i] = osc.Process(0f, 0f);

        return y;
    }

    /// <summary>A unit step smoothed by the cubic B-spline: what the oscillator turns each edge into.</summary>
    private static double SmoothedStep(double t)
    {
        if (t <= -2.0)
            return 0.0;

        if (t < -1.0)
            return Math.Pow(2.0 + t, 4) / 24.0;

        if (t < 0.0)
            return 0.5 + 2.0 * t / 3.0 - t * t * t / 3.0 - t * t * t * t / 8.0;

        if (t < 1.0)
            return 0.5 + 2.0 * t / 3.0 - t * t * t / 3.0 + t * t * t * t / 8.0;

        return t < 2.0 ? 1.0 - Math.Pow(2.0 - t, 4) / 24.0 : 1.0;
    }

    [Theory]
    [InlineData(0.5f)]
    [InlineData(0.2f)]
    public void A_2_kHz_Pulse_Keeps_Its_Aliases_Under_Minus_60_dB(float width)
    {
        // On a bin, so every harmonic is too, and off any divisor of the sample rate, so the
        // folded harmonics land between the true ones (40 bins away) instead of hiding under them.
        var f0 = 1367 * BinHz;
        var y = Render(Make((float)f0, width), FftSize + 64);
        var mags = Spectrum.MagnitudeDb(y[64..], FftSize);

        var below12k = Spectrum.AliasFloorDb(mags, BinHz, f0, 12000, 6);
        var audible = Spectrum.AliasFloorDb(mags, BinHz, f0, 20000, 6);

        output.WriteLine($"width {width}: alias floor {below12k:F1} dB below 12 kHz, {audible:F1} dB below 20 kHz");
        Assert.True(below12k < -60, $"width {width}: alias floor below 12 kHz is {below12k:F1} dB (limit -60 dB)");
        Assert.True(audible < -42, $"width {width}: alias floor below 20 kHz is {audible:F1} dB (limit -42 dB)");
    }

    [Fact]
    public void Aliases_Sit_Far_Below_A_Bare_Pulse()
    {
        var f0 = 1367 * BinHz;
        var smoothed = Spectrum.AliasFloorDb(Spectrum.MagnitudeDb(Render(Make((float)f0), FftSize + 64)[64..], FftSize), BinHz, f0, 12000, 6);

        var bare = new float[FftSize];
        var phase = 0.137;
        for (var i = 0; i < bare.Length; i++)
        {
            bare[i] = phase < 0.5 ? 1f : -1f;
            phase += f0 / SampleRate;
            if (phase >= 1.0)
                phase -= 1.0;
        }

        var naive = Spectrum.AliasFloorDb(Spectrum.MagnitudeDb(bare, FftSize), BinHz, f0, 12000, 6);

        Assert.True(naive - smoothed > 40, $"the smoothed pulse should beat the bare one by more than 40 dB (bare {naive:F1} dB, smoothed {smoothed:F1} dB)");
    }

    [Fact]
    public void Frequency_Is_Accurate()
    {
        var y = Render(Make(440f), SampleRate * 2);
        var cycles = 0;
        for (var i = 1; i < y.Length; i++)
        {
            if (y[i - 1] < 0f && y[i] >= 0f)
                cycles++;
        }

        Assert.InRange(cycles, 879, 881);
    }

    [Fact]
    public void Output_Is_The_Ideal_Pulse_Smoothed_However_The_Frequency_Is_Modulated()
    {
        const int n = 20000;
        const float hz = 3000f;
        const float width = 0.3f;
        const double startPhase = 0.25;

        // Modulation that changes at every sample, as another voice's output would: the increment
        // runs from a twentieth to nearly twice its base.
        var rng = new Xoshiro128(11);
        var fm = new float[n];
        for (var i = 0; i < n; i++)
            fm[i] = 0.95f * rng.NextBipolar();

        var osc = Make(hz, width, startPhase);
        var actual = new float[n];
        for (var i = 0; i < n; i++)
            actual[i] = osc.Process(fm[i], 0f);

        // The same phase path, followed here only to note when each edge happens.
        var w = (double)width;
        var edges = new List<(double Time, double Step)>();
        var p = startPhase;
        for (var i = 0; i < n; i++)
        {
            var dt = (double)hz / SampleRate * (1.0 + fm[i]);
            for (var lap = 0; lap <= 1; lap++)
            {
                var falling = lap + w;
                if (p < falling && falling <= p + dt)
                    edges.Add((i + (falling - p) / dt, -2.0));

                var rising = lap + 1.0;
                if (p < rising && rising <= p + dt)
                    edges.Add((i + (rising - p) / dt, 2.0));
            }

            p += dt;
            p -= Math.Floor(p);
        }

        edges.Sort((a, b) => a.Time.CompareTo(b.Time));
        Assert.True(edges.Count > 2000, $"only {edges.Count} edges");

        // Output i carries moment i - 1: the level before any edge, plus every edge so far as a
        // smoothed step.
        var settled = (startPhase < w ? 2.0 : 0.0) - 2.0 * w;
        var first = 0;
        for (var i = 0; i < n; i++)
        {
            var moment = i - PulseOscillator.LatencySamples;
            while (first < edges.Count && edges[first].Time <= moment - 2.0)
                settled += edges[first++].Step;

            var expected = settled;
            for (var e = first; e < edges.Count && edges[e].Time < moment + 2.0; e++)
                expected += edges[e].Step * SmoothedStep(moment - edges[e].Time);

            Assert.True(Math.Abs(actual[i] - expected) < 1e-4, $"sample {i}: expected {expected:F6}, got {actual[i]:F6}");
        }
    }

    [Fact]
    public void A_Moving_Width_Never_Makes_A_Bare_Step()
    {
        // A voice slow enough that the gliding width overtakes the phase in both directions.
        var osc = Make(20f, 0.1f);
        var previous = osc.Process(0f, 0f);
        var largestStep = 0f;
        var highest = float.MinValue;
        var lowest = float.MaxValue;
        for (var i = 0; i < SampleRate * 4; i++)
        {
            if (i % 1000 == 0)
                osc.SetWidth((i / 1000) % 2 == 0 ? 0.9f : 0.1f);

            var y = osc.Process(0f, 0f);
            largestStep = MathF.Max(largestStep, MathF.Abs(y - previous));
            highest = MathF.Max(highest, y);
            lowest = MathF.Min(lowest, y);
            previous = y;
        }

        // A smoothed edge moves at most 1.2 in one sample; a bare one moves 2.
        Assert.True(largestStep < 1.3f, $"largest step {largestStep}");
        Assert.True(highest > 0.15f && lowest < -0.15f, $"the pulse should keep switching (highest {highest}, lowest {lowest})");
        Assert.InRange(highest, 0f, 1.8001f);
        Assert.InRange(lowest, -1.8001f, 0f);
    }

    [Theory]
    [InlineData(0.05f)]
    [InlineData(0.2f)]
    [InlineData(0.5f)]
    [InlineData(0.8f)]
    [InlineData(0.95f)]
    public void Carries_No_Dc_And_Never_Overshoots_Its_Two_Levels(float width)
    {
        foreach (var hz in new[] { 100f, 1000f, 7919f })
        {
            var y = Render(Make(hz, width), SampleRate);

            Assert.InRange(y.Average(), -0.005f, 0.005f);
            Assert.InRange(y.Max(), 0f, 2f * (1f - width) + 1e-4f);
            Assert.InRange(y.Min(), -2f * width - 1e-4f, 0f);
        }
    }

    [Fact]
    public void Width_Sets_The_Part_Of_The_Cycle_That_Is_High()
    {
        var y = Render(Make(100f, 0.25f), SampleRate);

        Assert.InRange(y.Count(v => v > 0f) / (float)y.Length, 0.24f, 0.26f);
    }

    [Fact]
    public void Am_Scales_The_Level_Around_One()
    {
        var plain = Render(Make(330f), 4096);
        var osc = Make(330f);
        for (var i = 0; i < plain.Length; i++)
        {
            var am = i % 3 == 0 ? -1f : i % 3 == 1 ? 0.5f : 1f;
            Assert.Equal(plain[i] * (1f + am), osc.Process(0f, am), 1e-5f);
        }
    }

    [Fact]
    public void Fm_Is_A_Ratio_Of_The_Pitch()
    {
        foreach (var (fm, expected) in new[] { (1f, 880), (-0.5f, 220), (-1f, 0), (-3f, 0) })
        {
            var osc = Make(440f);
            var cycles = 0;
            var previous = osc.Process(fm, 0f);
            for (var i = 1; i < SampleRate; i++)
            {
                var y = osc.Process(fm, 0f);
                if (previous < 0f && y >= 0f)
                    cycles++;

                previous = y;
            }

            Assert.InRange(cycles, expected - 1, expected + 1);
        }
    }

    [Fact]
    public void Stays_Finite_And_Bounded_Whatever_It_Is_Set_To_And_Fed()
    {
        var rng = new Xoshiro128(3);
        foreach (var hz in new[] { 0f, -50f, 6.5f, 55f, 1000f, 8000f, 20000f, 30000f, float.NaN })
        {
            foreach (var width in new[] { 0f, 0.05f, 0.5f, 0.95f, 1f })
            {
                var osc = Make(hz, width);
                for (var i = 0; i < 8192; i++)
                {
                    var fm = i % 97 == 0 ? float.NaN : 4f * rng.NextBipolar();
                    var y = osc.Process(fm, rng.NextBipolar());
                    Assert.True(float.IsFinite(y) && MathF.Abs(y) <= 3.8001f, $"{hz} Hz width {width}: sample {i} = {y}");
                }
            }
        }
    }

    [Theory]
    [InlineData(7, 3)]
    [InlineData(3, 1)]
    [InlineData(15, 2)]
    [InlineData(2, 9)]
    public void Modulated_By_Another_Pulse_It_Keeps_Its_Aliases_Under_Minus_60_dB(int carrierMultiple, int sourceMultiple)
    {
        // Two pulses on multiples of one frequency: everything their modulation truly makes -
        // every sum and difference of their harmonics - falls on that grid, and whatever folds
        // back from above half the sample rate falls beside it. A bare pulse is the brightest
        // source a voice can be given, so this is the worst case.
        const int gridBins = 97;
        const int lead = SampleRate / 2;
        var grid = gridBins * BinHz;

        foreach (var (fm, am) in new[] { (0.5f, 0f), (0f, 1f), (0.2f, 0.3f) })
        {
            var carrier = Make((float)(carrierMultiple * grid));
            var source = Make((float)(sourceMultiple * grid), phase: 0.611);
            var y = new float[FftSize + lead];
            var heard = 0f;
            for (var i = 0; i < y.Length; i++)
            {
                y[i] = carrier.Process(fm * heard, am * heard);
                heard = source.Process(0f, 0f);
            }

            var mags = Spectrum.MagnitudeDb(y[lead..], FftSize);
            var loudest = mags.Skip(8).Max();
            var beside = double.NegativeInfinity;
            for (var k = 8; k <= (int)(12000 / BinHz); k++)
            {
                if (Math.Abs(k - Math.Round((double)k / gridBins) * gridBins) > 7)
                    beside = Math.Max(beside, mags[k]);
            }

            output.WriteLine($"{carrierMultiple * grid:F0} Hz by {sourceMultiple * grid:F0} Hz, pitch depth {fm}, level depth {am}: {beside - loudest:F1} dB below 12 kHz");
            Assert.True(beside - loudest < -60, $"pitch depth {fm}, level depth {am}: {beside - loudest:F1} dB (limit -60 dB)");
        }
    }

    [Fact]
    public void A_Frequency_Jump_Glides()
    {
        var osc = Make(220f);
        Render(osc, 4096);
        osc.SetFrequency(880f);

        var y = Render(osc, SampleRate / 5);
        var periods = new List<int>();
        var last = -1;
        for (var i = 1; i < y.Length; i++)
        {
            if (y[i - 1] < 0f && y[i] >= 0f)
            {
                if (last >= 0)
                    periods.Add(i - last);

                last = i;
            }
        }

        // 220 Hz is 218 samples a cycle, 880 Hz is 54.5: the cycles shorten one after another.
        Assert.True(periods[0] > 130, $"the first cycle after the jump is {periods[0]} samples");
        Assert.InRange(periods[^1], 54, 55);
        for (var i = 1; i < periods.Count; i++)
            Assert.True(periods[i] <= periods[i - 1] + 1, $"cycle {i} is {periods[i]} samples after one of {periods[i - 1]}");
    }
}
