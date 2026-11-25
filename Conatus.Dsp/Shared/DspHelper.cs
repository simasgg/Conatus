using System.Runtime.CompilerServices;

namespace Conatus.Dsp.Shared;

/// <summary>
/// The small arithmetic every block shares: clamps, the denormal flush, one-pole coefficients and
/// the soft clip that bounds a voice and its delay loop. All of it is allocation-free and safe on
/// the audio thread.
/// </summary>
internal static class DspHelper
{
    public const float TwoPi = 2f * MathF.PI;

    /// <summary>
    /// Flushes denormal / vanishingly small values to zero. Feedback and smoothing paths decay
    /// through the denormal range when their input goes silent, and denormal arithmetic can cost
    /// 10-100x the CPU. Anything below ~1e-18 is far under -300 dB, so flushing it is inaudible.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Undenormalize(float value) => value is < 1e-18f and > -1e-18f ? 0f : value;

    /// <summary>Holds a value inside a range. Something that is not a number comes out as the lower bound, so no setter built on this can let one through.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Clamp(float value, float min, float max) => value > min ? value < max ? value : max : min;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Clamp01(float value) => value > 0f ? value < 1f ? value : 1f : 0f;

    /// <summary>One-pole coefficient that reaches ~63 % of a step in <paramref name="seconds"/>; 1 (instant) for a non-positive time.</summary>
    public static float SmoothingCoeff(double sampleRate, float seconds) => seconds <= 0f ? 1f : 1f - MathF.Exp(-1f / (seconds * (float)sampleRate));

    /// <summary>
    /// Passes anything up to <paramref name="knee"/> untouched and bends what is louder toward
    /// <paramref name="ceiling"/>, which it never reaches. The slope is 1 at the knee, so the curve
    /// has no corner, and a signal that stays under the knee is not coloured at all.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SoftClip(float value, float knee, float ceiling)
    {
        var magnitude = MathF.Abs(value);
        if (magnitude <= knee)
            return value;

        var room = ceiling - knee;
        var shaped = knee + room * MathF.Tanh((magnitude - knee) / room);

        return value < 0f ? -shaped : shaped;
    }
}
