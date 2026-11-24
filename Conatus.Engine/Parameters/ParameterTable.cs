namespace Conatus.Engine.Parameters;

/// <summary>The six rings, in <see cref="ParamId"/> order.</summary>
public enum RingId
{
    Pitch,
    Delay,
    Filter,
    Cross,
    Depth,
    Width,
}

/// <summary>The two parameters of one ring, in <see cref="ParamId"/> order: where its range starts and how far it reaches (the sign is the polarity).</summary>
public enum RingPart
{
    Position,
    Spread,
}

/// <summary>The two coordinates of a voice's marker on the field, in <see cref="ParamId"/> order: x runs left to right, y bottom to top.</summary>
public enum VoiceAxis
{
    X,
    Y,
}

/// <summary>
/// The single source of truth for every parameter: one <see cref="ParamInfo"/> row per
/// <see cref="ParamId"/>, in enum order. The developer panel, the editor, the plugins' parameter
/// lists, the preset format and the randomizer all read from here. The two repeated blocks are
/// addressed arithmetically (<see cref="Ring"/>, <see cref="Voice"/>); <see cref="Build"/> verifies
/// that the rows and the enum agree, so a table/enum mismatch fails at first touch, not in a host.
/// Defaults are the init patch: the eight markers evenly round a circle, a modest fan of pitches,
/// every delay at its shortest, each voice lightly modulated by its neighbour.
/// </summary>
public static class ParameterTable
{
    public const int RingCount = 6;
    public const int RingPartCount = 2;
    public const int VoiceCount = 8;
    public const int VoiceAxisCount = 2;

    /// <summary>The largest seed the panel can hold; a <see cref="float"/> carries it exactly.</summary>
    public const int MaxSeed = 9999;

    public static readonly IReadOnlyList<string> RootNotes = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    /// <summary>The scale list. Append-only: presets store the index. "User" is the scale loaded from a Scala file.</summary>
    public static readonly IReadOnlyList<string> Scales =
    [
        "Chromatic", "Major", "Minor", "Dorian", "Phrygian", "Lydian", "Mixolydian", "Locrian",
        "Pentatonic Major", "Pentatonic Minor", "Whole Tone", "Pelog", "Slendro", "Just Major", "Just Minor", "User",
    ];

    /// <summary>What a roll of the randomizer touches. Append-only.</summary>
    public static readonly IReadOnlyList<string> RandomizeScopes = ["All", "Rings", "Field", "Sound"];

    private static readonly string[] RingNames = ["Pitch", "Delay", "Filter", "Cross", "Depth", "Width"];
    private static readonly string[] RingShortNames = ["Pitch", "Delay", "Filt", "Cross", "Depth", "Width"];

    // The init patch's rings, as (position, spread) in ring coordinates: pitches fan upward from
    // the played note, cutoffs open upward from the middle of the range, every delay sits at its
    // shortest, each voice listens to its next neighbour, and the voices cover the middle half of
    // the stereo field.
    private static readonly float[] DefaultRingPosition = [0.5f, 0f, 0.7f, 0f, 0.2f, 0.25f];
    private static readonly float[] DefaultRingSpread = [0.25f, 0f, 0.2f, 0f, 0.2f, 0.5f];

    // The init patch's markers: evenly round a circle of radius 0.35 about the field's centre,
    // voice 1 at the top, clockwise. Literals rather than computed, so a default is the same
    // number on every machine.
    private static readonly float[] DefaultVoiceX = [0.5f, 0.7475f, 0.85f, 0.7475f, 0.5f, 0.2525f, 0.15f, 0.2525f];
    private static readonly float[] DefaultVoiceY = [0.85f, 0.7475f, 0.5f, 0.2525f, 0.15f, 0.2525f, 0.5f, 0.7475f];

    public static readonly IReadOnlyList<ParamInfo> All = Build();

    public static int Count => All.Count;

    public static ParamInfo Get(ParamId id) => All[(int)id];

    /// <summary>The group's name where a plugin host lists parameters (VST2 categories, VST3 units).</summary>
    public static string GroupName(ParamGroup group) => group switch
    {
        ParamGroup.Rings => "Rings",
        ParamGroup.Field => "Field",
        ParamGroup.Voice => "Voice",
        ParamGroup.Envelope => "Envelope",
        ParamGroup.Scale => "Scale",
        ParamGroup.Reverb => "Reverb",
        ParamGroup.Output => "Output",
        ParamGroup.Drift => "Drift",
        ParamGroup.Randomize => "Randomize",
        ParamGroup.Performance => "Performance",
        _ => group.ToString(),
    };

    /// <summary>A parameter by its <see cref="ParamId"/> name or its display name, ignoring case.</summary>
    public static ParamInfo? Find(string name)
    {
        foreach (var info in All)
        {
            if (string.Equals(info.Id.ToString(), name, StringComparison.OrdinalIgnoreCase) || string.Equals(info.Name, name, StringComparison.OrdinalIgnoreCase))
                return info;
        }

        return null;
    }

    public static float[] CreateDefaults()
    {
        var values = new float[All.Count];
        for (var i = 0; i < values.Length; i++)
            values[i] = All[i].Default;

        return values;
    }

