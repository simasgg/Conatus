using Conatus.Dsp.Reverb;
using Conatus.Dsp.Shared;
using Xunit.Abstractions;

namespace Conatus.Tests;

/// <summary>
/// The reverb by itself, one control at a time: a mix of nothing is no reverb at all, a room that
/// wakes is empty, the decay is the time it says, the size moves every tap and is glided to, the
/// lean tilts what is heard, the color darkens it, the diffusion thickens it, the wander bends it
/// and is the same walk for the same seed. And what holds at every setting: the output stays
/// bounded, ends at an exact zero, does not depend on how it is cut into blocks, and nothing is
/// allocated to make it.
/// </summary>
public class PlateReverbTests(ITestOutputHelper output)
{
    private const int Rate = 48000;

    // The setting of Size at which the room has the stock tunings: a quarter of them times eight to the two thirds.
    private const float StockSize = 2f / 3f;

    private static PlateReverb Make(float size = StockSize, float decay = 0.4f, float lean = 0f, float diffuse = PlateReverb.StockDiffuse, float color = 1f, float wander = 0f, float mix = 1f, int rate = Rate, ulong seed = 1)
    {
        var reverb = new PlateReverb();
        reverb.Prepare(rate);
        reverb.SetSize(size);
        reverb.SetDecay(decay);
        reverb.SetLean(lean);
        reverb.SetDiffuse(diffuse);
        reverb.SetColor(color);
        reverb.SetWander(wander);
        reverb.SetMix(mix);
        reverb.Reset(seed);

        return reverb;
    }

    /// <summary>A tenth of a second of noise in the middle of the stereo field, then silence.</summary>
    private static (float[] left, float[] right) Burst(PlateReverb reverb, double seconds, int rate = Rate, float pan = 0f)
    {
        var n = (int)(seconds * rate);
        var l = new float[n];
        var r = new float[n];
        var noise = new Xoshiro128(4);
        for (var i = 0; i < rate / 10; i++)
        {
            var sample = 0.5f * noise.NextBipolar();
            l[i] = sample * (1f - MathF.Max(0f, pan));
            r[i] = sample * (1f + MathF.Min(0f, pan));
        }

        reverb.Process(l, r, 0, n);

        return (l, r);
    }

    private static (float[] left, float[] right) Impulse(PlateReverb reverb, double seconds, int rate = Rate)
    {
        var n = (int)(seconds * rate);
        var l = new float[n];
        var r = new float[n];
        l[0] = 1f;
        r[0] = 1f;
        reverb.Process(l, r, 0, n);

        return (l, r);
    }

    private static double Level(float[] x, double fromSeconds, double seconds, int rate = Rate)
    {
        var from = (int)(fromSeconds * rate);
        var to = Math.Min(x.Length, from + (int)(seconds * rate));
        var sum = 0.0;
        for (var i = from; i < to; i++)
            sum += (double)x[i] * x[i];

        return Math.Sqrt(sum / Math.Max(1, to - from));
    }

    private static double Level(float[] l, float[] r, double fromSeconds, double seconds, int rate = Rate)
    {
        var a = Level(l, fromSeconds, seconds, rate);
        var b = Level(r, fromSeconds, seconds, rate);

        return Math.Sqrt(0.5 * (a * a + b * b));
    }

    /// <summary>The time the tail would take to fall 60 dB, from how far it falls between two moments.</summary>
    private static double DecaySeconds(float[] l, float[] r, double from, double to, int rate = Rate)
    {
        const double window = 0.25;
        var fall = 20.0 * Math.Log10(Level(l, r, from, window, rate) / Level(l, r, to, window, rate));

        return 60.0 * (to - from) / fall;
    }

    private static int Onset(float[] x)
    {
        for (var i = 0; i < x.Length; i++)
        {
            if (x[i] != 0f)
                return i;
        }

        return -1;
    }

