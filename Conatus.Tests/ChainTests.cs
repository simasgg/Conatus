using Conatus.Dsp.Output;
using Conatus.Engine;
using Conatus.Engine.Parameters;
using Conatus.Engine.Presets;
using Conatus.Engine.Scales;
using Xunit.Abstractions;

namespace Conatus.Tests;

/// <summary>
/// The engine with everything behind the envelope in it: the reverb rings on after a note and
/// then ends, every control of the reverb, the EQ and the output is heard, the mute fades while
/// the instrument carries on behind it, the limiter holds the loudest patch under its ceiling
/// and is out of the path below it - and with all of that moving, a morph under way and the
/// randomizer being asked for, nothing is allocated and the render does not depend on how it is
/// cut into blocks.
/// </summary>
public class ChainTests(ITestOutputHelper output)
{
    private const int SampleRate = 48000;

    private static ConatusEngine Drone(ulong seed = 1, Action<ParameterBank>? set = null)
    {
        var engine = new ConatusEngine();
        engine.Parameters.Set(ParamId.Hold, true);
        engine.Parameters.Set(ParamId.Sustain, 1f);
        set?.Invoke(engine.Parameters);
        engine.Prepare(SampleRate, 512);
        engine.Reset(seed);

        return engine;
    }

    private static (float[] left, float[] right) Render(ConatusEngine engine, double seconds, int block = 512)
    {
        var n = (int)Math.Round(seconds * SampleRate);
        var l = new float[n];
        var r = new float[n];
        for (var pos = 0; pos < n; pos += block)
            engine.Process(l, r, pos, Math.Min(block, n - pos));

        return (l, r);
    }

    private static double Rms(float[] x, int from = 0, int to = -1)
    {
        var end = to < 0 ? x.Length : to;
        var sum = 0.0;
        for (var i = from; i < end; i++)
            sum += (double)x[i] * x[i];

        return Math.Sqrt(sum / Math.Max(1, end - from));
    }

    private static void LoudestPatch(ParameterBank bank)
    {
        // Every voice deep in its clip and all eight in one place between the speakers, the
        // longest room mixed in, both shelves and the volume at their tops.
        bank.Set(ParamId.PulseWidth, 0.05f);
        bank.Set(ParamId.Resonance, 1f);
        bank.Set(ParamId.DelayFeedback, 0.99f);
        bank.Set(ParamId.DepthPosition, 1f);
        bank.Set(ParamId.DepthSpread, 1f);
        bank.Set(ParamId.WidthSpread, 0f);
        bank.Set(ParamId.ReverbDecay, 1f);
        bank.Set(ParamId.ReverbMix, 0.5f);
        bank.Set(ParamId.ReverbColor, 1f);
        bank.Set(ParamId.EqLow, 12f);
        bank.Set(ParamId.EqHigh, 12f);
        bank.Set(ParamId.Volume, 6f);
    }

    [Fact]
    public void The_Room_Rings_On_After_The_Note_And_Then_Ends()
    {
        static ConatusEngine Played(float mix)
        {
            var engine = new ConatusEngine();
            engine.Parameters.Set(ParamId.ReverbMix, mix);
            engine.Parameters.Set(ParamId.ReverbDecay, 0.2f);
            engine.Parameters.Set(ParamId.Release, 0.2f);
            engine.Prepare(SampleRate, 512);
            engine.Midi.NoteOn(57, 100);
            Render(engine, 1);
            engine.Midi.NoteOff(57);

            return engine;
        }

        // Without the room the note is over when its release is.
        var dry = Played(0f);
        var (dryLeft, _) = Render(dry, 1.5);
        Assert.Equal(0f, dry.EnvelopeLevel);
        Assert.All(dryLeft[(SampleRate / 2)..], s => Assert.Equal(0f, s));

        // With it the envelope closes just the same, and the room is still sounding a second later.
        var wet = Played(0.4f);
        var (wetLeft, wetRight) = Render(wet, 1.5);
        Assert.Equal(0f, wet.EnvelopeLevel);
        var tail = Rms(wetLeft, SampleRate, SampleRate * 3 / 2);
        output.WriteLine($"a second after the release: {tail:0.00000}");
        Assert.True(tail > 1e-4, $"the room should ring on, level {tail}");
        Assert.True(Rms(wetRight, SampleRate, SampleRate * 3 / 2) > 1e-4);

        // It falls all the while, and in the end it is silence itself.
        var (later, _) = Render(wet, 1);
        Assert.True(Rms(later) < tail * 0.5);
        Render(wet, 40);
        var (ended, endedRight) = Render(wet, 0.5);
        Assert.All(ended, s => Assert.Equal(0f, s));
        Assert.All(endedRight, s => Assert.Equal(0f, s));
    }

