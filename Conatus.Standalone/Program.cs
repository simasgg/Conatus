using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using Conatus.Engine;
using Conatus.Engine.Parameters;
using Conatus.Engine.Playing;
using Conatus.Engine.Presets;
using Conatus.Engine.Recording;
using Conatus.Standalone.Audio;

namespace Conatus.Standalone;

/// <summary>
/// Entry point of the standalone instrument. Normally it opens <see cref="MainForm"/>: the
/// audio and MIDI host with the developer panel. With <c>--bounce</c> or <c>--record</c> it
/// opens no window and prints to the console it was started from. The garbage collector runs in
/// its sustained-low-latency mode, so a collection never holds the audio thread up for long.
///
/// <para>
/// The exit code says how it went: 0 when all is well, 1 when a recording had overruns or
/// dropped frames, a bounce held a sample that was not a number or the self-test found a row
/// that does not work, 2 for a command line that cannot be read, 3 when a preset or the audio
/// device could not be opened.
/// </para>
/// </summary>
internal static partial class Program
{
    private const int AttachParentProcess = -1;
    private const int Velocity = 100;
    private const int MuteFadeMs = 150;

    [STAThread]
    private static int Main(string[] args)
    {
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;

        var options = LaunchOptions.Parse(args);
        var headless = options.BouncePath is not null || options.RecordPath is not null;
        if (headless || options.SelfTest || options.Error is not null)
            AttachConsole(AttachParentProcess);

        if (options.Error is not null)
        {
            Console.Error.WriteLine(options.Error);
            return 2;
        }

        if (headless)
            return options.BouncePath is not null ? Bounce(options) : RecordHeadless(options);

        ApplicationConfiguration.Initialize();
        using var window = new MainForm(options);
        Application.Run(window);

        return window.ExitCode;
    }