    /// <summary>
    /// The sharpest turn a wave takes from one sample to the next. A click is a turn of its own
    /// size, where a smooth wave turns by a small part of its level - even one that is being
    /// bent in pitch.
    /// </summary>
    private static float SharpestTurn(float[] x, int from, int to)
    {
        var turn = 0f;
        for (var i = Math.Max(2, from); i < to; i++)
            turn = MathF.Max(turn, MathF.Abs(x[i] - 2f * x[i - 1] + x[i - 2]));

        return turn;
    }

    private static float[] Tone(double hz, int n, float level)
    {
        var x = new float[n];
        for (var i = 0; i < n; i++)
            x[i] = (float)(level * Math.Sin(2.0 * Math.PI * hz * i / Rate));

        return x;
    }

    [Fact]
    public void At_No_Mix_The_Sound_Passes_Bit_For_Bit()
    {
        var reverb = Make(mix: 0f, wander: 0.5f);
        Assert.True(reverb.IsIdle);

        var noise = new Xoshiro128(9);
        var l = new float[Rate];
        var r = new float[Rate];
        for (var i = 0; i < Rate; i++)
        {
            l[i] = noise.NextBipolar();
            r[i] = noise.NextBipolar();
        }

        var keptLeft = (float[])l.Clone();
        var keptRight = (float[])r.Clone();
        reverb.Process(l, r, 0, Rate);

        Assert.Equal(keptLeft, l);
        Assert.Equal(keptRight, r);
        Assert.True(reverb.IsIdle);
    }

    [Fact]
    public void The_Two_Ends_Of_The_Mix_Are_Exact_And_The_Middle_Keeps_The_Power()
    {
        // The room alone: nothing of the sound as it came in. The impulse is gone from the first
        // sample, and what comes instead comes later.
        var (wetLeft, wetRight) = Impulse(Make(mix: 1f), 0.5);
        Assert.Equal(0f, wetLeft[0]);
        Assert.Equal(0f, wetRight[0]);
        Assert.True(Onset(wetLeft) > 100);

        // Halfway: the sound as it came in at the cosine of an eighth of a turn, and the same room under it.
        var (halfLeft, _) = Impulse(Make(mix: 0.5f), 0.5);
        Assert.Equal(MathF.Cos(MathF.PI / 4f), halfLeft[0], 1e-6f);
        for (var i = 1; i < halfLeft.Length; i++)
            Assert.Equal(wetLeft[i] * MathF.Sin(MathF.PI / 4f), halfLeft[i], 1e-6f);

        // A tenth: mostly the sound, a little room.
        var (tenthLeft, _) = Impulse(Make(mix: 0.1f), 0.5);
        Assert.Equal(MathF.Cos(0.05f * MathF.PI), tenthLeft[0], 1e-6f);
    }

    [Fact]
    public void A_Room_That_Wakes_Is_Empty()
    {
        // A burst, and its tail well under way.
        var reverb = Make(decay: 0.8f, mix: 0.5f);
        var (l, r) = Burst(reverb, 1);
        Assert.True(Level(l, r, 0.7, 0.3) > 1e-3);

        // The mix goes to nothing and the block falls asleep; the tail that was in the room is
        // not there when it wakes.
        reverb.SetMix(0f);
        var silenceLeft = new float[Rate];
        var silenceRight = new float[Rate];
        reverb.Process(silenceLeft, silenceRight, 0, Rate / 2);
        Assert.True(reverb.IsIdle);

        reverb.SetMix(0.5f);
        Array.Clear(silenceLeft);
        Array.Clear(silenceRight);
        reverb.Process(silenceLeft, silenceRight, 0, Rate);
        Assert.False(reverb.IsIdle);
        Assert.All(silenceLeft, s => Assert.Equal(0f, s));
        Assert.All(silenceRight, s => Assert.Equal(0f, s));

        // Left awake, the same tail would still be heard.
        var awake = Make(decay: 0.8f, mix: 0.5f);
        Burst(awake, 1.5);
        Array.Clear(silenceLeft);
        Array.Clear(silenceRight);
        awake.Process(silenceLeft, silenceRight, 0, Rate);
        Assert.True(Level(silenceLeft, silenceRight, 0, 1) > 1e-4);
    }

