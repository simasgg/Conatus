using Conatus.Dsp.Envelopes;

namespace Conatus.Tests;

/// <summary>
/// The envelope's promises: each of its three times is what it says within five percent, at
/// every sample rate; the sustain level is held exactly; a release ends at an exact zero; and
/// whatever the gate does and whenever it does it, the level never jumps.
/// </summary>
public class AdsrTests
{
    private const int SampleRate = 48000;

    private static Adsr Make(float attack, float decay, float sustain, float release, int sampleRate = SampleRate)
    {
        var envelope = new Adsr();
        envelope.Prepare(sampleRate);
        envelope.SetTimes(attack, decay, sustain, release);
        envelope.Reset();

        return envelope;
    }

    private static float[] Run(Adsr envelope, double seconds, int sampleRate = SampleRate)
    {
        var x = new float[(int)Math.Round(seconds * sampleRate)];
        for (var i = 0; i < x.Length; i++)
            x[i] = envelope.Next();

        return x;
    }

    private static void AssertWithinFivePercent(double expectedSamples, int samples, string what)
    {
        // One sample of slack: at a rate of 44.1 kHz a millisecond is not a whole number of them.
        var slack = Math.Max(1.0, 0.05 * expectedSamples);
        Assert.True(Math.Abs(samples - expectedSamples) <= slack, $"{what}: {samples} samples, expected {expectedSamples:0.#}");
    }

    [Theory]
    [InlineData(0.001f, 48000)]
    [InlineData(0.005f, 44100)]
    [InlineData(0.005f, 48000)]
    [InlineData(0.1f, 96000)]
    [InlineData(2f, 48000)]
    [InlineData(10f, 44100)]
    public void The_Attack_Reaches_Full_Level_When_Its_Time_Is_Up(float attack, int sampleRate)
    {
        var envelope = Make(attack, 1f, 0.5f, 1f, sampleRate);
        envelope.SetGate(true);
        var x = Run(envelope, attack * 1.5 + 0.01, sampleRate);

        var full = Array.FindIndex(x, level => level >= 1f);
        Assert.True(full >= 0, "the attack never reached full level");
        AssertWithinFivePercent(attack * sampleRate, full + 1, $"attack {attack} s at {sampleRate} Hz");

        // A straight line: halfway there at half the time, and never falling on the way.
        Assert.Equal(0.5f, x[(full + 1) / 2 - 1], 0.02f);
        for (var i = 1; i <= full; i++)
            Assert.True(x[i] > x[i - 1]);
    }

    [Theory]
    [InlineData(0.01f, 0f, 48000)]
    [InlineData(0.3f, 0.8f, 48000)]
    [InlineData(0.3f, 0.5f, 44100)]
    [InlineData(0.3f, 0.5f, 96000)]
    [InlineData(3f, 0.2f, 48000)]
    public void The_Decay_Covers_Sixty_Decibels_Of_The_Way_To_The_Sustain_Level_In_Its_Time(float decay, float sustain, int sampleRate)
    {
        const float attack = 0.002f;
        var envelope = Make(attack, decay, sustain, 1f, sampleRate);
        envelope.SetGate(true);
        var x = Run(envelope, attack + decay * 1.3 + 0.3, sampleRate);

        var peak = Array.FindIndex(x, level => level >= 1f);
        var remaining = Adsr.TimedFall * (1.0 - sustain);
        var arrived = Array.FindIndex(x, peak, level => level - sustain <= remaining);
        Assert.True(arrived > peak, "the decay never arrived");
        AssertWithinFivePercent(decay * sampleRate, arrived - peak, $"decay {decay} s to {sustain} at {sampleRate} Hz");

        // Halfway through its time the fall has covered half the decibels: a thirtieth is left.
        var halfway = x[peak + (arrived - peak) / 2] - sustain;
        Assert.Equal(Math.Sqrt(Adsr.TimedFall) * (1.0 - sustain), halfway, 0.1 * Math.Sqrt(Adsr.TimedFall) * (1.0 - sustain) + 1e-6);

        // And then the level is the sustain level itself, not something near it.
        Assert.Equal(sustain, x[^1]);
        Assert.Equal(sustain, envelope.Level);
    }

