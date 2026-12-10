using System.Text.Json;
using System.Text.Json.Serialization;
using Conatus.Engine.Recording;

namespace Conatus.Standalone.Audio;

public enum OutputApi
{
    Wasapi,
    Asio,
}

/// <summary>
/// What the standalone remembers from one run to the next - the output device, its rate and
/// buffer, the MIDI port, the record format and folder, whether the limiter is on - as a JSON
/// file in the user's application-data folder. It is the setup, not the sound: no preset holds
/// any of it. Loading never fails: a file that is missing or damaged gives the defaults, which
/// open the system's default WASAPI output at its own rate with no MIDI port.
/// </summary>
internal sealed class HostSettings
{
    public OutputApi Api { get; set; } = OutputApi.Wasapi;

    /// <summary>The WASAPI endpoint's ID or the ASIO driver's name; null is the system's default output (WASAPI) or the first driver (ASIO).</summary>
    public string? OutputDevice { get; set; }

    public bool Exclusive { get; set; }

    /// <summary>The sample rate to run at; 0 is the device's own.</summary>
    public int SampleRate { get; set; }

    /// <summary>The WASAPI buffer length; an ASIO driver uses its own buffer size.</summary>
    public int LatencyMs { get; set; } = 20;

    /// <summary>The MIDI input port's product name, or null for none.</summary>
    public string? MidiDevice { get; set; }

    public bool KeyboardMidi { get; set; } = true;

    /// <summary>The limiter at the end of the chain. On unless the player switches it off.</summary>
    public bool Limiter { get; set; } = true;

    public WavSampleFormat RecordFormat { get; set; } = WavSampleFormat.Pcm24;

    public string? RecordFolder { get; set; }

    public string? LastPresetFolder { get; set; }

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Conatus");

    public static string FilePath => Path.Combine(Folder, "settings.json");

    [JsonIgnore]
    public string EffectiveRecordFolder => string.IsNullOrWhiteSpace(RecordFolder) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Conatus", "Recordings") : RecordFolder;

    public static HostSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJsonContext.Default.HostSettings) ?? new HostSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return new HostSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, SettingsJsonContext.Default.HostSettings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public HostSettings Clone() => (HostSettings)MemberwiseClone();

    public void CopyFrom(HostSettings other)
    {
        Api = other.Api;
        OutputDevice = other.OutputDevice;
        Exclusive = other.Exclusive;
        SampleRate = other.SampleRate;
        LatencyMs = other.LatencyMs;
        MidiDevice = other.MidiDevice;
        KeyboardMidi = other.KeyboardMidi;
        Limiter = other.Limiter;
        RecordFormat = other.RecordFormat;
        RecordFolder = other.RecordFolder;
        LastPresetFolder = other.LastPresetFolder;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(HostSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext
{
}