    [Theory]
    [InlineData(0.15f)]
    [InlineData(0.5f)]
    [InlineData(0.8f)]
    public void The_Decay_Is_The_Time_A_Tail_Takes_To_Fall_60_Db(float decay)
    {
        // A room of the stock size with nothing damped: the time the control stands for.
        var expected = PlateReverb.DecaySeconds(decay);
        var (l, r) = Burst(Make(decay: decay), 2.0 + expected / 3.0 + 0.5);
        var measured = DecaySeconds(l, r, 1.5, 1.5 + expected / 3.0);

        output.WriteLine($"decay {decay}: {expected:0.00} s expected, {measured:0.00} s measured");
        Assert.InRange(measured, expected * 0.9, expected * 1.1);
    }

    [Fact]
    public void The_Decay_Runs_From_A_Second_To_Forty_By_Equal_Ratios()
    {
        Assert.Equal(PlateReverb.MinDecaySeconds, PlateReverb.DecaySeconds(0f), 1e-4f);
        Assert.Equal(PlateReverb.MaxDecaySeconds, PlateReverb.DecaySeconds(1f), 1e-2f);
        Assert.Equal(PlateReverb.DecaySeconds(0.5f) / PlateReverb.DecaySeconds(0.25f), PlateReverb.DecaySeconds(0.75f) / PlateReverb.DecaySeconds(0.5f), 1e-3f);
        Assert.Equal(PlateReverb.MaxDecaySeconds, PlateReverb.DecaySeconds(float.PositiveInfinity), 1e-2f);
        Assert.Equal(PlateReverb.MinDecaySeconds, PlateReverb.DecaySeconds(float.NaN), 1e-4f);
    }