    [Theory]
    [InlineData(0.001f, 48000)]
    [InlineData(0.05f, 44100)]
    [InlineData(1.5f, 48000)]
    [InlineData(1.5f, 96000)]
    [InlineData(10f, 48000)]
    public void The_Release_Falls_Sixty_Decibels_In_Its_Time_And_Ends_At_Zero(float release, int sampleRate)
    {
        const float sustain = 0.8f;
        var envelope = Make(0.001f, 0.01f, sustain, release, sampleRate);
        envelope.SetGate(true);
        Run(envelope, 0.2, sampleRate);
        Assert.Equal(sustain, envelope.Level);

        envelope.SetGate(false);
        var x = Run(envelope, release * 2.5 + 0.05, sampleRate);

        var fallen = Array.FindIndex(x, level => level <= Adsr.TimedFall * sustain);
        Assert.True(fallen >= 0, "the release never fell sixty decibels");
        AssertWithinFivePercent(release * sampleRate, fallen + 1, $"release {release} s at {sampleRate} Hz");

        Assert.Equal(0f, x[^1]);
        Assert.True(envelope.IsIdle);
        for (var i = 1; i < x.Length; i++)
            Assert.True(x[i] <= x[i - 1]);
    }

    [Fact]
    public void It_Is_Silent_Until_The_Gate_Opens_And_Holds_The_Sustain_Level_While_It_Is_Open()
    {
        var envelope = Make(0.005f, 0.05f, 0.6f, 0.1f);
        Assert.True(envelope.IsIdle);
        Assert.All(Run(envelope, 0.1), level => Assert.Equal(0f, level));

        envelope.SetGate(true);
        Assert.False(envelope.IsIdle);
        Run(envelope, 0.5);
        Assert.All(Run(envelope, 5), level => Assert.Equal(0.6f, level));
        Assert.True(envelope.Gate);
    }

    [Fact]
    public void Whatever_The_Gate_Does_The_Level_Never_Jumps()
    {
        // The largest move a stage makes in one sample at these times: the attack's step, and the
        // first sample of a decay or a release from full level.
        const float attack = 0.01f, decay = 0.05f, release = 0.1f;
        var largest = Math.Max(1.0 / (attack * SampleRate), 1.0 - Math.Exp(Math.Log(Adsr.TimedFall) / (decay * SampleRate)));
        var envelope = Make(attack, decay, 0.4f, release);

        var state = 12345u;
        var last = 0f;
        var gate = false;
        var opened = 0;
        for (var i = 0; i < SampleRate * 20; i++)
        {
            state = state * 1664525u + 1013904223u;
            if (state >> 22 == 0)
            {
                // About once in a thousand samples: every stage is cut into at every point of its course.
                if ((state & 0x300) == 0)
                {
                    envelope.Trigger();
                    gate = true;
                }
                else
                {
                    gate = !gate;
                    envelope.SetGate(gate);
                }

                opened++;
            }

            var level = envelope.Next();
            Assert.True(level is >= 0f and <= 1f, $"sample {i}: {level}");
            Assert.True(Math.Abs(level - last) <= largest * 1.001, $"sample {i}: {last} -> {level}");
            last = level;
        }

        Assert.True(opened > 500);
    }

    [Fact]
    public void A_Gate_That_Reopens_Starts_The_Attack_From_Where_The_Release_Got_To()
    {
        const float attack = 0.1f;
        var envelope = Make(attack, 0.01f, 1f, 0.5f);
        envelope.SetGate(true);
        Run(envelope, 0.3);
        envelope.SetGate(false);
        Run(envelope, 0.05);
        var reached = envelope.Level;
        Assert.InRange(reached, 0.3f, 0.7f);

        envelope.SetGate(true);
        var x = Run(envelope, attack);
        Assert.True(x[0] > reached && x[0] - reached < 0.001f);

        // The rest of the way takes the rest of the time.
        var full = Array.FindIndex(x, level => level >= 1f);
        AssertWithinFivePercent((1.0 - reached) * attack * SampleRate, full + 1, "the attack from a release");
    }

