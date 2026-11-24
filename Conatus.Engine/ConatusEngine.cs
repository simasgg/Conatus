using Conatus.Engine.Parameters;

namespace Conatus.Engine;

/// <summary>
/// The instrument: owns the live <see cref="Parameters"/> and renders them. Every
/// <see cref="ControlInterval"/> samples a control tick reads the parameter bank and sets the
/// targets the audio path glides to per sample. The tick grid runs independently of the host's
/// block boundaries, so a render is bit-identical whatever block size it is cut into.
/// <see cref="Process(float[],float[],int,int)"/> is the audio-thread hot path: no allocation, no
/// locks, no strings.
///
/// This is the skeleton: the tick grid and the render loop are in place and the output is
/// silence. The eight voices, the mapper that drives them, the envelope and the output chain are
/// added by the following phases.
/// </summary>
public sealed class ConatusEngine
{
    public const int ControlInterval = 32;
    public const double DefaultSampleRate = 48000.0;

    private double sampleRate = DefaultSampleRate;
    private bool prepared;
    private int samplesUntilTick;
    private ulong seed = 1;

    public ConatusEngine() => Prepare(DefaultSampleRate, 512);

    public ParameterBank Parameters { get; } = new();

    public double SampleRate => sampleRate;

    /// <summary>The seed every random source was last reset from.</summary>
    public ulong Seed => seed;

    /// <summary>
    /// Sizes everything for a sample rate and the largest block the host will ask for. Called off
    /// the audio thread. Ends with a <see cref="Reset()"/>, so a prepared engine starts from a
    /// clean, deterministic state.
    /// </summary>
    public void Prepare(double sampleRate, int maxBlockSize)
    {
        this.sampleRate = sampleRate <= 0 ? DefaultSampleRate : sampleRate;
        prepared = true;
        Reset();
    }

    public void Reset() => Reset(seed);

    /// <summary>
    /// Applies the current parameters without gliding and restarts every random source from
    /// <paramref name="seed"/>: two engines reset with the same parameters and seed render the
    /// same samples.
    /// </summary>
    public void Reset(ulong seed)
    {
        this.seed = seed;
        ControlTick();
        samplesUntilTick = 0;
    }

    public void Process(float[] left, float[] right, int count) => Process(left, right, 0, count);

    /// <summary>Renders <paramref name="count"/> stereo samples into the buffers starting at <paramref name="offset"/> (overwriting them).</summary>
    public void Process(float[] left, float[] right, int offset, int count)
    {
        var end = offset + count;
        if (!prepared)
        {
            Array.Clear(left, offset, count);
            Array.Clear(right, offset, count);
            return;
        }

        var i = offset;
        while (i < end)
        {
            if (samplesUntilTick <= 0)
            {
                ControlTick();
                samplesUntilTick = ControlInterval;
            }

            var run = Math.Min(samplesUntilTick, end - i);
            for (var n = 0; n < run; n++)
            {
                left[i] = 0f;
                right[i] = 0f;
                i++;
            }

            samplesUntilTick -= run;
        }
    }

    /// <summary>Reads the parameter bank and sets every block's targets. Runs on the audio thread; allocation-free. Nothing to set until the voices exist.</summary>
    private void ControlTick()
    {
    }
}