    [Theory]
    [InlineData(ParamId.ReverbSize, 0.1f)]
    [InlineData(ParamId.ReverbDecay, 0.9f)]
    [InlineData(ParamId.ReverbLean, 0.8f)]
    [InlineData(ParamId.ReverbDiffuse, 0f)]
    [InlineData(ParamId.ReverbColor, 0f)]
    [InlineData(ParamId.ReverbWander, 1f)]
    [InlineData(ParamId.ReverbMix, 0.8f)]
    [InlineData(ParamId.EqLow, 9f)]
    [InlineData(ParamId.EqHigh, -9f)]
    [InlineData(ParamId.Volume, -6f)]
    [InlineData(ParamId.Mute, 1f)]
    public void The_Reverb_The_Eq_And_The_Output_Are_Live(ParamId id, float value)
    {
        var (plain, _) = Render(Drone(), 2);

        var engine = Drone();
        engine.Parameters.Set(id, value);
        var (changed, _) = Render(engine, 2);

        var difference = new float[SampleRate];
        for (var i = 0; i < difference.Length; i++)
            difference[i] = changed[SampleRate + i] - plain[SampleRate + i];

        output.WriteLine($"{id} = {value}: the render moved by {Rms(difference):0.00000} (it sounds at {Rms(plain, SampleRate):0.00000})");
        Assert.True(Rms(difference) > 0.002, $"{id} = {value} changed the render by only {Rms(difference)}");
    }

    [Fact]
    public void The_Lean_Is_Heard_Between_The_Speakers()
    {
        // All eight voices in the middle, so whatever differs between the sides is the room.
        static (double left, double right) Sides(float lean)
        {
            var (l, r) = Render(Drone(set: bank =>
            {
                bank.Set(ParamId.WidthSpread, 0f);
                bank.Set(ParamId.WidthPosition, 0.5f);
                bank.Set(ParamId.ReverbMix, 1f);
                bank.Set(ParamId.ReverbLean, lean);
            }), 3);

            return (Rms(l, SampleRate), Rms(r, SampleRate));
        }

        var right = Sides(0.7f);
        var left = Sides(-0.7f);
        Assert.True(right.right > right.left * 2, $"leaning right: {right.left} left, {right.right} right");
        Assert.True(left.left > left.right * 2, $"leaning left: {left.left} left, {left.right} right");
    }

    [Fact]
    public void The_Volume_Scales_The_Whole_Sound_And_Its_Bottom_Is_Silence()
    {
        var (plain, plainRight) = Render(Drone(), 1);
        var (quiet, quietRight) = Render(Drone(set: bank => bank.Set(ParamId.Volume, -6f)), 1);
        var (silent, _) = Render(Drone(set: bank => bank.Set(ParamId.Volume, ParameterTable.Get(ParamId.Volume).Min)), 1);

        var gain = MathF.Pow(10f, -6f / 20f);
        for (var i = 0; i < plain.Length; i++)
        {
            Assert.Equal(plain[i] * gain, quiet[i], 1e-6f);
            Assert.Equal(plainRight[i] * gain, quietRight[i], 1e-6f);
        }

        Assert.All(silent, s => Assert.Equal(0f, s));
        Assert.True(Rms(plain, SampleRate / 2) > 0.02);
    }

