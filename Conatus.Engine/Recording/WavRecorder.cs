using NAudio.Wave;

namespace Conatus.Engine.Recording;

/// <summary>
/// Records what is heard to a WAV file while it is played, without the audio thread ever
/// waiting for a disk: <see cref="Push(ReadOnlySpan{float})"/> copies the block into a
/// <see cref="SampleRing"/> and returns, and a thread of the recorder's own takes it out again,
/// converts it and writes it. The file's header is brought up to date once a second, so a crash
/// still leaves a file that plays. Only whole frames go into the ring, so the two channels can
/// never slip against each other.
///
/// <para>
/// A ring that is full - the disk stood still for longer than the ring holds - drops frames and
/// counts them in <see cref="FramesDropped"/> rather than hold the audio thread up. A write
/// that fails, or a file that has reached the 4 GB a WAV can hold, ends the recording and shows
/// in <see cref="Error"/>; the file up to there is complete. Disposing stops the thread, writes
/// what is left and closes the file.
/// </para>
/// </summary>
public sealed class WavRecorder : IDisposable
{
    private const int ChunkFrames = 4096;
    private const int FlushIntervalMs = 1000;
    private const int IdleSleepMs = 10;

    private readonly SampleRing ring;
    private readonly WaveFileWriter writer;
    private readonly Thread thread;
    private readonly int channels;
    private readonly long frameLimit;
    private readonly float[] chunk;
    private readonly byte[] bytes;
    private float[] scratch;
    private long framesWritten;
    private long framesDropped;
    private Exception? error;
    private volatile bool stopping;
    private bool disposed;

    public WavRecorder(string path, int sampleRate, WavSampleFormat format, int channels = WavSamples.Channels, float ringSeconds = 4f, int maxBlockFrames = 4096)
        : this(path, sampleRate, format, channels, ringSeconds, maxBlockFrames, null)
    {
    }

    /// <param name="frameLimit">Where the file ends, for a test; null is what a WAV can hold.</param>
    internal WavRecorder(string path, int sampleRate, WavSampleFormat format, int channels, float ringSeconds, int maxBlockFrames, long? frameLimit)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));

        if (channels is < 1 or > 2)
            throw new ArgumentOutOfRangeException(nameof(channels), channels, "The recorder writes mono or stereo.");

        Path = System.IO.Path.GetFullPath(path);
        SampleRate = sampleRate;
        Format = format;
        this.channels = channels;
        this.frameLimit = frameLimit ?? WavSamples.MaxFrames(format, channels);
        ring = new SampleRing((int)(Math.Max(0.1f, ringSeconds) * sampleRate * channels));
        scratch = new float[Math.Max(1, maxBlockFrames) * channels];
        chunk = new float[ChunkFrames * channels];
        bytes = new byte[chunk.Length * 4];

        var folder = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(folder))
            Directory.CreateDirectory(folder);

        writer = new WaveFileWriter(Path, WavSamples.WaveFormatFor(format, sampleRate, channels));
        thread = new Thread(Run) { Name = "Conatus WAV writer", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    public string Path { get; }

    public int SampleRate { get; }

    public WavSampleFormat Format { get; }

    public long FramesWritten => Volatile.Read(ref framesWritten);

    public long FramesDropped => Volatile.Read(ref framesDropped);

    public double SecondsWritten => FramesWritten / (double)SampleRate;

    /// <summary>Set by the writer thread when the file could not be written; what is pushed after that is ignored.</summary>
    public Exception? Error => Volatile.Read(ref error);

    public bool IsRecording => !stopping;

    /// <summary>Audio thread: queues one interleaved block; never waits, never allocates.</summary>
    public void Push(ReadOnlySpan<float> interleaved)
    {
        if (stopping)
            return;

        var frames = interleaved.Length / channels;
        var fit = Math.Min(ring.Free / channels, frames);
        if (fit > 0)
            ring.Write(interleaved[..(fit * channels)]);

        if (fit < frames)
            Interlocked.Add(ref framesDropped, frames - fit);
    }

    /// <summary>Audio thread: queues one block from two channel arrays; allocates only if the block is larger than the constructor was told.</summary>
    public void Push(float[] left, float[] right, int count)
    {
        var needed = count * channels;
        if (scratch.Length < needed)
            scratch = new float[needed];

        if (channels == 1)
        {
            Array.Copy(left, scratch, count);
        }
        else
        {
            for (int i = 0, j = 0; i < count; i++, j += 2)
            {
                scratch[j] = left[i];
                scratch[j + 1] = right[i];
            }
        }

        Push(scratch.AsSpan(0, needed));
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        stopping = true;
        thread.Join();
        writer.Dispose();
    }

    private void Run()
    {
        var lastFlush = Environment.TickCount64;
        try
        {
            while (true)
            {
                var n = ring.Read(chunk);
                if (n > 0)
                {
                    if (framesWritten + n / channels > frameLimit)
                    {
                        Volatile.Write(ref error, new IOException("The recording reached the 4 GB a WAV file can hold and was stopped there."));
                        stopping = true;
                        break;
                    }

                    var byteCount = WavSamples.Convert(chunk.AsSpan(0, n), Format, bytes);
                    writer.Write(bytes, 0, byteCount);
                    Volatile.Write(ref framesWritten, framesWritten + n / channels);
                    var now = Environment.TickCount64;
                    if (now - lastFlush >= FlushIntervalMs)
                    {
                        writer.Flush();
                        lastFlush = now;
                    }

                    continue;
                }

                if (stopping)
                    break;

                Thread.Sleep(IdleSleepMs);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or ArgumentException or NotSupportedException)
        {
            // The library's writer reports its own size limit as an ArgumentException; nothing may escape this thread.
            Volatile.Write(ref error, ex);
            stopping = true;
        }
    }
}
