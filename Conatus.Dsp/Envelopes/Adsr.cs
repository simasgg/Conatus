using System.Runtime.CompilerServices;
using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Envelopes;

/// <summary>
/// The amplitude envelope: what makes notes of eight voices that never stop sounding. A gate opens
/// it and closes it; in between it runs attack, decay, sustain and release.
///
/// <para>
/// Each time means one thing, so it can be read off a panel and measured in a render. The attack
/// is a straight line that reaches full level when its time is up. The decay and the release are
/// exponential, the way a struck or a released thing dies away, and their time is how long the
/// fall takes to cover 60 dB: after the decay time the level is within a thousandth of the way
/// to the sustain level, and after the release time it is a thousandth of what it was when the
/// key was let go. The release then runs on below that until it is past hearing, and ends at an
/// exact zero.
/// </para>
///
/// <para>
/// Nothing in it jumps. A gate that opens during a release starts the attack from the level the
/// release has reached, a gate that closes during an attack releases from where the attack got
/// to, and a sustain level that is moved while a note is held is followed over about 20 ms. The
/// times are taken as they are set: a stage under way carries on at the new rate.
/// <see cref="Process"/> runs on the audio thread and does not allocate.
/// </para>
/// </summary>
public sealed class Adsr
{
    public const float MinSeconds = 0.001f;
    public const float MaxSeconds = 1000f;

    /// <summary>How far a decay or a release has fallen when its time is up: a thousandth, 60 dB.</summary>
    public const double TimedFall = 1e-3;

    // Below this a release is over: -120 dB, under the last bit of a 24-bit file at any level.
    private const double Silence = 1e-6;
    private const float SustainGlideSeconds = 0.02f;

    private static readonly double TimedFallLog = Math.Log(TimedFall);

    private enum Stage
    {
        Idle,
        Attack,
        Decay,
        Sustain,
        Release,
    }

    private double sampleRate = 48000.0;
    private double level;
    private Stage stage = Stage.Idle;
    private bool gate;

    private float attackSeconds = float.NaN;
    private float decaySeconds = float.NaN;
    private float releaseSeconds = float.NaN;
    private double attackStep = 1.0;
    private double decayCoeff;
    private double releaseCoeff;
    private double sustainCoeff = 1.0;
    private double sustain = 1.0;

    public Adsr() => SetTimes(0.005f, 0.3f, 0.8f, 1.5f);

    /// <summary>Where the envelope stands, 0-1.</summary>
    public float Level => (float)level;

    /// <summary>The gate is closed and the release has run out: the output is exactly zero.</summary>
    public bool IsIdle => stage == Stage.Idle;

    public bool Gate => gate;

    /// <summary>Called off the audio thread; follow it with <see cref="Reset"/>.</summary>
    public void Prepare(double sampleRate)
    {
        this.sampleRate = sampleRate <= 0 ? 48000.0 : sampleRate;
        sustainCoeff = DspHelper.SmoothingCoeff(this.sampleRate, SustainGlideSeconds);

        var attack = attackSeconds;
        var decay = decaySeconds;
        var release = releaseSeconds;
        attackSeconds = float.NaN;
        decaySeconds = float.NaN;
        releaseSeconds = float.NaN;
        SetTimes(attack, decay, (float)sustain, release);
    }

    /// <summary>Closes the envelope at once, without a release.</summary>
    public void Reset()
    {
        level = 0.0;
        stage = Stage.Idle;
        gate = false;
    }

    /// <param name="attack">Seconds from silence to full level.</param>
    /// <param name="decay">Seconds for the fall from full level to cover 60 dB of the way to the sustain level.</param>
    /// <param name="sustainLevel">0-1.</param>
    /// <param name="release">Seconds for the level to fall by 60 dB once the gate has closed.</param>
    public void SetTimes(float attack, float decay, float sustainLevel, float release)
    {
        sustain = DspHelper.Clamp01(sustainLevel);

        attack = DspHelper.Clamp(attack, MinSeconds, MaxSeconds);
        if (attack != attackSeconds)
        {
            attackSeconds = attack;
            attackStep = 1.0 / (attack * sampleRate);
        }

        decay = DspHelper.Clamp(decay, MinSeconds, MaxSeconds);
        if (decay != decaySeconds)
        {
            decaySeconds = decay;
            decayCoeff = Math.Exp(TimedFallLog / (decay * sampleRate));
        }

        release = DspHelper.Clamp(release, MinSeconds, MaxSeconds);
        if (release != releaseSeconds)
        {
            releaseSeconds = release;
            releaseCoeff = Math.Exp(TimedFallLog / (release * sampleRate));
        }
    }

    /// <summary>Opens or closes the gate. Setting it to what it already is does nothing.</summary>
    public void SetGate(bool open)
    {
        if (open == gate)
            return;

        gate = open;
        if (open)
        {
            stage = Stage.Attack;
            return;
        }

        if (level > Silence)
        {
            stage = Stage.Release;
            return;
        }

        level = 0.0;
        stage = Stage.Idle;
    }

    /// <summary>
    /// A new note, whether or not the gate was still open from the last one: the attack starts
    /// again from the level the envelope is at.
    /// </summary>
    public void Trigger()
    {
        gate = true;
        stage = Stage.Attack;
    }

    /// <summary>The next sample's gain.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Next()
    {
        switch (stage)
        {
            case Stage.Attack:
                level += attackStep;
                if (level >= 1.0)
                {
                    level = 1.0;
                    stage = Stage.Decay;
                }

                break;
            case Stage.Decay:
                level = sustain + (level - sustain) * decayCoeff;
                if (Math.Abs(level - sustain) <= TimedFall * Math.Abs(1.0 - sustain))
                    stage = Stage.Sustain;

                break;
            case Stage.Sustain:
                if (level != sustain)
                {
                    level += (sustain - level) * sustainCoeff;
                    if (Math.Abs(sustain - level) <= Silence)
                        level = sustain;
                }

                break;
            case Stage.Release:
                level *= releaseCoeff;
                if (level <= Silence)
                {
                    level = 0.0;
                    stage = Stage.Idle;
                }

                break;
        }

        return (float)level;
    }

    /// <summary>Shapes <paramref name="count"/> stereo samples in place, starting at <paramref name="offset"/>.</summary>
    public void Process(float[] left, float[] right, int offset, int count)
    {
        if (stage == Stage.Idle)
        {
            Array.Clear(left, offset, count);
            Array.Clear(right, offset, count);
            return;
        }

        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            var gain = Next();
            left[i] *= gain;
            right[i] *= gain;
        }
    }
}
