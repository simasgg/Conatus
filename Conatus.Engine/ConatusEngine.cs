using Conatus.Dsp.Shared;
using Conatus.Dsp.Voices;
using Conatus.Engine.Parameters;

namespace Conatus.Engine;

/// <summary>
/// The instrument: owns the live <see cref="Parameters"/> and renders them. Every
/// <see cref="ControlInterval"/> samples a control tick reads the parameter bank and sets the
/// targets the audio path glides to per sample. The tick grid runs independently of the host's
/// block boundaries, so a render is bit-identical whatever block size it is cut into.
/// <see cref="Process(float[],float[],int,int)"/> is the audio-thread hot path: no allocation, no
/// locks, no strings.
///
/// So far the engine is the eight voices, always sounding. The pulse width, the resonance and the
/// delay feedback are live; each voice's pitch, delay time, cutoff and place in the stereo field
/// are a fixed chord until the mapper derives them from the rings and the markers. The envelope
/// and the output chain are added by the following phases.
/// </summary>
public sealed class ConatusEngine
{
    public const int ControlInterval = 32;
    public const double DefaultSampleRate = 48000.0;

    // The chord the voices hold until the rings and markers drive them: an open D minor ninth,
    // voice 1 lowest. The delay times run from the shortest the line has to nearly half a second,
    // so raising the feedback turns the low voices into combs and gives the high ones echoes; the
    // cutoffs open with the pitch, and the voices fan out from the centre.
    private static readonly float[] ChordHz = NotesToHz([38f, 45f, 50f, 53f, 60f, 64f, 69f, 74f]);
    private static readonly float[] ChordDelaySeconds = [0.0001f, 0.0005f, 0.002f, 0.007f, 0.02f, 0.06f, 0.18f, 0.45f];
    private static readonly float[] ChordCutoffHz = [900f, 1400f, 2000f, 2800f, 4000f, 5600f, 8000f, 11000f];
    private static readonly float[] ChordPan = [0f, -0.25f, 0.25f, -0.5f, 0.5f, -0.75f, 0.75f, 0f];

    private readonly VoiceBank voices = new();

    private double sampleRate = DefaultSampleRate;
    private bool prepared;
    private int samplesUntilTick;
    private ulong seed = 1;

    public ConatusEngine() => Prepare(DefaultSampleRate, 512);

    public ParameterBank Parameters { get; } = new();

    public double SampleRate => sampleRate;

    /// <summary>The seed every random source was last reset from.</summary>
    public ulong Seed => seed;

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

    /// <summary>Reads the parameter bank and sets every block's targets. Runs on the audio thread; allocation-free.</summary>
    private void ControlTick()
    {
        var bank = Parameters;
        voices.SetTone(bank.Get(ParamId.PulseWidth), bank.Get(ParamId.Resonance), bank.Get(ParamId.DelayFeedback));
        for (var v = 0; v < VoiceBank.VoiceCount; v++)
            voices.SetVoice(v, ChordHz[v], ChordDelaySeconds[v], ChordCutoffHz[v], ChordPan[v]);
    }

    private static float[] NotesToHz(float[] midiNotes)
    {
        var hz = new float[midiNotes.Length];
        for (var i = 0; i < hz.Length; i++)
            hz[i] = Tuning.NoteToHz(midiNotes[i]);

        return hz;
    }
}
