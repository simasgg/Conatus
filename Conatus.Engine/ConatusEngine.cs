using Conatus.Dsp.Envelopes;
using Conatus.Dsp.Shared;
using Conatus.Dsp.Voices;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;
using Conatus.Engine.Playing;
using Conatus.Engine.Scales;

namespace Conatus.Engine;

/// <summary>
/// The instrument: owns the live <see cref="Parameters"/> and the <see cref="Midi"/> input and
/// renders them. Every <see cref="ControlInterval"/> samples a control tick reads the parameter
/// bank and the keys, lets the <see cref="RingMapper"/> turn the rings and the markers into eight
/// voices' settings, tunes each voice to the played note on the scale, and sets the targets the
/// audio path glides to per sample. The tick grid runs independently of the host's block
/// boundaries, so a render is bit-identical whatever block size it is cut into.
/// <see cref="Process(float[],float[],int,int)"/> is the audio-thread hot path: no allocation, no
/// locks, no strings.
///
/// <para>
/// The eight voices never stop: they sound, modulate each other and fill their delay lines
/// whether or not a key is down, and the envelope behind their sum is what makes notes of them.
/// The envelope's gate is open while a key is held, or for as long as Hold is on. Hold needs no
/// key: switched on, it opens the gate on the note played last - <see cref="DefaultNote"/> if
/// none has been - and the instrument drones until it is switched off. While the gate is open a
/// new key is tied to the sound that is there, so it glides and the envelope carries on; a key
/// struck with the gate closed is a note of its own, which starts the attack again and starts
/// on its pitch.
/// </para>
///
/// <para>
/// So far the engine is the voices and the envelope. The reverb and the output chain are added
/// by the following phase.
/// </para>
/// </summary>
public sealed class ConatusEngine
{
    public const int ControlInterval = 32;
    public const double DefaultSampleRate = 48000.0;

    /// <summary>The note the voices are tuned around until a key has been pressed: C3, as a MIDI note number.</summary>
    public const int DefaultNote = 48;

    private readonly VoiceBank voices = new();
    private readonly Adsr envelope = new();
    private readonly PitchLayer pitch = new();
    private readonly VoiceMap map = new();
    private readonly Scale[] scales = [..Scale.BuiltIn];
    private readonly float[] resolved = new float[ParameterTable.Count];
    private readonly float[] voicePitch = new float[ParameterTable.VoiceCount];

    private double sampleRate = DefaultSampleRate;
    private bool prepared;
    private int samplesUntilTick;
    private ulong seed = 1;
    private bool gateOpen;
    private float envelopeLevel;
    private Scale? userScale;

    public ConatusEngine() => Prepare(DefaultSampleRate, 512);

    public ParameterBank Parameters { get; } = new();

    /// <summary>The keys, the bend and the controllers. Any thread may send to it; what was sent is heard from the next control tick on.</summary>
    public MidiInput Midi { get; } = new();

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
    /// The scale the last entry of the scale list stands for, usually read from a Scala file.
    /// Any thread may set it. With none set, that entry plays the chromatic scale.
    /// </summary>
    public Scale? UserScale
    {
        get => Volatile.Read(ref userScale);
        set => Volatile.Write(ref userScale, value);
    }

    /// <summary>The scale the parameters select now.</summary>
    public Scale ActiveScale => ScaleAt(Parameters.GetInt(ParamId.Scale));

    /// <summary>The note the voices are tuned around: the key that sounds, or the last that did.</summary>
    public int Note => PlayedNote(Midi);

    /// <summary>The envelope's level at the last control tick, 0-1.</summary>
    public float EnvelopeLevel => Volatile.Read(ref envelopeLevel);

    /// <summary>
    /// The pitch a voice was tuned to at the last control tick, as a MIDI note number with
    /// fractions: its place on the scale, with what is left of a glide and the bend.
    /// </summary>
    /// <param name="voice">0 = voice 1 ... 7 = voice 8.</param>
    public float VoicePitch(int voice) => Volatile.Read(ref voicePitch[voice]);