    private static int Bounce(LaunchOptions options)
    {
        var inv = CultureInfo.InvariantCulture;
        var settings = HostSettings.Load();
        var engine = new ConatusEngine();
        var name = LoadPreset(engine, options, out var error);
        if (error is not null)
        {
            Console.Error.WriteLine(error);
            return 3;
        }

        var state = engine.CapturePreset(name);
        if (options.Seed is { } seed)
            state.Seed = seed;

        var rate = options.SampleRate > 0 ? options.SampleRate : settings.SampleRate > 0 ? settings.SampleRate : (int)ConatusEngine.DefaultSampleRate;
        var format = options.Format ?? settings.RecordFormat;
        var seconds = options.Minutes * 60.0;
        var maxMinutes = Math.Floor(WavSamples.MaxSeconds(format, rate) / 60.0);
        if (options.Minutes > maxMinutes)
        {
            Console.Error.WriteLine($"A {format} WAV at {rate} Hz holds at most {maxMinutes.ToString("0", inv)} minutes (4 GB); {options.Minutes.ToString("0.##", inv)} were asked for.");
            return 2;
        }

        // Without --tail: what the patch needs to die away, but never more than half of the file.
        var tail = options.TailSeconds ?? Math.Min(OfflineRenderer.SuggestedTailSeconds(engine.Parameters), seconds / 2.0);
        if (tail >= seconds)
        {
            Console.Error.WriteLine($"--tail {tail.ToString("0.##", inv)} lets the note go before it begins: the file is {seconds.ToString("0.##", inv)} s long.");
            return 2;
        }

        var note = options.Note ?? ConatusEngine.DefaultNote;
        var bounce = new BounceOptions { Note = note, TailSeconds = tail, Limiter = settings.Limiter };
        Console.WriteLine($"Bounce: {name} -> {options.BouncePath}  ({options.Minutes.ToString("0.##", inv)} min @ {rate} Hz, {format}; {NoteNames.Name(note)} held, let go {tail.ToString("0.##", inv)} s before the end)");
        var lastShown = -1;
        var progress = new SynchronousProgress(p =>
        {
            var percent = (int)(p * 100);
            if (percent / 10 != lastShown / 10)
            {
                lastShown = percent;
                Console.Write($"{percent}% ");
            }
        });

        var result = OfflineRenderer.Render(state, options.BouncePath!, seconds, rate, format, bounce, progress);
        var clean = result.NonFiniteSamples == 0;
        var limiter = !settings.Limiter ? "limiter off" : result.LimiterReductionDb > 0f ? $"limiter held it down by up to {result.LimiterReductionDb.ToString("0.0", inv)} dB" : "limiter never reached";
        Console.WriteLine();
        Console.WriteLine($"Wrote : {result.Path}  ({result.Frames} frames, peak {result.Peak.ToString("0.000", inv)}, {limiter})");
        Console.WriteLine($"Time  : {result.Elapsed.TotalSeconds.ToString("0.0", inv)} s, {result.RealTimeFactor.ToString("0.0", inv)}x real time");
        Console.WriteLine($"Health: {result.NonFiniteSamples} samples that were not numbers -> {(clean ? "clean" : "NOT clean")}");

        return clean ? 0 : 1;
    }

    private static int RecordHeadless(LaunchOptions options)
    {
        var inv = CultureInfo.InvariantCulture;
        var settings = HostSettings.Load();
        var engine = new ConatusEngine { LimiterOn = settings.Limiter };
        var name = LoadPreset(engine, options, out var error);
        if (error is not null)
        {
            Console.Error.WriteLine(error);
            return 3;
        }

        if (options.SampleRate > 0)
            settings.SampleRate = options.SampleRate;

        if (options.Exclusive is { } exclusive)
            settings.Exclusive = exclusive;

        if (options.LatencyMs is { } latency)
            settings.LatencyMs = latency;

        if (options.Format is { } format)
            settings.RecordFormat = format;

        // The seed the engine starts from when the stream prepares it.
        if (options.Seed is { } seed)
            engine.Reset(seed);

        using var host = new AudioHost(engine, settings);
        if (!host.Start())
        {
            Console.Error.WriteLine(host.LastError ?? "The audio device could not be started.");
            return 3;
        }

        var note = options.Note ?? ConatusEngine.DefaultNote;
        Console.WriteLine($"Audio : {host.Description}");
        Console.WriteLine($"Patch : {name}, {NoteNames.Name(note)} held");
        var recorder = host.StartRecording(options.RecordPath!);
        engine.Midi.NoteOn(note, Velocity);
        Console.WriteLine($"Record: {recorder.Path}  ({recorder.Format}, {options.Seconds.ToString("0.#", inv)} s)");
        var stopwatch = Stopwatch.StartNew();
        var nextReport = 10.0;
        var peak = 0f;
        var heldDown = 0f;
        while (stopwatch.Elapsed.TotalSeconds < options.Seconds)
        {
            Thread.Sleep(100);
            host.TakePeaks(out var l, out var r);
            peak = MathF.Max(peak, MathF.Max(l, r));
            heldDown = MathF.Max(heldDown, engine.LimiterReductionDb);
            if (stopwatch.Elapsed.TotalSeconds >= nextReport)
            {
                Console.WriteLine(string.Create(inv, $"  {stopwatch.Elapsed.TotalSeconds,6:0} s  load {host.Load * 100,5:0.0} %  overruns {host.Overruns}  dropped {recorder.FramesDropped}  written {recorder.SecondsWritten:0.0} s"));
                nextReport += 10.0;
            }
        }

        // The mute's fade ends the sound, so neither the file nor the speakers end on a step.
        engine.Parameters.Set(ParamId.Mute, true);
        Thread.Sleep(MuteFadeMs);
        var callbacks = host.Callbacks;
        var lastBlock = host.LastBlockFrames;
        var overruns = host.Overruns;
        var startupOverruns = host.StartupOverruns;
        var streamError = host.LastError;
        host.StopRecording();
        host.Stop();
        var clean = recorder.FramesDropped == 0 && overruns == 0 && recorder.Error is null && streamError is null;
        var limiter = !settings.Limiter ? "limiter off" : heldDown > 0f ? $"limiter held it down by up to {heldDown.ToString("0.0", inv)} dB" : "limiter never reached";
        Console.WriteLine($"Done  : {recorder.SecondsWritten.ToString("0.0", inv)} s written, peak {peak.ToString("0.000", inv)}, {limiter}, {callbacks} callbacks, last block {lastBlock} frames");
        Console.WriteLine($"Health: overruns {overruns} (plus {startupOverruns} in the first {EngineProvider.WarmupCallbacks} callbacks), dropped frames {recorder.FramesDropped}{(recorder.Error is null ? "" : ", error: " + recorder.Error.Message)}{(streamError is null ? "" : ", stream: " + streamError)} -> {(clean ? "clean" : "NOT clean")}");

        return clean ? 0 : 1;
    }

    /// <summary>Puts the preset the command line names into the engine, then rolls the patch if a seed was given. Returns the patch's name.</summary>
    private static string LoadPreset(ConatusEngine engine, LaunchOptions options, out string? error)
    {
        error = null;
        var name = "Init";
        if (options.PresetPath is { } presetPath)
        {
            var library = new PresetLibrary();
            var resolved = library.Find(presetPath);
            if (resolved is null)
            {
                error = $"Preset '{presetPath}' not found: it is not a file, and neither the factory bank ({library.FactoryFolder ?? "none found"}) nor {library.UserFolder} has one of that name.";
                return name;
            }

            try
            {
                var state = PresetIo.Load(resolved);
                engine.ApplyPreset(state);
                name = state.Name;
            }
            catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
            {
                error = $"Preset '{presetPath}': {ex.Message}";
                return name;
            }
        }

        if (options.Seed is { } seed)
        {
            Randomizer.Randomize(engine, seed, (RandomizeScope)engine.Parameters.GetInt(ParamId.RandomizeScope), engine.Parameters.Get(ParamId.RandomizeAmount));
            name = options.PresetPath is null ? $"seed {seed}" : $"{name}, seed {seed}";
        }

        return name;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);

    private sealed class SynchronousProgress(Action<float> report) : IProgress<float>
    {
        public void Report(float value) => report(value);
    }
}
