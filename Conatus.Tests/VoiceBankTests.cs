using Conatus.Dsp.Voices;
using Xunit.Abstractions;

namespace Conatus.Tests;

/// <summary>
/// The eight voices as one block: the sum cannot run away and carries no DC whatever is set, a
/// seed decides the render and nothing else does, a voice sits where its pan puts it, and a jump
/// in a setting begins as no change at all.
/// </summary>
public class VoiceBankTests(ITestOutputHelper output)
{
    private const int SampleRate = 48000;

    private static readonly float[] Pitches = [73.4f, 110f, 146.8f, 174.6f, 261.6f, 329.6f, 440f, 587.3f];

    private static VoiceBank Make(ulong seed = 1, float pan = 0f, float delaySeconds = 0.0001f, float cutoffHz = 4000f, float pulseWidth = 0.5f, float resonance = 0.1f, float feedback = 0f)
    {
        var bank = new VoiceBank();
        bank.Prepare(SampleRate);
        bank.SetTone(pulseWidth, resonance, feedback);
        for (var v = 0; v < VoiceBank.VoiceCount; v++)
            bank.SetVoice(v, Pitches[v], delaySeconds, cutoffHz, pan);

        bank.Reset(seed);

        return bank;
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
            for (var v = 0; v < VoiceBank.VoiceCount; v++)
                bank.SetVoice(v, absurd, absurd, absurd, absurd);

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
        var bank = Make(seed: 9, delaySeconds: 0.05f, resonance: 0.8f, feedback: 0.9f);
        var (first, _) = Render(bank, SampleRate);
        bank.Reset(9);
        var (second, _) = Render(bank, SampleRate);

        Assert.Equal(first, second);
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
    public void A_Jump_In_A_Setting_Begins_As_No_Change_At_All(string setting)
    {
        const int before = 4800;
        const int after = 9600;
        var changed = Make(seed: 5, pan: -0.5f, delaySeconds: 0.003f);
        var untouched = Make(seed: 5, pan: -0.5f, delaySeconds: 0.003f);
        Render(changed, before);
        Render(untouched, before);

        switch (setting)
        {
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