    [Fact]
    public void A_Gate_That_Closes_During_The_Attack_Releases_From_Where_The_Attack_Got_To()
    {
        var envelope = Make(0.1f, 0.01f, 1f, 0.2f);
        envelope.SetGate(true);
        Run(envelope, 0.04);
        var reached = envelope.Level;
        Assert.InRange(reached, 0.35f, 0.45f);

        envelope.SetGate(false);
        var x = Run(envelope, 1);
        Assert.True(x[0] < reached && reached - x[0] < 0.001f);
        Assert.Equal(0f, x[^1]);
    }

    [Fact]
    public void A_New_Note_Starts_The_Attack_Again_While_The_Gate_Is_Still_Open()
    {
        var envelope = Make(0.01f, 0.02f, 0.5f, 0.2f);
        envelope.SetGate(true);
        Run(envelope, 0.2);
        Assert.Equal(0.5f, envelope.Level);

        envelope.Trigger();
        var x = Run(envelope, 0.2);
        Assert.True(x[0] > 0.5f && x[0] < 0.51f);
        Assert.Equal(1f, x.Max());
        Assert.Equal(0.5f, x[^1]);
    }

    [Fact]
    public void A_Moved_Sustain_Level_Is_Followed_Without_A_Step()
    {
        var envelope = Make(0.001f, 0.01f, 0.8f, 5f);
        envelope.SetGate(true);
        Run(envelope, 0.2);

        // The times do not matter here: a held note follows the level in about 20 ms.
        envelope.SetTimes(0.001f, 10f, 0.3f, 5f);
        var x = Run(envelope, 0.5);
        Assert.True(0.8f - x[0] < 0.002f);
        Assert.Equal(0.3f, x[^1]);
        Assert.True(x[SampleRate / 10] < 0.31f);
        for (var i = 1; i < x.Length; i++)
            Assert.True(x[i] <= x[i - 1] && x[i - 1] - x[i] < 0.002f);
    }

    [Fact]
    public void Reset_Closes_It_At_Once()
    {
        var envelope = Make(0.001f, 0.01f, 0.8f, 5f);
        envelope.SetGate(true);
        Run(envelope, 0.2);

        envelope.Reset();
        Assert.True(envelope.IsIdle);
        Assert.False(envelope.Gate);
        Assert.Equal(0f, envelope.Next());
    }

    [Fact]
    public void Process_Shapes_Exactly_The_Range_It_Is_Given()
    {
        var envelope = Make(0.001f, 0.01f, 0.5f, 0.01f);
        var l = new float[200];
        var r = new float[200];
        Array.Fill(l, 1f);
        Array.Fill(r, -1f);

        // Closed: the range is silence, and what lies outside it is left alone.
        envelope.Process(l, r, 50, 100);
        for (var i = 0; i < l.Length; i++)
        {
            var inside = i is >= 50 and < 150;
            Assert.Equal(inside ? 0f : 1f, l[i]);
            Assert.Equal(inside ? 0f : -1f, r[i]);
        }

        envelope.SetGate(true);
        var a = new float[SampleRate / 5];
        var b = new float[a.Length];
        Array.Fill(a, 1f);
        Array.Fill(b, -1f);
        envelope.Process(a, b, 0, a.Length);
        Assert.Equal(1f, a.Max());
        Assert.Equal(0.5f, a[^1]);
        Assert.Equal(-0.5f, b[^1]);
        for (var i = 0; i < a.Length; i++)
            Assert.Equal(a[i], -b[i]);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(-1f)]
    [InlineData(0f)]
    public void Nothing_It_Can_Be_Set_To_Breaks_It(float value)
    {
        var envelope = Make(value, value, value, value);
        envelope.SetGate(true);
        Assert.All(Run(envelope, 0.5), level => Assert.True(level is >= 0f and <= 1f));
        envelope.SetGate(false);
        Assert.All(Run(envelope, 0.5), level => Assert.True(level is >= 0f and <= 1f));
    }
}
