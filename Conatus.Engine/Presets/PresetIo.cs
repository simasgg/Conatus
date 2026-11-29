using System.Text.Json;
using System.Text.Json.Nodes;

namespace Conatus.Engine.Presets;

/// <summary>
/// Reads and writes <c>.conatus</c> files - JSON, through a source-generated serializer - and
/// lists the presets of a folder. Reading goes through a JSON tree first, so a file of an older
/// version can be brought up to date field by field before it becomes a <see cref="PresetState"/>.
/// Whatever is wrong with a text - not JSON, not an object, a field of the wrong kind, a version
/// from the future, a scale with no period - it is refused with a <see cref="FormatException"/>
/// that says why, before anything of it has been used: an unreadable file changes nothing.
/// </summary>
public static class PresetIo
{
    public const string Extension = ".conatus";

    public static string Serialize(PresetState state) => JsonSerializer.Serialize(state, PresetJsonContext.Default.PresetState);

    public static PresetState Deserialize(string json)
    {
        PresetState? state;
        try
        {
            var node = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("A preset must be a JSON object.");
            var version = node["Version"]?.GetValue<int>() ?? 0;
            if (version > PresetState.CurrentVersion)
                throw new FormatException($"Preset version {version} is newer than this build understands ({PresetState.CurrentVersion}).");

            Migrate(node, version);
            state = node.Deserialize(PresetJsonContext.Default.PresetState);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new FormatException($"The preset could not be read: {e.Message}", e);
        }

        if (state is null)
            throw new FormatException("The preset could not be read.");

        // A field written as null reads as none.
        state.Name ??= "";
        state.Parameters ??= new Dictionary<string, float>();
        state.Locked ??= [];
        if (state.UserScale is { } scale)
        {
            scale.Name ??= "";
            scale.DegreesCents ??= [];
            if (!(scale.PeriodCents > 0f) || !float.IsFinite(scale.PeriodCents))
                throw new FormatException("The preset's scale has no period to repeat at.");
        }

        return state;
    }

    public static void Save(PresetState state, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
        File.WriteAllText(path, Serialize(state));
    }

    /// <summary>Reads a preset file. One that holds no name is called after its file.</summary>
    public static PresetState Load(string path)
    {
        var state = Deserialize(File.ReadAllText(path));
        if (string.IsNullOrWhiteSpace(state.Name))
            state.Name = Path.GetFileNameWithoutExtension(path);

        return state;
    }

    /// <summary>The presets in a folder and its subfolders, each subfolder a family: the folder's own first, then family by family, by name within each.</summary>
    public static IReadOnlyList<PresetInfo> Scan(string folder)
    {
        if (!Directory.Exists(folder))
            return [];

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };

        return Directory.EnumerateFiles(folder, "*" + Extension, options)
            .Select(path => new PresetInfo(Path.GetFileNameWithoutExtension(path), path, FamilyOf(folder, path)))
            .OrderBy(info => info.Family, StringComparer.OrdinalIgnoreCase)
            .ThenBy(info => info.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>The subfolder a preset sits in relative to its bank, with '/' between levels; empty at the root.</summary>
    private static string FamilyOf(string folder, string path)
    {
        var relative = Path.GetRelativePath(folder, Path.GetDirectoryName(path) ?? folder);

        return relative == "." ? "" : relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>Brings an older preset up to date in place; one with no version field is taken as the first format.</summary>
    private static void Migrate(JsonObject node, int version)
    {
        if (version < 1)
            node["Version"] = 1;
    }
}

/// <param name="Family">The subfolder of its bank the preset sits in ('/' between levels), empty at the bank's root.</param>
public sealed record PresetInfo(string Name, string Path, string Family = "");
