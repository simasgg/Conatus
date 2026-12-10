using System.Globalization;
using Conatus.Engine.Playing;
using Conatus.Engine.Recording;

namespace Conatus.Standalone;

/// <summary>
/// The command line. With nothing, the instrument's window opens. <c>--smoke</c> closes it
/// again by itself; <c>--selftest</c> also works every control of the developer panel first and
/// prints what it found, and <c>--screenshot</c> saves a picture of each of its pages.
/// <c>--preset</c> loads a file or a preset's name at the start.
/// <c>--bounce</c> and <c>--record</c> run with no window: a render to a file, or the configured
/// device played for a while into a WAV with its overruns and dropped frames counted - so what
/// a phase promises of the standalone can be shown from a script. Both play one note,
/// <c>--note</c>. Reading the arguments never throws: one that is wrong ends up in
/// <see cref="Error"/>.
/// </summary>
internal sealed class LaunchOptions
{
    private const string Usage = "Options: --smoke, --selftest, --screenshot <folder>, --preset <file|name>, --bounce <wav> [--minutes n] [--rate hz] [--float|--pcm24] [--seed n] [--note n] [--tail s], --record <wav> [--seconds n] [--rate hz] [--exclusive|--shared] [--latency ms] [--float|--pcm24] [--seed n] [--note n].";

    public bool Smoke { get; private set; }

    /// <summary>With the window: work every row of the developer panel, print the report, then close (so it is a smoke run too).</summary>
    public bool SelfTest { get; private set; }

    /// <summary>With the window: save a picture of every page of the developer panel into this folder, then close (so it is a smoke run too).</summary>
    public string? ScreenshotFolder { get; private set; }

    public string? PresetPath { get; private set; }

    public string? BouncePath { get; private set; }

    public string? RecordPath { get; private set; }

    public double Minutes { get; private set; } = 1.0;

    public double Seconds { get; private set; } = 30.0;

    public int SampleRate { get; private set; }

    public WavSampleFormat? Format { get; private set; }

    /// <summary>Rolls a patch from this seed, with the scope and the amount the patch holds, and starts the engine from it.</summary>
    public ulong? Seed { get; private set; }

    /// <summary>The key a bounce or a headless recording holds, as a MIDI note number; null is the engine's own note.</summary>
    public int? Note { get; private set; }

    /// <summary>How long before the end a bounce lets its note go; null is as long as the patch needs to die away.</summary>
    public double? TailSeconds { get; private set; }

    /// <summary>For a headless recording, in place of the saved device settings: the WASAPI share mode and the buffer length.</summary>
    public bool? Exclusive { get; private set; }

    public int? LatencyMs { get; private set; }

    public string? Error { get; private set; }

    public static LaunchOptions Parse(string[] args)
    {
        var options = new LaunchOptions();
        var inv = CultureInfo.InvariantCulture;
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            var hasValue = i + 1 < args.Length;
            try
            {
                if (Is(a, "--smoke"))
                {
                    options.Smoke = true;
                }
                else if (Is(a, "--selftest"))
                {
                    options.SelfTest = true;
                    options.Smoke = true;
                }
                else if (Is(a, "--screenshot") && hasValue)
                {
                    options.ScreenshotFolder = args[++i];
                    options.Smoke = true;
                }
                else if (Is(a, "--preset") && hasValue)
                {
                    options.PresetPath = args[++i];
                }
                else if (Is(a, "--bounce") && hasValue)
                {
                    options.BouncePath = args[++i];
                }
                else if (Is(a, "--record") && hasValue)
                {
                    options.RecordPath = args[++i];
                }
                else if (Is(a, "--minutes") && hasValue)
                {
                    options.Minutes = double.Parse(args[++i], inv);
                }
                else if (Is(a, "--seconds") && hasValue)
                {
                    options.Seconds = double.Parse(args[++i], inv);
                }
                else if (Is(a, "--rate") && hasValue)
                {
                    options.SampleRate = int.Parse(args[++i], inv);
                }
                else if (Is(a, "--seed") && hasValue)
                {
                    options.Seed = ulong.Parse(args[++i], inv);
                }
                else if (Is(a, "--tail") && hasValue)
                {
                    options.TailSeconds = double.Parse(args[++i], inv);
                }
                else if (Is(a, "--note") && hasValue)
                {
                    if (NoteNames.TryParse(args[++i], out var note))
                        options.Note = note;
                    else
                        options.Error = $"--note takes a MIDI note number or a name such as C3 or F#2, not '{args[i]}'.";
                }
                else if (Is(a, "--float"))
                {
                    options.Format = WavSampleFormat.Float32;
                }
                else if (Is(a, "--pcm24"))
                {
                    options.Format = WavSampleFormat.Pcm24;
                }
                else if (Is(a, "--exclusive"))
                {
                    options.Exclusive = true;
                }
                else if (Is(a, "--shared"))
                {
                    options.Exclusive = false;
                }
                else if (Is(a, "--latency") && hasValue)
                {
                    options.LatencyMs = int.Parse(args[++i], inv);
                }
                else
                {
                    options.Error = $"Unknown argument '{a}'. {Usage}";
                }
            }
            catch (FormatException)
            {
                options.Error = $"'{args[i]}' is not a valid value for {a}.";
            }
            catch (OverflowException)
            {
                options.Error = $"'{args[i]}' is out of range for {a}.";
            }

            if (options.Error is not null)
                return options;
        }

        if (!(options.Minutes > 0) || !(options.Seconds > 0) || options.SampleRate < 0 || options.TailSeconds < 0)
            options.Error = "--minutes and --seconds must be positive; --rate and --tail cannot be negative.";

        return options;
    }

    private static bool Is(string arg, string name) => arg.Equals(name, StringComparison.OrdinalIgnoreCase);
}
