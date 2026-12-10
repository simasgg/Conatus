using System.Diagnostics;
using Conatus.Dsp.Reverb;
using Conatus.Dsp.Voices;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;
using Conatus.Engine.Presets;
using NAudio.Wave;

namespace Conatus.Engine.Recording;

/// <summary>What a bounce plays and how, beside the patch itself.</summary>
public sealed record BounceOptions
{
    /// <summary>The key that is held, as a MIDI note number.</summary>
    public int Note { get; init; } = ConatusEngine.DefaultNote;

    /// <summary>How long before the end of the file the note is let go, in seconds; 0 holds it to the end.</summary>
    public double TailSeconds { get; init; }

    public bool Limiter { get; init; } = true;

    public PickMode Pick { get; init; } = PickMode.Projected;

    public ModulationTap Tap { get; init; } = ModulationTap.Voice;
}

/// <param name="LimiterReductionDb">The most the limiter held the sound down, in decibels; 0 when it never had to.</param>
/// <param name="NonFiniteSamples">Samples that were not finite numbers. With the limiter on there are none: it lets them out as silence.</param>
public sealed record OfflineRenderResult(string Path, long Frames, int SampleRate, float Peak, float LimiterReductionDb, long NonFiniteSamples, TimeSpan Elapsed)
{
    public double Seconds => Frames / (double)SampleRate;

    /// <summary>How many seconds of sound were rendered in one second of the clock.</summary>
    public double RealTimeFactor => Elapsed.TotalSeconds > 0 ? Seconds / Elapsed.TotalSeconds : 0;
}

/// <summary>
/// The bounce: a patch rendered to a WAV file faster than it can be played, on whatever thread
/// calls it and in an engine of its own, so the instrument that is sounding is left alone.
///
/// <para>
/// With no key down the instrument is silent, so a bounce plays one note. The engine first runs
/// for <see cref="RunUpSeconds"/> with its gate closed, tuned to that note already, so every
/// voice's delay line holds what it would on an instrument that has been standing ready. The
/// key goes down on the file's first sample: the file begins with the attack. It comes up
/// <see cref="BounceOptions.TailSeconds"/> before the end, and Hold is switched off with it,
/// so the release and the room's tail are in the file; the last hundredth of a second is faded
/// in any case, for a note still sounding when the file is over.
/// </para>
///
/// <para>
/// The render starts from the patch's own seed and the note's two moments end a block, so a
/// bounce is the same file every time and whatever block size it is cut into. A length that
/// does not fit one WAV is refused before a sample is rendered, and a cancelled bounce leaves
/// no file behind.
/// </para>
/// </summary>
public static class OfflineRenderer
{
    public const int DefaultBlockSize = 4096;

    /// <summary>How long the engine runs, unheard, before the file begins.</summary>
    public const double RunUpSeconds = 2.0;

    private const double FadeSeconds = 0.01;
    private const int Velocity = 100;

    /// <summary>
    /// The time a patch needs to die away once its note is let go, in whole seconds: its
    /// release, and with a room in the sound the room's own tail.
    /// </summary>
    public static double SuggestedTailSeconds(ParameterBank bank)
    {
        var seconds = (double)bank.Get(ParamId.Release);
        if (bank.Get(ParamId.ReverbMix) > 0f)
            seconds += PlateReverb.DecaySeconds(bank.Get(ParamId.ReverbDecay)) * PlateReverb.SizeScale(bank.Get(ParamId.ReverbSize));

        return Math.Ceiling(seconds);
    }

