using Conatus.Dsp.Shared;
using Conatus.Engine.Parameters;

namespace Conatus.Engine;

/// <summary>What a roll of the <see cref="Randomizer"/> touches; the order is the parameter table's choice list.</summary>
public enum RandomizeScope
{
    All,
    Rings,
    Field,
    Sound,
}

/// <summary>
/// Seeded patch randomization: the same seed always rolls the same patch, so a happy accident can
/// be written down and recalled. A roll is drawn to be a patch worth hearing, not a uniform
/// scatter over every range: the pitches stay within reach of the played note, the cutoffs stay
/// open enough to be heard, the pitch modulation is shallow far more often than deep, and the
/// voices are always spread evenly about the centre.
///
/// <para>
/// Each scope draws from a stream of its own, so the rings a seed rolls are the same whether the
/// markers are rolled with them or not, and a scope added later leaves the patches of the seeds
/// already written down as they were. So far the rings and the field are rolled; the sound scope
/// follows with the settings it will cover.
/// </para>
///
/// <para>
/// Runs off the audio thread: it allocates, and the engine picks the result up through the
/// parameter bank.
/// </para>
/// </summary>
public static class Randomizer
{
    private const ulong FieldStream = 0xC2B2AE3D27D4EB4FUL;

    // How close to the field's edge a rolled marker may land.
    private const float FieldMargin = 0.05f;

    // How often a roll puts all eight voices on one pitch.
    private const float UnisonChance = 0.15f;

    public static void Randomize(ParameterBank bank, ulong seed, RandomizeScope scope = RandomizeScope.All)
    {
        if (scope is RandomizeScope.All or RandomizeScope.Rings)
            RollRings(bank, new Xoshiro128(seed));

        if (scope is RandomizeScope.All or RandomizeScope.Field)
            RollField(bank, new Xoshiro128(seed ^ FieldStream));
    }

    private static void RollRings(ParameterBank bank, Xoshiro128 rng)
    {
        for (var r = 0; r < ParameterTable.RingCount; r++)
        {
            // Three draws for every ring, whatever it does with them, so one ring's rules can
            // change without moving the others' rolls.
            var a = rng.NextFloat();
            var b = rng.NextFloat();
            var c = rng.NextFloat();
            var sign = c < 0.5f ? -1f : 1f;

            float position, spread;
            switch ((RingId)r)
            {
                case RingId.Pitch:
                    // Now and then a unison; otherwise a fan of up to three octaves, its middle
                    // within seven semitones of the played note. The ring is a circle, so a fan
                    // that runs past its end comes back round.
                    spread = b < UnisonChance ? 0f : sign * (0.1f + 0.65f * (b - UnisonChance) / (1f - UnisonChance));
                    position = 0.35f + 0.3f * a - 0.5f * spread;
                    position -= MathF.Floor(position);
                    break;
                case RingId.Delay:
                    // From the shortest to about 150 ms; the longest times are left to the player.
                    spread = sign * 0.5f * b;
                    position = Place(0f, 0.8f, spread, a);
                    break;
                case RingId.Filter:
                    // From about 450 Hz up, so no roll is all but silent.
                    spread = sign * 0.45f * b;
                    position = Place(0.4f, 1f, spread, a);
                    break;
                case RingId.Cross:
                    // Often one routing for all eight - the clean rings and pairs - otherwise scattered.
                    spread = c < 0.4f ? 0f : c < 0.7f ? b : -b;
                    position = Place(0f, 1f, spread, a);
                    break;
                case RingId.Depth:
                    // Pitch modulation turns to noise quickly, so it is drawn shallow most of the time.
                    position = 0.6f * a * a * a;
                    spread = 0.8f * b;
                    break;
                default:
                    // The voices' reach between the speakers, always centred.
                    spread = sign * (0.2f + 0.8f * b);
                    position = 0.5f - 0.5f * spread;
                    break;
            }

            bank.Set(ParameterTable.Ring((RingId)r, RingPart.Position), position);
            bank.Set(ParameterTable.Ring((RingId)r, RingPart.Spread), spread);
        }
    }

    /// <summary>
    /// A position that keeps the whole reach, from the position across <paramref name="spread"/>,
    /// between <paramref name="low"/> and <paramref name="high"/>: a rolled range never runs into
    /// the end of its ring, where several voices would pile up on one value.
    /// </summary>
    private static float Place(float low, float high, float spread, float along)
    {
        var from = low - MathF.Min(0f, spread);
        var to = high - MathF.Max(0f, spread);

        return from + (to - from) * along;
    }

    private static void RollField(ParameterBank bank, Xoshiro128 rng)
    {
        for (var v = 0; v < ParameterTable.VoiceCount; v++)
        {
            bank.Set(ParameterTable.Voice(v, VoiceAxis.X), rng.NextRange(FieldMargin, 1f - FieldMargin));
            bank.Set(ParameterTable.Voice(v, VoiceAxis.Y), rng.NextRange(FieldMargin, 1f - FieldMargin));
        }
    }
}