    public static ParamId Ring(RingId ring, RingPart part) => ParamId.PitchPosition + (int)ring * RingPartCount + (int)part;

    /// <param name="voice">0 = voice 1 … 7 = voice 8.</param>
    public static ParamId Voice(int voice, VoiceAxis axis) => ParamId.Voice1X + voice * VoiceAxisCount + (int)axis;

    private static IReadOnlyList<ParamInfo> Build()
    {
        var ids = Enum.GetValues<ParamId>();
        var rows = new List<ParamInfo>(ids.Length);

        var targetMax = ids.Length;   // 0 = none, k = ParamId k-1; a target list can only grow, like the enum

        for (var r = 0; r < RingCount; r++)
        {
            var ring = (RingId)r;
            rows.Add(Linear(Ring(ring, RingPart.Position), ParamGroup.Rings, $"{RingNames[r]} Position", $"{RingShortNames[r]}Pos", 0f, 1f, DefaultRingPosition[r], Units.Percent));
            rows.Add(Linear(Ring(ring, RingPart.Spread), ParamGroup.Rings, $"{RingNames[r]} Spread", $"{RingShortNames[r]}Spr", -1f, 1f, DefaultRingSpread[r], Units.Percent));
        }

        for (var v = 0; v < VoiceCount; v++)
        {
            rows.Add(Linear(Voice(v, VoiceAxis.X), ParamGroup.Field, $"Voice {v + 1} X", $"V{v + 1} X", 0f, 1f, DefaultVoiceX[v], Units.Percent, ParamFlags.Drift));
            rows.Add(Linear(Voice(v, VoiceAxis.Y), ParamGroup.Field, $"Voice {v + 1} Y", $"V{v + 1} Y", 0f, 1f, DefaultVoiceY[v], Units.Percent, ParamFlags.Drift));
        }

        rows.Add(Linear(ParamId.PulseWidth, ParamGroup.Voice, "Pulse Width", "PulseWid", 0.05f, 0.95f, 0.5f, Units.Percent));
        rows.Add(Linear(ParamId.Resonance, ParamGroup.Voice, "Resonance", "Reso", 0f, 1f, 0.1f, Units.None));
        rows.Add(Linear(ParamId.DelayFeedback, ParamGroup.Voice, "Delay Feedback", "DelayFB", 0f, 0.99f, 0f, Units.None));

        rows.Add(Log(ParamId.Attack, ParamGroup.Envelope, "Attack", "Attack", 0.001f, 10f, 0.005f, Units.Seconds));
        rows.Add(Log(ParamId.Decay, ParamGroup.Envelope, "Decay", "Decay", 0.001f, 10f, 0.3f, Units.Seconds));
        rows.Add(Linear(ParamId.Sustain, ParamGroup.Envelope, "Sustain", "Sustain", 0f, 1f, 0.8f, Units.Percent));
        rows.Add(Log(ParamId.Release, ParamGroup.Envelope, "Release", "Release", 0.001f, 30f, 1.5f, Units.Seconds));
        rows.Add(Linear(ParamId.Glide, ParamGroup.Envelope, "Glide", "Glide", 0f, 5f, 0.1f, Units.Seconds));
        rows.Add(Toggle(ParamId.Hold, ParamGroup.Envelope, "Hold", "Hold", false));
        rows.Add(Integer(ParamId.BendRange, ParamGroup.Envelope, "Bend Range", "Bend", 0, 24, 2, Units.Semitones));

        rows.Add(Choice(ParamId.ScaleRoot, ParamGroup.Scale, "Root", "Root", RootNotes, 0));
        rows.Add(Choice(ParamId.Scale, ParamGroup.Scale, "Scale", "Scale", Scales, 0));
        rows.Add(Linear(ParamId.TuningA4, ParamGroup.Scale, "A4", "A4", 415f, 466f, 440f, Units.Hertz));

        rows.Add(Linear(ParamId.ReverbSize, ParamGroup.Reverb, "Reverb Size", "Rv Size", 0f, 1f, 0.6f, Units.Percent));
        rows.Add(Linear(ParamId.ReverbDecay, ParamGroup.Reverb, "Reverb Decay", "Rv Decay", 0f, 1f, 0.6f, Units.Percent));
        rows.Add(Linear(ParamId.ReverbLean, ParamGroup.Reverb, "Reverb Lean", "Rv Lean", -1f, 1f, 0f, Units.Percent));
        rows.Add(Linear(ParamId.ReverbDiffuse, ParamGroup.Reverb, "Reverb Diffuse", "Rv Diff", 0f, 1f, 0.75f, Units.Percent));
        rows.Add(Linear(ParamId.ReverbColor, ParamGroup.Reverb, "Reverb Color", "Rv Color", 0f, 1f, 0.5f, Units.Percent));
        rows.Add(Linear(ParamId.ReverbWander, ParamGroup.Reverb, "Reverb Wander", "Rv Wandr", 0f, 1f, 0.2f, Units.Percent));
        rows.Add(Linear(ParamId.ReverbMix, ParamGroup.Reverb, "Reverb Mix", "Rv Mix", 0f, 1f, 0.3f, Units.Percent));

        rows.Add(Linear(ParamId.EqLow, ParamGroup.Output, "EQ Low", "EQ Low", -12f, 12f, 0f, Units.Decibels));
        rows.Add(Linear(ParamId.EqHigh, ParamGroup.Output, "EQ High", "EQ High", -12f, 12f, 0f, Units.Decibels));
        rows.Add(Linear(ParamId.Volume, ParamGroup.Output, "Volume", "Volume", Units.SilenceDb, 6f, 0f, Units.Decibels));
        rows.Add(Toggle(ParamId.Mute, ParamGroup.Output, "Mute", "Mute", false));

        rows.Add(Toggle(ParamId.DriftOn, ParamGroup.Drift, "Drift On", "Drift On", false));
        rows.Add(Log(ParamId.DriftRate, ParamGroup.Drift, "Drift Rate", "DriftRte", 0.1f, 10f, 1f, Units.Multiplier));
        rows.Add(Linear(ParamId.DriftDistance, ParamGroup.Drift, "Drift Distance", "DriftDst", 0f, 1f, 0.3f, Units.Percent));
        rows.Add(Trigger(ParamId.DriftRestart, ParamGroup.Drift, "Drift Restart", "DriftRst"));

        // A seed of 0 rolls a new patch every time; any other number makes the roll repeatable.
        rows.Add(Trigger(ParamId.Randomize, ParamGroup.Randomize, "Randomize", "Random"));
        rows.Add(Choice(ParamId.RandomizeScope, ParamGroup.Randomize, "Randomize Scope", "RndScope", RandomizeScopes, 0));
        rows.Add(Linear(ParamId.RandomizeAmount, ParamGroup.Randomize, "Randomize Amount", "RndAmt", 0f, 1f, 1f, Units.Percent));
        rows.Add(Integer(ParamId.RandomizeSeed, ParamGroup.Randomize, "Randomize Seed", "RndSeed", 0, MaxSeed, 0, Units.None));

        // The wheel moves one parameter between Min and Max of that parameter's normalized range.
        rows.Add(Linear(ParamId.VelocityDepth, ParamGroup.Performance, "Velocity Depth", "VelDepth", 0f, 1f, 0f, Units.Percent));
        rows.Add(Integer(ParamId.WheelTarget, ParamGroup.Performance, "Wheel Target", "Whl Targ", 0, targetMax, 0, Units.Target));
        rows.Add(Linear(ParamId.WheelMin, ParamGroup.Performance, "Wheel Min", "Whl Min", 0f, 1f, 0f, Units.Percent));
        rows.Add(Linear(ParamId.WheelMax, ParamGroup.Performance, "Wheel Max", "Whl Max", 0f, 1f, 1f, Units.Percent));

        if (rows.Count != ids.Length)
            throw new InvalidOperationException($"ParameterTable has {rows.Count} rows but ParamId has {ids.Length} members.");

        for (var i = 0; i < rows.Count; i++)
        {
            if ((int)rows[i].Id != i)
                throw new InvalidOperationException($"ParameterTable row {i} is {rows[i].Id}, expected {(ParamId)i}: the table and the enum are out of step.");
        }

        return rows;
    }

