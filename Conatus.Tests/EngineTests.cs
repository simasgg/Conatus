using Conatus.Engine;
using Conatus.Engine.Parameters;

namespace Conatus.Tests;

/// <summary>
/// The guarantees of the whole engine: allocation-free rendering, a render that does not depend
/// on how it is cut into blocks, a <c>Process</c> that writes exactly the range it was given, the
/// same sound at every sample rate, and a minute of output that stays finite, inside full scale
/// and free of DC.
/// </summary>
public class EngineTests
{
    private const int SampleRate = 48000;

    private static ConatusEngine Make(ulong seed = 1, int sampleRate = SampleRate)
    {
        var engine = new ConatusEngine();
        engine.Prepare(sampleRate, 512);
        engine.Reset(seed);

        return engine;
    }

    private static (float[] left, float[] right) Render(ConatusEngine engine, int n, int block = 512)
    {
        var l = new float[n];
        var r = new float[n];
        for (var pos = 0; pos < n; pos += block)
            engine.Process(l, r, pos, Math.Min(block, n - pos));

        return (l, r);
    }

    private static double Rms(float[] x, int from = 0)
    {
        var sum = 0.0;
        for (var i = from; i < x.Length; i++)
            sum += (double)x[i] * x[i];

        return Math.Sqrt(sum / (x.Length - from));
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void The_Voices_Sound_The_Same_Chord_At_Every_Rate(int rate)
    {
        const int fftSize = 65536;
        var (l, r) = Render(Make(sampleRate: rate), rate + fftSize);

        Assert.All(l, s => Assert.True(float.IsFinite(s) && MathF.Abs(s) <= 1f));
        Assert.All(r, s => Assert.True(float.IsFinite(s) && MathF.Abs(s) <= 1f));
        Assert.InRange(Rms(l, rate), 0.05, 0.25);
        Assert.InRange(Rms(r, rate), 0.05, 0.25);

        // The lowest voice is D2 and the next is A2, whatever the rate: a wrong rate anywhere in
        // the voice would move them.
        var binHz = (double)rate / fftSize;
        var mags = Spectrum.MagnitudeDb(l[rate..], fftSize);
        Assert.Equal(73.42, Spectrum.PeakFrequency(mags, binHz, 60, 90), 0.2);
        Assert.Equal(110.0, Spectrum.PeakFrequency(mags, binHz, 95, 125), 0.2);
    }

    [Fact]
    public void Process_Does_Not_Allocate()
    {
        var engine = Make();
        var l = new float[512];
        var r = new float[512];

        // Warm up with the exact loop that is measured, so a first-call initializer is not counted.
        for (var pass = 0; pass < 2; pass++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var k = 0; k < 1000; k++)
            {
                engine.Parameters.Set(ParamId.PulseWidth, (k & 1) == 0 ? 0.3f : 0.6f);
                engine.Parameters.Set(ParamId.Resonance, (k & 2) == 0 ? 0.1f : 0.9f);
                engine.Parameters.Set(ParamId.DelayFeedback, (k & 4) == 0 ? 0f : 0.9f);
                engine.Parameters.Set(ParamId.PitchPosition, (k & 1) == 0 ? 0.3f : 0.6f);
                engine.Parameters.Set(ParameterTable.Voice(k & 7, VoiceAxis.X), (k & 1) == 0 ? 0.2f : 0.8f);
                engine.Process(l, r, l.Length);
            }

            var after = GC.GetAllocatedBytesForCurrentThread();
            if (pass == 1)
                Assert.Equal(0, after - before);
        }
    }

    [Fact]
    public void Render_Is_BlockSize_Invariant()
    {
        const int n = SampleRate * 2;
        const int half = n / 2;

        // Halfway through, every live parameter jumps, so the glides are compared too. The jump
        // falls between two calls in both renders: a parameter can only change between calls.
        static void Jump(ConatusEngine engine)
        {
            engine.Parameters.Set(ParamId.PulseWidth, 0.2f);
            engine.Parameters.Set(ParamId.Resonance, 0.8f);
            engine.Parameters.Set(ParamId.DelayFeedback, 0.9f);
        }

        var whole = Make(7);
        var oneL = new float[n];
        var oneR = new float[n];
        whole.Process(oneL, oneR, 0, half);
        Jump(whole);
        whole.Process(oneL, oneR, half, n - half);

        var engine = Make(7);
        var blkL = new float[n];
        var blkR = new float[n];
        int[] blocks = [1, 32, 512, 7, 333, 1024, 17, 31, 64];
        int pos = 0, bi = 0;
        while (pos < n)
        {
            var limit = pos < half ? half : n;
            var len = Math.Min(blocks[bi++ % blocks.Length], limit - pos);
            engine.Process(blkL, blkR, pos, len);
            pos += len;
            if (pos == half)
                Jump(engine);
        }

        for (var i = 0; i < n; i++)
        {
            Assert.True(oneL[i] == blkL[i], $"L differs at {i}: one-shot={oneL[i]} blocked={blkL[i]}");
            Assert.True(oneR[i] == blkR[i], $"R differs at {i}: one-shot={oneR[i]} blocked={blkR[i]}");
        }

        Assert.NotEqual(Rms(oneL[..half]), Rms(oneL[half..]));
    }

