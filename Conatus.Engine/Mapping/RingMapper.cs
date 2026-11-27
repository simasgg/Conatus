using Conatus.Engine.Parameters;

namespace Conatus.Engine.Mapping;

/// <summary>
/// How a marker's place on the field becomes its voice's place along a ring's range. Two ways are
/// built so they can be heard side by side on the same patches; one stays and the other is taken
/// out again.
/// </summary>
public enum PickMode
{
    /// <summary>Each ring reads the field along its own axis; a value slides as a marker moves.</summary>
    Projected,

    /// <summary>The field is a grid of cells and every cell holds one step for each ring; a value jumps as a marker crosses into another cell.</summary>
    Stepped,
}

/// <summary>
/// The one place where the rings and the markers meet. A ring says where a range starts
/// (<c>position</c>) and how far it reaches (<c>spread</c>, whose sign is the direction); a
/// voice's marker says how far along that reach the voice sits (<c>pick</c>, 0-1):
/// <c>value = fit(position + spread * pick)</c>. The pitch ring is a circle, so its value wraps;
/// the others end at 0 and 1 and are held there. The depth ring is the exception: it is read
/// whole, its position as the pitch modulation depth and the size of its spread as the level
/// modulation depth, the same for every voice.
///
/// <para>
/// The mapping is a pure function of the twelve ring values and the sixteen marker coordinates.
/// The same patch gives the same eight voices, so a preset recalls exactly; a ring with no
/// spread gives all eight voices the same value; moving one marker changes one voice only; and
/// each ring reads the field in its own way, so one move of a marker is five different moves.
/// </para>
///
/// <para>
/// Read as <see cref="PickMode.Projected"/>, the field is a stage: left to right is the place
/// between the speakers (WIDTH), bottom to top the pitch (PITCH), the diagonal from the bottom
/// left to the top right the delay time (DELAY), the distance from the centre the cutoff (FILTER)
/// and the angle round the centre, clockwise from the top, the voice listened to (CROSS). Read
/// as <see cref="PickMode.Stepped"/>, the field is eight by eight cells, and each ring has its
/// own fixed shuffle that deals its eight steps out over them, every step to eight cells.
/// </para>
///
/// <para>
/// <see cref="Map"/> runs at the control tick on the audio thread and does not allocate.
/// </para>
/// </summary>
public static class RingMapper
{
    /// <summary>The pitch ring's whole circle, centred on the played note: a value of 0.5 is the note itself.</summary>
    public const float PitchRangeSemitones = 48f;

    public const float MinDelaySeconds = 0.0001f;
    public const float MaxDelaySeconds = 1f;
    public const float MinCutoffHz = 40f;
    public const float MaxCutoffHz = 18000f;

    public const int CellsPerAxis = 8;
    public const int StepsPerRing = 8;

    // Corner to centre: the farthest a marker can be from the middle of the field.
    private const float MaxRadius = 0.70710678f;

    private static readonly float DelayLogRange = MathF.Log(MaxDelaySeconds / MinDelaySeconds);
    private static readonly float CutoffLogRange = MathF.Log(MaxCutoffHz / MinCutoffHz);
    private static readonly byte[][] StepTables = BuildStepTables();

    /// <param name="values">Every parameter in its own units, indexed by <see cref="ParamId"/>; only the rings and the markers are read.</param>
    public static void Map(ReadOnlySpan<float> values, PickMode mode, VoiceMap map)
    {
        map.FmDepth = Clamp01(values[(int)ParamId.DepthPosition]);
        map.AmDepth = Clamp01(MathF.Abs(values[(int)ParamId.DepthSpread]));

        for (var v = 0; v < ParameterTable.VoiceCount; v++)
        {
            var x = values[(int)ParameterTable.Voice(v, VoiceAxis.X)];
            var y = values[(int)ParameterTable.Voice(v, VoiceAxis.Y)];

            map.Semitones[v] = SemitonesAt(Value(values, RingId.Pitch, mode, x, y));
            map.DelaySeconds[v] = DelayAt(Value(values, RingId.Delay, mode, x, y));
            map.CutoffHz[v] = CutoffAt(Value(values, RingId.Filter, mode, x, y));
            map.Source[v] = (v + OffsetAt(Value(values, RingId.Cross, mode, x, y))) % ParameterTable.VoiceCount;
            map.Pan[v] = PanAt(Value(values, RingId.Width, mode, x, y));
        }
    }

