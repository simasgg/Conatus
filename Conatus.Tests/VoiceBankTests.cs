using Conatus.Dsp.Voices;
using Xunit.Abstractions;

namespace Conatus.Tests;

/// <summary>
/// The eight voices as one block: the sum cannot run away and carries no DC whatever is set, a
/// seed decides the render and nothing else does, a voice sits where its pan puts it, a jump in a
/// setting begins as no change at all, and a voice's pitch and level follow the voice it listens
/// to by the depths that are set.
/// </summary>
public class VoiceBankTests(ITestOutputHelper output)
{
    private const int SampleRate = 48000;

    private static readonly float[] Pitches = [73.4f, 110f, 146.8f, 174.6f, 261.6f, 329.6f, 440f, 587.3f];

    public static TheoryData<ModulationTap> Taps => [ModulationTap.Voice, ModulationTap.Oscillator];

    private static VoiceBank Make(ulong seed = 1, float pan = 0f, float delaySeconds = 0.0001f, float cutoffHz = 4000f, float pulseWidth = 0.5f, float resonance = 0.1f, float feedback = 0f, float fm = 0f, float am = 0f, ModulationTap tap = ModulationTap.Voice)
    {
        var bank = new VoiceBank { Tap = tap };
        bank.Prepare(SampleRate);
        bank.SetTone(pulseWidth, resonance, feedback);
        bank.SetModulation(fm, am);
        for (var v = 0; v < VoiceBank.VoiceCount; v++)
            bank.SetVoice(v, Pitches[v], delaySeconds, cutoffHz, pan);

        bank.Reset(seed);

        return bank;
    }

    /// <summary>
    /// Voice 1 alone in the left channel, listening to voice 2, a slow pulse; everything else is
    /// in the right channel. So the left channel shows what one source does to one listener. The
    /// other six voices stand still, so the source itself hears nothing that moves.
    /// </summary>
    private static VoiceBank MakeListener(float listenerHz, float sourceHz, float fm, float am, ModulationTap tap)
    {
        var bank = new VoiceBank { Tap = tap };
        bank.Prepare(SampleRate);
        bank.SetTone(0.5f, 0.1f, 0f);
        bank.SetModulation(fm, am);
        bank.SetVoice(0, listenerHz, 0.0001f, 18000f, -1f);
        bank.SetVoice(1, sourceHz, 0.0001f, 18000f, 1f);
        for (var v = 2; v < VoiceBank.VoiceCount; v++)
            bank.SetVoice(v, 0f, 0.0001f, 18000f, 1f);

        bank.Reset(1);

        return bank;
    }

    /// <summary>The shortest and the longest cycle in a signal, in samples, from its upward zero crossings (placed between samples).</summary>
    private static (double shortest, double longest) CycleLengths(float[] x, int from)
    {
        var shortest = double.MaxValue;
        var longest = 0.0;
        var last = double.NaN;
        for (var i = from + 1; i < x.Length; i++)
        {
            if (!(x[i - 1] < 0f && x[i] >= 0f))
                continue;

            var crossing = i - 1 + x[i - 1] / (double)(x[i - 1] - x[i]);
            if (!double.IsNaN(last))
            {
                shortest = Math.Min(shortest, crossing - last);
                longest = Math.Max(longest, crossing - last);
            }

            last = crossing;
        }

        return (shortest, longest);
    }

    private static (float[] left, float[] right) Render(VoiceBank bank, int n)
    {
        var l = new float[n];
        var r = new float[n];
        bank.Process(l, r, 0, n);

        return (l, r);
    }

    private static double Rms(float[] x, int from = 0)
    {
        var sum = 0.0;
        for (var i = from; i < x.Length; i++)
            sum += (double)x[i] * x[i];

        return Math.Sqrt(sum / (x.Length - from));
    }

