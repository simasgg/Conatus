using System.Runtime.CompilerServices;
using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Reverb;

/// <summary>
/// A slow walk between 0 and 1 that never repeats: every so often a new place is drawn and the
/// walk eases over to it, starting and arriving without a jolt. The reverb moves the length of a
/// tank all-pass with it, so what is bent is pitch, and an eased walk bends it smoothly where a
/// walk of straight lines would step from one detune to the next. The places come from a seeded
/// generator, so the same seed walks the same way.
/// </summary>
internal sealed class RandomWalk
{
    private readonly Xoshiro128 random = new(1);

    private double phase;
    private double increment;
    private float from;
    private float to;

    /// <param name="seconds">How long the walk takes from one place to the next.</param>
    public void SetPeriod(double sampleRate, double seconds) => increment = 1.0 / Math.Max(1.0, seconds * sampleRate);

    public void Reset(ulong seed)
    {
        random.Reseed(seed);
        from = random.NextFloat();
        to = random.NextFloat();
        phase = 0.0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Next()
    {
        phase += increment;
        if (phase >= 1.0)
        {
            phase -= 1.0;
            from = to;
            to = random.NextFloat();
        }

        var along = (float)phase;

        return from + (to - from) * (along * along * (3f - 2f * along));
    }
}