    /// <summary>
    /// How far along <paramref name="ring"/>'s reach a marker at (<paramref name="x"/>,
    /// <paramref name="y"/>) sits, 0-1. The depth ring is not picked from and gives 0.
    /// </summary>
    public static float Pick(RingId ring, PickMode mode, float x, float y)
    {
        x = Clamp01(x);
        y = Clamp01(y);
        if (ring == RingId.Depth)
            return 0f;

        return mode == PickMode.Stepped ? Stepped(ring, x, y) : Projected(ring, x, y);
    }

    /// <summary>Brings <c>position + spread * pick</c> back onto the ring: round the circle for the pitch ring, held at the ends for the others.</summary>
    public static float Fit(RingId ring, float value)
    {
        if (ring != RingId.Pitch)
            return Clamp01(value);

        var wrapped = value - MathF.Floor(value);

        return wrapped >= 0f && wrapped < 1f ? wrapped : 0f;
    }

    /// <summary>A pitch ring value as semitones from the played note: 0.5 is the note, the circle closes two octaves away from it.</summary>
    public static float SemitonesAt(float value) => (value - 0.5f) * PitchRangeSemitones;

    /// <summary>A delay ring value as a time, on a logarithmic scale from the shortest to the longest.</summary>
    public static float DelayAt(float value) => Clamp(MinDelaySeconds * MathF.Exp(Clamp01(value) * DelayLogRange), MinDelaySeconds, MaxDelaySeconds);

    /// <summary>A filter ring value as a cutoff, on a logarithmic scale.</summary>
    public static float CutoffAt(float value) => Clamp(MinCutoffHz * MathF.Exp(Clamp01(value) * CutoffLogRange), MinCutoffHz, MaxCutoffHz);

    /// <summary>A cross ring value as how many voices further round the circle a voice listens: 1 to 7, so never to itself.</summary>
    public static int OffsetAt(float value) => 1 + Math.Min(ParameterTable.VoiceCount - 2, (int)(Clamp01(value) * (ParameterTable.VoiceCount - 1)));

    /// <summary>A width ring value as a place between left (-1) and right (+1).</summary>
    public static float PanAt(float value) => 2f * value - 1f;

    private static float Value(ReadOnlySpan<float> values, RingId ring, PickMode mode, float x, float y)
    {
        var position = Clamp01(values[(int)ParameterTable.Ring(ring, RingPart.Position)]);
        var spread = Clamp(values[(int)ParameterTable.Ring(ring, RingPart.Spread)], -1f, 1f);

        return Fit(ring, position + spread * Pick(ring, mode, x, y));
    }

    private static float Projected(RingId ring, float x, float y)
    {
        var dx = x - 0.5f;
        var dy = y - 0.5f;
        switch (ring)
        {
            case RingId.Pitch:
                return y;
            case RingId.Delay:
                return 0.5f * (x + y);
            case RingId.Filter:
                return Clamp01(MathF.Sqrt(dx * dx + dy * dy) / MaxRadius);
            case RingId.Cross:
                // Clockwise from the top, so the markers of the init patch read 0, 1/8, 2/8 ... in voice order.
                var turn = MathF.Atan2(dx, dy) / MathF.Tau;

                return turn < 0f ? turn + 1f : turn;
            default:
                return x;
        }
    }

    private static float Stepped(RingId ring, float x, float y) => StepTables[(int)ring][Cell(y) * CellsPerAxis + Cell(x)] / (float)(StepsPerRing - 1);

    private static int Cell(float coordinate) => Math.Min(CellsPerAxis - 1, (int)(coordinate * CellsPerAxis));

    /// <summary>
    /// For each ring, which step every cell of the field holds: each step in as many cells as
    /// any other, dealt out by a fixed shuffle of the ring's own. Whole-number arithmetic only,
    /// so a cell holds the same step on every machine and in every version.
    /// </summary>
    private static byte[][] BuildStepTables()
    {
        const int cells = CellsPerAxis * CellsPerAxis;
        var tables = new byte[ParameterTable.RingCount][];
        for (var ring = 0; ring < tables.Length; ring++)
        {
            var table = new byte[cells];
            for (var i = 0; i < cells; i++)
                table[i] = (byte)(i % StepsPerRing);

            var state = 0x9E3779B9u * (uint)(ring + 1);
            for (var i = cells - 1; i > 0; i--)
            {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                var j = (int)(state % (uint)(i + 1));
                (table[i], table[j]) = (table[j], table[i]);
            }

            tables[ring] = table;
        }

        return tables;
    }

    // Written so that something that is not a number comes out as the lower bound.
    private static float Clamp(float value, float min, float max) => value > min ? value < max ? value : max : min;

    private static float Clamp01(float value) => value > 0f ? value < 1f ? value : 1f : 0f;
}
