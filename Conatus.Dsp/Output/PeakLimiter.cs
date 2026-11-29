using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Output;

/// <summary>
/// The guard at the very end of the chain. It follows the louder of the two channels with an
/// envelope that jumps up to every peak at once and falls back slowly, and turns both channels
/// down by the same amount whenever that envelope is above the <see cref="Ceiling"/>. The
/// envelope is never below the sample in hand, so nothing leaves louder than the ceiling,
/// whatever arrives: eight resonant voices in phase, a room that has built up, a volume above
/// 0 dB - and a sample that is not a finite number at all leaves as silence. It is a guard and
/// not a part of the sound: below the ceiling it changes nothing, bit for bit, and a patch that
/// leans on it is too loud.
/// </summary>
public sealed class PeakLimiter
{
    public const float DefaultCeiling = 0.98f;
    public const float DefaultReleaseSeconds = 0.2f;

    private float envelope;
    private float releaseCoeff;

    public PeakLimiter() => Prepare(48000.0);

    public float Ceiling { get; set; } = DefaultCeiling;

    /// <summary>The gain the limiter applies at this moment: 1 while it has nothing to do, less while it holds the sound down.</summary>
    public float Gain => envelope > Ceiling ? Ceiling / envelope : 1f;

    public void Prepare(double sampleRate, float releaseSeconds = DefaultReleaseSeconds)
    {
        var rate = sampleRate <= 0 ? 48000.0 : sampleRate;
        releaseCoeff = MathF.Exp(-1f / (MathF.Max(1e-4f, releaseSeconds) * (float)rate));
        Clear();
    }

    public void Clear() => envelope = 0f;

    /// <summary>Holds <paramref name="count"/> stereo samples under the ceiling in place, starting at <paramref name="offset"/>.</summary>
    public void Process(float[] left, float[] right, int offset, int count)
    {
        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            var peak = MathF.Max(MathF.Abs(left[i]), MathF.Abs(right[i]));
            if (!(peak <= float.MaxValue))
            {
                // Not a number, or not a finite one: nothing of it goes out, and the envelope
                // does not learn from it, or it would hold the sound down for good.
                left[i] = 0f;
                right[i] = 0f;
                continue;
            }

            envelope = peak > envelope ? peak : DspHelper.Undenormalize(envelope * releaseCoeff);
            if (envelope > Ceiling)
            {
                // The clamp is for the last bit only: the division and the product each round,
                // and "never above" is meant exactly.
                var gain = Ceiling / envelope;
                left[i] = DspHelper.Clamp(left[i] * gain, -Ceiling, Ceiling);
                right[i] = DspHelper.Clamp(right[i] * gain, -Ceiling, Ceiling);
            }
        }
    }
}
