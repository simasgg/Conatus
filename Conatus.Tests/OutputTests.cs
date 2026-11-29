using Conatus.Dsp.Output;
using Conatus.Dsp.Shared;

namespace Conatus.Tests;

/// <summary>
/// The three blocks behind the reverb, each by itself. The EQ: flat is no filter at all, a shelf
/// lifts or cuts its own end by what it is set to and leaves the other end alone, at any sample
/// rate, and a moved gain is glided to. The output stage: 0 dB is the sound as it is, the bottom
/// of the volume is an exact zero, the mute fades out and back without a corner. The limiter:
/// nothing leaves above the ceiling, whatever arrives, and below it nothing is changed.
/// </summary>
public class OutputTests
{
    private const int Rate = 48000;

    private static float[] Sine(double hz, int n, int rate = Rate, float level = 0.25f)
    {
        var x = new float[n];
        for (var i = 0; i < n; i++)
            x[i] = level * (float)Math.Sin(2.0 * Math.PI * hz * i / rate);

        return x;
    }

    private static float[] Noise(int n, ulong seed, float level = 1f)
    {
        var random = new Xoshiro128(seed);
        var x = new float[n];
        for (var i = 0; i < n; i++)
            x[i] = level * random.NextBipolar();

        return x;
    }

    private static double Rms(float[] x, int from)
    {
        var sum = 0.0;
        for (var i = from; i < x.Length; i++)
            sum += (double)x[i] * x[i];

        return Math.Sqrt(sum / (x.Length - from));
    }

    private static float LargestStep(float[] x, int from, int to)
    {
        var step = 0f;
        for (var i = Math.Max(1, from); i < to; i++)
            step = MathF.Max(step, MathF.Abs(x[i] - x[i - 1]));

        return step;
    }

    /// <summary>What the EQ does to a steady tone, in decibels, once it has settled.</summary>
    private static double GainDb(float lowDb, float highDb, double hz, int rate = Rate)
    {
        var eq = new ShelfEq();
        eq.Prepare(rate);
        eq.SetLow(lowDb);
        eq.SetHigh(highDb);
        eq.Reset();
        var l = Sine(hz, rate, rate);
        var r = Sine(hz, rate, rate);
        var dry = Rms(l, rate / 2);
        eq.Process(l, r, 0, rate);
        Assert.Equal(l, r);

        return 20.0 * Math.Log10(Rms(l, rate / 2) / dry);
    }

