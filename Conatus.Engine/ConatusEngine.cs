using Conatus.Dsp.Envelopes;
using Conatus.Dsp.Output;
using Conatus.Dsp.Reverb;
using Conatus.Dsp.Shared;
using Conatus.Dsp.Voices;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;
using Conatus.Engine.Playing;
using Conatus.Engine.Presets;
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
/// Behind the envelope the sound passes the reverb, the two-band EQ, the volume and the mute,
/// and last of all a limiter that lets nothing out above its ceiling. Each of them is out of
/// the path, bit for bit, while it has nothing to do: the reverb at a mix of nothing, the EQ at
/// 0 dB, the volume at 0 dB, the limiter under its ceiling.
/// </para>
///
/// <para>
/// A patch is taken out and put back as a <see cref="PresetState"/>, from any thread and while
/// the engine sounds: the values land in the parameter bank and every block glides to them.
/// <see cref="Morph"/> travels to a patch over a set time instead. What the audio thread cannot
/// do itself - a roll of the randomizer allocates - it only asks for
/// (<see cref="ConsumeRandomizeRequest"/>).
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
    private readonly PlateReverb reverb = new();
    private readonly ShelfEq eq = new();
    private readonly OutputStage output = new();
    private readonly PeakLimiter limiter = new();
    private readonly PresetMorph morph = new();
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
    private float limiterGain = 1f;
    private bool limiterOn = true;
    private int randomizeRequested;
    private int snapshotVersion;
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

    /// <summary>
    /// One flag per parameter, by its number: a locked parameter is left alone by the
    /// randomizer. The flags belong to the thread that draws the panel; they travel with a patch.
    /// </summary>
    public bool[] Locks { get; } = new bool[ParameterTable.Count];

    /// <summary>
    /// The limiter at the end of the chain, on unless it is switched off here. A setting of the
    /// setup, not of a patch: no preset holds it. Any thread may set it.
    /// </summary>
    public bool LimiterOn
    {
        get => Volatile.Read(ref limiterOn);
        set => Volatile.Write(ref limiterOn, value);
    }

    /// <summary>How far the limiter held the sound down at the last control tick, in decibels; 0 while it has nothing to do.</summary>
    public float LimiterReductionDb
    {
        get
        {
            var gain = Volatile.Read(ref limiterGain);

            return gain < 1f ? -20f * MathF.Log10(gain) : 0f;
        }
    }

    /// <summary>
    /// Counts the times the whole patch was replaced at once - a preset applied, a roll of the
    /// randomizer, a morph begun, stopped or arrived - and stays as it is for an edit of one
    /// parameter. A host watches it to tell "everything is new" from "one control moved".
    /// </summary>
    public int SnapshotVersion => Volatile.Read(ref snapshotVersion);

    public bool IsMorphing => morph.IsActive;

    /// <summary>How far a morph has come, 0-1; 1 when none is running.</summary>
    public float MorphProgress => morph.Progress;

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
        reverb.Prepare(this.sampleRate);
        eq.Prepare(this.sampleRate);
        output.Prepare(this.sampleRate);
        limiter.Prepare(this.sampleRate);
        prepared = true;
        Reset();
    }

    public void Reset() => Reset(seed);

    /// <summary>
    /// Applies the current parameters without gliding, empties every voice and the reverb, closes
    /// the envelope and restarts every random source from <paramref name="seed"/> - the voices'
    /// starting phases and the reverb's wander. Two engines reset with the same parameters, the
    /// same keys down and the same seed render the same samples. The keys are the player's and
    /// are left as they are, so a key that is down, or Hold, opens the envelope again from
    /// silence.
    /// </summary>
    public void Reset(ulong seed)
    {
        this.seed = seed;
        envelope.Reset();
        pitch.Reset();
        gateOpen = false;
        ControlTick();
        voices.Reset(seed);
        reverb.Reset(seed);
        eq.Reset();
        output.Reset();
        limiter.Clear();
        Volatile.Write(ref limiterGain, 1f);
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

        var limiting = Volatile.Read(ref limiterOn);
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
            reverb.Process(left, right, i, run);
            eq.Process(left, right, i, run);
            output.Process(left, right, i, run);
            if (limiting)
                limiter.Process(left, right, i, run);

            i += run;
            samplesUntilTick -= run;
        }
    }

    /// <summary>
    /// The patch as it stands, as plain data: every parameter but the momentary ones, the seed,
    /// the scale a Scala file gave, the locks. Read from the thread that draws the panel.
    /// </summary>
    public PresetState CapturePreset(string name, string? description = null)
    {
        var state = new PresetState { Name = name, Description = description, Seed = seed };
        foreach (var info in ParameterTable.All)
        {
            if (info.Kind != ParamKind.Trigger)
                state.Parameters[info.Key] = Parameters.Get(info.Id);
        }

        if (UserScale is { } scale)
            state.UserScale = new ScaleState { Name = scale.Name, DegreesCents = [..scale.DegreesCents], PeriodCents = scale.PeriodCents };

        for (var i = 0; i < Locks.Length; i++)
        {
            if (Locks[i])
                state.Locked.Add(ParameterTable.All[i].Key);
        }

        return state;
    }

    /// <summary>
    /// Puts a patch back, from any thread and while the engine sounds: a parameter the patch
    /// does not name takes its default, a name the table does not know is passed over, and
    /// every block glides to its new values. A morph under way is stopped. The keys, the bend
    /// and <see cref="LimiterOn"/> are not part of a patch and stay as they are; the seed is
    /// taken for the next <see cref="Reset()"/>.
    /// </summary>
    public void ApplyPreset(PresetState state)
    {
        // Built first: a scale that cannot be one stops the patch before it has changed anything.
        var scale = ToScale(state.UserScale);

        morph.Cancel();
        foreach (var info in ParameterTable.All)
        {
            if (info.Kind != ParamKind.Trigger)
                Parameters.Set(info.Id, state.Parameters.TryGetValue(info.Key, out var value) ? value : info.Default);
        }

        UserScale = scale;
        seed = state.Seed;
        Array.Clear(Locks);
        foreach (var name in state.Locked)
        {
            if (ParameterTable.Find(name) is { } info)
                Locks[info.Index] = true;
        }

        SnapshotReplaced();
    }

    /// <summary>
    /// Travels from the patch that sounds to <paramref name="target"/> over
    /// <paramref name="seconds"/>: the continuous parameters glide, the others and the target's
    /// own scale switch halfway. The seed and the locks are not part of the journey. A morph
    /// begun over a running one starts from where that one has got to.
    /// </summary>
    public void Morph(PresetState target, float seconds)
    {
        var scale = ToScale(target.UserScale);
        var from = new float[ParameterTable.Count];
        Parameters.CopyTo(from);
        var to = ParameterTable.CreateDefaults();
        foreach (var info in ParameterTable.All)
        {
            if (info.Kind == ParamKind.Trigger)
                to[info.Index] = from[info.Index];
            else if (target.Parameters.TryGetValue(info.Key, out var value))
                to[info.Index] = info.Clamp(value);
        }

        morph.Start(from, to, scale, seconds);
        SnapshotReplaced();
    }

    /// <summary>Stops a morph where it is; the patch stays as far as it has come.</summary>
    public void CancelMorph()
    {
        if (!morph.IsActive)
            return;

        morph.Cancel();
        SnapshotReplaced();
    }

    /// <summary>
    /// True once for every time the Randomize parameter was fired, by a host or from the panel.
    /// The roll itself allocates, so the audio thread only notes that it was asked for; a thread
    /// that may allocate asks here and runs <see cref="Randomizer.RandomizeFromPanel"/>.
    /// </summary>
    public bool ConsumeRandomizeRequest() => Interlocked.Exchange(ref randomizeRequested, 0) != 0;

    public void RequestRandomize() => Interlocked.Exchange(ref randomizeRequested, 1);

    internal void SnapshotReplaced() => Interlocked.Increment(ref snapshotVersion);

    private static Scale? ToScale(ScaleState? state) => state is null ? null : new Scale(state.Name, state.DegreesCents, state.PeriodCents);

    private static int PlayedNote(MidiInput midi)
    {
        var note = midi.Note;

        return note < 0 ? DefaultNote : note;
    }

    private Scale ScaleAt(int index) => (uint)index < (uint)scales.Length ? scales[index] : UserScale ?? Scale.Chromatic;

    /// <summary>Reads the parameter bank and the keys and sets every block's targets. Runs on the audio thread; allocation-free.</summary>
    private void ControlTick()
    {
        // A roll of the randomizer is only asked for here; a morph writes the bank it is about
        // to be read from.
        if (Parameters.Get(ParamId.Randomize) >= 0.5f)
        {
            Parameters.Set(ParamId.Randomize, 0f);
            Interlocked.Exchange(ref randomizeRequested, 1);
        }

        if (morph.Tick(ControlInterval / sampleRate, Parameters, ref userScale))
            SnapshotReplaced();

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

        reverb.SetSize(resolved[(int)ParamId.ReverbSize]);
        reverb.SetDecay(resolved[(int)ParamId.ReverbDecay]);
        reverb.SetLean(resolved[(int)ParamId.ReverbLean]);
        reverb.SetDiffuse(resolved[(int)ParamId.ReverbDiffuse]);
        reverb.SetColor(resolved[(int)ParamId.ReverbColor]);
        reverb.SetWander(resolved[(int)ParamId.ReverbWander]);
        reverb.SetMix(resolved[(int)ParamId.ReverbMix]);
        eq.SetLow(resolved[(int)ParamId.EqLow]);
        eq.SetHigh(resolved[(int)ParamId.EqHigh]);
        output.SetVolumeDb(resolved[(int)ParamId.Volume]);
        output.SetMute(resolved[(int)ParamId.Mute] >= 0.5f);
        Volatile.Write(ref limiterGain, Volatile.Read(ref limiterOn) ? limiter.Gain : 1f);
    }
}
