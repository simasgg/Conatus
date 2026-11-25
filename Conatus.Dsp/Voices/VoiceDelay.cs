using System.Runtime.CompilerServices;
using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Voices;

/// <summary>
/// One voice's delay line. A short time rings like a comb, a long one echoes, and the feedback
/// amount decides for how long.
///
/// <para>
/// The length glides to its target (about 20 ms) instead of jumping, so moving the time bends the
/// pitch of what is in the line the way a tape does when its speed changes. That bend is part of
/// the sound and is kept; only the click a jump would make is removed. The line is read between
/// samples with a four-point (third-order Lagrange) interpolator: unlike a two-point read it
/// stays nearly flat to a quarter of the sample rate at every fraction, so a comb does not turn
/// dull and bright again as its length slides, and unlike most sharper interpolators it never
/// amplifies any frequency, so it cannot make the loop grow.
/// </para>
///
/// <para>
/// What comes back round passes through a soft clip: below the knee the loop is exactly linear,
/// so an echo decays by the feedback amount each time; above it the loop is held under the
/// ceiling, so a resonance that builds up saturates and cannot run away. What the line holds is
/// therefore never more than the loudest input plus that ceiling. Sized in
/// <see cref="Prepare"/>; <see cref="Process"/> does not allocate.
/// </para>
/// </summary>
internal sealed class VoiceDelay
{
    public const float MinSeconds = 0.0001f;
    public const float MaxSeconds = 1f;
    public const float MaxFeedback = 0.99f;

    /// <summary>The loop passes this level untouched and never carries more than <see cref="LoopCeiling"/>.</summary>
    public const float LoopKnee = 1f;
    public const float LoopCeiling = 2f;

    private const float GlideSeconds = 0.02f;

    // The four-point read sits between its two middle samples, and the newest sample in the line
    // is one sample old: a shorter delay would reach for a sample that is not written yet.
    private const double MinSamples = 2.0;

    // A glide is finished when it is this close, in samples: far below anything audible, and well
    // above where a double stops being able to step closer.
    private const double SettledSamples = 1e-6;

    private readonly Smoother feedback = new();

    private float[] buffer = [];
    private int mask;
    private int write;
    private double sampleRate = 48000.0;
    private double length = MinSamples;
    private double lengthTarget = MinSamples;
    private double glideCoeff = 1.0;
    private float seconds = MinSeconds;

    public void Prepare(double sampleRate)
    {
        this.sampleRate = sampleRate <= 0 ? 48000.0 : sampleRate;

        // A power of two, so an index wraps with a mask; four samples to spare for the interpolator.
        var needed = (int)Math.Ceiling(MaxSeconds * this.sampleRate) + 4;
        var size = 1;
        while (size < needed)
            size <<= 1;

        if (buffer.Length != size)
            buffer = new float[size];

        mask = size - 1;
        glideCoeff = DspHelper.SmoothingCoeff(this.sampleRate, GlideSeconds);
        feedback.SetTime(this.sampleRate, GlideSeconds);
        lengthTarget = ToSamples(seconds);
        Reset();
    }

    /// <summary>Empties the line and puts the length and the feedback on their targets.</summary>
    public void Reset()
    {
        Array.Clear(buffer);
        write = 0;
        length = lengthTarget;
        feedback.Snap();
    }

    public void SetTime(float seconds)
    {
        this.seconds = seconds;
        lengthTarget = ToSamples(seconds);
    }

    public void SetFeedback(float amount) => feedback.Target = DspHelper.Clamp(amount, 0f, MaxFeedback);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float input)
    {
        if (length != lengthTarget)
        {
            length += (lengthTarget - length) * glideCoeff;
            if (Math.Abs(lengthTarget - length) < SettledSamples)
                length = lengthTarget;
        }

        // The slot about to be written holds the oldest sample; the one written a moment ago is
        // one sample old. So the sample `whole` samples old sits `whole` slots back.
        var whole = (int)length;
        var fraction = (float)(length - whole);
        var at = write - whole;
        var delayed = Interpolate(buffer[(at + 1) & mask], buffer[at & mask], buffer[(at - 1) & mask], buffer[(at - 2) & mask], fraction);

        var returned = DspHelper.SoftClip(delayed * feedback.Next(), LoopKnee, LoopCeiling);
        buffer[write] = DspHelper.Undenormalize(input + returned);
        write = (write + 1) & mask;

        return delayed;
    }

    /// <summary>
    /// The third-order Lagrange read through four consecutive samples, newest first.
    /// <paramref name="fraction"/> 0 returns <paramref name="x1"/> and 1 returns <paramref name="x2"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Interpolate(float x0, float x1, float x2, float x3, float fraction)
    {
        var f = fraction;
        var a = f + 1f;
        var b = f - 1f;
        var c = f - 2f;

        return -f * b * c * (1f / 6f) * x0 + a * b * c * 0.5f * x1 - a * f * c * 0.5f * x2 + a * f * b * (1f / 6f) * x3;
    }

    private double ToSamples(float seconds)
    {
        var samples = (double)DspHelper.Clamp(seconds, MinSeconds, MaxSeconds) * sampleRate;

        return samples >= MinSamples ? samples : MinSamples;
    }
}
