using System.Runtime.CompilerServices;
using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Voices;

/// <summary>
/// One voice's sound source: a pulse wave from a phase accumulator, with a frequency-modulation
/// input and an amplitude-modulation input.
///
/// <para>
/// A pulse is nothing but its edges, so making it band-limited means making every edge
/// band-limited. Each edge is located exactly inside the sample step it falls in and replaced by
/// a step smoothed with a cubic B-spline - a four-point PolyBLEP: a small correction on the two
/// samples before the edge and the two after. Because the edge time is solved from this step's
/// own increment and width, the correction lands where the edge is however fast the frequency is
/// being modulated; modulation therefore adds no aliasing of its own. The price is one sample of
/// latency: a sample can only be finished once the step after it is known. The smoothing kernel
/// is never negative, so the output never overshoots the two levels of the pulse, and it rounds
/// the top octave slightly (about -2.5 dB at 10 kHz at a 48 kHz rate).
/// </para>
///
/// <para>
/// The pulse's mean is taken out at the source: the levels are <c>2(1 - width)</c> and
/// <c>-2 width</c>, one edge apart by exactly 2, so a narrow pulse does not push a constant offset
/// into the delay loop behind it. The frequency is <c>base * (1 + fm)</c>, a ratio, so a given
/// modulation depth bends a high voice as far, in pitch, as a low one; it is held between zero
/// and half the sample rate. The amplitude is <c>1 + am</c>. Frequency and width glide (about
/// 20 ms). <see cref="Process"/> runs on the audio thread and does not allocate.
/// </para>
/// </summary>
internal sealed class PulseOscillator
{
    public const float MinWidth = 0.05f;
    public const float MaxWidth = 0.95f;

    /// <summary>Samples between a moment in the wave and the output that carries it.</summary>
    public const int LatencySamples = 1;

    private const float GlideSeconds = 0.02f;
    private const float StepHeight = 2f;

    // The wave never runs faster than half the sample rate; the limit in hertz only keeps the
    // glide's own arithmetic finite when it is handed something absurd.
    private const double MaxIncrement = 0.5;
    private const float MaxFrequencyHz = 100000f;

    private readonly Smoother frequency = new();
    private readonly Smoother width = new();

    private double sampleRate = 48000.0;
    private double phase;

    // The width at the current sample instant; the smoother already holds the next one.
    private double edgeWidth = 0.5;

    // The uncorrected level of the previous sample, and the corrections still owed to it and to
    // the three samples after it.
    private float held;
    private float c0, c1, c2, c3;

    public PulseOscillator()
    {
        frequency.Snap(220f);
        width.Snap(0.5f);
    }

    public void Prepare(double sampleRate)
    {
        this.sampleRate = sampleRate <= 0 ? 48000.0 : sampleRate;
        frequency.SetTime(this.sampleRate, GlideSeconds);
        width.SetTime(this.sampleRate, GlideSeconds);
    }

    /// <param name="startPhase">Where in its cycle the wave starts, 0-1.</param>
    public void Reset(double startPhase)
    {
        phase = startPhase - Math.Floor(startPhase);
        frequency.Snap();
        width.Snap();
        edgeWidth = width.Current;
        held = Level(phase, edgeWidth);
        c0 = 0f;
        c1 = 0f;
        c2 = 0f;
        c3 = 0f;
    }

    public void SetFrequency(float hz) => frequency.Target = DspHelper.Clamp(hz, 0f, MaxFrequencyHz);

    /// <summary>Puts the frequency on its target without the glide. The wave itself carries on unbroken: only its speed changes.</summary>
    public void SnapFrequency() => frequency.Snap();

    public void SetWidth(float value) => width.Target = DspHelper.Clamp(value, MinWidth, MaxWidth);

    /// <param name="fm">Added to 1 to scale the frequency: 0 leaves it alone, +1 doubles it, -1 stops it.</param>
    /// <param name="am">Added to 1 to scale the amplitude.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float fm, float am)
    {
        var dt = frequency.Next() / sampleRate * (1.0 + fm);
        if (!(dt > 0.0))
            dt = 0.0;
        else if (dt > MaxIncrement)
            dt = MaxIncrement;

        var p = phase;
        var w0 = edgeWidth;
        var w1 = (double)width.Next();
        var end = p + dt;
        var level = Level(p, w0);

        // Where the phase stands against the falling edge, now and one sample on. The width may be
        // moving too, so the two are compared as a pair: whichever overtakes the other makes an edge.
        var d0 = p - w0;
        var d1 = end - w1;
        if (d0 < 0.0)
        {
            if (d1 >= 0.0)
                AddEdge(d0 / (d0 - d1), -StepHeight);
        }
        else if (d1 < 0.0)
        {
            AddEdge(d0 / (d0 - d1), StepHeight);
        }

        if (end >= 1.0)
        {
            // The wrap is the rising edge; a fast or narrow pulse can fall again inside the same step.
            AddEdge((1.0 - p) / dt, StepHeight);
            end -= 1.0;
            var e0 = d0 - 1.0;
            var e1 = end - w1;
            if (e1 >= 0.0)
                AddEdge(e0 / (e0 - e1), -StepHeight);
        }

        var y = held + c0;
        held = level;
        c0 = c1;
        c1 = c2;
        c2 = c3;
        c3 = 0f;
        phase = end;
        edgeWidth = w1;

        return y * (1f + am);
    }

    /// <summary>The pulse's level at a phase, with its mean taken out.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Level(double phase, double width) => (float)((phase < width ? 2.0 : 0.0) - 2.0 * width);

    /// <summary>
    /// Spreads one edge over the four samples around it: what a step smoothed by the cubic B-spline
    /// differs by from a bare step, at the two samples before the edge and the two after.
    /// </summary>
    /// <param name="a">How far into this sample step the edge falls, 0-1.</param>
    /// <param name="step">The height of the edge: +2 rising, -2 falling.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddEdge(double a, float step)
    {
        var t = (float)a;
        var u = 1f - t;
        var t2 = t * t;
        var u2 = u * u;
        c0 += step * (u2 * u2 * (1f / 24f));
        c1 += step * (0.5f - t * (2f / 3f) + t2 * t * (1f / 3f) - t2 * t2 * 0.125f);
        c2 -= step * (0.5f - u * (2f / 3f) + u2 * u * (1f / 3f) - u2 * u2 * 0.125f);
        c3 -= step * (t2 * t2 * (1f / 24f));
    }
}
