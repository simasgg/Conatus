using Conatus.Engine.Parameters;

namespace Conatus.Engine.Mapping;

/// <summary>
/// What <see cref="RingMapper"/> makes of the rings and the markers: for each of the eight voices
/// a pitch, a delay time, a cutoff, a voice to listen to and a place between left and right, and
/// for all of them together the two modulation depths. It is a plain holder that the engine keeps
/// one of and the mapper fills at every control tick, so mapping allocates nothing.
/// </summary>
public sealed class VoiceMap
{
    /// <summary>Each voice's pitch in semitones from the played note, before it is brought onto the scale.</summary>
    public float[] Semitones { get; } = new float[ParameterTable.VoiceCount];

    public float[] DelaySeconds { get; } = new float[ParameterTable.VoiceCount];

    public float[] CutoffHz { get; } = new float[ParameterTable.VoiceCount];

    /// <summary>The voice each voice listens to, 0 = voice 1. Never the voice itself.</summary>
    public int[] Source { get; } = new int[ParameterTable.VoiceCount];

    /// <summary>-1 left, 0 centre, +1 right.</summary>
    public float[] Pan { get; } = new float[ParameterTable.VoiceCount];

    /// <summary>How far a voice's pitch follows its source, 0-1: an index, a ratio of the pitch.</summary>
    public float FmDepth { get; set; }

    /// <summary>How far a voice's level follows its source, 0-1.</summary>
    public float AmDepth { get; set; }
}
