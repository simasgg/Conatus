using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Voices;

/// <summary>Where the voices listen to each other.</summary>
public enum ModulationTap
{
    /// <summary>The whole voice, after its delay, its filter and its clip: a voice's delay time and cutoff shape what the next voice hears of it.</summary>
    Voice,

    /// <summary>The oscillator by itself, before its own amplitude modulation, its delay and its filter.</summary>
    Oscillator,
}

/// <summary>
/// The eight voices and their sum: the instrument's tone generator. Each voice is given a pitch,
/// a delay time, a cutoff, a place between left and right and one other voice to listen to; the
/// pulse width, the resonance, the delay feedback and the two modulation depths are the same for
/// all eight. Every one of these is a target the voices glide to.
///
/// <para>
/// Each voice's pitch and level follow the voice it listens to. The pitch is scaled by
/// <c>1 + fm depth * source</c>: the depth is an index, a ratio of the pitch, so a deep voice and
/// a high one are bent by the same interval. The level is scaled by <c>1 + am depth * source</c>.
/// The source is scaled so that a plain pulse reads -1...+1: at a depth of 1 it swings the pitch
/// from a standstill to an octave up and the level from silence to double. A voice hears its
/// source one sample late (<see cref="ModulationBus"/>), which is what lets voices modulate each
/// other in a ring.
/// </para>
///
/// <para>
/// Each voice is clipped to -1...+1 and enters the sum at one eighth, so the sum cannot run away
/// whatever the settings: eight voices driven as hard as they go stay around full scale, and
/// twice that is the limit in theory. Eight plain pulses spread over the stereo field add up to
/// about -18 dBFS RMS a channel.
/// </para>
///
/// <para>
/// The voices are rendered sample by sample, all eight for one sample before any for the next.
/// They start at phases drawn from the seed: the same seed gives the same samples, and another
/// seed another pattern of beats between the same pitches. <see cref="Process"/> runs on the audio
/// thread and does not allocate.
/// </para>
/// </summary>
public sealed class VoiceBank
{
    public const int VoiceCount = 8;
    public const float VoiceGain = 1f / VoiceCount;

    private const float DepthGlideSeconds = 0.02f;

    // A plain pulse leaves a voice at the clip's knee; on the bus it reads -1...+1 like the bare wave.
    private const float VoiceTapGain = 1f / VoiceUnit.Headroom;

    private readonly VoiceUnit[] voices = new VoiceUnit[VoiceCount];
    private readonly ModulationBus bus = new(VoiceCount);
    private readonly Smoother fmDepth = new();
    private readonly Smoother amDepth = new();
    private readonly Xoshiro128 random = new(1);

    public VoiceBank()
    {
        for (var v = 0; v < voices.Length; v++)
            voices[v] = new VoiceUnit();
    }

    /// <summary>Where the voices listen to each other. Set it before a <see cref="Reset"/>, not while rendering.</summary>
    public ModulationTap Tap { get; set; } = ModulationTap.Voice;

    /// <summary>Sizes the delay lines for a sample rate. Called off the audio thread; follow it with <see cref="Reset"/>.</summary>
    public void Prepare(double sampleRate)
    {
        for (var v = 0; v < voices.Length; v++)
            voices[v].Prepare(sampleRate);

        bus.Prepare(sampleRate);
        fmDepth.SetTime(sampleRate, DepthGlideSeconds);
        amDepth.SetTime(sampleRate, DepthGlideSeconds);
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

        bus.Reset();
        fmDepth.Snap();
        amDepth.Snap();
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

    /// <summary>
    /// Puts every voice's pitch on its target at once. The pitch's glide is there for a ring that
    /// turns and a marker that moves; a newly played note starts on its pitch. Nothing clicks:
    /// the waves carry on unbroken at their new speed.
    /// </summary>
    public void SnapPitch()
    {
        for (var v = 0; v < voices.Length; v++)
            voices[v].SnapFrequency();
    }

    /// <summary>Which voice <paramref name="voice"/> listens to. A change crossfades.</summary>
    /// <param name="voice">The listener, 0 = voice 1 ... 7 = voice 8.</param>
    /// <param name="source">The voice it listens to, counted the same way.</param>
    public void SetSource(int voice, int source) => bus.SetSource(voice, source);

    /// <summary>How far every voice follows the voice it listens to.</summary>
    /// <param name="fm">The pitch's depth, 0-1: an index, a ratio of the pitch.</param>
    /// <param name="am">The level's depth, 0-1.</param>
    public void SetModulation(float fm, float am)
    {
        fmDepth.Target = DspHelper.Clamp01(fm);
        amDepth.Target = DspHelper.Clamp01(am);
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
        var wholeVoice = Tap == ModulationTap.Voice;
        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            var fm = fmDepth.Next();
            var am = amDepth.Next();
            var l = 0f;
            var r = 0f;
            for (var v = 0; v < voices.Length; v++)
            {
                var source = bus.Read(v);
                var y = voices[v].Process(fm * source, am * source, ref l, ref r, out var wave);
                bus.Write(v, wholeVoice ? y * VoiceTapGain : wave);
            }

            bus.Advance();
            left[i] = l * VoiceGain;
            right[i] = r * VoiceGain;
        }
    }
}