    [Fact]
    public void The_Mute_Fades_While_The_Instrument_Carries_On_Behind_It()
    {
        var reference = Drone(3);
        var engine = Drone(3);
        var fade = (int)(OutputStage.MuteFadeSeconds * SampleRate);

        var (plain, _) = Render(reference, 3);
        var (before, _) = Render(engine, 1);
        engine.Parameters.Set(ParamId.Mute, true);
        var (muting, _) = Render(engine, 1);
        engine.Parameters.Set(ParamId.Mute, false);
        var (back, _) = Render(engine, 1);

        // Untouched until the switch; gone a fade's length after it, with no step on the way
        // larger than the sound makes by itself; silence from there on.
        Assert.Equal(plain[..SampleRate], before);
        Assert.All(muting[(fade + 64)..], s => Assert.Equal(0f, s));
        var step = 0f;
        var plainStep = 0f;
        for (var i = 1; i < fade + 64; i++)
        {
            step = MathF.Max(step, MathF.Abs(muting[i] - muting[i - 1]));
            plainStep = MathF.Max(plainStep, MathF.Abs(plain[SampleRate + i] - plain[SampleRate + i - 1]));
        }

        Assert.True(step <= plainStep * 1.05f, $"the mute stepped by {step}, the sound by {plainStep}");
        Assert.Equal(1f, engine.EnvelopeLevel);

        // And once it has faded back in, what is heard is what the instrument never stopped
        // playing: the same samples as if no one had touched the switch.
        Assert.True(Rms(back, 0, fade / 4) < Rms(plain, 2 * SampleRate, 2 * SampleRate + fade / 4) * 0.5);
        for (var i = fade + 64; i < back.Length; i++)
            Assert.True(back[i] == plain[2 * SampleRate + i], $"sample {i} after the mute: {back[i]}, not {plain[2 * SampleRate + i]}");
    }

    [Fact]
    public void The_Limiter_Holds_The_Loudest_Patch_Under_Its_Ceiling()
    {
        var engine = Drone(set: LoudestPatch);
        var held = 0f;
        var peak = 0f;
        var l = new float[512];
        var r = new float[512];
        for (var k = 0; k < SampleRate * 20 / 512; k++)
        {
            engine.Process(l, r, 512);
            held = MathF.Max(held, engine.LimiterReductionDb);
            for (var i = 0; i < 512; i++)
            {
                Assert.True(float.IsFinite(l[i]) && float.IsFinite(r[i]), $"block {k}, sample {i}: {l[i]}, {r[i]}");
                peak = MathF.Max(peak, MathF.Max(MathF.Abs(l[i]), MathF.Abs(r[i])));
            }
        }

        // The same patch with the limiter switched off, to know there was something to hold.
        var bare = Drone(set: LoudestPatch);
        bare.LimiterOn = false;
        var (bareLeft, bareRight) = Render(bare, 20);
        var barePeak = MathF.Max(bareLeft.Max(MathF.Abs), bareRight.Max(MathF.Abs));

        output.WriteLine($"peak {peak:0.0000} with the limiter (held down by up to {held:0.0} dB), {barePeak:0.00} without");
        Assert.True(peak <= PeakLimiter.DefaultCeiling, $"{peak} left the engine");
        Assert.True(barePeak > 1.5f, $"without the limiter the patch only reaches {barePeak}");
        Assert.True(held > 3f);
        Assert.Equal(0f, bare.LimiterReductionDb);
    }

    [Fact]
    public void Below_Its_Ceiling_The_Limiter_Is_Not_In_The_Sound()
    {
        var with = Drone(5);
        var without = Drone(5);
        without.LimiterOn = false;

        var (a, ar) = Render(with, 3);
        var (b, br) = Render(without, 3);

        Assert.Equal(b, a);
        Assert.Equal(br, ar);
        Assert.Equal(0f, with.LimiterReductionDb);
        Assert.True(a.Max(MathF.Abs) < PeakLimiter.DefaultCeiling);
    }

