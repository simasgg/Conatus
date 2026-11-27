using Conatus.Engine.Parameters;
using Conatus.Engine.Scales;

namespace Conatus.Engine.Playing;

/// <summary>
/// Where each of the eight voices is tuned, as a MIDI note number with fractions. A voice's pitch
/// is the played note plus what the pitch ring gives that voice, brought onto the nearest pitch
/// of the scale - so the played note moves the whole chord, and the chord is always made of the
/// scale's own pitches, whatever the scale. The bend is added after that, the same for all
/// eight, or the scale would swallow it.
///
/// <para>
/// A note that is tied to the one before it - played while that one is still held - is glided
/// to: each voice slides from where it is to its new place in the glide time, in a straight line
/// of pitch, and all eight arrive together. What glides is the distance that note change left
/// behind and nothing else: a ring turned or a marker moved during a glide still moves its
/// voices at once. A note of its own, struck with no key down, starts on its pitch.
/// </para>
///
/// <para>
/// <see cref="Tick"/> runs at the control tick on the audio thread and does not allocate.
/// </para>
/// </summary>
internal sealed class PitchLayer
{
    private const int VoiceCount = ParameterTable.VoiceCount;

    // Each voice's place on the scale, how far from it the voice stood when the glide began,
    // and the two put together with the bend.
    private readonly float[] place = new float[VoiceCount];
    private readonly float[] away = new float[VoiceCount];
    private readonly float[] pitch = new float[VoiceCount];

    // How much of the glide is still to go: 1 as it begins, 0 once it has arrived.
    private float glide;
    private float note = float.NaN;

    /// <summary>The pitch a voice is tuned to now: a MIDI note number with fractions, glide and bend included.</summary>
    public float Pitch(int voice) => pitch[voice];

    public bool Gliding => glide > 0f;

    /// <summary>Forgets the note and any glide: the next tick puts every voice on its pitch.</summary>
    public void Reset()
    {
        glide = 0f;
        note = float.NaN;
    }

    /// <param name="playedNote">The note that sounds, as a MIDI note number.</param>
    /// <param name="semitones">What the pitch ring gives each voice, in semitones from the played note.</param>
    /// <param name="root">The scale's root as a pitch class, 0 = C.</param>
    /// <param name="tied">The played note, if it has changed, is tied to the one before it.</param>
    /// <param name="tickSeconds">The time since the last call.</param>
    /// <returns>True when the played note changed and nothing glides: the voices jump to their pitches.</returns>
    public bool Tick(float playedNote, float[] semitones, Scale scale, int root, bool tied, float glideSeconds, float tickSeconds, float bendSemitones)
    {
        var changed = playedNote != note;
        var glides = changed && tied && glideSeconds > 0f && !float.IsNaN(note);
        if (glides)
        {
            // Where each voice stands now is where its glide starts.
            for (var v = 0; v < VoiceCount; v++)
                away[v] = place[v] + away[v] * glide;
        }
        else if (changed || glideSeconds <= 0f)
        {
            glide = 0f;
        }
        else if (glide > 0f)
        {
            glide = MathF.Max(0f, glide - tickSeconds / glideSeconds);
        }

        for (var v = 0; v < VoiceCount; v++)
        {
            place[v] = scale.Quantize(playedNote + semitones[v], root);
            if (glides)
                away[v] -= place[v];
        }

        if (glides)
            glide = 1f;

        for (var v = 0; v < VoiceCount; v++)
            pitch[v] = place[v] + away[v] * glide + bendSemitones;

        note = playedNote;

        return changed && !glides;
    }
}