    private static ParamInfo Linear(ParamId id, ParamGroup group, string name, string shortName, float min, float max, float defaultValue, string unit, ParamFlags flags = ParamFlags.None) =>
        new(id, group, name, shortName, ParamKind.Continuous, ParamScale.Linear, min, max, defaultValue, unit, null, flags);

    private static ParamInfo Log(ParamId id, ParamGroup group, string name, string shortName, float min, float max, float defaultValue, string unit, ParamFlags flags = ParamFlags.None) =>
        new(id, group, name, shortName, ParamKind.Continuous, ParamScale.Logarithmic, min, max, defaultValue, unit, null, flags);

    private static ParamInfo Integer(ParamId id, ParamGroup group, string name, string shortName, int min, int max, int defaultValue, string unit, ParamFlags flags = ParamFlags.None) =>
        new(id, group, name, shortName, ParamKind.Integer, ParamScale.Linear, min, max, defaultValue, unit, null, flags);

    private static ParamInfo Toggle(ParamId id, ParamGroup group, string name, string shortName, bool defaultOn, ParamFlags flags = ParamFlags.None) =>
        new(id, group, name, shortName, ParamKind.Toggle, ParamScale.Linear, 0f, 1f, defaultOn ? 1f : 0f, Units.None, null, flags);

    private static ParamInfo Choice(ParamId id, ParamGroup group, string name, string shortName, IReadOnlyList<string> choices, int defaultIndex, ParamFlags flags = ParamFlags.None) =>
        new(id, group, name, shortName, ParamKind.Choice, ParamScale.Linear, 0f, choices.Count - 1, defaultIndex, Units.None, choices, flags);

    private static ParamInfo Trigger(ParamId id, ParamGroup group, string name, string shortName, ParamFlags flags = ParamFlags.None) =>
        new(id, group, name, shortName, ParamKind.Trigger, ParamScale.Linear, 0f, 1f, 0f, Units.None, null, flags);
}