    [Fact]
    public void Process_Does_Not_Allocate_With_The_Whole_Chain_Moving()
    {
        var engine = Drone(set: bank => bank.Set(ParamId.Volume, 6f));
        engine.UserScale = new Scale("Seven equal steps", Enumerable.Range(0, 7).Select(i => 1200f * i / 7f));

        // A morph that outlasts the test, so every tick of it writes the bank; its target has a
        // scale of its own to hand over halfway.
        var target = engine.CapturePreset("target");
        target.Parameters["FilterPosition"] = 0.1f;
        target.Parameters["ReverbSize"] = 1f;
        target.Parameters["Attack"] = 2f;
        target.Parameters["Scale"] = ParameterTable.Scales.Count - 1;
        target.UserScale = new ScaleState { Name = "Fifths", DegreesCents = [701.955f], PeriodCents = 1200f };
        engine.Morph(target, 30f);

        var l = new float[512];
        var r = new float[512];

        // Warm up with the exact loop that is measured, so a first-call initializer is not counted.
        for (var pass = 0; pass < 2; pass++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var k = 0; k < 1000; k++)
            {
                var bank = engine.Parameters;
                bank.Set(ParamId.ReverbDecay, (k & 15) / 15f);
                bank.Set(ParamId.ReverbLean, (k & 3) - 1.5f);
                bank.Set(ParamId.ReverbDiffuse, (k & 1) == 0 ? 0.2f : 1f);
                bank.Set(ParamId.ReverbColor, (k & 31) / 31f);
                bank.Set(ParamId.ReverbWander, (k & 5) / 5f);
                bank.Set(ParamId.ReverbMix, k % 50 < 10 ? 0f : (k & 3) / 3f);
                bank.Set(ParamId.EqLow, (k & 7) == 0 ? 0f : (k & 7) * 3f - 12f);
                bank.Set(ParamId.EqHigh, (k & 12) == 0 ? 0f : 9f);
                bank.Set(ParamId.Mute, (k & 64) != 0);
                bank.Set(ParamId.Resonance, (k & 2) == 0 ? 0.2f : 1f);
                bank.Set(ParamId.Randomize, (k & 31) == 0);
                engine.LimiterOn = (k & 128) == 0;
                if ((k & 3) == 0)
                    engine.Midi.NoteOn(40 + (k & 15), 100);

                engine.Process(l, r, l.Length);
                _ = engine.LimiterReductionDb + engine.MorphProgress + engine.SnapshotVersion;
                engine.ConsumeRandomizeRequest();
            }

            var after = GC.GetAllocatedBytesForCurrentThread();
            if (pass == 1)
                Assert.Equal(0, after - before);
        }

