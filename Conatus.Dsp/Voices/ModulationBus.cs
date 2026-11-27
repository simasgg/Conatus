using System.Runtime.CompilerServices;

namespace Conatus.Dsp.Voices;

/// <summary>
/// What the eight voices hear of each other. Every voice puts one sample on the bus and listens to
/// one other voice on it, and what it hears is always the sample before: a voice never needs a
/// neighbour's output from the sample that is still being rendered. So the eight can be rendered
/// in any order with the same result, and a ring of voices that modulate each other is an
/// ordinary feedback loop with one sample in it, not an equation to be solved.
///
/// <para>
/// Which voice a voice listens to is a whole number, and swapping one source for another in one
/// step would be a jump in the modulation, heard as a click in pitch and level. A change is
/// therefore a crossfade (about 10 ms) from the old source to the new one. A second change that
/// arrives during a fade waits for it to end, so the fades follow one another and a voice is
/// never between more than two sources.
/// </para>
///
/// <para>
/// The bus only carries; how deep the modulation goes is decided by whoever reads it.
/// <see cref="Read"/>, <see cref="Write"/> and <see cref="Advance"/> run on the audio thread and
/// do not allocate.
/// </para>
/// </summary>
internal sealed class ModulationBus
{
    public const float CrossfadeSeconds = 0.01f;

    private readonly int count;
    private readonly int[] current;
    private readonly int[] next;
    private readonly int[] wanted;
    private readonly float[] mix;

    // What every voice put out one sample ago, and what they put out in the sample being rendered.
    private float[] heard;
    private float[] written;
    private float fadeStep = 1f;

    public ModulationBus(int voiceCount)
    {
        count = voiceCount;
        current = new int[voiceCount];
        next = new int[voiceCount];
        wanted = new int[voiceCount];
        mix = new float[voiceCount];
        heard = new float[voiceCount];
        written = new float[voiceCount];

        // Until told otherwise each voice listens to its next neighbour round the circle.
        for (var v = 0; v < voiceCount; v++)
        {
            wanted[v] = (v + 1) % voiceCount;
            current[v] = wanted[v];
            next[v] = wanted[v];
        }
    }

    public void Prepare(double sampleRate)
    {
        var sr = sampleRate <= 0 ? 48000.0 : sampleRate;
        fadeStep = (float)(1.0 / Math.Max(1.0, CrossfadeSeconds * sr));
    }

    /// <summary>Empties the bus and puts every voice on the source it was last given, without a fade.</summary>
    public void Reset()
    {
        Array.Clear(heard);
        Array.Clear(written);
        for (var v = 0; v < count; v++)
        {
            current[v] = wanted[v];
            next[v] = wanted[v];
            mix[v] = 0f;
        }
    }

    /// <param name="voice">The listener, 0 = voice 1.</param>
    /// <param name="source">The voice it listens to; held inside the range of voices.</param>
    public void SetSource(int voice, int source) => wanted[voice] = source < 0 ? 0 : source >= count ? count - 1 : source;

    /// <summary>The voice <paramref name="voice"/> will be listening to once any fade has ended.</summary>
    public int SourceOf(int voice) => wanted[voice];

    /// <summary>What <paramref name="voice"/> hears: its source's sample from one sample ago. Call once per voice per sample; it moves the voice's crossfade on.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Read(int voice)
    {
        var from = heard[current[voice]];
        if (next[voice] == current[voice])
        {
            if (wanted[voice] == current[voice])
                return from;

            next[voice] = wanted[voice];
            mix[voice] = 0f;
        }

        var m = mix[voice] + fadeStep;
        if (m >= 1f)
        {
            current[voice] = next[voice];
            mix[voice] = 0f;

            return heard[current[voice]];
        }

        mix[voice] = m;

        return from + (heard[next[voice]] - from) * m;
    }

    /// <summary>Puts <paramref name="voice"/>'s sample on the bus, to be heard from the next sample on.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(int voice, float value) => written[voice] = value;

    /// <summary>Ends the sample: what was written becomes what is heard.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Advance() => (heard, written) = (written, heard);
}
