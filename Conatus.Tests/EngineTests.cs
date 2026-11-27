using Conatus.Dsp.Voices;
using Conatus.Engine;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;
using Conatus.Engine.Playing;
using Conatus.Engine.Scales;

namespace Conatus.Tests;

/// <summary>
/// The guarantees of the whole engine: allocation-free rendering, a render that does not depend
/// on how it is cut into blocks, a <c>Process</c> that writes exactly the range it was given, the
/// same pitches at every sample rate, rings and markers that are heard, a seed that is a render,
/// and a minute of output that stays finite, inside full scale and free of DC. Most of these are
/// about the voices, so they are heard as a drone: Hold keeps the gate open, and at full sustain
/// the envelope adds nothing once its attack is over. What the keys do is in
/// <see cref="PlayingTests"/>.
/// </summary>
public class EngineTests
{
    private const int SampleRate = 48000;

    private static void Drone(ConatusEngine engine)
    {
        engine.Parameters.Set(ParamId.Hold, true);
        engine.Parameters.Set(ParamId.Sustain, 1f);
    }

    private static ConatusEngine Make(ulong seed = 1, int sampleRate = SampleRate)
    {
        var engine = new ConatusEngine();
        Drone(engine);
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
        // the middle of the ring that is the note the instrument starts on, C3, and a quarter of
        // the ring further it is an octave above, whatever the rate: a wrong rate anywhere would
        // move them.
        var engine = new ConatusEngine();
        Drone(engine);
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
    public void Process_Does_Not_Allocate()
    {
        var engine = Make();
        engine.UserScale = new Scale("Seven equal steps", Enumerable.Range(0, 7).Select(i => 1200f * i / 7f));
        var l = new float[512];
        var r = new float[512];

        // Warm up with the exact loop that is measured, so a first-call initializer is not counted.
        for (var pass = 0; pass < 2; pass++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var k = 0; k < 1000; k++)
            {
                // Keys going down and up, tied and not, the bend and the wheel moving, every
                // scale of the list in every root, Hold on and off, the envelope's times changing.
                if ((k & 3) == 0)
                    engine.Midi.NoteOn(36 + (k * 7 & 31), 100);

                if ((k & 7) == 5)
                    engine.Midi.NoteOff(36 + ((k - 1) * 7 & 31));

                if ((k & 63) == 63)
                    engine.Midi.AllNotesOff();

                engine.Midi.PitchBend(k * 37 & 16383);
                engine.Midi.ControlChange(1, k & 127);
                engine.Parameters.Set(ParamId.Scale, k % ParameterTable.Scales.Count);
                engine.Parameters.Set(ParamId.ScaleRoot, k % 12);
                engine.Parameters.Set(ParamId.TuningA4, (k & 1) == 0 ? 440f : 432f);
                engine.Parameters.Set(ParamId.Hold, (k & 32) != 0);
                engine.Parameters.Set(ParamId.Glide, (k & 16) == 0 ? 0f : 0.05f);
                engine.Parameters.Set(ParamId.Attack, (k & 2) == 0 ? 0.001f : 0.02f);
                engine.Parameters.Set(ParamId.Decay, (k & 4) == 0 ? 0.01f : 0.2f);
                engine.Parameters.Set(ParamId.Sustain, (k & 8) == 0 ? 0.3f : 0.9f);
                engine.Parameters.Set(ParamId.Release, (k & 1) == 0 ? 0.005f : 0.5f);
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
        const int steps = 8;
        const int stepLength = 12345;
        const int n = steps * stepLength;

        // A phrase with everything in it that glides, fades or is timed: a note struck, a second
        // tied to it and bent, the first coming back, every live parameter jumping to a rolled
        // patch on another scale - so the crossfades between sources are compared too - the
        // release, a note struck into the release, and Hold taking over from the key. Each
        // step falls between two calls in both renders - what changes can only change between
        // calls - and all but the first between two of the engine's ticks.
        static void Play(ConatusEngine engine, int step)
        {
            switch (step)
            {
                case 0:
                    engine.Midi.NoteOn(48, 100);
                    break;
                case 1:
                    engine.Midi.NoteOn(55, 90);
                    engine.Midi.PitchBend(12000);
                    break;
                case 2:
                    engine.Midi.NoteOff(55);
                    break;
                case 3:
                    Randomizer.Randomize(engine.Parameters, 5);
                    engine.Parameters.Set(ParamId.PulseWidth, 0.2f);
                    engine.Parameters.Set(ParamId.Resonance, 0.8f);
                    engine.Parameters.Set(ParamId.DelayFeedback, 0.9f);
                    engine.Parameters.Set(ParamId.Scale, 13);
                    engine.Parameters.Set(ParamId.Release, 0.2f);
                    break;
                case 4:
                    engine.Midi.NoteOff(48);
                    engine.Midi.PitchBend(MidiInput.BendCentre);
                    break;
                case 5:
                    engine.Midi.NoteOn(62, 127);
                    break;
                case 6:
                    engine.Parameters.Set(ParamId.Hold, true);
                    engine.Midi.NoteOff(62);
                    break;
                default:
                    engine.Midi.NoteOn(50, 60);
                    engine.Parameters.Set(ParamId.Hold, false);
                    break;
            }
        }

        static ConatusEngine Start()
        {
            var engine = new ConatusEngine();
            engine.Parameters.Set(ParamId.Glide, 0.15f);
            engine.Prepare(SampleRate, 512);
            engine.Reset(7);

            return engine;
        }

        var whole = Start();
        var oneL = new float[n];
        var oneR = new float[n];
        for (var step = 0; step < steps; step++)
        {
            Play(whole, step);
            whole.Process(oneL, oneR, step * stepLength, stepLength);
        }

        var engine = Start();
        var blkL = new float[n];
        var blkR = new float[n];
        int[] blocks = [1, 32, 512, 7, 333, 1024, 17, 31, 64];
        int pos = 0, bi = 0;
        while (pos < n)
        {
            if (pos % stepLength == 0)
                Play(engine, pos / stepLength);

            var len = Math.Min(blocks[bi++ % blocks.Length], stepLength - pos % stepLength);
            engine.Process(blkL, blkR, pos, len);
            pos += len;
        }

        for (var i = 0; i < n; i++)
        {
            Assert.True(oneL[i] == blkL[i], $"L differs at {i}: one-shot={oneL[i]} blocked={blkL[i]}");
            Assert.True(oneR[i] == blkR[i], $"R differs at {i}: one-shot={oneR[i]} blocked={blkR[i]}");
        }

        // Every step is heard: none of the eight sounds like the one before it.
        for (var step = 1; step < steps; step++)
            Assert.NotEqual(Rms(oneL[((step - 1) * stepLength)..(step * stepLength)]), Rms(oneL[(step * stepLength)..((step + 1) * stepLength)]));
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
        Drone(engine);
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
    [InlineData(ParamId.Sustain, 0.3f)]
    [InlineData(ParamId.Scale, 1f)]
    [InlineData(ParamId.TuningA4, 452f)]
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
        Drone(engine);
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