    public static OfflineRenderResult Render(PresetState state, string path, double seconds, int sampleRate, WavSampleFormat format, BounceOptions? options = null, IProgress<float>? progress = null, CancellationToken cancellation = default, int blockSize = DefaultBlockSize)
    {
        if (!(seconds > 0))
            throw new ArgumentOutOfRangeException(nameof(seconds));

        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));

        // Refused before a sample is rendered: the writer would only fail at the 4 GB mark, far into the render.
        var maxSeconds = WavSamples.MaxSeconds(format, sampleRate);
        if (seconds > maxSeconds)
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, $"A WAV in this format holds at most {Math.Floor(maxSeconds / 60.0)} minutes at {sampleRate} Hz (4 GB).");

        options ??= new BounceOptions();
        blockSize = Math.Max(1, blockSize);
        var note = Math.Clamp(options.Note, 0, 127);
        var engine = new ConatusEngine { Pick = options.Pick, Tap = options.Tap, LimiterOn = options.Limiter };
        engine.ApplyPreset(state);

        // The run-up is silent whatever the patch: Hold waits for the file to begin. A key
        // pressed and let go at once opens nothing, and leaves the voices tuned to its note.
        var bank = engine.Parameters;
        var hold = bank.GetBool(ParamId.Hold);
        bank.Set(ParamId.Hold, false);
        engine.Midi.NoteOn(note, Velocity);
        engine.Midi.NoteOff(note);
        engine.Prepare(sampleRate, blockSize);
        engine.Reset(state.Seed);

        var fullPath = Path.GetFullPath(path);
        var folder = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(folder))
            Directory.CreateDirectory(folder);

        var total = (long)(seconds * sampleRate);
        var tail = (long)(Math.Clamp(options.TailSeconds, 0.0, seconds) * sampleRate);
        var release = tail > 0 ? total - tail : long.MaxValue;
        var fade = Math.Min(total, (long)(FadeSeconds * sampleRate));
        var fadeStart = total - fade;
        var left = new float[blockSize];
        var right = new float[blockSize];
        var interleaved = new float[blockSize * WavSamples.Channels];
        var bytes = new byte[interleaved.Length * 4];
        var peak = 0f;
        var heldDown = 0f;
        var nonFinite = 0L;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var writer = new WaveFileWriter(fullPath, WavSamples.WaveFormatFor(format, sampleRate));

            // A whole number of control ticks, so the key lands on the file's first sample.
            var runUp = (long)(RunUpSeconds * sampleRate) / ConatusEngine.ControlInterval * ConatusEngine.ControlInterval;
            for (var remaining = runUp; remaining > 0; remaining -= blockSize)
            {
                cancellation.ThrowIfCancellationRequested();
                engine.Process(left, right, (int)Math.Min(blockSize, remaining));
            }

            bank.Set(ParamId.Hold, hold);
            engine.Midi.NoteOn(note, Velocity);

            var position = 0L;
            var nextReport = 0L;
            var reportStep = Math.Max(1, total / 200);
            while (position < total)
            {
                cancellation.ThrowIfCancellationRequested();
                if (position == release)
                {
                    engine.Midi.NoteOff(note);
                    bank.Set(ParamId.Hold, false);
                }

                // A block ends where the note does, so the note ends on the same sample in any block size.
                var count = (int)Math.Min(blockSize, total - position);
                if (position < release)
                    count = (int)Math.Min(count, release - position);

                engine.Process(left, right, count);
                heldDown = MathF.Max(heldDown, engine.LimiterReductionDb);
                for (int i = 0, j = 0; i < count; i++, j += 2)
                {
                    var l = left[i];
                    var r = right[i];
                    if (!float.IsFinite(l) || !float.IsFinite(r))
                        nonFinite++;

                    var at = position + i;
                    if (at >= fadeStart)
                    {
                        var gain = (float)(0.5 + 0.5 * Math.Cos(Math.PI * (at - fadeStart + 0.5) / fade));
                        l *= gain;
                        r *= gain;
                    }

                    interleaved[j] = l;
                    interleaved[j + 1] = r;
                    var a = MathF.Abs(l);
                    if (a > peak)
                        peak = a;

                    a = MathF.Abs(r);
                    if (a > peak)
                        peak = a;
                }

                writer.Write(bytes, 0, WavSamples.Convert(interleaved.AsSpan(0, count * 2), format, bytes));
                position += count;
                if (progress is not null && position >= nextReport)
                {
                    progress.Report((float)(position / (double)total));
                    nextReport = position + reportStep;
                }
            }
        }
        catch (OperationCanceledException)
        {
            TryDelete(fullPath);
            throw;
        }

        stopwatch.Stop();
        progress?.Report(1f);

        return new OfflineRenderResult(fullPath, total, sampleRate, peak, heldDown, nonFinite, stopwatch.Elapsed);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