    /// <summary>
    /// Sizes everything for a sample rate and the largest block the host will ask for. Called off
    /// the audio thread. Ends with a <see cref="Reset()"/>, so a prepared engine starts from a
    /// clean, deterministic state.
    /// </summary>
    public void Prepare(double sampleRate, int maxBlockSize)
    {
        this.sampleRate = sampleRate <= 0 ? DefaultSampleRate : sampleRate;
        voices.Prepare(this.sampleRate);
        envelope.Prepare(this.sampleRate);
        prepared = true;
        Reset();
    }

    public void Reset() => Reset(seed);

    /// <summary>
    /// Applies the current parameters without gliding, empties every voice, closes the envelope
    /// and restarts every random source from <paramref name="seed"/>: two engines reset with the
    /// same parameters, the same keys down and the same seed render the same samples. The keys
    /// are the player's and are left as they are, so a key that is down, or Hold, opens the
    /// envelope again from silence.
    /// </summary>
    public void Reset(ulong seed)
    {
        this.seed = seed;
        envelope.Reset();
        pitch.Reset();
        gateOpen = false;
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
            envelope.Process(left, right, i, run);
            i += run;
            samplesUntilTick -= run;
        }
    }

    private static int PlayedNote(MidiInput midi)
    {
        var note = midi.Note;

        return note < 0 ? DefaultNote : note;
    }

    private Scale ScaleAt(int index) => (uint)index < (uint)scales.Length ? scales[index] : UserScale ?? Scale.Chromatic;

    /// <summary>Reads the parameter bank and the keys and sets every block's targets. Runs on the audio thread; allocation-free.</summary>
    private void ControlTick()
    {
        // One snapshot per tick: everything below sees the same patch, and what will later move
        // the markers by itself has one place to do it, in front of the mapper.
        Parameters.CopyTo(resolved);
        RingMapper.Map(resolved, Pick, map);

        // The keys. A key struck while Hold already keeps the gate open is tied to the drone
        // like any key pressed while another is down.
        var struck = Midi.Drain();
        var hold = resolved[(int)ParamId.Hold] >= 0.5f;
        var open = hold || Midi.HeldCount > 0;
        var fresh = struck && !(hold && gateOpen);
        envelope.SetTimes(resolved[(int)ParamId.Attack], resolved[(int)ParamId.Decay], resolved[(int)ParamId.Sustain], resolved[(int)ParamId.Release]);
        if (fresh)
            envelope.Trigger();

        envelope.SetGate(open);
        gateOpen = open;
        Volatile.Write(ref envelopeLevel, envelope.Level);

        var scale = ScaleAt((int)resolved[(int)ParamId.Scale]);
        var root = (int)resolved[(int)ParamId.ScaleRoot];
        var bend = Midi.Bend * resolved[(int)ParamId.BendRange];
        var jumped = pitch.Tick(PlayedNote(Midi), map.Semitones, scale, root, !fresh, resolved[(int)ParamId.Glide], (float)(ControlInterval / sampleRate), bend);

        var a4 = resolved[(int)ParamId.TuningA4];
        voices.SetTone(resolved[(int)ParamId.PulseWidth], resolved[(int)ParamId.Resonance], resolved[(int)ParamId.DelayFeedback]);
        voices.SetModulation(map.FmDepth, map.AmDepth);
        for (var v = 0; v < VoiceBank.VoiceCount; v++)
        {
            var note = pitch.Pitch(v);
            Volatile.Write(ref voicePitch[v], note);
            voices.SetVoice(v, Tuning.NoteToHz(note, a4), map.DelaySeconds[v], map.CutoffHz[v], map.Pan[v]);
            voices.SetSource(v, map.Source[v]);
        }

        if (jumped)
            voices.SnapPitch();
    }
}
