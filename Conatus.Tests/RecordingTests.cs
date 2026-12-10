using Conatus.Engine;
using Conatus.Engine.Parameters;
using Conatus.Engine.Playing;
using Conatus.Engine.Presets;
using Conatus.Engine.Recording;
using NAudio.Wave;

namespace Conatus.Tests;

/// <summary>
/// What the standalone records and bounces with. The ring between the audio thread and the
/// file never waits or allocates and keeps its order across its wrap; the recorder writes
/// exactly what it was handed, in both formats, without touching the garbage collector on the
/// thread that hands it over; and a bounce is the engine played by hand - one note from the
/// file's first sample, let go before its end - the same file every time and in any block size.
/// </summary>
public class RecordingTests : IDisposable
{
    private const int SampleRate = 48000;

    private readonly string dir = Path.Combine(Path.GetTempPath(), "conatus-recording-" + Guid.NewGuid().ToString("N"));

    public RecordingTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(dir, true);
        }
        catch (IOException)
        {
            // A file still held by a scanner is left for the system's own cleanup.
        }
    }

    private string TempPath(string name) => Path.Combine(dir, name);

    private static float[] Ramp(int count, int start = 0)
    {
        var values = new float[count];
        for (var i = 0; i < count; i++)
            values[i] = (start + i) * 1e-4f;

        return values;
    }

    private static (float[] Left, float[] Right, int SampleRate) ReadWav(string path)
    {
        using var reader = new WaveFileReader(path);
        Assert.Equal(2, reader.WaveFormat.Channels);
        var frames = (int)reader.SampleCount;
        var samples = reader.ToSampleProvider();
        var interleaved = new float[frames * 2];
        var read = 0;
        while (read < interleaved.Length)
        {
            var n = samples.Read(interleaved, read, interleaved.Length - read);
            if (n == 0)
                break;

            read += n;
        }

        Assert.Equal(interleaved.Length, read);
        var left = new float[frames];
        var right = new float[frames];
        for (var i = 0; i < frames; i++)
        {
            left[i] = interleaved[2 * i];
            right[i] = interleaved[2 * i + 1];
        }

        return (left, right, reader.WaveFormat.SampleRate);
    }

    private static double Rms(float[] left, float[] right, int from, int to)
    {
        var sum = 0.0;
        for (var i = from; i < to; i++)
            sum += (double)left[i] * left[i] + (double)right[i] * right[i];

        return Math.Sqrt(sum / (2.0 * Math.Max(1, to - from)));
    }

    // A patch with no room in it and a short release, so the note's end can be told to the sample.
    private static PresetState DryPatch(bool hold = false, ulong seed = 7)
    {
        var engine = new ConatusEngine();
        engine.Parameters.Set(ParamId.ReverbMix, 0f);
        engine.Parameters.Set(ParamId.Release, 0.1f);
        engine.Parameters.Set(ParamId.Hold, hold);
        var state = engine.CapturePreset("dry");
        state.Seed = seed;

        return state;
    }

    [Fact]
    public void Ring_Keeps_Order_Across_The_Wrap_And_Reports_What_Did_Not_Fit()
    {
        var ring = new SampleRing(100);   // rounded up to 128
        Assert.Equal(128, ring.Capacity);

        var destination = new float[128];
        var produced = ring.Write(Ramp(40));   // 40 stay queued, so every block straddles another place
        var consumed = 0;
        for (var round = 0; round < 20; round++)
        {
            var written = ring.Write(Ramp(37, produced));
            Assert.Equal(37, written);
            produced += written;

            var read = ring.Read(destination.AsSpan(0, 37));
            Assert.Equal(37, read);
            for (var i = 0; i < read; i++)
                Assert.Equal((consumed + i) * 1e-4f, destination[i]);

            consumed += read;
            Assert.Equal(40, ring.Count);
        }

        var overflow = ring.Write(Ramp(200, produced));
        Assert.Equal(88, overflow);   // only the free 128 - 40 fit; the rest is dropped, the ring does not grow
        Assert.Equal(128, ring.Count);
        Assert.Equal(0, ring.Free);
        Assert.Equal(0, ring.Write(Ramp(1)));

        var drained = ring.Read(destination);
        Assert.Equal(128, drained);
        for (var i = 0; i < drained; i++)
            Assert.Equal((consumed + i) * 1e-4f, destination[i]);

        ring.Write(Ramp(5));
        ring.Clear();
        Assert.Equal(0, ring.Count);
        Assert.Equal(0, ring.Read(destination));
    }

    [Fact]
    public void Ring_Write_And_Read_Do_Not_Allocate()
    {
        var ring = new SampleRing(8192);
        var block = Ramp(512);
        var destination = new float[512];
        ring.Write(block);
        ring.Read(destination);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            ring.Write(block);
            ring.Read(destination);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Theory]
    [InlineData(WavSampleFormat.Float32)]
    [InlineData(WavSampleFormat.Pcm24)]
    public void Recorder_Writes_Exactly_What_Was_Pushed(WavSampleFormat format)
    {
        var path = TempPath($"take-{format}.wav");
        const int frames = SampleRate * 2;
        var left = new float[frames];
        var right = new float[frames];
        for (var i = 0; i < frames; i++)
        {
            left[i] = 0.8f * MathF.Sin(2f * MathF.PI * 220f * i / SampleRate);
            right[i] = 0.5f * MathF.Sin(2f * MathF.PI * 330f * i / SampleRate);
        }

        using (var recorder = new WavRecorder(path, SampleRate, format, maxBlockFrames: 512))
        {
            var blockL = new float[512];
            var blockR = new float[512];
            for (var pos = 0; pos < frames; pos += 512)
            {
                var n = Math.Min(512, frames - pos);
                Array.Copy(left, pos, blockL, 0, n);
                Array.Copy(right, pos, blockR, 0, n);
                recorder.Push(blockL, blockR, n);
                if ((pos / 512) % 16 == 0)
                    Thread.Sleep(1);   // the writer takes its turns between the pushes, as it does live
            }

            Assert.Equal(0, recorder.FramesDropped);
        }

        var (readLeft, readRight, rate) = ReadWav(path);
        Assert.Equal(SampleRate, rate);
        Assert.Equal(frames, readLeft.Length);
        var tolerance = format == WavSampleFormat.Float32 ? 0f : 2.5f / 8388607f;   // 24-bit: half a step of rounding, and the reader divides by 8388608
        for (var i = 0; i < frames; i++)
        {
            Assert.True(MathF.Abs(readLeft[i] - left[i]) <= tolerance, $"left differs at {i}: {readLeft[i]} against {left[i]}");
            Assert.True(MathF.Abs(readRight[i] - right[i]) <= tolerance, $"right differs at {i}: {readRight[i]} against {right[i]}");
        }
    }

    [Fact]
    public void Recorder_Push_Does_Not_Allocate_On_The_Audio_Thread()
    {
        var path = TempPath("alloc.wav");
        var interleaved = Ramp(1024);
        var left = Ramp(512);
        var right = Ramp(512);
        using var recorder = new WavRecorder(path, SampleRate, WavSampleFormat.Pcm24, ringSeconds: 8f, maxBlockFrames: 512);
        recorder.Push(interleaved);
        recorder.Push(left, right, 512);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 200; i++)
        {
            recorder.Push(interleaved);
            recorder.Push(left, right, 512);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Twenty_Four_Bits_Are_Held_At_Full_Scale_And_Silent_Where_A_Sample_Is_Not_A_Number()
    {
        var bytes = new byte[12];
        var written = WavSamples.Convert([1.7f, -3f, float.NaN, 0.5f], WavSampleFormat.Pcm24, bytes);

        Assert.Equal(12, written);
        Assert.Equal(0x7FFFFF, bytes[0] | (bytes[1] << 8) | (bytes[2] << 16));
        Assert.Equal(-0x7FFFFF, bytes[3] | (bytes[4] << 8) | ((sbyte)bytes[5] << 16));
        Assert.Equal(0, bytes[6] | (bytes[7] << 8) | (bytes[8] << 16));
        Assert.Equal((int)MathF.Round(0.5f * 8388607f), bytes[9] | (bytes[10] << 8) | (bytes[11] << 16));
    }

    [Fact]
    public void A_Wav_Holds_Four_Gigabytes_In_Either_Format()
    {
        foreach (var format in new[] { WavSampleFormat.Pcm24, WavSampleFormat.Float32 })
        {
            var bytes = WavSamples.MaxFrames(format) * WavSamples.BytesPerSample(format) * WavSamples.Channels;
            Assert.InRange(bytes, uint.MaxValue - 8192L, uint.MaxValue - 1024L);   // all of the range, less room for the headers
        }

        Assert.Equal(248, (int)(WavSamples.MaxSeconds(WavSampleFormat.Pcm24, 48000) / 60.0));
        Assert.Equal(93, (int)(WavSamples.MaxSeconds(WavSampleFormat.Float32, 96000) / 60.0));
    }

    [Fact]
    public void Recorder_Stops_At_The_End_Of_The_File_And_Leaves_It_Complete()
    {
        var path = TempPath("full.wav");
        const int limit = 10000;
        var block = Ramp(1024);
        using (var recorder = new WavRecorder(path, SampleRate, WavSampleFormat.Float32, WavSamples.Channels, ringSeconds: 4f, maxBlockFrames: 512, frameLimit: limit))
        {
            for (var i = 0; i < 100 && recorder.Error is null; i++)
            {
                recorder.Push(block);
                Thread.Sleep(2);
            }

            Assert.True(SpinWait.SpinUntil(() => recorder.Error is not null, TimeSpan.FromSeconds(10)), "the writer should stop by itself at the limit");
            Assert.IsType<IOException>(recorder.Error);
            Assert.False(recorder.IsRecording);
            Assert.InRange(recorder.FramesWritten, 1, limit);
            recorder.Push(block);   // ignored, and never an exception on the audio thread
        }

        var (left, _, _) = ReadWav(path);   // the header was closed: what was written before the limit plays
        Assert.InRange(left.Length, 1, limit);
        Assert.Equal(2e-4f, left[1]);
    }

    [Fact]
    public void A_Bounce_Too_Long_For_One_Wav_Is_Refused_Before_It_Starts()
    {
        var state = new ConatusEngine().CapturePreset("long");
        var path = TempPath("too-long.wav");

        var refused = Assert.Throws<ArgumentOutOfRangeException>(() => OfflineRenderer.Render(state, path, 100 * 60.0, 96000, WavSampleFormat.Float32));
        Assert.Contains("93 minutes", refused.Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_Bounce_Is_The_Engine_Played_By_Hand()
    {
        const int note = 57;
        const double seconds = 1.5;
        const double tail = 0.5;
        var source = new ConatusEngine();
        Randomizer.Randomize(source, 11);
        var state = source.CapturePreset("bounce");
        state.Seed = 11;

        var path = TempPath("bounce.wav");
        var reports = new List<float>();
        var result = OfflineRenderer.Render(state, path, seconds, SampleRate, WavSampleFormat.Float32, new BounceOptions { Note = note, TailSeconds = tail }, new SynchronousProgress(reports), blockSize: 1000);

        // The same, step by step: a run-up with the gate closed and the voices on the note
        // already, the key down on the first sample, up half a second before the last.
        var reference = new ConatusEngine();
        reference.ApplyPreset(state);
        reference.Midi.NoteOn(note, 100);
        reference.Midi.NoteOff(note);
        reference.Prepare(SampleRate, 512);
        reference.Reset(state.Seed);
        var scratchLeft = new float[512];
        var scratchRight = new float[512];
        var runUp = (int)(OfflineRenderer.RunUpSeconds * SampleRate) / ConatusEngine.ControlInterval * ConatusEngine.ControlInterval;
        for (var remaining = runUp; remaining > 0; remaining -= 512)
            reference.Process(scratchLeft, scratchRight, Math.Min(512, remaining));

        Assert.Equal(note, reference.Note);
        Assert.Equal(0f, reference.EnvelopeLevel);

        var frames = (int)(seconds * SampleRate);
        var release = frames - (int)(tail * SampleRate);
        var left = new float[frames];
        var right = new float[frames];
        reference.Midi.NoteOn(note, 100);
        reference.Process(left, right, 0, release);
        reference.Midi.NoteOff(note);
        reference.Process(left, right, release, frames - release);
        var fade = SampleRate / 100;
        for (var k = 0; k < fade; k++)
        {
            var gain = (float)(0.5 + 0.5 * Math.Cos(Math.PI * (k + 0.5) / fade));
            left[frames - fade + k] *= gain;
            right[frames - fade + k] *= gain;
        }

        var (readLeft, readRight, _) = ReadWav(path);
        Assert.Equal(frames, result.Frames);
        Assert.Equal(left, readLeft);
        Assert.Equal(right, readRight);
        Assert.True(result.Peak > 0.01f, $"the bounce should sound, its peak is {result.Peak}");
        Assert.Equal(0, result.NonFiniteSamples);
        Assert.Equal(1f, reports[^1]);
        Assert.True(reports.Count > 10, "progress is reported along the way");
    }

    [Fact]
    public void A_Bounce_Is_The_Same_File_Every_Time_And_In_Any_Block_Size()
    {
        var state = DryPatch();
        var options = new BounceOptions { TailSeconds = 0.4 };
        var first = TempPath("first.wav");
        var again = TempPath("again.wav");
        var small = TempPath("small.wav");
        OfflineRenderer.Render(state, first, 1.2, SampleRate, WavSampleFormat.Pcm24, options);
        OfflineRenderer.Render(state, again, 1.2, SampleRate, WavSampleFormat.Pcm24, options);
        OfflineRenderer.Render(state, small, 1.2, SampleRate, WavSampleFormat.Pcm24, options, blockSize: 37);

        var bytes = File.ReadAllBytes(first);
        Assert.Equal(bytes, File.ReadAllBytes(again));
        Assert.Equal(bytes, File.ReadAllBytes(small));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_Bounce_Begins_With_The_Attack_And_Ends_In_Silence(bool hold)
    {
        var path = TempPath($"note-{hold}.wav");
        OfflineRenderer.Render(DryPatch(hold), path, 3.0, SampleRate, WavSampleFormat.Float32, new BounceOptions { TailSeconds = 1.0 });
        var (left, right, _) = ReadWav(path);

        // The run-up is not heard, Hold or no Hold: the file opens at the foot of the attack.
        Assert.True(MathF.Abs(left[0]) < 1e-3f && MathF.Abs(right[0]) < 1e-3f, $"the first sample is {left[0]}, {right[0]}");
        Assert.True(Rms(left, right, SampleRate / 2, SampleRate) > 0.01, "the note should sound half a second in");
        Assert.True(Rms(left, right, 3 * SampleRate / 2, 2 * SampleRate - 480) > 0.01, "the note should still sound just before it is let go");

        // Let go a second before the end with a release of a tenth: the key is up, Hold is off
        // with it, and the last half second is silence to the bit.
        for (var i = 5 * SampleRate / 2; i < left.Length; i++)
            Assert.True(left[i] == 0f && right[i] == 0f, $"sample {i} is {left[i]}, {right[i]}");
    }

    [Fact]
    public void A_Bounce_With_No_Tail_Holds_Its_Note_To_The_End_And_Fades_The_Last_Samples()
    {
        var path = TempPath("held.wav");
        OfflineRenderer.Render(DryPatch(), path, 2.0, SampleRate, WavSampleFormat.Float32);
        var (left, right, _) = ReadWav(path);

        Assert.True(Rms(left, right, 3 * SampleRate / 2, 2 * SampleRate - 480) > 0.01, "the note should sound right up to the fade");
        Assert.True(MathF.Abs(left[^1]) < 1e-3f && MathF.Abs(right[^1]) < 1e-3f, $"the last sample is {left[^1]}, {right[^1]}");
    }

    [Fact]
    public void A_Bounce_Plays_The_Note_It_Is_Given()
    {
        var low = TempPath("low.wav");
        var high = TempPath("high.wav");
        var state = DryPatch();
        OfflineRenderer.Render(state, low, 1.0, SampleRate, WavSampleFormat.Float32, new BounceOptions { Note = 36 });
        OfflineRenderer.Render(state, high, 1.0, SampleRate, WavSampleFormat.Float32, new BounceOptions { Note = 60 });
        var (lowLeft, lowRight, _) = ReadWav(low);
        var (highLeft, highRight, _) = ReadWav(high);

        // Two octaves up the wave turns four times as often.
        var lowTurns = Turns(lowLeft, lowRight);
        var highTurns = Turns(highLeft, highRight);
        Assert.True(highTurns > 2.5 * lowTurns, $"{lowTurns} turns at C2, {highTurns} at C4");

        static int Turns(float[] left, float[] right)
        {
            var turns = 0;
            for (var i = SampleRate / 4 + 1; i < 3 * SampleRate / 4; i++)
            {
                var before = left[i - 1] + right[i - 1];
                var now = left[i] + right[i];
                if (before < 0f && now >= 0f)
                    turns++;
            }

            return turns;
        }
    }

    [Fact]
    public void A_Bounce_Passes_The_Limiter_Unless_It_Is_Switched_Off()
    {
        var engine = new ConatusEngine();
        var bank = engine.Parameters;
        bank.Set(ParamId.Resonance, 1f);
        bank.Set(ParamId.WidthSpread, 0f);
        bank.Set(ParamId.EqLow, 12f);
        bank.Set(ParamId.EqHigh, 12f);
        bank.Set(ParamId.Volume, 6f);
        var state = engine.CapturePreset("loud");

        var limited = OfflineRenderer.Render(state, TempPath("limited.wav"), 2.0, SampleRate, WavSampleFormat.Float32);
        var bare = OfflineRenderer.Render(state, TempPath("bare.wav"), 2.0, SampleRate, WavSampleFormat.Float32, new BounceOptions { Limiter = false });

        Assert.True(bare.Peak > 1f, $"the patch should be louder than full scale by itself, its peak is {bare.Peak}");
        Assert.Equal(0f, bare.LimiterReductionDb);
        Assert.True(limited.Peak <= 0.98f, $"the limiter's ceiling is 0.98, the peak is {limited.Peak}");
        Assert.True(limited.LimiterReductionDb > 0f, "the limiter should report what it held down");
    }

    [Fact]
    public void The_Tail_A_Patch_Needs_Is_Its_Release_And_Its_Room()
    {
        var engine = new ConatusEngine();
        var bank = engine.Parameters;

        // The init patch: a release of 1.5 s and a room of about 3.8 s.
        Assert.Equal(6.0, OfflineRenderer.SuggestedTailSeconds(bank));

        bank.Set(ParamId.ReverbMix, 0f);
        Assert.Equal(2.0, OfflineRenderer.SuggestedTailSeconds(bank));

        bank.Set(ParamId.Release, 30f);
        Assert.Equal(30.0, OfflineRenderer.SuggestedTailSeconds(bank));
    }

    [Fact]
    public void A_Bounce_Runs_Faster_Than_It_Plays()
    {
        var state = new ConatusEngine().CapturePreset("fast");
        var result = OfflineRenderer.Render(state, TempPath("fast.wav"), 4.0, SampleRate, WavSampleFormat.Pcm24);

        Assert.Equal(4.0, result.Seconds, 3);
        Assert.True(result.RealTimeFactor > 1.5, $"a bounce should outrun the clock, it ran at {result.RealTimeFactor:F2}x");
    }

    [Fact]
    public void A_Bounce_That_Is_Cancelled_Leaves_No_File()
    {
        var state = new ConatusEngine().CapturePreset("cancel");
        var path = TempPath("cancelled.wav");
        using var cancellation = new CancellationTokenSource();
        var progress = new SynchronousProgress([]) { OnReport = _ => cancellation.Cancel() };

        Assert.Throws<OperationCanceledException>(() => OfflineRenderer.Render(state, path, 10.0, SampleRate, WavSampleFormat.Pcm24, progress: progress, cancellation: cancellation.Token));
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("C3", 48)]
    [InlineData("c4", 60)]
    [InlineData("F#2", 42)]
    [InlineData("Bb1", 34)]
    [InlineData("A-1", 9)]
    [InlineData("69", 69)]
    public void A_Note_Is_Read_By_Name_Or_By_Number(string text, int expected)
    {
        Assert.True(NoteNames.TryParse(text, out var note));
        Assert.Equal(expected, note);
    }

    [Theory]
    [InlineData("H2")]
    [InlineData("C")]
    [InlineData("C99")]
    [InlineData("128")]
    [InlineData("")]
    public void What_Is_Not_A_Note_Is_Not_Read(string text) => Assert.False(NoteNames.TryParse(text, out _));

    [Fact]
    public void A_Pitch_Is_Named_By_Its_Nearest_Key_And_The_Cents_It_Lies_Off()
    {
        Assert.Equal("C3", NoteNames.Name(48f));
        Assert.Equal("A4", NoteNames.Name(69f));
        Assert.Equal("F#2", NoteNames.Name(42f));
        Assert.Equal("C-1", NoteNames.Name(0f));
        Assert.Equal("E3 -13.7 ct", NoteNames.Name(51.863f));
        Assert.Equal("G3 +2.0 ct", NoteNames.Name(55.02f));

        // A name reads back as its key.
        for (var key = 0; key < 128; key++)
        {
            Assert.True(NoteNames.TryParse(NoteNames.Name(key), out var note));
            Assert.Equal(key, note);
        }
    }

    private sealed class SynchronousProgress(List<float> reports) : IProgress<float>
    {
        public Action<float>? OnReport { get; init; }

        public void Report(float value)
        {
            reports.Add(value);
            OnReport?.Invoke(value);
        }
    }
}
