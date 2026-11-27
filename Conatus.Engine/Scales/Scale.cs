namespace Conatus.Engine.Scales;

/// <summary>
/// The pitches the eight voices may sound on: a list of degrees in cents above a root, repeating
/// at a period (normally the 1200-cent octave). Whatever the rings and the played note add up to,
/// each voice is brought onto the nearest of them, so a patch is always a chord of the scale.
/// The degrees may be any cents at all, so just intonation, equal divisions other than twelve and
/// scales read from Scala files (<see cref="ScalaParser"/>) are held the same way as the modes.
///
/// <para>
/// The scale's first degree sits on the root's own pitch in twelve-tone equal temperament, in
/// the octave of middle C, and the scale repeats up and down from there. For a scale that
/// repeats at the octave the choice of octave makes no difference; for one that does not, it is
/// where the scale and the keyboard agree.
/// </para>
///
/// <para>
/// A scale never changes once it is made, so the audio thread can hold one while another thread
/// swaps in the next, and <see cref="Quantize"/> walks a plain array and allocates nothing.
/// </para>
/// </summary>
public sealed class Scale
{
    public const float OctaveCents = 1200f;

    /// <summary>The MIDI note the root C's first degree sits on.</summary>
    public const int MiddleC = 60;

    private readonly float[] degrees;

    /// <param name="degreesCents">The degrees above the root, in any order; the root itself (0) is always one of them, and what lies outside one period is left out.</param>
    public Scale(string name, IEnumerable<float> degreesCents, float periodCents = OctaveCents)
    {
        if (!(periodCents > 0f) || float.IsInfinity(periodCents))
            throw new ArgumentOutOfRangeException(nameof(periodCents));

        var sorted = degreesCents.Where(c => c > 0f && c < periodCents).Distinct().OrderBy(c => c).ToArray();
        degrees = [0f, ..sorted];
        Name = name;
        DegreesCents = degrees;
        PeriodCents = periodCents;
    }

    public string Name { get; }

    /// <summary>The degrees in one period, rising from the root at 0.</summary>
    public IReadOnlyList<float> DegreesCents { get; }

    public float PeriodCents { get; }

    /// <summary>Every semitone: the scale that leaves a keyboard as it is.</summary>
    public static Scale Chromatic { get; } = new("Chromatic", EqualSteps(12, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11));

    /// <summary>
    /// The built-in scales, in the order of the parameter table's list without its last entry,
    /// the scale read from a file. The two gamelan scales are the textbook idealisations: slendro
    /// as five equal steps to the octave, pelog as seven of nine equal steps. The two just scales
    /// are the 5-limit major and minor.
    /// </summary>
    public static IReadOnlyList<Scale> BuiltIn { get; } =
    [
        Chromatic,
        new("Major", [0f, 200f, 400f, 500f, 700f, 900f, 1100f]),
        new("Minor", [0f, 200f, 300f, 500f, 700f, 800f, 1000f]),
        new("Dorian", [0f, 200f, 300f, 500f, 700f, 900f, 1000f]),
        new("Phrygian", [0f, 100f, 300f, 500f, 700f, 800f, 1000f]),
        new("Lydian", [0f, 200f, 400f, 600f, 700f, 900f, 1100f]),
        new("Mixolydian", [0f, 200f, 400f, 500f, 700f, 900f, 1000f]),
        new("Locrian", [0f, 100f, 300f, 500f, 600f, 800f, 1000f]),
        new("Pentatonic Major", [0f, 200f, 400f, 700f, 900f]),
        new("Pentatonic Minor", [0f, 300f, 500f, 700f, 1000f]),
        new("Whole Tone", [0f, 200f, 400f, 600f, 800f, 1000f]),
        new("Pelog", EqualSteps(9, 0, 1, 2, 4, 5, 6, 7)),
        new("Slendro", EqualSteps(5, 0, 1, 2, 3, 4)),
        new("Just Major", [0f, Ratio(9, 8), Ratio(5, 4), Ratio(4, 3), Ratio(3, 2), Ratio(5, 3), Ratio(15, 8)]),
        new("Just Minor", [0f, Ratio(9, 8), Ratio(6, 5), Ratio(4, 3), Ratio(3, 2), Ratio(8, 5), Ratio(9, 5)]),
    ];

    /// <summary>A frequency ratio as cents.</summary>
    public static float Ratio(int numerator, int denominator) => (float)(1200.0 * Math.Log2((double)numerator / denominator));

    /// <summary>
    /// The scale's pitch nearest to <paramref name="note"/>; one that lies exactly between two
    /// goes to the upper.
    /// </summary>
    /// <param name="note">A MIDI note number, fractions allowed.</param>
    /// <param name="root">The scale's root as a pitch class, 0 = C ... 11 = B.</param>
    /// <returns>A MIDI note number with fractions: where the scale's pitch lies against twelve-tone equal temperament.</returns>
    public float Quantize(float note, int root)
    {
        var period = PeriodCents / 100f;
        var anchor = MiddleC + root;
        var relative = note - anchor;
        var periods = MathF.Floor(relative / period);
        var within = (relative - periods * period) * 100f;

        var best = 0f;
        var bestDistance = float.MaxValue;
        for (var i = 0; i < degrees.Length; i++)
        {
            var distance = MathF.Abs(degrees[i] - within);
            if (distance <= bestDistance)
            {
                bestDistance = distance;
                best = degrees[i];
            }
        }

        // The root of the next period up is a pitch of the scale too.
        if (PeriodCents - within <= bestDistance)
            best = PeriodCents;

        return anchor + periods * period + best / 100f;
    }

    private static float[] EqualSteps(int divisions, params int[] steps)
    {
        var cents = new float[steps.Length];
        for (var i = 0; i < steps.Length; i++)
            cents[i] = (float)(1200.0 * steps[i] / divisions);

        return cents;
    }
}