    [Fact]
    public void A_Flat_Eq_Is_No_Filter_At_All()
    {
        var eq = new ShelfEq();
        eq.Prepare(Rate);
        var l = Noise(Rate, 1);
        var r = Noise(Rate, 2);
        var keptLeft = (float[])l.Clone();
        var keptRight = (float[])r.Clone();

        eq.Process(l, r, 0, Rate);

        Assert.Equal(keptLeft, l);
        Assert.Equal(keptRight, r);

        // Moved and brought back, it is out of the path again once the glide has landed.
        eq.SetLow(9f);
        eq.SetHigh(-9f);
        eq.Process(l, r, 0, Rate);
        Assert.NotEqual(keptLeft, l);

        eq.SetLow(0f);
        eq.SetHigh(0f);
        eq.Process(l, r, 0, Rate);
        l = Noise(Rate, 1);
        r = Noise(Rate, 2);
        eq.Process(l, r, 0, Rate);
        Assert.Equal(keptLeft, l);
        Assert.Equal(keptRight, r);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void A_Shelf_Moves_Its_Own_End_By_What_It_Is_Set_To(int rate)
    {
        // Well below the low corner and well above the high one, the whole gain; at the other
        // end, next to nothing; at the corner itself, half of it.
        Assert.Equal(6.0, GainDb(6f, 0f, 40, rate), 0.3);
        Assert.Equal(-12.0, GainDb(-12f, 0f, 40, rate), 0.5);
        Assert.Equal(0.0, GainDb(12f, 0f, 3000, rate), 0.3);
        Assert.Equal(3.0, GainDb(6f, 0f, ShelfEq.LowShelfHz, rate), 0.3);

        Assert.Equal(-9.0, GainDb(0f, -9f, 16000, rate), 0.6);
        Assert.Equal(12.0, GainDb(0f, 12f, 16000, rate), 0.8);
        Assert.Equal(0.0, GainDb(0f, 12f, 250, rate), 0.3);
        Assert.Equal(-3.0, GainDb(0f, -6f, ShelfEq.HighShelfHz, rate), 0.3);

        // Both at once: each end by its own shelf.
        Assert.Equal(-6.0, GainDb(-6f, 9f, 40, rate), 0.4);
        Assert.Equal(9.0, GainDb(-6f, 9f, 16000, rate), 0.8);
    }

    [Fact]
    public void A_Gain_Beyond_The_Range_Is_Held_At_Its_End()
    {
        Assert.Equal(ShelfEq.MaxGainDb, GainDb(90f, 0f, 30), 0.5);
        Assert.Equal(-ShelfEq.MaxGainDb, GainDb(float.NegativeInfinity, 0f, 30), 0.5);
        Assert.Equal(-ShelfEq.MaxGainDb, GainDb(float.NaN, 0f, 30), 0.5);
    }

    [Fact]
    public void A_Moved_Shelf_Is_Glided_To()
    {
        // A low tone, and the low shelf thrown from flat to its top and back: the tone swells
        // and sinks, and never steps further than a tone of that level does by itself.
        const int n = Rate * 2;
        var eq = new ShelfEq();
        eq.Prepare(Rate);
        var l = Sine(40, n);
        var r = Sine(40, n);
        eq.Process(l, r, 0, Rate / 2);
        eq.SetLow(12f);
        eq.Process(l, r, Rate / 2, Rate / 2);
        eq.SetLow(0f);
        eq.Process(l, r, Rate, Rate);

        var plain = LargestStep(l, 0, Rate / 2);
        Assert.True(LargestStep(l, Rate / 2, Rate) < plain * 4.6f, "the jump up clicked");
        Assert.True(LargestStep(l, Rate, n) < plain * 4.6f, "the jump down clicked");
        Assert.Equal(12.0, 20.0 * Math.Log10(Rms(l[(Rate * 3 / 4)..Rate], 0) / Rms(l[..(Rate / 2)], 0)), 0.5);
    }

    [Fact]
    public void At_0_Db_And_Unmuted_The_Output_Stage_Passes_The_Sound_As_It_Is()
    {
        var stage = new OutputStage();
        stage.Prepare(Rate);
        var l = Noise(Rate, 3);
        var r = Noise(Rate, 4);
        var keptLeft = (float[])l.Clone();
        var keptRight = (float[])r.Clone();

        stage.Process(l, r, 0, Rate);

        Assert.Equal(keptLeft, l);
        Assert.Equal(keptRight, r);
        Assert.Equal(1f, stage.FadeLevel);
    }

    [Theory]
    [InlineData(-6f, 0.5011872f)]
    [InlineData(6f, 1.9952623f)]
    [InlineData(-20f, 0.1f)]
    [InlineData(-59.9f, 0.0010115795f)]
    [InlineData(-60f, 0f)]
    [InlineData(-200f, 0f)]
    public void The_Volume_Is_A_Gain_In_Decibels_And_Its_Bottom_Is_Silence(float db, float gain)
    {
        var stage = new OutputStage();
        stage.Prepare(Rate);
        stage.SetVolumeDb(db);
        stage.Reset();
        var l = Noise(4096, 5);
        var r = Noise(4096, 6);
        var keptLeft = (float[])l.Clone();
        var keptRight = (float[])r.Clone();

        stage.Process(l, r, 0, l.Length);

        for (var i = 0; i < l.Length; i++)
        {
            Assert.Equal(keptLeft[i] * gain, l[i], 1e-6f);
            Assert.Equal(keptRight[i] * gain, r[i], 1e-6f);
        }

        if (gain == 0f)
            Assert.All(l, s => Assert.Equal(0f, s));
    }

    [Fact]
    public void A_Moved_Volume_Is_Glided_To()
    {
        const int n = Rate;
        var stage = new OutputStage();
        stage.Prepare(Rate);
        var l = Sine(100, n);
        var r = Sine(100, n);
        stage.Process(l, r, 0, n / 4);
        stage.SetVolumeDb(-60f);
        stage.Process(l, r, n / 4, n / 4);
        stage.SetVolumeDb(6f);
        stage.Process(l, r, n / 2, n / 2);

        var plain = LargestStep(l, 0, n / 4);
        Assert.True(LargestStep(l, n / 4, n / 2) <= plain * 1.01f, "the jump to silence clicked");
        Assert.True(LargestStep(l, n / 2, n) < plain * 2.1f, "the jump from silence to +6 dB clicked");
        Assert.Equal(0f, l[n / 2 - 1], 1e-5f);
        Assert.Equal(Sine(100, n)[n - 1] * 1.9952623f, l[n - 1], 1e-5f);
    }

    [Fact]
    public void The_Mute_Fades_Out_And_Back_Without_A_Corner()
    {
        // A level that does not move, so what is read off the output is the fade itself.
        var fade = (int)(OutputStage.MuteFadeSeconds * Rate);
        var n = fade * 3;
        var stage = new OutputStage();
        stage.Prepare(Rate);
        var l = new float[n];
        var r = new float[n];
        Array.Fill(l, 1f);
        Array.Fill(r, 1f);

        stage.SetMute(true);
        stage.Process(l, r, 0, n);

        // Down all the way in the time it says, never up on the way, and no step larger than
        // the curve's steepest - one and a half times a straight line's.
        Assert.Equal(1f, l[0], 1e-3f);
        Assert.Equal(0.5f, l[fade / 2 - 1], 1e-3f);
        Assert.Equal(0f, l[fade - 1], 1e-6f);
        Assert.All(l[fade..], s => Assert.Equal(0f, s));
        Assert.Equal(0f, stage.FadeLevel);
        for (var i = 1; i < fade; i++)
        {
            Assert.True(l[i] <= l[i - 1], $"the fade rose at {i}");
            Assert.True(l[i - 1] - l[i] <= 1.5f / fade + 1e-6f, $"the fade stepped by {l[i - 1] - l[i]} at {i}");
        }

        // It starts and ends level: the first and the last steps are a small part of the steepest.
        Assert.True(1f - l[10] < 0.1f * 10 * 1.5f / fade);
        Assert.True(l[fade - 11] < 0.1f * 10 * 1.5f / fade);
        Assert.Equal(l, r);

        // And back the same way, to the sound exactly as it is.
        Array.Fill(l, 1f);
        Array.Fill(r, 1f);
        stage.SetMute(false);
        stage.Process(l, r, 0, n);
        Assert.Equal(0f, l[0], 1e-3f);
        Assert.Equal(0.5f, l[fade / 2 - 1], 1e-3f);
        Assert.All(l[fade..], s => Assert.Equal(1f, s));
        Assert.Equal(1f, stage.FadeLevel);
        for (var i = 1; i < fade; i++)
            Assert.True(l[i] >= l[i - 1], $"the fade fell at {i}");
    }

    [Fact]
    public void A_Mute_Turned_Back_Halfway_Comes_Back_From_Where_It_Was()
    {
        var fade = (int)(OutputStage.MuteFadeSeconds * Rate);
        var stage = new OutputStage();
        stage.Prepare(Rate);
        var l = new float[fade];
        var r = new float[fade];
        Array.Fill(l, 1f);
        Array.Fill(r, 1f);

        stage.SetMute(true);
        stage.Process(l, r, 0, fade / 2);
        stage.SetMute(false);
        stage.Process(l, r, fade / 2, fade / 2);

        Assert.Equal(0.5f, l[fade / 2 - 1], 1e-3f);
        Assert.Equal(1f, l[fade - 1]);
        Assert.True(LargestStep(l, 0, fade) <= 1.5f / fade + 1e-6f);
    }

    [Fact]
    public void A_Reset_Takes_The_Volume_And_The_Mute_As_They_Are_Set()
    {
        var stage = new OutputStage();
        stage.Prepare(Rate);
        stage.SetMute(true);
        stage.SetVolumeDb(-6f);
        stage.Reset();
        var l = Noise(256, 7);
        var r = Noise(256, 8);
        stage.Process(l, r, 0, 256);
        Assert.All(l, s => Assert.Equal(0f, s));

        stage.SetMute(false);
        stage.Reset();
        l = Noise(256, 7);
        var kept = (float[])l.Clone();
        stage.Process(l, r, 0, 256);
        for (var i = 0; i < l.Length; i++)
            Assert.Equal(kept[i] * 0.5011872f, l[i], 1e-6f);
    }

    [Fact]
    public void The_Limiter_Never_Passes_Its_Ceiling_On_A_Square_Burst()
    {
        // Silence, then a square wave at four times full scale that starts at its top, then
        // silence again, and the same once more - on one channel, on the other, on both.
        const int n = Rate * 2;
        var limiter = new PeakLimiter();
        limiter.Prepare(Rate);
        var l = new float[n];
        var r = new float[n];
        for (var i = 0; i < n; i++)
        {
            var burst = i / (Rate / 4) % 2 == 1;
            var square = i / 37 % 2 == 0 ? 4f : -4f;
            l[i] = burst && i < Rate * 3 / 2 ? square : 0f;
            r[i] = burst && i > Rate / 2 ? -square * 0.8f : 0f;
        }

        var loudest = MathF.Max(l.Max(MathF.Abs), r.Max(MathF.Abs));
        limiter.Process(l, r, 0, n);

        Assert.Equal(4f, loudest);
        Assert.All(l, s => Assert.True(MathF.Abs(s) <= PeakLimiter.DefaultCeiling, $"{s} is above the ceiling"));
        Assert.All(r, s => Assert.True(MathF.Abs(s) <= PeakLimiter.DefaultCeiling, $"{s} is above the ceiling"));

        // The burst is held at the ceiling, not thrown away: its first sample already.
        Assert.Equal(PeakLimiter.DefaultCeiling, l[Rate / 4], 1e-6f);
        Assert.Equal(PeakLimiter.DefaultCeiling, l.Max(MathF.Abs), 1e-6f);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void The_Limiter_Never_Passes_Its_Ceiling_On_Anything(ulong seed)
    {
        // Noise whose level leaps about between a whisper and thirty times full scale.
        const int n = Rate * 4;
        var limiter = new PeakLimiter { Ceiling = 0.5f };
        limiter.Prepare(Rate, 0.05f);
        var random = new Xoshiro128(seed);
        var l = new float[n];
        var r = new float[n];
        var level = 1f;
        for (var i = 0; i < n; i++)
        {
            if (i % 997 == 0)
                level = MathF.Pow(10f, random.NextRange(-2f, 1.5f));

            l[i] = level * random.NextBipolar();
            r[i] = level * random.NextBipolar();
        }

        limiter.Process(l, r, 0, n);

        Assert.All(l, s => Assert.True(MathF.Abs(s) <= 0.5f, $"{s} is above the ceiling"));
        Assert.All(r, s => Assert.True(MathF.Abs(s) <= 0.5f, $"{s} is above the ceiling"));
        Assert.True(Rms(l, 0) > 0.05);
    }

    [Fact]
    public void Below_The_Ceiling_The_Limiter_Changes_Nothing()
    {
        var limiter = new PeakLimiter();
        limiter.Prepare(Rate);
        var l = Noise(Rate, 9, PeakLimiter.DefaultCeiling);
        var r = Noise(Rate, 10, PeakLimiter.DefaultCeiling);
        var keptLeft = (float[])l.Clone();
        var keptRight = (float[])r.Clone();

        limiter.Process(l, r, 0, Rate);

        Assert.Equal(keptLeft, l);
        Assert.Equal(keptRight, r);
        Assert.Equal(1f, limiter.Gain);
    }

    [Fact]
    public void The_Limiter_Turns_Both_Channels_Down_Together_And_Lets_Go_Slowly()
    {
        // A loud tone on the left, a quiet one on the right: the right is turned down with it,
        // by the same amount, so the picture between the speakers does not move.
        const int n = Rate * 2;
        var limiter = new PeakLimiter();
        limiter.Prepare(Rate);
        var l = Sine(1000, n, level: 3f);
        var r = Sine(1000, n, level: 0.3f);
        for (var i = Rate / 2; i < n; i++)
            l[i] *= 0.1f;

        limiter.Process(l, r, 0, n);

        // While the loud tone lasts the pair sits about 9.7 dB down; the ratio between the two is kept.
        for (var i = 100; i < Rate / 2; i++)
        {
            if (MathF.Abs(r[i]) > 0.01f)
                Assert.Equal(10f, l[i] / r[i], 1e-2f);
        }

        Assert.InRange(r[(Rate / 4)..(Rate / 2)].Max(MathF.Abs), 0.09f, 0.1f);

        // The loud tone has dropped to the level of the quiet one. The gain comes back over
        // the release, not at once, and is all the way back well within the second after.
        Assert.InRange(r[(Rate / 2 + 480)..(Rate / 2 + 960)].Max(MathF.Abs), 0.09f, 0.12f);
        Assert.Equal(0.3f, r[(n - Rate / 4)..].Max(MathF.Abs), 1e-3f);
        Assert.Equal(1f, limiter.Gain);
    }

    [Fact]
    public void A_Sample_That_Is_Not_A_Number_Leaves_As_Silence()
    {
        var limiter = new PeakLimiter();
        limiter.Prepare(Rate);
        var l = Sine(500, 1000, level: 0.5f);
        var r = Sine(500, 1000, level: 0.5f);
        var kept = (float[])l.Clone();
        l[100] = float.NaN;
        r[200] = float.PositiveInfinity;
        l[300] = float.NegativeInfinity;

        limiter.Process(l, r, 0, 1000);

        Assert.All(l, s => Assert.True(float.IsFinite(s)));
        Assert.All(r, s => Assert.True(float.IsFinite(s)));
        Assert.Equal(0f, l[100]);
        Assert.Equal(0f, r[200]);
        Assert.Equal(0f, l[300]);

        // And what follows is not held down for it.
        for (var i = 301; i < 1000; i++)
            Assert.Equal(kept[i], l[i]);
    }

    [Fact]
    public void None_Of_The_Three_Depends_On_How_It_Is_Cut_Into_Blocks_Or_Allocates()
    {
        const int n = 60000;

        static void Run(ShelfEq eq, OutputStage stage, PeakLimiter limiter, float[] l, float[] r, int[] lengths)
        {
            int pos = 0, next = 0;
            while (pos < n)
            {
                // A move every 5000 samples, wherever the blocks fall.
                if (pos % 5000 == 0)
                {
                    var move = pos / 5000;
                    eq.SetLow(move % 3 == 0 ? 0f : move % 3 == 1 ? 8f : -5f);
                    eq.SetHigh(move % 4 == 0 ? 0f : 6f);
                    stage.SetVolumeDb(move % 5 == 0 ? 6f : move % 5 == 3 ? -60f : -3f);
                    stage.SetMute(move % 6 == 4);
                }

                var length = Math.Min(lengths[next++ % lengths.Length], 5000 - pos % 5000);
                eq.Process(l, r, pos, length);
                stage.Process(l, r, pos, length);
                limiter.Process(l, r, pos, length);
                pos += length;
            }
        }

        static (float[] l, float[] r) Render(int[] lengths)
        {
            var eq = new ShelfEq();
            var stage = new OutputStage();
            var limiter = new PeakLimiter();
            eq.Prepare(Rate);
            stage.Prepare(Rate);
            limiter.Prepare(Rate);
            var l = Noise(n, 31, 1.5f);
            var r = Noise(n, 32, 1.5f);
            Run(eq, stage, limiter, l, r, lengths);

            return (l, r);
        }

        var (wholeLeft, wholeRight) = Render([5000]);
        var (cutLeft, cutRight) = Render([1, 32, 7, 512, 333, 64, 17, 1024, 3]);
        Assert.Equal(wholeLeft, cutLeft);
        Assert.Equal(wholeRight, cutRight);
        Assert.All(wholeLeft, s => Assert.True(MathF.Abs(s) <= PeakLimiter.DefaultCeiling));

        // The same run again, with nothing allocated on the way.
        var eq = new ShelfEq();
        var stage = new OutputStage();
        var limiter = new PeakLimiter();
        var l = Noise(n, 31, 1.5f);
        var r = Noise(n, 32, 1.5f);
        int[] lengths = [1, 32, 7, 512, 333, 64, 17, 1024, 3];
        for (var pass = 0; pass < 2; pass++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Run(eq, stage, limiter, l, r, lengths);
            var after = GC.GetAllocatedBytesForCurrentThread();
            if (pass == 1)
                Assert.Equal(0, after - before);
        }
    }
}