    [Fact]
    public void A_Larger_Room_Rings_Longer_At_The_Same_Decay()
    {
        var times = new double[3];
        float[] sizes = [0.2f, StockSize, 1f];
        for (var k = 0; k < sizes.Length; k++)
        {
            // Measured once the sound has been round the tank, over the next 20 dB of its fall.
            var scale = PlateReverb.SizeScale(sizes[k]);
            var from = 0.5 + 1.5 * scale;
            var (l, r) = Burst(Make(size: sizes[k], decay: 0.3f), 7);
            times[k] = DecaySeconds(l, r, from, from + PlateReverb.DecaySeconds(0.3f) * scale / 3.0);
            output.WriteLine($"size {sizes[k]:0.00} (x{PlateReverb.SizeScale(sizes[k]):0.00}): 60 dB in {times[k]:0.00} s");
        }

        // The tail's length goes with the room's.
        Assert.InRange(times[0] / times[1], PlateReverb.SizeScale(sizes[0]) * 0.8, PlateReverb.SizeScale(sizes[0]) * 1.2);
        Assert.InRange(times[2] / times[1], PlateReverb.SizeScale(sizes[2]) * 0.8, PlateReverb.SizeScale(sizes[2]) * 1.2);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.4f)]
    [InlineData(StockSize)]
    [InlineData(1f)]
    public void The_Size_Moves_Every_Tap(float size)
    {
        // With nothing smeared, an impulse reaches each output first through its nearest tap,
        // and the two nearest taps lie a known distance apart in a room of a known size.
        var (l, r) = Impulse(Make(size: size, diffuse: 0f), 0.6);
        var scale = Rate / 29761f * PlateReverb.SizeScale(size);
        var nearLeft = (int)MathF.Round(266 * scale);
        var nearRight = (int)MathF.Round(353 * scale);

        Assert.True(Onset(l) > 0 && Onset(r) > 0);
        Assert.Equal(nearRight - nearLeft, Onset(r) - Onset(l));

        // And the way in is the same whatever the size: the four input all-passes do not scale.
        var (stockLeft, _) = Impulse(Make(size: StockSize, diffuse: 0f), 0.6);
        Assert.Equal(Onset(stockLeft) - (int)MathF.Round(266 * Rate / 29761f), Onset(l) - nearLeft);
    }

    [Fact]
    public void The_Size_Scale_Runs_From_A_Quarter_To_Twice_The_Stock_Tunings()
    {
        Assert.Equal(PlateReverb.MinSizeScale, PlateReverb.SizeScale(0f), 1e-6f);
        Assert.Equal(1f, PlateReverb.SizeScale(StockSize), 1e-5f);
        Assert.Equal(PlateReverb.MaxSizeScale, PlateReverb.SizeScale(1f), 1e-5f);
    }

    [Fact]
    public void A_New_Size_Is_Glided_To_And_Comes_To_Rest_Exactly()
    {
        // A steady tone in a room whose size jumps: the tail bends, and nothing in it steps
        // further from one sample to the next than a tone of this level does anyway.
        const int n = Rate * 3;
        var reverb = Make(size: 0.3f, decay: 0.5f);
        var l = Tone(220, n, 0.5f);
        var r = Tone(220, n, 0.5f);
        reverb.Process(l, r, 0, Rate);
        reverb.SetSize(0.9f);
        reverb.Process(l, r, Rate, Rate);
        reverb.SetSize(0.3f);
        reverb.Process(l, r, 2 * Rate, Rate);

        // Growing, the tail drops in pitch; shrinking, it rises, by less than an octave, and
        // either way it may swell as the room's resonances pass the tone. A click would turn
        // a hundred times more sharply than any of that.
        var before = SharpestTurn(l, Rate / 2, Rate);
        var growing = SharpestTurn(l, Rate, 2 * Rate);
        var shrinking = SharpestTurn(l, 2 * Rate, n);
        output.WriteLine($"sharpest turn before the jumps {before:0.000000}, while growing {growing:0.000000}, while shrinking {shrinking:0.000000}");
        Assert.True(growing < before * 12f, $"the jump to a larger room turned by {growing}, the steady tone by {before}");
        Assert.True(shrinking < before * 12f, $"the jump to a smaller room turned by {shrinking}, the steady tone by {before}");

        // Once the room has gone quiet at its new size it is the room that was always that
        // size: every length has landed on its sample.
        var glided = Make(size: 0.3f, decay: 0f, diffuse: 0f);
        Burst(glided, 0.5);
        glided.SetSize(0.9f);
        Burst(glided, 0.2);
        var quiet = new float[Rate * 8];
        glided.Process(quiet, new float[quiet.Length], 0, quiet.Length);

        var (glidedLeft, glidedRight) = Impulse(glided, 1);
        var (freshLeft, freshRight) = Impulse(Make(size: 0.9f, decay: 0f, diffuse: 0f), 1);
        Assert.True(freshLeft.Max(MathF.Abs) > 0.1f);
        for (var i = 0; i < freshLeft.Length; i++)
        {
            Assert.Equal(freshLeft[i], glidedLeft[i], 1e-7f);
            Assert.Equal(freshRight[i], glidedRight[i], 1e-7f);
        }
    }

    [Fact]
    public void The_Lean_Tilts_The_Room_To_One_Side()
    {
        (double left, double right) Sides(float lean)
        {
            var (l, r) = Burst(Make(lean: lean, decay: 0.5f), 3);

            return (Level(l, 0, 3), Level(r, 0, 3));
        }

        // Standing straight the two sides are about as loud as each other.
        var even = Sides(0f);
        Assert.InRange(even.left / even.right, 0.7, 1.4);

        // Leaning, the far side falls away, the further the more; all the way over it is gone.
        var right = Sides(0.5f);
        var left = Sides(-0.5f);
        output.WriteLine($"even {even.left:0.0000}/{even.right:0.0000}  right {right.left:0.0000}/{right.right:0.0000}  left {left.left:0.0000}/{left.right:0.0000}");
        Assert.True(right.right / right.left > 1.7 * even.right / even.left, "a lean to the right should leave the right louder");
        Assert.True(left.left / left.right > 1.7 * even.left / even.right, "a lean to the left should leave the left louder");

        var slightly = Sides(0.25f);
        Assert.True(slightly.right / slightly.left > even.right / even.left && slightly.right / slightly.left < right.right / right.left);

        var (overLeft, overRight) = Burst(Make(lean: 1f), 2);
        Assert.All(overLeft, s => Assert.Equal(0f, s));
        Assert.True(Level(overRight, 0, 2) > 1e-3);

        (overLeft, overRight) = Burst(Make(lean: -1f), 2);
        Assert.All(overRight, s => Assert.Equal(0f, s));
        Assert.True(Level(overLeft, 0, 2) > 1e-3);
    }

    [Fact]
    public void The_Color_Runs_From_Dark_To_Bright()
    {
        // How quickly the tail moves from sample to sample for its level: more the brighter it is.
        double Brightness(float color)
        {
            var (l, _) = Burst(Make(color: color, decay: 0.5f), 2);
            double moved = 0, level = 0;
            for (var i = Rate / 2; i < l.Length; i++)
            {
                moved += (double)(l[i] - l[i - 1]) * (l[i] - l[i - 1]);
                level += (double)l[i] * l[i];
            }

            return Math.Sqrt(moved / level);
        }

        var dark = Brightness(0f);
        var middle = Brightness(0.5f);
        var bright = Brightness(0.9f);
        var open = Brightness(1f);
        output.WriteLine($"dark {dark:0.000}  middle {middle:0.000}  bright {bright:0.000}  open {open:0.000}");
        Assert.True(dark < middle * 0.7 && middle < bright * 0.8 && bright < open);

        // And the high end of a dark room dies sooner: the tail as a whole is shorter-lived.
        var (darkLeft, darkRight) = Burst(Make(color: 0.1f, decay: 0.6f), 4);
        var (openLeft, openRight) = Burst(Make(color: 1f, decay: 0.6f), 4);
        Assert.True(Level(darkLeft, darkRight, 3, 1) < Level(openLeft, openRight, 3, 1) * 0.7);
    }

    [Fact]
    public void The_Diffusion_Turns_Bare_Echoes_Into_A_Wash()
    {
        // How much of the first quarter second holds sound at all.
        static int Filled(float diffuse)
        {
            var (l, _) = Impulse(Make(diffuse: diffuse, decay: 0.3f), 0.25);
            var peak = l.Max(MathF.Abs);

            return l.Count(s => MathF.Abs(s) > peak * 1e-3f);
        }

        var bare = Filled(0f);
        var stock = Filled(PlateReverb.StockDiffuse);
        var full = Filled(1f);
        output.WriteLine($"samples that sound in the first 250 ms: {bare} bare, {stock} stock, {full} full");
        Assert.True(bare < 200, $"with nothing smeared an impulse stays a handful of echoes, not {bare} samples");
        Assert.True(stock > bare * 20 && full > bare * 20);
    }

    [Fact]
    public void The_Wander_Moves_The_Tail_And_A_Seed_Is_A_Walk()
    {
        // A steady tone in a still room settles into a steady tone. With the two halves
        // wandering, what recirculates is bent against what arrives, and the level never rests.
        static double Unrest(float wander, ulong seed = 1)
        {
            const int n = Rate * 12;
            var reverb = Make(wander: wander, decay: 0.3f, seed: seed);
            var l = Tone(330, n, 0.3f);
            var r = Tone(330, n, 0.3f);
            reverb.Process(l, r, 0, n);
            var levels = new List<double>();
            for (var k = 0; k < 30; k++)
                levels.Add(Level(l, 6.0 + 0.2 * k, 0.2));

            var mean = levels.Average();

            return Math.Sqrt(levels.Sum(x => (x - mean) * (x - mean)) / levels.Count) / mean;
        }

        var still = Unrest(0f);
        var touched = Unrest(0.2f);
        var wide = Unrest(1f);
        output.WriteLine($"level unrest: still {still:0.00000}, a touch {touched:0.00000}, wide {wide:0.00000}");
        Assert.True(still < 1e-4, $"a still room should settle, unrest {still}");
        Assert.True(touched > 0.05 && wide > 0.05, $"a wandering room should not, unrest {touched} and {wide}");

        // A still room is the same room whatever the seed; a wandering one is the same for the
        // same seed, and another for another.
        var (a, _) = Burst(Make(wander: 0f, seed: 1), 2);
        var (b, _) = Burst(Make(wander: 0f, seed: 2), 2);
        Assert.Equal(a, b);

        (a, _) = Burst(Make(wander: 0.5f, seed: 7), 2);
        (b, _) = Burst(Make(wander: 0.5f, seed: 7), 2);
        var (c, _) = Burst(Make(wander: 0.5f, seed: 8), 2);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);

        var again = Make(wander: 0.5f, seed: 3);
        Burst(again, 1);
        again.Reset(7);
        (b, _) = Burst(again, 2);
        Assert.Equal(a, b);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(96000)]
    public void A_Setting_Sounds_The_Same_At_Every_Rate(int rate)
    {
        // The same tail length and the same brightness as at 48 kHz, within what the rounding
        // of the lengths to whole samples leaves.
        var (l, r) = Burst(Make(decay: 0.35f, color: 0.4f), 5);
        var (otherLeft, otherRight) = Burst(Make(decay: 0.35f, color: 0.4f, rate: rate), 5, rate);
        var time = DecaySeconds(l, r, 1.0, 2.5);
        var otherTime = DecaySeconds(otherLeft, otherRight, 1.0, 2.5, rate);
        output.WriteLine($"48 kHz: {time:0.00} s, {rate} Hz: {otherTime:0.00} s");
        Assert.InRange(otherTime / time, 0.9, 1.1);

        // The room speaks after the same time.
        var (impulse, _) = Impulse(Make(diffuse: 0f), 0.2);
        var (otherImpulse, _) = Impulse(Make(diffuse: 0f, rate: rate), 0.2, rate);
        Assert.Equal(Onset(impulse) / (double)Rate, Onset(otherImpulse) / (double)rate, 1e-4);
    }

    [Fact]
    public void It_Stays_Bounded_At_Every_Extreme_And_Ends_At_An_Exact_Zero()
    {
        // Full-scale noise into the longest tail, while every control is thrown from one end
        // to the other.
        const int block = 512;
        var reverb = Make(decay: 1f, wander: 1f, diffuse: 1f);
        var noise = new Xoshiro128(11);
        var l = new float[block];
        var r = new float[block];
        var peak = 0f;
        double sumLeft = 0, sumRight = 0;
        var count = 0;
        for (var k = 0; k < Rate * 40 / block; k++)
        {
            reverb.SetSize((k / 40 & 1) == 0 ? 0f : 1f);
            reverb.SetLean((k / 25 % 3) - 1f);
            reverb.SetWander((k / 60 & 1) == 0 ? 1f : 0f);
            reverb.SetDiffuse((k / 33 & 1) == 0 ? 1f : 0f);
            reverb.SetColor((k / 21 & 1) == 0 ? 1f : 0.3f);
            for (var i = 0; i < block; i++)
            {
                l[i] = noise.NextBipolar();
                r[i] = noise.NextBipolar();
            }

            reverb.Process(l, r, 0, block);
            for (var i = 0; i < block; i++)
            {
                Assert.True(float.IsFinite(l[i]) && float.IsFinite(r[i]), $"block {k}, sample {i}: {l[i]}, {r[i]}");
                peak = MathF.Max(peak, MathF.Max(MathF.Abs(l[i]), MathF.Abs(r[i])));
                sumLeft += l[i];
                sumRight += r[i];
                count++;
            }
        }

        output.WriteLine($"peak {peak:0.00} for noise at full scale; mean {sumLeft / count:0.00000} / {sumRight / count:0.00000}");
        Assert.True(peak < 12f, $"the room built up to {peak}");
        Assert.InRange(sumLeft / count, -5e-3, 5e-3);
        Assert.InRange(sumRight / count, -5e-3, 5e-3);

        // The input stops and the decay is turned down: the tail dies all the way, to zero itself.
        reverb.SetDecay(0f);
        reverb.SetSize(0.3f);
        reverb.SetWander(0.3f);
        reverb.SetLean(0f);
        var tail = Rate * 30 / block;
        for (var k = 0; k < tail; k++)
        {
            Array.Clear(l);
            Array.Clear(r);
            reverb.Process(l, r, 0, block);
        }

        Assert.All(l, s => Assert.Equal(0f, s));
        Assert.All(r, s => Assert.Equal(0f, s));
    }

    [Fact]
    public void It_Does_Not_Depend_On_How_It_Is_Cut_Into_Blocks()
    {
        // A minute's worth of moves in a few seconds: the mix down to nothing and back - asleep
        // and awake again - the size jumping, the lean, the wander. Once in one piece per move,
        // once in pieces of every length.
        const int moves = 12;
        const int moveLength = 9973;
        const int n = moves * moveLength;

        static void Move(PlateReverb reverb, int move)
        {
            reverb.SetMix(move is 3 or 4 or 9 ? 0f : move == 10 ? 1f : 0.4f);
            reverb.SetSize(move % 4 == 1 ? 0.2f : 0.7f);
            reverb.SetLean(move % 3 == 2 ? 0.5f : -0.2f);
            reverb.SetWander(move % 5 == 0 ? 0.8f : 0.1f);
            reverb.SetColor(move % 2 == 0 ? 0.5f : 1f);
            reverb.SetDecay(move < 6 ? 0.7f : 0.2f);
            reverb.SetDiffuse(move % 4 == 3 ? 0.2f : 0.75f);
        }

        static void Fill(float[] l, float[] r)
        {
            var noise = new Xoshiro128(21);
            for (var i = 0; i < l.Length; i++)
            {
                // Sound for a while, silence for a while: the mix reaches nothing in both.
                var on = i / 20000 % 2 == 0;
                l[i] = on ? 0.4f * noise.NextBipolar() : 0f;
                r[i] = on ? 0.4f * noise.NextBipolar() : 0f;
            }
        }

        var whole = Make(seed: 5);
        var oneLeft = new float[n];
        var oneRight = new float[n];
        Fill(oneLeft, oneRight);
        for (var move = 0; move < moves; move++)
        {
            Move(whole, move);
            whole.Process(oneLeft, oneRight, move * moveLength, moveLength);
        }

        var pieces = Make(seed: 5);
        var cutLeft = new float[n];
        var cutRight = new float[n];
        Fill(cutLeft, cutRight);
        int[] lengths = [1, 32, 7, 512, 333, 64, 17, 1024, 3];
        int pos = 0, next = 0;
        while (pos < n)
        {
            if (pos % moveLength == 0)
                Move(pieces, pos / moveLength);

            var length = Math.Min(lengths[next++ % lengths.Length], moveLength - pos % moveLength);
            pieces.Process(cutLeft, cutRight, pos, length);
            pos += length;
        }

        for (var i = 0; i < n; i++)
        {
            Assert.True(oneLeft[i] == cutLeft[i], $"L differs at {i}: {oneLeft[i]} in one piece, {cutLeft[i]} cut up");
            Assert.True(oneRight[i] == cutRight[i], $"R differs at {i}: {oneRight[i]} in one piece, {cutRight[i]} cut up");
        }
    }

    [Fact]
    public void Process_Does_Not_Allocate()
    {
        var reverb = Make(mix: 0.3f, wander: 0.2f);
        var l = new float[256];
        var r = new float[256];
        var noise = new Xoshiro128(2);

        // Warm up with the exact loop that is measured, so a first-call initializer is not counted.
        for (var pass = 0; pass < 2; pass++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var k = 0; k < 2000; k++)
            {
                reverb.SetSize((k & 7) / 7f);
                reverb.SetDecay((k & 15) / 15f);
                reverb.SetLean((k & 3) - 1.5f);
                reverb.SetDiffuse((k & 1) == 0 ? 0.2f : 1f);
                reverb.SetColor((k & 31) / 31f);
                reverb.SetWander((k & 5) / 5f);
                reverb.SetMix(k % 50 < 10 ? 0f : (k & 3) / 3f);
                for (var i = 0; i < l.Length; i++)
                {
                    l[i] = noise.NextBipolar();
                    r[i] = noise.NextBipolar();
                }

                reverb.Process(l, r, 0, l.Length);
            }

            var after = GC.GetAllocatedBytesForCurrentThread();
            if (pass == 1)
                Assert.Equal(0, after - before);
        }
    }
}