    [Fact]
    public void Eight_Plain_Pulses_Sum_To_A_Level_With_Room_Above_It()
    {
        var (l, r) = Render(Make(), SampleRate * 2);

        // Each voice at half scale, an eighth of it into the sum, the power split between the channels.
        Assert.InRange(Rms(l, SampleRate), 0.08, 0.16);
        Assert.InRange(Rms(r, SampleRate), 0.08, 0.16);
        Assert.True(l.Max(MathF.Abs) < 0.75f && r.Max(MathF.Abs) < 0.75f);
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(0f)]
    [InlineData(1f)]
    public void The_Sum_Cannot_Run_Away_And_Stays_Centred(float pan)
    {
        // Everything that makes a voice loud at once: a comb tuned by a long feedback, a filter at
        // full resonance, a narrow pulse, and all eight voices on one side.
        var bank = Make(seed: 3, pan: pan, delaySeconds: 0.004f, cutoffHz: 1200f, pulseWidth: 0.1f, resonance: 1f, feedback: 0.99f);
        var (l, r) = Render(bank, SampleRate * 10);

        var peak = 0f;
        for (var i = 0; i < l.Length; i++)
        {
            Assert.True(float.IsFinite(l[i]) && float.IsFinite(r[i]), $"sample {i}: {l[i]}, {r[i]}");
            peak = MathF.Max(peak, MathF.Max(MathF.Abs(l[i]), MathF.Abs(r[i])));
        }

        var level = Math.Sqrt(Math.Pow(Rms(l, SampleRate), 2) + Math.Pow(Rms(r, SampleRate), 2));
        output.WriteLine($"pan {pan}: peak {peak:F3}, level {level:F3}");

        // Twice full scale is the limit in theory; driven voices stay around full scale.
        Assert.True(peak <= 1.1f, $"peak {peak}");
        Assert.True(level > 0.2, $"the voices should be driven hard in this test (level {level:F3})");
        Assert.InRange(l[SampleRate..].Average(), -1e-3f, 1e-3f);
        Assert.InRange(r[SampleRate..].Average(), -1e-3f, 1e-3f);
    }

    [Fact]
    public void Nothing_It_Can_Be_Set_To_Breaks_It()
    {
        var bank = Make();
        var l = new float[4096];
        var r = new float[4096];
        foreach (var absurd in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1e30f, -1e30f, 0f })
        {
            bank.SetTone(absurd, absurd, absurd);
            bank.SetModulation(absurd, absurd);
            for (var v = 0; v < VoiceBank.VoiceCount; v++)
            {
                bank.SetVoice(v, absurd, absurd, absurd, absurd);
                bank.SetSource(v, absurd > 0f ? int.MaxValue : int.MinValue);
            }

            bank.Process(l, r, 0, l.Length);
            for (var i = 0; i < l.Length; i++)
                Assert.True(float.IsFinite(l[i]) && float.IsFinite(r[i]), $"set to {absurd}: sample {i} = {l[i]}, {r[i]}");
        }

        // And it comes back: sensible settings sound again.
        bank.SetTone(0.5f, 0.1f, 0f);
        for (var v = 0; v < VoiceBank.VoiceCount; v++)
            bank.SetVoice(v, Pitches[v], 0.0001f, 4000f, 0f);

