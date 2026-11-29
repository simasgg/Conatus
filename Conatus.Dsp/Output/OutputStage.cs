using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Output;

/// <summary>
/// The volume and the mute. The volume is a gain in decibels that glides to where it is set, so
/// a jump of the control is a short slide and not a click; at <see cref="SilenceDb"/> or below it
/// is silence, an exact zero. The mute is a fade: the sound leaves over
/// <see cref="MuteFadeSeconds"/> along a curve with no corner at either end, and comes back the
/// same way. Everything in front of this stage keeps running while it is muted, so what comes
/// back is the sound as it is by then. At 0 dB and unmuted the stage passes the sound bit for bit.
/// </summary>
public sealed class OutputStage
{
    /// <summary>A volume at or below this many decibels is silence.</summary>
    public const float SilenceDb = -60f;

    public const float MuteFadeSeconds = 0.1f;

    private const float GainSmoothSeconds = 0.02f;

    private readonly Smoother gain = new();

    private float volumeDb;
    private double fadeStep;
    private double fadeTarget = 1.0;
    private double fadeLevel = 1.0;

    public OutputStage()
    {
        gain.Snap(1f);
        Prepare(48000.0);
    }

    /// <summary>1 while the sound is through, 0 once a mute has faded it out, in between while it fades either way.</summary>
    public float FadeLevel => (float)fadeLevel;

    public void SetVolumeDb(float db)
    {
        if (db == volumeDb)
            return;

        volumeDb = db;
        gain.Target = db > SilenceDb ? MathF.Pow(10f, db / 20f) : 0f;
    }

    public void SetMute(bool mute) => fadeTarget = mute ? 0.0 : 1.0;

    public void Prepare(double sampleRate)
    {
        var rate = sampleRate <= 0 ? 48000.0 : sampleRate;
        gain.SetTime(rate, GainSmoothSeconds);
        fadeStep = 1.0 / (rate * MuteFadeSeconds);
        Reset();
    }

    /// <summary>Takes the volume and the mute as they are set, without gliding or fading.</summary>
    public void Reset()
    {
        gain.Snap();
        fadeLevel = fadeTarget;
    }

    /// <summary>Scales <paramref name="count"/> stereo samples in place, starting at <paramref name="offset"/>.</summary>
    public void Process(float[] left, float[] right, int offset, int count)
    {
        // At rest on 0 dB and not muted: the sound as it is.
        if (gain.Current == 1f && gain.Target == 1f && fadeLevel == 1.0 && fadeTarget == 1.0)
            return;

        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            var g = gain.Next();
            if (fadeLevel != fadeTarget)
                fadeLevel = fadeTarget > fadeLevel ? Math.Min(fadeTarget, fadeLevel + fadeStep) : Math.Max(fadeTarget, fadeLevel - fadeStep);

            if (fadeLevel < 1.0)
                g *= (float)(fadeLevel * fadeLevel * (3.0 - 2.0 * fadeLevel));

            left[i] *= g;
            right[i] *= g;
        }
    }
}
