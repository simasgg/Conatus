using System.Globalization;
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
/// open enough to be heard, the pitch modulation is shallow far more often than deep, the voices
/// are always spread evenly about the centre, a held note never decays to nothing, and the room
/// is never the whole sound.
///
/// <para>
/// Three scopes, and All for the three together. <b>Rings</b> rolls the six rings, <b>Field</b>
/// the eight markers, <b>Sound</b> what the voices share - pulse width, resonance, delay feedback
/// - with the envelope's four stages and the reverb. The scale, the tuning, the EQ, the volume
/// and the playing switches are the player's and are never rolled. Each scope draws from a
/// stream of its own, and every ring and every sound setting takes a fixed number of draws
/// whatever it does with them: so the rings a seed rolls are the same whether the markers are
/// rolled with them or not, and one rule can change without moving the rest of a seed's patch.
/// </para>
///
/// <para>
/// <b>Amount</b> is how far the patch goes toward the roll: all the way at 1, where the seed
/// alone says what comes out, and part of the way below it, each parameter along its own scale.
/// A small amount is a nudge of the patch that is there. A <b>locked</b> parameter is left as it
/// is; the draws it would have used are still taken, so locking one changes nothing else.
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
    private const ulong SoundStream = 0x165667B19E3779F9UL;

    // How close to the field's edge a rolled marker may land.
    private const float FieldMargin = 0.05f;

    // How often a roll puts all eight voices on one pitch.
    private const float UnisonChance = 0.15f;

    // How often a rolled room stands straight.
    private const float EvenRoomChance = 0.7f;

    /// <summary>
    /// A roll on an engine: its locks are kept, a morph under way is stopped, and the engine's
    /// count of replaced patches moves on.
    /// </summary>
    public static void Randomize(ConatusEngine engine, ulong seed, RandomizeScope scope = RandomizeScope.All, float amount = 1f)
    {
        engine.CancelMorph();
        Randomize(engine.Parameters, seed, scope, amount, engine.Locks);
        engine.SnapshotReplaced();
    }

    /// <summary>
    /// The Randomize trigger as every host runs it: with the Randomize Seed parameter when it is
    /// set, otherwise with the next seed out of the host's own <paramref name="seeds"/>, and
    /// with the scope and the amount the parameters hold. Returns the seed, which is what
    /// recalls the roll: typed into Randomize Seed it gives the same one again.
    /// </summary>
    public static ulong RandomizeFromPanel(ConatusEngine engine, Xoshiro128 seeds)
    {
        var bank = engine.Parameters;
        var set = bank.GetInt(ParamId.RandomizeSeed);
        var seed = set != 0 ? (ulong)set : (ulong)(1 + seeds.NextInt(ParameterTable.MaxSeed));
        Randomize(engine, seed, (RandomizeScope)bank.GetInt(ParamId.RandomizeScope), bank.Get(ParamId.RandomizeAmount));

        return seed;
    }

    /// <summary>The line a host shows after <see cref="RandomizeFromPanel"/>: the seed, the scope and the amount.</summary>
    public static string Describe(ConatusEngine engine, ulong seed)
    {
        var bank = engine.Parameters;
        var scope = ParameterTable.RandomizeScopes[Math.Clamp(bank.GetInt(ParamId.RandomizeScope), 0, ParameterTable.RandomizeScopes.Count - 1)];

        return $"Randomized: seed {seed}, {scope}, {(bank.Get(ParamId.RandomizeAmount) * 100f).ToString("0", CultureInfo.InvariantCulture)} %";
    }

    /// <param name="amount">How far the patch goes toward the roll, 0-1.</param>
    /// <param name="locks">One flag per parameter, by its number: true leaves that parameter as it is. Null locks nothing.</param>
    public static void Randomize(ParameterBank bank, ulong seed, RandomizeScope scope = RandomizeScope.All, float amount = 1f, bool[]? locks = null)
    {
        var roll = new Roll(bank.Count);
        if (scope is RandomizeScope.All or RandomizeScope.Rings)
            RollRings(roll, new Xoshiro128(seed));

        if (scope is RandomizeScope.All or RandomizeScope.Field)
            RollField(roll, new Xoshiro128(seed ^ FieldStream));

        if (scope is RandomizeScope.All or RandomizeScope.Sound)
            RollSound(roll, new Xoshiro128(seed ^ SoundStream));

        var toward = float.IsNaN(amount) ? 1f : Math.Clamp(amount, 0f, 1f);
        foreach (var info in ParameterTable.All)
        {
            var i = info.Index;
            if (!roll.Drawn[i] || (locks is not null && locks[i]) || toward <= 0f)
                continue;

            if (toward >= 1f)
            {
                bank.Set(info.Id, roll.Values[i]);
                continue;
            }

            var from = info.ToNormalized(bank.Get(info.Id));
            bank.Set(info.Id, info.FromNormalized(from + (info.ToNormalized(roll.Values[i]) - from) * toward));
        }
    }

    private static void RollRings(Roll roll, Xoshiro128 rng)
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

            roll.Put(ParameterTable.Ring((RingId)r, RingPart.Position), position);
            roll.Put(ParameterTable.Ring((RingId)r, RingPart.Spread), spread);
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

    private static void RollField(Roll roll, Xoshiro128 rng)
    {
        for (var v = 0; v < ParameterTable.VoiceCount; v++)
        {
            roll.Put(ParameterTable.Voice(v, VoiceAxis.X), rng.NextRange(FieldMargin, 1f - FieldMargin));
            roll.Put(ParameterTable.Voice(v, VoiceAxis.Y), rng.NextRange(FieldMargin, 1f - FieldMargin));
        }
    }

    private static void RollSound(Roll roll, Xoshiro128 rng)
    {
        // Two draws for every setting, used or not, in this order for good.
        static (float First, float Second) Draw(Xoshiro128 rng) => (rng.NextFloat(), rng.NextFloat());

        // The pulse: near square more often than thin. Resonance and feedback low most of the
        // time - both get loud and long quickly, and a roll should not be all ringing.
        var (a, b) = Draw(rng);
        roll.Put(ParamId.PulseWidth, 0.5f + 0.4f * (2f * a - 1f) * MathF.Abs(2f * a - 1f));
        (a, b) = Draw(rng);
        roll.Put(ParamId.Resonance, 0.7f * a * a);
        (a, b) = Draw(rng);
        roll.Put(ParamId.DelayFeedback, 0.9f * a * a);

        // The envelope: quick attacks more often than slow ones, up to a second and a half; a
        // sustain level that leaves a held note well in hearing.
        (a, b) = Draw(rng);
        roll.Put(ParamId.Attack, 0.002f * MathF.Pow(750f, a * a));
        (a, b) = Draw(rng);
        roll.Put(ParamId.Decay, 0.05f * MathF.Pow(60f, a));
        (a, b) = Draw(rng);
        roll.Put(ParamId.Sustain, 0.4f + 0.6f * a);
        (a, b) = Draw(rng);
        roll.Put(ParamId.Release, 0.1f * MathF.Pow(60f, a));

        // The room: any size but the smallest, a tail of a second or two up to a quarter of a
        // minute in the largest, straight more often than leaning, never the whole sound and
        // never none of it.
        (a, b) = Draw(rng);
        roll.Put(ParamId.ReverbSize, 0.2f + 0.8f * a);
        (a, b) = Draw(rng);
        roll.Put(ParamId.ReverbDecay, 0.1f + 0.5f * a);
        (a, b) = Draw(rng);
        roll.Put(ParamId.ReverbLean, a < EvenRoomChance ? 0f : 1.2f * b - 0.6f);
        (a, b) = Draw(rng);
        roll.Put(ParamId.ReverbDiffuse, 0.4f + 0.6f * a);
        (a, b) = Draw(rng);
        roll.Put(ParamId.ReverbColor, 0.25f + 0.65f * a);
        (a, b) = Draw(rng);
        roll.Put(ParamId.ReverbWander, 0.7f * a * a);
        (a, b) = Draw(rng);
        roll.Put(ParamId.ReverbMix, 0.1f + 0.5f * a);
    }

    /// <summary>What a roll came to: the values it drew, and which parameters it drew them for.</summary>
    private sealed class Roll(int count)
    {
        public readonly float[] Values = new float[count];
        public readonly bool[] Drawn = new bool[count];

        public void Put(ParamId id, float value)
        {
            Values[(int)id] = ParameterTable.Get(id).Clamp(value);
            Drawn[(int)id] = true;
        }
    }
}
