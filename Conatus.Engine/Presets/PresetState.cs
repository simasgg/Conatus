using System.Text.Json.Serialization;

namespace Conatus.Engine.Presets;

/// <summary>
/// Everything a patch is, as plain data for JSON: the parameter values keyed by their
/// <c>ParamId</c> names, the seed the engine starts its random sources from, the scale read from
/// a Scala file if there is one, and which parameters the randomizer is to leave alone. A panel
/// preset, a host project's state and a plugin's chunk are all this one shape.
///
/// <para>
/// It is made to survive the instrument changing. A parameter that a file does not name takes
/// its default, so a preset written before a parameter existed still loads; a name the table
/// does not know is passed over, so a newer preset loads in an older build. <see cref="Version"/>
/// is raised only when the shape itself changes, and <see cref="PresetIo"/> brings older files
/// up to it; a field added with an empty default needs no new version.
/// </para>
/// </summary>
public sealed class PresetState
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public Dictionary<string, float> Parameters { get; set; } = new();

    public ulong Seed { get; set; } = 1;

    public ScaleState? UserScale { get; set; }

    public List<string> Locked { get; set; } = [];
}

/// <summary>A scale as a preset holds it: the pitches of one period in cents above the first, and the period.</summary>
public sealed class ScaleState
{
    public string Name { get; set; } = "";

    public float[] DegreesCents { get; set; } = [];

    public float PeriodCents { get; set; } = 1200f;
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PresetState))]
internal partial class PresetJsonContext : JsonSerializerContext
{
}
