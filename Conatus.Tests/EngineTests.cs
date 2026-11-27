using Conatus.Dsp.Voices;
using Conatus.Engine;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;

namespace Conatus.Tests;

/// <summary>
/// The guarantees of the whole engine: allocation-free rendering, a render that does not depend
/// on how it is cut into blocks, a <c>Process</c> that writes exactly the range it was given, the
/// same pitches at every sample rate, rings and markers that are heard, a seed that is a render,
/// and a minute of output that stays finite, inside full scale and free of DC.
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
    public void The_Pitch_Ring_Tunes_The_Voices_The_Same_At_Every_Rate(int rate)
    {
        const int fftSize = 65536;
        var binHz = (double)rate / fftSize;

        // No spread and no modulation: all eight voices on one pitch, the ring's position. In
        // the middle of the ring that is the held note, C3, and a quarter of the ring further
        // it is an octave above, whatever the rate: a wrong rate anywhere would move them.
        var engine = new ConatusEngine();
        engine.Parameters.Set(ParamId.PitchSpread, 0f);
        engine.Parameters.Set(ParamId.DepthPosition, 0f);
        engine.Parameters.Set(ParamId.DepthSpread, 0f);
        engine.Prepare(rate, 512);

        var (l, r) = Render(engine, rate + fftSize);
        Assert.All(l, s => Assert.True(float.IsFinite(s) && MathF.Abs(s) <= 1f));
        Assert.All(r, s => Assert.True(float.IsFinite(s) && MathF.Abs(s) <= 1f));
        Assert.True(Rms(l, rate) > 0.02 && Rms(r, rate) > 0.02);
        Assert.Equal(130.81, Spectrum.PeakFrequency(Spectrum.MagnitudeDb(l[rate..], fftSize), binHz, 100, 200), 0.2);

        engine.Parameters.Set(ParamId.PitchPosition, 0.75f);
        (l, _) = Render(engine, rate + fftSize);
        Assert.Equal(261.63, Spectrum.PeakFrequency(Spectrum.MagnitudeDb(l[rate..], fftSize), binHz, 200, 300), 0.3);
    }

    [Fact]
    public void A_Voice_Sounds_On_The_Nearest_Semitone()
    {
        Assert.Equal(48f, ConatusEngine.VoiceNote(0f));
        Assert.Equal(48f, ConatusEngine.VoiceNote(0.49f));
        Assert.Equal(49f, ConatusEngine.VoiceNote(0.5f));
        Assert.Equal(47f, ConatusEngine.VoiceNote(-0.51f));
        Assert.Equal(72f, ConatusEngine.VoiceNote(24f));
        Assert.Equal(24f, ConatusEngine.VoiceNote(-24f));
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
                engine.Parameters.Set(ParamId.CrossPosition, (k & 3) / 3f);
                engine.Parameters.Set(ParamId.CrossSpread, (k & 8) == 0 ? -1f : 1f);
                engine.Parameters.Set(ParamId.DepthPosition, (k & 2) == 0 ? 0.1f : 0.9f);
                engine.Parameters.Set(ParamId.DepthSpread, (k & 4) == 0 ? 0.2f : -0.8f);
                engine.Parameters.Set(ParameterTable.Voice(k & 7, VoiceAxis.X), (k & 1) == 0 ? 0.2f : 0.8f);
                engine.Parameters.Set(ParameterTable.Voice(k & 7, VoiceAxis.Y), (k & 16) == 0 ? 0.9f : 0.1f);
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

        // Halfway through, every live parameter jumps - the rings and the markers to a rolled
        // patch - so the glides and the crossfades between sources are compared too. The jump
        // falls between two calls in both renders: a parameter can only change between calls.
        static void Jump(ConatusEngine engine)
        {
            Randomizer.Randomize(engine.Parameters, 5);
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

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(1f, 1f)]
    public void A_Minute_At_The_Loudest_Settings_Stays_Finite_Inside_Full_Scale_And_Free_Of_Dc(float pitchDepth, float levelDepth)
    {
        // The narrowest pulse, every filter ringing, every delay loop saturated: each voice is
        // deep in its clip, and a clipped narrow pulse is as lopsided as a wave gets. Once by
        // themselves, and once with every voice bending the next one's pitch and level as far
        // as the depth ring goes.
        var engine = new ConatusEngine();
        engine.Parameters.Set(ParamId.PulseWidth, 0.05f);
        engine.Parameters.Set(ParamId.Resonance, 1f);
        engine.Parameters.Set(ParamId.DelayFeedback, 0.99f);
        engine.Parameters.Set(ParamId.DepthPosition, pitchDepth);
        engine.Parameters.Set(ParamId.DepthSpread, levelDepth);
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
    [InlineData(ParamId.PitchPosition, 0.6f)]
    [InlineData(ParamId.PitchSpread, -0.25f)]
    [InlineData(ParamId.DelayPosition, 0.5f)]
    [InlineData(ParamId.DelaySpread, 0.5f)]
    [InlineData(ParamId.FilterPosition, 0.3f)]
    [InlineData(ParamId.FilterSpread, -0.2f)]
    [InlineData(ParamId.CrossPosition, 0.5f)]
    [InlineData(ParamId.CrossSpread, 1f)]
    [InlineData(ParamId.DepthPosition, 0.6f)]
    [InlineData(ParamId.DepthSpread, 0.9f)]
    [InlineData(ParamId.WidthPosition, 0f)]
    [InlineData(ParamId.WidthSpread, -0.5f)]
    [InlineData(ParamId.Voice3X, 0.1f)]
    [InlineData(ParamId.Voice3Y, 0.9f)]
    public void The_Rings_The_Markers_And_The_Voice_Parameters_Are_Live(ParamId id, float value)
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

    private static ConatusEngine MakeRolled(ulong seed, PickMode pick = PickMode.Projected, ModulationTap tap = ModulationTap.Voice)
    {
        var engine = new ConatusEngine { Pick = pick, Tap = tap };
        Randomizer.Randomize(engine.Parameters, seed);
        engine.Prepare(SampleRate, 512);
        engine.Reset(seed);

        return engine;
    }

    [Theory]
    [InlineData(PickMode.Projected, ModulationTap.Voice)]
    [InlineData(PickMode.Projected, ModulationTap.Oscillator)]
    [InlineData(PickMode.Stepped, ModulationTap.Voice)]
    [InlineData(PickMode.Stepped, ModulationTap.Oscillator)]
    public void A_Rolled_Seed_Is_A_Render(PickMode pick, ModulationTap tap)
    {
        // The patch a seed rolls, started from that seed: the same samples every time, and
        // another seed's are different. Two seconds, so the delays have come round.
        const int n = SampleRate * 2;
        for (var seed = 1UL; seed <= 3; seed++)
        {
            var (a, ar) = Render(MakeRolled(seed, pick, tap), n);
            var (b, br) = Render(MakeRolled(seed, pick, tap), n);
            var (c, _) = Render(MakeRolled(seed + 100, pick, tap), n);

            Assert.Equal(a, b);
            Assert.Equal(ar, br);
            Assert.NotEqual(a, c);
            Assert.All(a, s => Assert.True(float.IsFinite(s) && MathF.Abs(s) <= 1f));
            Assert.True(Rms(a, SampleRate) > 0.01 || Rms(ar, SampleRate) > 0.01, $"seed {seed} is all but silent");
        }
    }

    [Fact]
    public void The_Two_Picks_And_The_Two_Taps_Are_Heard()
    {
        const int n = SampleRate;
        var (reference, _) = Render(MakeRolled(4), n);
        var (stepped, _) = Render(MakeRolled(4, PickMode.Stepped), n);
        var (oscillator, _) = Render(MakeRolled(4, tap: ModulationTap.Oscillator), n);

        Assert.NotEqual(reference, stepped);
        Assert.NotEqual(reference, oscillator);
    }
}
