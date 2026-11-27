using Conatus.Dsp.Shared;
using Conatus.Dsp.Voices;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;

namespace Conatus.Engine;

/// <summary>
/// The instrument: owns the live <see cref="Parameters"/> and renders them. Every
/// <see cref="ControlInterval"/> samples a control tick reads the parameter bank, lets the
/// <see cref="RingMapper"/> turn the rings and the markers into eight voices' settings, and sets
/// the targets the audio path glides to per sample. The tick grid runs independently of the
/// host's block boundaries, so a render is bit-identical whatever block size it is cut into.
/// <see cref="Process(float[],float[],int,int)"/> is the audio-thread hot path: no allocation, no
/// locks, no strings.
///
/// So far the engine is the eight voices, always sounding, driven by the six rings and the eight
/// markers and modulating each other. There is no keyboard yet: the voices hold
/// <see cref="HeldNote"/>, each at its ring's distance from it and brought onto the nearest
/// semitone. The scale, the envelope and the output chain are added by the following phases.
/// </summary>
public sealed class ConatusEngine
{
    public const int ControlInterval = 32;
    public const double DefaultSampleRate = 48000.0;

    /// <summary>The note the voices are tuned around until notes can be played: C3, as a MIDI note number.</summary>
    public const float HeldNote = 48f;

    private readonly VoiceBank voices = new();
    private readonly VoiceMap map = new();
    private readonly float[] resolved = new float[ParameterTable.Count];

    private double sampleRate = DefaultSampleRate;
    private bool prepared;
    private int samplesUntilTick;
    private ulong seed = 1;

    public ConatusEngine() => Prepare(DefaultSampleRate, 512);

    public ParameterBank Parameters { get; } = new();

    public double SampleRate => sampleRate;

    /// <summary>The seed every random source was last reset from.</summary>
    public ulong Seed => seed;

    /// <summary>How a marker picks from a ring. Both ways are built to be compared by ear; set it before a <see cref="Reset()"/>, not while rendering.</summary>
    public PickMode Pick { get; set; } = PickMode.Projected;

    /// <summary>Where the voices listen to each other. Both places are built to be compared by ear; set it before a <see cref="Reset()"/>, not while rendering.</summary>
    public ModulationTap Tap
    {
        get => voices.Tap;
        set => voices.Tap = value;
    }

    /// <summary>
    /// Sizes everything for a sample rate and the largest block the host will ask for. Called off
    /// the audio thread. Ends with a <see cref="Reset()"/>, so a prepared engine starts from a
    /// clean, deterministic state.
    /// </summary>
    public void Prepare(double sampleRate, int maxBlockSize)
    {
        this.sampleRate = sampleRate <= 0 ? DefaultSampleRate : sampleRate;
        voices.Prepare(this.sampleRate);
        prepared = true;
        Reset();
    }

    public void Reset() => Reset(seed);

    /// <summary>
    /// Applies the current parameters without gliding, empties every voice and restarts every
    /// random source from <paramref name="seed"/>: two engines reset with the same parameters and
    /// seed render the same samples.
    /// </summary>
    public void Reset(ulong seed)
    {
        this.seed = seed;
        ControlTick();
        voices.Reset(seed);
        samplesUntilTick = 0;
    }

    public void Process(float[] left, float[] right, int count) => Process(left, right, 0, count);

    /// <summary>Renders <paramref name="count"/> stereo samples into the buffers starting at <paramref name="offset"/> (overwriting them).</summary>
    public void Process(float[] left, float[] right, int offset, int count)
    {
        var end = offset + count;
        if (!prepared)
        {
            Array.Clear(left, offset, count);
            Array.Clear(right, offset, count);
            return;
        }

        var i = offset;
        while (i < end)
        {
            if (samplesUntilTick <= 0)
            {
                ControlTick();
                samplesUntilTick = ControlInterval;
            }

            var run = Math.Min(samplesUntilTick, end - i);
            voices.Process(left, right, i, run);
            i += run;
            samplesUntilTick -= run;
        }
    }

    /// <summary>The pitch a voice sounds at: the held note plus its ring's semitones, on the nearest semitone.</summary>
    public static float VoiceNote(float semitones) => MathF.Floor(HeldNote + semitones + 0.5f);

    /// <summary>Reads the parameter bank and sets every block's targets. Runs on the audio thread; allocation-free.</summary>
    private void ControlTick()
    {
        // One snapshot per tick: everything below sees the same patch, and what will later move
        // the markers by itself has one place to do it, in front of the mapper.
        Parameters.CopyTo(resolved);
        RingMapper.Map(resolved, Pick, map);

        voices.SetTone(resolved[(int)ParamId.PulseWidth], resolved[(int)ParamId.Resonance], resolved[(int)ParamId.DelayFeedback]);
        voices.SetModulation(map.FmDepth, map.AmDepth);
        for (var v = 0; v < VoiceBank.VoiceCount; v++)
        {
            voices.SetVoice(v, Tuning.NoteToHz(VoiceNote(map.Semitones[v])), map.DelaySeconds[v], map.CutoffHz[v], map.Pan[v]);
            voices.SetSource(v, map.Source[v]);
        }
    }
}
