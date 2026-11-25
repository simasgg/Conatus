using System.Runtime.CompilerServices;
using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Voices;

/// <summary>
/// One voice's lowpass: a 12 dB/octave state-variable filter in the trapezoidal (zero-delay
/// feedback) form, which stays stable at any cutoff up to near half the sample rate, at full
/// resonance, and while its cutoff is being moved.
///
/// <para>
/// Resonance 0-1 sets the damping from 2 down to 0.02 on an exponential curve, so equal steps of
/// the control add equal decibels at the cutoff: -6 dB at 0, the flattest response near 0.08, a
/// +34 dB peak at 1. The damping never reaches zero, so the filter rings but does not sing by
/// itself.
/// </para>
///
/// <para>
/// What glides (about 20 ms) is not the cutoff but the integrator gain it stands for, and the
/// damping. The <c>tan</c> and the <c>exp</c> behind them are then paid once per change of a
/// target, at control rate, and the per-sample work while something moves is one division. Once
/// both have settled the coefficients are left alone.
/// </para>
/// </summary>
internal sealed class VoiceFilter
{
    public const float MinCutoffHz = 5f;
    public const float MaxCutoffFraction = 0.45f;
    public const float MaxDamping = 2f;
    public const float MinDamping = 0.02f;

    private const float GlideSeconds = 0.02f;

    private readonly Smoother gain = new();
    private readonly Smoother damping = new();

    private double sampleRate = 48000.0;
    private float cutoffHz = float.NaN;
    private float resonance = float.NaN;
    private float g = float.NaN;
    private float k = float.NaN;
    private float a1, a2, a3;
    private float ic1eq, ic2eq;

    public VoiceFilter()
    {
        SetCutoff(1000f);
        SetResonance(0f);
        Reset();
    }

    public void Prepare(double sampleRate)
    {
        this.sampleRate = sampleRate <= 0 ? 48000.0 : sampleRate;
        gain.SetTime(this.sampleRate, GlideSeconds);
        damping.SetTime(this.sampleRate, GlideSeconds);

        // The same cutoff is a different integrator gain at a different rate.
        var hz = cutoffHz;
        cutoffHz = float.NaN;
        SetCutoff(hz);
    }

    /// <summary>Empties the filter and puts the cutoff and the resonance on their targets.</summary>
    public void Reset()
    {
        gain.Snap();
        damping.Snap();
        ic1eq = 0f;
        ic2eq = 0f;
    }

    public void SetCutoff(float hz)
    {
        if (hz == cutoffHz)
            return;

        cutoffHz = hz;
        var sr = (float)sampleRate;
        var fc = hz >= MinCutoffHz ? MathF.Min(hz, MaxCutoffFraction * sr) : MinCutoffHz;
        gain.Target = MathF.Tan(MathF.PI * fc / sr);
    }

    public void SetResonance(float amount)
    {
        if (amount == resonance)
            return;

        resonance = amount;
        damping.Target = DampingFor(amount);
    }

    /// <summary>The damping (1/Q) a resonance amount stands for.</summary>
    internal static float DampingFor(float resonance) => MaxDamping * MathF.Pow(MinDamping / MaxDamping, DspHelper.Clamp01(resonance));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float input)
    {
        var gNow = gain.Next();
        var kNow = damping.Next();
        if (gNow != g || kNow != k)
        {
            g = gNow;
            k = kNow;
            a1 = 1f / (1f + g * (g + k));
            a2 = g * a1;
            a3 = g * a2;
        }

        var v3 = input - ic2eq;
        var v1 = a1 * ic1eq + a2 * v3;
        var v2 = ic2eq + a2 * ic1eq + a3 * v3;
        ic1eq = DspHelper.Undenormalize(2f * v1 - ic1eq);
        ic2eq = DspHelper.Undenormalize(2f * v2 - ic2eq);

        return v2;
    }
}
