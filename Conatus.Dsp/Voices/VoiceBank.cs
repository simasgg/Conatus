using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Voices;

/// <summary>
/// The eight voices and their sum: the instrument's tone generator. Each voice is given a pitch,
/// a delay time, a cutoff and a place between left and right; the pulse width, the resonance and
/// the delay feedback are the same for all eight. Every one of these is a target the voices glide
/// to.
///
/// <para>
/// Each voice is clipped to -1...+1 and enters the sum at one eighth, so the sum cannot run away
/// whatever the settings: eight voices driven as hard as they go stay around full scale, and
/// twice that is the limit in theory. Eight plain pulses spread over the stereo field add up to
/// about -18 dBFS RMS a channel.
/// </para>
///
/// <para>
/// The voices are rendered sample by sample, all eight for one sample before any for the next,
/// which is the order that lets a voice listen to another's previous sample. They start at
/// phases drawn from the seed: the same seed gives the same samples, and another seed another
/// pattern of beats between the same pitches. <see cref="Process"/> runs on the audio thread and
/// does not allocate.
/// </para>
/// </summary>
public sealed class VoiceBank
{
    public const int VoiceCount = 8;
    public const float VoiceGain = 1f / VoiceCount;

    private readonly VoiceUnit[] voices = new VoiceUnit[VoiceCount];
    private readonly Xoshiro128 random = new(1);

    public VoiceBank()
    {
        for (var v = 0; v < voices.Length; v++)
            voices[v] = new VoiceUnit();
    }

    /// <summary>Sizes the delay lines for a sample rate. Called off the audio thread; follow it with <see cref="Reset"/>.</summary>
    public void Prepare(double sampleRate)
    {
        for (var v = 0; v < voices.Length; v++)
            voices[v].Prepare(sampleRate);
    }

    /// <summary>
    /// Empties every voice, puts every setting on its target without a glide, and starts the
    /// oscillators at the phases <paramref name="seed"/> gives.
    /// </summary>
    public void Reset(ulong seed)
    {
        random.Reseed(seed);
        for (var v = 0; v < voices.Length; v++)
            voices[v].Reset(random.NextFloat());
    }

    /// <param name="voice">0 = voice 1 ... 7 = voice 8.</param>
    /// <param name="pan">-1 left, 0 centre, +1 right.</param>
    public void SetVoice(int voice, float frequencyHz, float delaySeconds, float cutoffHz, float pan)
    {
        var unit = voices[voice];
        unit.SetFrequency(frequencyHz);
        unit.SetDelayTime(delaySeconds);
        unit.SetCutoff(cutoffHz);
        unit.SetPan(pan);
    }

    /// <summary>What all eight voices share.</summary>
    /// <param name="pulseWidth">The part of each cycle the pulse is high, 0.05-0.95.</param>
    /// <param name="resonance">0-1.</param>
    /// <param name="delayFeedback">0-0.99.</param>
    public void SetTone(float pulseWidth, float resonance, float delayFeedback)
    {
        for (var v = 0; v < voices.Length; v++)
        {
            var unit = voices[v];
            unit.SetPulseWidth(pulseWidth);
            unit.SetResonance(resonance);
            unit.SetDelayFeedback(delayFeedback);
        }
    }

    /// <summary>Renders <paramref name="count"/> stereo samples into the buffers starting at <paramref name="offset"/> (overwriting them).</summary>
    public void Process(float[] left, float[] right, int offset, int count)
    {
        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            var l = 0f;
            var r = 0f;
            for (var v = 0; v < voices.Length; v++)
                voices[v].Process(0f, 0f, ref l, ref r);

            left[i] = l * VoiceGain;
            right[i] = r * VoiceGain;
        }
    }
}