        Assert.True(engine.IsMorphing);
        Assert.InRange(engine.MorphProgress, 0.65f, 0.75f);
        Assert.Equal("Fifths", engine.UserScale!.Name);
    }

    [Fact]
    public void Render_Is_BlockSize_Invariant_With_The_Whole_Chain_Moving()
    {
        const int steps = 10;
        const int stepLength = 14321;
        const int n = steps * stepLength;

        // Everything behind the envelope that glides, fades, sleeps or is timed: the room put
        // to sleep and woken, its size and lean thrown, the shelves and the volume moved, the
        // mute on and off, the limiter working, a morph begun and one stopped halfway, the
        // randomizer fired. Each step falls between two calls in both renders.
        static void Play(ConatusEngine engine, PresetState far, int step)
        {
            var bank = engine.Parameters;
            switch (step)
            {
                case 0:
                    engine.Midi.NoteOn(45, 100);
                    break;
                case 1:
                    bank.Set(ParamId.ReverbMix, 0f);
                    bank.Set(ParamId.EqLow, 9f);
                    break;
                case 2:
                    bank.Set(ParamId.Mute, true);
                    bank.Set(ParamId.ReverbSize, 0.1f);
                    break;
                case 3:
                    bank.Set(ParamId.ReverbMix, 0.6f);
                    bank.Set(ParamId.Mute, false);
                    bank.Set(ParamId.ReverbLean, -0.6f);
                    break;
                case 4:
                    bank.Set(ParamId.Volume, 6f);
                    bank.Set(ParamId.Resonance, 1f);
                    bank.Set(ParamId.EqHigh, 12f);
                    bank.Set(ParamId.ReverbSize, 0.9f);
                    break;
                case 5:
                    engine.Morph(far, 0.5f);
                    break;
                case 6:
                    engine.Midi.NoteOff(45);
                    bank.Set(ParamId.Randomize, true);
                    break;
                case 7:
                    engine.Morph(new PresetState(), 2f);
                    engine.Midi.NoteOn(52, 80);
                    break;
                case 8:
                    engine.CancelMorph();
                    bank.Set(ParamId.EqLow, 0f);
                    bank.Set(ParamId.EqHigh, 0f);
                    break;
                default:
                    bank.Set(ParamId.Volume, -12f);
                    bank.Set(ParamId.ReverbWander, 1f);
                    break;
            }
        }

        static ConatusEngine Start()
        {
            var engine = new ConatusEngine();
            engine.Prepare(SampleRate, 512);
            engine.Reset(7);

            return engine;
        }

        static PresetState Far()
        {
            var engine = new ConatusEngine();
            Randomizer.Randomize(engine, 31);
            var state = engine.CapturePreset("far");
            state.Parameters["Scale"] = 12f;
            state.Parameters["Volume"] = 3f;

            return state;
        }

        var whole = Start();
        var far = Far();
        var oneLeft = new float[n];
        var oneRight = new float[n];
        for (var step = 0; step < steps; step++)
        {
            Play(whole, far, step);
            whole.Process(oneLeft, oneRight, step * stepLength, stepLength);
        }

        var engine = Start();
        var cutLeft = new float[n];
        var cutRight = new float[n];
        int[] blocks = [1, 32, 512, 7, 333, 1024, 17, 31, 64];
        int pos = 0, next = 0;
        while (pos < n)
        {
            if (pos % stepLength == 0)
                Play(engine, far, pos / stepLength);

            var length = Math.Min(blocks[next++ % blocks.Length], stepLength - pos % stepLength);
            engine.Process(cutLeft, cutRight, pos, length);
            pos += length;
        }

        for (var i = 0; i < n; i++)
        {
            Assert.True(oneLeft[i] == cutLeft[i], $"L differs at {i}: one-shot={oneLeft[i]} blocked={cutLeft[i]}");
            Assert.True(oneRight[i] == cutRight[i], $"R differs at {i}: one-shot={oneRight[i]} blocked={cutRight[i]}");
        }

        // The two engines went the same way, and the way had everything in it.
        Assert.Equal(whole.SnapshotVersion, engine.SnapshotVersion);
        Assert.True(whole.ConsumeRandomizeRequest() && engine.ConsumeRandomizeRequest());
        Assert.All(oneLeft, s => Assert.True(MathF.Abs(s) <= PeakLimiter.DefaultCeiling));
        Assert.True(oneLeft[(4 * stepLength)..(5 * stepLength)].Max(MathF.Abs) > 0.9f, "the limiter should have had work in the loud step");
        Assert.All(oneLeft[(2 * stepLength + 8000)..(3 * stepLength)], s => Assert.Equal(0f, s));
        for (var step = 1; step < steps; step++)
            Assert.NotEqual(Rms(oneLeft, (step - 1) * stepLength, step * stepLength), Rms(oneLeft, step * stepLength, (step + 1) * stepLength));
    }
}
