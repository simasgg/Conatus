using Conatus.Engine;
using Conatus.Engine.Recording;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Conatus.Standalone.Audio;

/// <summary>
/// The standalone's sound output round one <see cref="ConatusEngine"/>: it opens the chosen
/// device (WASAPI shared or exclusive, or an ASIO driver), prepares the engine for the rate the
/// stream really runs at, and lets the device pull its blocks from <see cref="EngineProvider"/>.
///
/// <para>
/// Every change of device or rate goes through <see cref="Start"/> again - stop, prepare,
/// start - so the engine is never prepared while the callback can run. Preparing starts the
/// engine afresh: the keys that are down stay down, the sound begins again from silence. A
/// recording under way ends when the stream stops, because the file's rate could change.
/// <see cref="Start"/> never throws for a device's sake: it returns false and leaves the reason
/// in <see cref="LastError"/>.
/// </para>
/// </summary>
internal sealed class AudioHost : IDisposable
{
    private const int MinLatencyMs = 3;
    private const int MaxLatencyMs = 500;
    private const int DefaultAsioRate = 48000;

    private readonly ConatusEngine engine;
    private readonly HostSettings settings;
    private readonly EngineProvider provider;
    private IWavePlayer? player;
    private AsioOut? asio;
    private WavRecorder? recorder;
    private string? lastError;

    public AudioHost(ConatusEngine engine, HostSettings settings)
    {
        this.engine = engine;
        this.settings = settings;
        provider = new EngineProvider(engine);
    }

    public bool IsRunning => player is { PlaybackState: PlaybackState.Playing };

    public string Description { get; private set; } = "Audio stopped";

    public int SampleRate { get; private set; }

    /// <summary>The device's own buffering in milliseconds: the WASAPI buffer length, or the ASIO driver's.</summary>
    public int DeviceLatencyMs { get; private set; }

    public double Load => provider.Load;

    public long Overruns => provider.Overruns;

    public long StartupOverruns => provider.StartupOverruns;

    public long Callbacks => provider.Callbacks;

    public int LastBlockFrames => provider.LastBlockFrames;

    public WavRecorder? Recorder => Volatile.Read(ref recorder);

    public string? LastError => Volatile.Read(ref lastError);

    public bool CanShowAsioPanel => asio is not null;

    public void TakePeaks(out float left, out float right) => provider.TakePeaks(out left, out right);

    public bool Start()
    {
        Stop();
        Volatile.Write(ref lastError, null);
        try
        {
            if (settings.Api == OutputApi.Asio)
                StartAsio();
            else
                StartWasapi();

            return true;
        }
        catch (Exception ex) when (AudioDevices.IsDeviceFailure(ex))
        {
            Stop();
            Volatile.Write(ref lastError, ex.Message);
            Description = "Audio failed: " + ex.Message;

            return false;
        }
    }

    public void Stop()
    {
        StopRecording();
        if (player is { } stopping)
        {
            stopping.PlaybackStopped -= OnPlaybackStopped;
            player = null;
            asio = null;

            // A device that never got as far as playing is only disposed (an ASIO driver refuses
            // a stop it has no buffers for), and a stop that fails must not keep the dispose from
            // running.
            if (stopping.PlaybackState != PlaybackState.Stopped)
                Quietly(stopping.Stop);

            Quietly(stopping.Dispose);
        }

        Description = "Audio stopped";
    }

    public void ShowAsioControlPanel() => asio?.ShowControlPanel();

    public WavRecorder StartRecording(string path)
    {
        StopRecording();
        var rate = SampleRate > 0 ? SampleRate : (int)ConatusEngine.DefaultSampleRate;
        var created = new WavRecorder(path, rate, settings.RecordFormat, maxBlockFrames: provider.MaxFrames);
        Volatile.Write(ref recorder, created);
        provider.Recorder = created;

        return created;
    }

    public WavRecorder? StopRecording()
    {
        var current = Interlocked.Exchange(ref recorder, null);
        if (current is null)
            return null;

        provider.Recorder = null;
        current.Dispose();

        return current;
    }

    public void Dispose() => Stop();

    private void StartWasapi()
    {
        var device = AudioDevices.FindOutput(settings.OutputDevice) ?? throw new InvalidOperationException("No WASAPI output device is available.");
        var mixRate = device.AudioClient.MixFormat.SampleRate;
        var rate = settings.SampleRate > 0 ? settings.SampleRate : mixRate;
        var latency = Math.Clamp(settings.LatencyMs, MinLatencyMs, MaxLatencyMs);
        var shareMode = settings.Exclusive ? AudioClientShareMode.Exclusive : AudioClientShareMode.Shared;
        var blockFrames = Math.Max(64, (int)(rate * latency / 1000.0));
        PrepareEngine(rate, blockFrames * 2 + 1024);

        // Held as the player from here on, so whatever fails before Play, Stop() still lets the
        // endpoint go (in exclusive mode it would stay taken otherwise).
        var output = new WasapiOut(device, shareMode, true, latency);
        player = output;
        output.Init(provider);
        output.PlaybackStopped += OnPlaybackStopped;
        output.Play();
        SampleRate = rate;
        DeviceLatencyMs = latency;
        Description = $"WASAPI {(settings.Exclusive ? "exclusive" : "shared")}, {device.FriendlyName}, {rate} Hz, {latency} ms{(rate != mixRate && !settings.Exclusive ? " (resampled from " + mixRate + " Hz)" : "")}";
    }

    private void StartAsio()
    {
        var name = settings.OutputDevice ?? AudioDevices.AsioDrivers().FirstOrDefault()?.Id ?? throw new InvalidOperationException("No ASIO driver is installed.");

        // Held from here on, as in StartWasapi: a driver left loaded by a start that failed cannot be opened again.
        var output = new AsioOut(name);
        player = output;
        asio = output;
        var rate = settings.SampleRate > 0 ? settings.SampleRate : DefaultAsioRate;
        if (!output.IsSampleRateSupported(rate))
        {
            var alternative = new[] { 48000, 44100, 96000, 88200 }.FirstOrDefault(output.IsSampleRateSupported);
            if (alternative == 0)
                throw new NotSupportedException($"ASIO driver '{name}' supports none of the usual sample rates.");

            rate = alternative;
        }

        PrepareEngine(rate, 8192);
        output.Init(provider);
        output.PlaybackStopped += OnPlaybackStopped;
        output.Play();
        SampleRate = rate;
        DeviceLatencyMs = output.PlaybackLatency;
        Description = $"ASIO, {name}, {rate} Hz, {output.FramesPerBuffer} samples";
    }

    private static void Quietly(Action release)
    {
        try
        {
            release();
        }
        catch (Exception ex) when (AudioDevices.IsDeviceFailure(ex))
        {
        }
    }

    private void PrepareEngine(int rate, int maxFrames)
    {
        provider.Configure(rate, maxFrames);
        provider.Warm();   // the JIT compiles the callback path now; the Prepare below undoes what it moved
        engine.Prepare(rate, maxFrames);
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is null)
            return;

        Volatile.Write(ref lastError, e.Exception.Message);
        Description = "Audio stopped: " + e.Exception.Message;
    }
}