        var (left, _) = Render(bank, SampleRate);
        Assert.InRange(Rms(left, SampleRate / 2), 0.08, 0.16);
    }

    [Fact]
    public void A_Seed_Decides_The_Render()
    {
        var (a, _) = Render(Make(seed: 42), 8192);
        var (b, _) = Render(Make(seed: 42), 8192);
        var (c, _) = Render(Make(seed: 43), 8192);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void Reset_Leaves_Nothing_Behind()
    {
        var bank = Make(seed: 9, delaySeconds: 0.05f, resonance: 0.8f, feedback: 0.9f, fm: 0.4f, am: 0.6f);
        var (first, _) = Render(bank, SampleRate);
        bank.Reset(9);
        var (second, _) = Render(bank, SampleRate);

        Assert.Equal(first, second);
    }

    [Fact]
    public void At_No_Depth_It_Does_Not_Matter_Who_Listens_To_Whom()
    {
        var plain = Make(seed: 4);
        var rerouted = Make(seed: 4);
        for (var v = 0; v < VoiceBank.VoiceCount; v++)
            rerouted.SetSource(v, (v + 5) % VoiceBank.VoiceCount);

        var (a, _) = Render(plain, 8192);
        var (b, _) = Render(rerouted, 8192);
        Assert.Equal(a, b);

        // And with depth it does: the same reroute now changes the sound.
        var modulated = Make(seed: 4, fm: 0.3f, am: 0.3f);
        var (c, _) = Render(modulated, 8192);
        Assert.NotEqual(a, c);

        rerouted = Make(seed: 4, fm: 0.3f, am: 0.3f);
        for (var v = 0; v < VoiceBank.VoiceCount; v++)
            rerouted.SetSource(v, (v + 5) % VoiceBank.VoiceCount);

        rerouted.Reset(4);
        var (d, _) = Render(rerouted, 8192);
        Assert.NotEqual(c, d);
    }

    [Theory]
    [MemberData(nameof(Taps))]
    public void The_Pitch_Depth_Is_A_Ratio_Of_The_Pitch(ModulationTap tap)
    {
        // A slow pulse reads -1...+1 on the bus, so at a depth of one half the listener swings
        // between half its pitch and one and a half times it - whatever its pitch is. (Heard
        // through the whole voice, the source's flat tops sag a little, so the swing is a little
        // wider than that.)
        foreach (var hz in new[] { 1000f, 2000f })
        {
            var (l, _) = Render(MakeListener(hz, 50f, fm: 0.5f, am: 0f, tap), SampleRate);
            var (shortest, longest) = CycleLengths(l, SampleRate / 10);
            var highest = SampleRate / shortest / hz;
            var lowest = SampleRate / longest / hz;
            output.WriteLine($"{tap}, {hz} Hz: swings from {lowest:F3} to {highest:F3} times its pitch");

            Assert.InRange(highest, 1.45, 1.65);
            Assert.InRange(lowest, 0.38, 0.55);
        }
    }

    [Theory]
    [MemberData(nameof(Taps))]
    public void The_Level_Depth_Swings_The_Level_Around_Its_Own(ModulationTap tap)
    {
        const int window = 120;
        var (plain, _) = Render(MakeListener(2000f, 50f, fm: 0f, am: 0f, tap), SampleRate);
        var (swung, _) = Render(MakeListener(2000f, 50f, fm: 0f, am: 1f, tap), SampleRate);

        var level = Rms(plain, SampleRate / 10);
        var loudest = 0.0;
        var quietest = double.MaxValue;
        for (var start = SampleRate / 10; start + window <= swung.Length; start += window)
        {
            var rms = Rms(swung[start..(start + window)]);
            loudest = Math.Max(loudest, rms);
            quietest = Math.Min(quietest, rms);
        }

        output.WriteLine($"{tap}: level {level:F4}, swings from {quietest / level:F2} to {loudest / level:F2} times it");

        // At full depth: from next to nothing to double. A voice's clip begins where a plain
        // pulse ends, so the doubled half comes out a little under double.
        Assert.InRange(loudest / level, 1.5, 2.3);
        Assert.True(quietest / level < 0.4, $"quietest {quietest / level:F2}");
    }

    [Theory]
    [MemberData(nameof(Taps))]
    public void Full_Modulation_Cannot_Run_Away_And_Stays_Centred(ModulationTap tap)
    {
        // Every voice bending the next one's pitch and level as far as they go, on top of
        // everything that makes a voice loud by itself.
        var bank = Make(seed: 3, pan: 0f, delaySeconds: 0.004f, cutoffHz: 1200f, pulseWidth: 0.1f, resonance: 1f, feedback: 0.99f, fm: 1f, am: 1f, tap: tap);
        var (l, r) = Render(bank, SampleRate * 10);

        var peak = 0f;
        for (var i = 0; i < l.Length; i++)
        {
            Assert.True(float.IsFinite(l[i]) && float.IsFinite(r[i]), $"sample {i}: {l[i]}, {r[i]}");
            peak = MathF.Max(peak, MathF.Max(MathF.Abs(l[i]), MathF.Abs(r[i])));
        }

        output.WriteLine($"{tap}: peak {peak:F3}, level {Rms(l, SampleRate):F3}");
        Assert.True(peak <= 1.1f, $"peak {peak}");
        Assert.True(Rms(l, SampleRate) > 0.05, "the voices should still sound");
        Assert.InRange(l[SampleRate..].Average(), -2e-3f, 2e-3f);
        Assert.InRange(r[SampleRate..].Average(), -2e-3f, 2e-3f);
    }

    [Fact]
    public void A_Voice_Sits_Where_Its_Pan_Puts_It()
    {
        var (l, r) = Render(Make(pan: -1f), 8192);
        Assert.True(Rms(l) > 0.05);
        Assert.True(Rms(r) < 1e-6);

        (l, r) = Render(Make(pan: 1f), 8192);
        Assert.True(Rms(l) < 1e-6);
        Assert.True(Rms(r) > 0.05);

        (l, r) = Render(Make(pan: 0f), 8192);
        for (var i = 0; i < l.Length; i++)
            Assert.Equal(l[i], r[i], 1e-6f);

        // Equal power: the centre is 3 dB down in each channel, not 6.
        var (side, _) = Render(Make(pan: -1f), 8192);
        Assert.Equal(Math.Sqrt(0.5), Rms(l) / Rms(side), 0.01);
    }

    [Theory]
    [InlineData("pan")]
    [InlineData("cutoff")]
    [InlineData("resonance")]
    [InlineData("feedback")]
    [InlineData("source")]
    [InlineData("depth")]
    public void A_Jump_In_A_Setting_Begins_As_No_Change_At_All(string setting)
    {
        const int before = 4800;
        const int after = 9600;
        var changed = Make(seed: 5, pan: -0.5f, delaySeconds: 0.003f, fm: 0.3f, am: 0.3f);
        var untouched = Make(seed: 5, pan: -0.5f, delaySeconds: 0.003f, fm: 0.3f, am: 0.3f);
        Render(changed, before);
        Render(untouched, before);

        switch (setting)
        {
            case "source":
                for (var v = 0; v < VoiceBank.VoiceCount; v++)
                    changed.SetSource(v, (v + 4) % VoiceBank.VoiceCount);

                break;
            case "depth":
                changed.SetModulation(0.9f, 0.9f);
                break;
            case "pan":
                for (var v = 0; v < VoiceBank.VoiceCount; v++)
                    changed.SetVoice(v, Pitches[v], 0.003f, 4000f, 0.9f);

                break;
            case "cutoff":
                for (var v = 0; v < VoiceBank.VoiceCount; v++)
                    changed.SetVoice(v, Pitches[v], 0.003f, 150f, -0.5f);

                break;
            case "resonance":
                changed.SetTone(0.5f, 0.95f, 0f);
                break;
            default:
                changed.SetTone(0.5f, 0.1f, 0.95f);
                break;
        }

        var (a, _) = Render(changed, after);
        var (b, _) = Render(untouched, after);

        // A click is a difference that is there at once. A glide starts from nothing: after four
        // samples it has moved less than half a percent of the way.
        for (var i = 0; i < 4; i++)
            Assert.True(MathF.Abs(a[i] - b[i]) < 0.003f, $"{setting}: sample {i} differs by {MathF.Abs(a[i] - b[i])}");

        var largest = 0f;
        for (var i = 0; i < after; i++)
            largest = MathF.Max(largest, MathF.Abs(a[i] - b[i]));

        Assert.True(largest > 0.02f, $"{setting}: the change should be heard in the end (largest difference {largest})");
    }
}
