using Conatus.Dsp.Shared;
using Conatus.Dsp.Voices;

namespace Conatus.Tests;

/// <summary>
/// The voice delay's promises: a sound comes back after exactly the time that was set, also
/// between samples; a repeat is quieter by the feedback amount; the loop cannot grow past its
/// ceiling; the read between samples never amplifies; and a change of time bends the sound
/// instead of clicking.
/// </summary>
public class VoiceDelayTests
{
    private const int SampleRate = 48000;

    private static VoiceDelay Make(double samples, float feedback = 0f)
    {
        var delay = new VoiceDelay();
        delay.Prepare(SampleRate);
        delay.SetTime((float)(samples / SampleRate));
        delay.SetFeedback(feedback);
        delay.Reset();

        return delay;
    }

    private static float[] ImpulseResponse(VoiceDelay delay, int n)
    {
        var y = new float[n];
        for (var i = 0; i < n; i++)
            y[i] = delay.Process(i == 0 ? 1f : 0f);

        return y;
    }

    [Fact]
    public void A_Sound_Comes_Back_After_The_Set_Time()
    {
        var y = ImpulseResponse(Make(480), 1000);

        Assert.Equal(1f, y[480], 1e-3f);
        for (var i = 0; i < y.Length; i++)
        {
            if (Math.Abs(i - 480) > 2)
                Assert.Equal(0f, y[i]);
        }
    }

    [Fact]
    public void A_Time_Between_Samples_Is_Read_Between_Them()
    {
        var y = ImpulseResponse(Make(100.5), 200);

        // Half-way between two samples the four-point read weighs its neighbours -1/16, 9/16, 9/16, -1/16.
        Assert.Equal(-0.0625f, y[99], 1e-4f);
        Assert.Equal(0.5625f, y[100], 1e-4f);
        Assert.Equal(0.5625f, y[101], 1e-4f);
        Assert.Equal(-0.0625f, y[102], 1e-4f);
        Assert.Equal(1f, y.Sum(), 1e-4f);
    }

    [Fact]
    public void The_Range_Runs_From_A_Tenth_Of_A_Millisecond_To_A_Second()
    {
        var shortest = new VoiceDelay();
        shortest.Prepare(SampleRate);
        shortest.SetTime(0f);
        shortest.Reset();
        var y = ImpulseResponse(shortest, 64);
        var centre = 0.0;
        for (var i = 0; i < y.Length; i++)
            centre += i * y[i];

        Assert.Equal(4.8, centre, 1e-3);

        var longest = new VoiceDelay();
        longest.Prepare(SampleRate);
        longest.SetTime(60f);
        longest.Reset();
        y = ImpulseResponse(longest, SampleRate + 8);

        Assert.Equal(1f, y[SampleRate], 1e-3f);
    }

    [Fact]
    public void Each_Repeat_Is_Quieter_By_The_Feedback_Amount()
    {
        var y = ImpulseResponse(Make(480, 0.5f), 2000);

        Assert.Equal(1f, y[480], 1e-3f);
        Assert.Equal(0.5f, y[960], 1e-3f);
        Assert.Equal(0.25f, y[1440], 1e-3f);
        Assert.Equal(0.125f, y[1920], 1e-3f);
    }

    [Fact]
    public void Feedback_Is_Held_Below_One()
    {
        var delay = Make(48, 5f);
        var y = ImpulseResponse(delay, 48 * 400);

        // At the most 0.99 a repeat: after 300 trips the impulse is down to 5 %, never growing.
        Assert.InRange(y[48 * 300], 0.03f, 0.06f);
    }

    [Fact]
    public void The_Loop_Saturates_Instead_Of_Running_Away()
    {
        // A loud square whose period is the delay time, so every trip round the loop adds in phase.
        const int period = 96;
        var delay = Make(period, VoiceDelay.MaxFeedback);
        var peak = 0f;
        for (var i = 0; i < SampleRate * 4; i++)
        {
            var y = delay.Process(i % period < period / 2 ? 2f : -2f);
            Assert.True(float.IsFinite(y));
            peak = MathF.Max(peak, MathF.Abs(y));
        }

        // Unclipped, this loop would reach 200. It holds the input plus what the loop may carry.
        Assert.InRange(peak, 3f, 2f + VoiceDelay.LoopCeiling);
    }

    [Fact]
    public void The_Read_Between_Samples_Never_Amplifies()
    {
        for (var step = 0; step <= 100; step++)
        {
            var fraction = step / 100f;
            var h0 = VoiceDelay.Interpolate(1f, 0f, 0f, 0f, fraction);
            var h1 = VoiceDelay.Interpolate(0f, 1f, 0f, 0f, fraction);
            var h2 = VoiceDelay.Interpolate(0f, 0f, 1f, 0f, fraction);
            var h3 = VoiceDelay.Interpolate(0f, 0f, 0f, 1f, fraction);
            Assert.Equal(1f, h0 + h1 + h2 + h3, 5);

            for (var k = 1; k <= 256; k++)
            {
                var w = Math.PI * k / 256;
                var re = h0 + h1 * Math.Cos(w) + h2 * Math.Cos(2 * w) + h3 * Math.Cos(3 * w);
                var im = h1 * Math.Sin(w) + h2 * Math.Sin(2 * w) + h3 * Math.Sin(3 * w);
                var gain = Math.Sqrt(re * re + im * im);
                Assert.True(gain <= 1.00001, $"fraction {fraction}: gain {gain:F6} at {k}/256 of half the sample rate");
            }
        }
    }

    [Fact]
    public void A_Change_Of_Time_Bends_The_Sound_Instead_Of_Clicking()
    {
        const float hz = 100f;
        var delay = Make(240);
        var position = 0;
        var previous = 0f;
        for (; position < 4800; position++)
            previous = delay.Process(MathF.Sin(DspHelper.TwoPi * hz * position / SampleRate));

        // Longer, then shorter again: the read head falls back, then catches up.
        foreach (var samples in new[] { 960, 240 })
        {
            delay.SetTime((float)samples / SampleRate);
            var largestStep = 0f;
            for (var end = position + SampleRate; position < end; position++)
            {
                var y = delay.Process(MathF.Sin(DspHelper.TwoPi * hz * position / SampleRate));
                largestStep = MathF.Max(largestStep, MathF.Abs(y - previous));
                previous = y;
            }

            // The sine moves 0.013 a sample, and a read head catching up at 0.75 samples a sample
            // makes that 0.023 at the most. A jump to the new time would be a step of up to 2.
            Assert.True(largestStep < 0.03f, $"to {samples} samples: largest step {largestStep}");
            Assert.Equal(MathF.Sin(DspHelper.TwoPi * hz * (position - 1 - samples) / SampleRate), previous, 1e-3f);
        }
    }

    [Fact]
    public void A_Settled_Time_Stays_Exactly_Where_It_Is()
    {
        var delay = Make(240);
        delay.SetTime(700f / SampleRate);
        for (var i = 0; i < SampleRate; i++)
            delay.Process(0f);

        var y = ImpulseResponse(delay, 800);

        Assert.Equal(1f, y[700], 1e-3f);
    }
}