    [Fact]
    public void Process_Writes_Exactly_The_Range_It_Was_Given()
    {
        var engine = Make();
        var l = new float[100];
        var r = new float[100];
        Array.Fill(l, 9f);
        Array.Fill(r, 9f);

        engine.Process(l, r, 10, 45);

        for (var i = 0; i < l.Length; i++)
        {
            var inside = i is >= 10 and < 55;
            Assert.Equal(inside, l[i] != 9f);
            Assert.Equal(inside, r[i] != 9f);
        }
    }

    [Fact]
    public void A_Minute_Stays_Finite_Inside_Full_Scale_And_Free_Of_Dc()
    {
        const int n = SampleRate * 60;
        var (l, r) = Render(Make(), n);

        double sumL = 0, sumR = 0;
        for (var i = 0; i < n; i++)
        {
            Assert.True(float.IsFinite(l[i]) && float.IsFinite(r[i]) && MathF.Abs(l[i]) <= 1f && MathF.Abs(r[i]) <= 1f, $"sample {i}: {l[i]}, {r[i]}");
            sumL += l[i];
            sumR += r[i];
        }

        Assert.InRange(sumL / n, -1e-4, 1e-4);
        Assert.InRange(sumR / n, -1e-4, 1e-4);

        // Still sounding at the end, and still centred: the last second is as free of DC as the whole.
        var tail = n - SampleRate;
        Assert.InRange(Rms(l, tail), 0.05, 0.25);
        Assert.InRange(l[tail..].Average(), -1e-3f, 1e-3f);
        Assert.InRange(r[tail..].Average(), -1e-3f, 1e-3f);
    }

    [Fact]
    public void A_Minute_At_The_Loudest_Settings_Stays_Finite_Inside_Full_Scale_And_Free_Of_Dc()
    {
        // The narrowest pulse, every filter ringing, every delay loop saturated: each voice is
        // deep in its clip, and a clipped narrow pulse is as lopsided as a wave gets.
        var engine = new ConatusEngine();
        engine.Parameters.Set(ParamId.PulseWidth, 0.05f);
        engine.Parameters.Set(ParamId.Resonance, 1f);
        engine.Parameters.Set(ParamId.DelayFeedback, 0.99f);
        engine.Prepare(SampleRate, 512);

        const int n = SampleRate * 60;
        var (l, r) = Render(engine, n);

        double sumL = 0, sumR = 0;
        for (var i = 0; i < n; i++)
        {
            Assert.True(float.IsFinite(l[i]) && float.IsFinite(r[i]) && MathF.Abs(l[i]) <= 1f && MathF.Abs(r[i]) <= 1f, $"sample {i}: {l[i]}, {r[i]}");
            sumL += l[i];
            sumR += r[i];
        }

        Assert.InRange(sumL / n, -1e-4, 1e-4);
        Assert.InRange(sumR / n, -1e-4, 1e-4);
        Assert.True(Rms(l, n - SampleRate) > 0.1);
    }

    [Theory]
    [InlineData(ParamId.PulseWidth, 0.15f)]
    [InlineData(ParamId.Resonance, 0.9f)]
    [InlineData(ParamId.DelayFeedback, 0.9f)]
    public void The_Voice_Parameters_Are_Live(ParamId id, float value)
    {
        var (plain, _) = Render(Make(), SampleRate);

        var engine = Make();
        engine.Parameters.Set(id, value);
        var (changed, _) = Render(engine, SampleRate);

        var difference = new float[SampleRate / 2];
        for (var i = 0; i < difference.Length; i++)
            difference[i] = changed[SampleRate / 2 + i] - plain[SampleRate / 2 + i];

        Assert.True(Rms(difference) > 0.01, $"{id} = {value} changed the render by only {Rms(difference)}");
    }

    [Fact]
    public void The_Same_Seed_Renders_The_Same_Samples()
    {
        var (a, _) = Render(Make(11), 16384);
        var (b, _) = Render(Make(11), 16384);
        var (c, _) = Render(Make(12), 16384);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);

        var engine = Make(11);
        Render(engine, 5000);
        engine.Reset(11);
        var (again, _) = Render(engine, 16384);

        Assert.Equal(a, again);
    }
}
