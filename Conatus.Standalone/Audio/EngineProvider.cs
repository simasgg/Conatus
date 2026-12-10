using System.Diagnostics;
using System.Runtime.InteropServices;
using Conatus.Engine;
using Conatus.Engine.Recording;
using NAudio.Wave;

namespace Conatus.Standalone.Audio;

/// <summary>
/// What the output device calls for its next block - the audio thread. It runs the engine,
/// which does not allocate, interleaves the two channels into the device's buffer, keeps the
/// peaks for the meters, hands the block to a recording if one is running, and measures how
/// much of the time it had it used.
///
/// <para>
/// Its buffers are sized when the host configures it, and grow only if a device asks for a
/// larger block than it announced - once, before the stream has settled. The first callback
/// raises the thread's priority and joins the system's "Pro Audio" scheduling class, which the
/// device library's playback thread does not do by itself.
/// </para>
/// </summary>
internal sealed partial class EngineProvider : IWaveProvider
{
    /// <summary>The callbacks at the start of a stream whose overruns are counted apart: the JIT and the device are still settling there.</summary>
    public const int WarmupCallbacks = 64;

    private const int BytesPerFrame = 2 * sizeof(float);
    private const double LoadSmoothing = 0.05;
    private const int WarmBlocks = 8;
    private const int WarmFrames = 512;

    private readonly ConatusEngine engine;
    private float[] left = new float[4096];
    private float[] right = new float[4096];
    private WavRecorder? recorder;
    private double ticksPerFrame = Stopwatch.Frequency / ConatusEngine.DefaultSampleRate;
    private double load;
    private float peakLeft;
    private float peakRight;
    private long overruns;
    private long startupOverruns;
    private long callbacks;
    private int lastBlock;
    private bool boosted;

    public EngineProvider(ConatusEngine engine) => this.engine = engine;

    public WaveFormat WaveFormat { get; private set; } = WaveFormat.CreateIeeeFloatWaveFormat((int)ConatusEngine.DefaultSampleRate, 2);

    public int MaxFrames => left.Length;

    public WavRecorder? Recorder
    {
        get => Volatile.Read(ref recorder);
        set => Volatile.Write(ref recorder, value);
    }

    /// <summary>The share of its time the callback used, smoothed over the last blocks: 1 is all of it.</summary>
    public double Load => Volatile.Read(ref load);

    /// <summary>Callbacks after the first <see cref="WarmupCallbacks"/> that took longer than the sound they made lasts.</summary>
    public long Overruns => Volatile.Read(ref overruns);

    /// <summary>Overruns within the first <see cref="WarmupCallbacks"/> callbacks of the stream.</summary>
    public long StartupOverruns => Volatile.Read(ref startupOverruns);

    public long Callbacks => Volatile.Read(ref callbacks);

    public int LastBlockFrames => Volatile.Read(ref lastBlock);

    /// <summary>The largest sample of each channel since the last call, which starts the count again.</summary>
    public void TakePeaks(out float left, out float right)
    {
        left = Interlocked.Exchange(ref peakLeft, 0f);
        right = Interlocked.Exchange(ref peakRight, 0f);
    }

    /// <summary>Off the audio thread, before the device starts.</summary>
    public void Configure(int sampleRate, int maxFrames)
    {
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
        EnsureCapacity(maxFrames);
        ticksPerFrame = Stopwatch.Frequency / (double)sampleRate;
        load = 0;
        overruns = 0;
        startupOverruns = 0;
        callbacks = 0;
        lastBlock = 0;
        boosted = false;
    }

    /// <summary>
    /// Runs the whole callback path a few times on the calling thread, so the JIT has compiled
    /// it before the device's first callback. Call it before the engine is prepared: preparing
    /// starts the engine afresh, which undoes whatever this moved.
    /// </summary>
    public void Warm()
    {
        EnsureCapacity(WarmFrames);
        var scratch = new byte[WarmFrames * BytesPerFrame];
        var samples = MemoryMarshal.Cast<byte, float>(scratch.AsSpan());
        for (var block = 0; block < WarmBlocks; block++)
        {
            engine.Process(left, right, WarmFrames);
            for (int i = 0, j = 0; i < WarmFrames; i++, j += 2)
            {
                samples[j] = left[i];
                samples[j + 1] = right[i];
            }
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        var frames = count / BytesPerFrame;
        if (frames <= 0)
            return 0;

        if (!boosted)
            Boost();

        var start = Stopwatch.GetTimestamp();
        EnsureCapacity(frames);
        engine.Process(left, right, frames);

        var samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, frames * BytesPerFrame));
        var pl = 0f;
        var pr = 0f;
        for (int i = 0, j = 0; i < frames; i++, j += 2)
        {
            var l = left[i];
            var r = right[i];
            samples[j] = l;
            samples[j + 1] = r;
            var a = l < 0f ? -l : l;
            if (a > pl)
                pl = a;

            a = r < 0f ? -r : r;
            if (a > pr)
                pr = a;
        }

        Recorder?.Push(samples);
        if (pl > Volatile.Read(ref peakLeft))
            Volatile.Write(ref peakLeft, pl);

        if (pr > Volatile.Read(ref peakRight))
            Volatile.Write(ref peakRight, pr);

        var elapsed = Stopwatch.GetTimestamp() - start;
        var budget = frames * ticksPerFrame;
        Volatile.Write(ref load, load + (elapsed / budget - load) * LoadSmoothing);
        if (elapsed > budget)
        {
            if (callbacks < WarmupCallbacks)
                Volatile.Write(ref startupOverruns, startupOverruns + 1);
            else
                Volatile.Write(ref overruns, overruns + 1);
        }

        Volatile.Write(ref callbacks, callbacks + 1);
        Volatile.Write(ref lastBlock, frames);

        return frames * BytesPerFrame;
    }

    private void EnsureCapacity(int frames)
    {
        if (left.Length >= frames)
            return;

        left = new float[frames];
        right = new float[frames];
    }

    private void Boost()
    {
        boosted = true;
        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.Highest;
        }
        catch (ThreadStateException)
        {
        }

        try
        {
            var index = 0u;
            AvSetMmThreadCharacteristics("Pro Audio", ref index);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    [LibraryImport("avrt.dll", EntryPoint = "AvSetMmThreadCharacteristicsW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint AvSetMmThreadCharacteristics(string taskName, ref uint taskIndex);
}
