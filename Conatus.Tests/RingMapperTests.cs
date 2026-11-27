using Conatus.Dsp.Shared;
using Conatus.Dsp.Voices;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;

namespace Conatus.Tests;

/// <summary>
/// The mapper's contract, which every later layer leans on: it is a pure function of the rings
/// and the markers, a ring with no spread gives all eight voices one value, moving one marker
/// changes one voice, and each ring reads the field in its own way. The contract is held for
/// both ways of picking; what tells the two apart is pinned below it.
/// </summary>
public class RingMapperTests
{
    private static readonly RingId[] PickedRings = [RingId.Pitch, RingId.Delay, RingId.Filter, RingId.Cross, RingId.Width];

    public static TheoryData<PickMode> Modes => [PickMode.Projected, PickMode.Stepped];

    private static void SetRing(float[] patch, RingId ring, float position, float spread)
    {
        patch[(int)ParameterTable.Ring(ring, RingPart.Position)] = position;
        patch[(int)ParameterTable.Ring(ring, RingPart.Spread)] = spread;
    }

    private static void SetMarker(float[] patch, int voice, float x, float y)
    {
        patch[(int)ParameterTable.Voice(voice, VoiceAxis.X)] = x;
        patch[(int)ParameterTable.Voice(voice, VoiceAxis.Y)] = y;
    }

    /// <summary>A patch with every ring and every marker somewhere of its own, wide spreads included.</summary>
    private static float[] RandomPatch(ulong seed)
    {
        var rng = new Xoshiro128(seed);
        var patch = ParameterTable.CreateDefaults();
        foreach (var ring in Enum.GetValues<RingId>())
            SetRing(patch, ring, rng.NextFloat(), rng.NextBipolar());

        for (var v = 0; v < ParameterTable.VoiceCount; v++)
            SetMarker(patch, v, rng.NextFloat(), rng.NextFloat());

        return patch;
    }

    private static VoiceMap Map(float[] patch, PickMode mode)
    {
        var map = new VoiceMap();
        RingMapper.Map(patch, mode, map);

        return map;
    }

    private static int Offset(VoiceMap map, int voice) => (map.Source[voice] - voice + ParameterTable.VoiceCount) % ParameterTable.VoiceCount;

    private static void AssertSameVoice(VoiceMap expected, VoiceMap actual, int voice)
    {
        Assert.Equal(expected.Semitones[voice], actual.Semitones[voice]);
        Assert.Equal(expected.DelaySeconds[voice], actual.DelaySeconds[voice]);
        Assert.Equal(expected.CutoffHz[voice], actual.CutoffHz[voice]);
        Assert.Equal(expected.Source[voice], actual.Source[voice]);
        Assert.Equal(expected.Pan[voice], actual.Pan[voice]);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void The_Same_Patch_Gives_The_Same_Voices(PickMode mode)
    {
        var patch = RandomPatch(1);
        var first = Map(patch, mode);

        // Into a holder that has just held another patch: nothing of it may be left behind.
        var reused = Map(RandomPatch(2), mode);
        RingMapper.Map(patch, mode, reused);

        for (var v = 0; v < ParameterTable.VoiceCount; v++)
            AssertSameVoice(first, reused, v);

        Assert.Equal(first.FmDepth, reused.FmDepth);
        Assert.Equal(first.AmDepth, reused.AmDepth);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Only_The_Rings_And_The_Markers_Are_Read(PickMode mode)
    {
        var patch = RandomPatch(3);
        var expected = Map(patch, mode);

        var rng = new Xoshiro128(4);
        foreach (var info in ParameterTable.All)
        {
            if (info.Group is not (ParamGroup.Rings or ParamGroup.Field))
                patch[info.Index] = info.FromNormalized(rng.NextFloat());
        }

        var actual = Map(patch, mode);
        for (var v = 0; v < ParameterTable.VoiceCount; v++)
            AssertSameVoice(expected, actual, v);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void A_Ring_With_No_Spread_Gives_Every_Voice_The_Same_Value(PickMode mode)
    {
        for (var seed = 1UL; seed <= 20; seed++)
        {
            var patch = RandomPatch(seed);
            foreach (var ring in Enum.GetValues<RingId>())
                patch[(int)ParameterTable.Ring(ring, RingPart.Spread)] = 0f;

            var map = Map(patch, mode);
            for (var v = 1; v < ParameterTable.VoiceCount; v++)
            {
                Assert.Equal(map.Semitones[0], map.Semitones[v]);
                Assert.Equal(map.DelaySeconds[0], map.DelaySeconds[v]);
                Assert.Equal(map.CutoffHz[0], map.CutoffHz[v]);
                Assert.Equal(map.Pan[0], map.Pan[v]);

                // The same routing for all eight: each listens the same number of voices on.
                Assert.Equal(Offset(map, 0), Offset(map, v));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Moving_One_Marker_Changes_Only_Its_Voice(PickMode mode)
    {
        var rng = new Xoshiro128(9);
        for (var seed = 1UL; seed <= 20; seed++)
        {
            var patch = RandomPatch(seed);
            var before = Map(patch, mode);

            var moved = (int)(seed % ParameterTable.VoiceCount);
            var x = patch[(int)ParameterTable.Voice(moved, VoiceAxis.X)];
            var y = patch[(int)ParameterTable.Voice(moved, VoiceAxis.Y)];
            SetMarker(patch, moved, x < 0.5f ? x + 0.4f : x - 0.4f, y < 0.5f ? y + 0.3f + 0.1f * rng.NextFloat() : y - 0.3f - 0.1f * rng.NextFloat());
            var after = Map(patch, mode);

            for (var v = 0; v < ParameterTable.VoiceCount; v++)
            {
                if (v != moved)
                    AssertSameVoice(before, after, v);
            }

            var changed = before.Semitones[moved] != after.Semitones[moved] || before.DelaySeconds[moved] != after.DelaySeconds[moved] || before.CutoffHz[moved] != after.CutoffHz[moved] || before.Source[moved] != after.Source[moved] || before.Pan[moved] != after.Pan[moved];
            Assert.True(changed, $"seed {seed}: a move right across the field left voice {moved + 1} as it was");
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Each_Ring_Reads_The_Field_In_Its_Own_Way(PickMode mode)
    {
        // Over the whole field, no two rings give the same picks: where one marker sits in one
        // ring's range says little about where it sits in another's.
        const int grid = 16;
        for (var a = 0; a < PickedRings.Length; a++)
        {
            for (var b = a + 1; b < PickedRings.Length; b++)
            {
                var different = 0;
                for (var i = 0; i < grid; i++)
                {
                    for (var j = 0; j < grid; j++)
                    {
                        var x = (i + 0.37f) / grid;
                        var y = (j + 0.61f) / grid;
                        if (MathF.Abs(RingMapper.Pick(PickedRings[a], mode, x, y) - RingMapper.Pick(PickedRings[b], mode, x, y)) > 0.02f)
                            different++;
                    }
                }

                Assert.True(different > grid * grid * 3 / 4, $"{mode}: {PickedRings[a]} and {PickedRings[b]} pick alike at {grid * grid - different} of {grid * grid} places");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void A_Pick_Stays_Between_Nought_And_One_Wherever_The_Marker_Is(PickMode mode)
    {
        float[] places = [float.NaN, float.NegativeInfinity, -3f, 0f, 0.001f, 0.125f, 0.5f, 0.875f, 0.999f, 1f, 7f, float.PositiveInfinity];
        foreach (var ring in Enum.GetValues<RingId>())
        {
            foreach (var x in places)
            {
                foreach (var y in places)
                    Assert.InRange(RingMapper.Pick(ring, mode, x, y), 0f, 1f);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Every_Ring_Can_Reach_Both_Ends_Of_Its_Range(PickMode mode)
    {
        const int grid = 64;
        foreach (var ring in PickedRings)
        {
            var lowest = 1f;
            var highest = 0f;
            for (var i = 0; i <= grid; i++)
            {
                for (var j = 0; j <= grid; j++)
                {
                    var pick = RingMapper.Pick(ring, mode, (float)i / grid, (float)j / grid);
                    lowest = MathF.Min(lowest, pick);
                    highest = MathF.Max(highest, pick);
                }
            }

            Assert.True(lowest < 0.01f && highest > 0.98f, $"{mode} {ring}: picks run from {lowest} to {highest}");
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void No_Voice_Listens_To_Itself(PickMode mode)
    {
        for (var seed = 1UL; seed <= 200; seed++)
        {
            var map = Map(RandomPatch(seed), mode);
            for (var v = 0; v < ParameterTable.VoiceCount; v++)
            {
                Assert.InRange(map.Source[v], 0, ParameterTable.VoiceCount - 1);
                Assert.NotEqual(v, map.Source[v]);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void The_Depth_Ring_Is_Read_Whole(PickMode mode)
    {
        var patch = RandomPatch(5);
        SetRing(patch, RingId.Depth, 0.35f, -0.6f);
        var map = Map(patch, mode);

        // Its position is the pitch depth and the size of its spread the level depth, whichever
        // way the spread points and wherever the markers are.
        Assert.Equal(0.35f, map.FmDepth);
        Assert.Equal(0.6f, map.AmDepth);

        SetRing(patch, RingId.Depth, 0.35f, 0.6f);
        for (var v = 0; v < ParameterTable.VoiceCount; v++)
            SetMarker(patch, v, 0.1f * v, 1f - 0.1f * v);

        map = Map(patch, mode);
        Assert.Equal(0.35f, map.FmDepth);
        Assert.Equal(0.6f, map.AmDepth);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Nothing_In_A_Patch_Can_Break_The_Map(PickMode mode)
    {
        foreach (var absurd in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1e30f, -1e30f })
        {
            var patch = ParameterTable.CreateDefaults();
            Array.Fill(patch, absurd);
            var map = Map(patch, mode);

            Assert.InRange(map.FmDepth, 0f, 1f);
            Assert.InRange(map.AmDepth, 0f, 1f);
            for (var v = 0; v < ParameterTable.VoiceCount; v++)
            {
                Assert.InRange(map.Semitones[v], -24f, 24f);
                Assert.InRange(map.DelaySeconds[v], RingMapper.MinDelaySeconds, RingMapper.MaxDelaySeconds);
                Assert.InRange(map.CutoffHz[v], RingMapper.MinCutoffHz, RingMapper.MaxCutoffHz);
                Assert.InRange(map.Pan[v], -1f, 1f);
                Assert.NotEqual(v, map.Source[v]);
            }
        }
    }

    [Fact]
    public void The_Pitch_Ring_Is_A_Circle_And_The_Others_Have_Ends()
    {
        Assert.Equal(0.2f, RingMapper.Fit(RingId.Pitch, 1.2f), 5);
        Assert.Equal(0.75f, RingMapper.Fit(RingId.Pitch, -0.25f), 5);
        Assert.Equal(0f, RingMapper.Fit(RingId.Pitch, 1f));
        Assert.Equal(0.4f, RingMapper.Fit(RingId.Pitch, 0.4f));

        foreach (var ring in new[] { RingId.Delay, RingId.Filter, RingId.Cross, RingId.Width })
        {
            Assert.Equal(1f, RingMapper.Fit(ring, 1.2f));
            Assert.Equal(0f, RingMapper.Fit(ring, -0.25f));
            Assert.Equal(0.4f, RingMapper.Fit(ring, 0.4f));
        }

        // Through the whole map: a reach that runs off the top of the pitch ring comes back at
        // the bottom, and one that runs off the top of the filter ring stops there.
        var patch = ParameterTable.CreateDefaults();
        SetRing(patch, RingId.Pitch, 0.9f, 0.5f);
        SetRing(patch, RingId.Filter, 0.9f, 0.5f);
        SetMarker(patch, 0, 0.5f, 1f);
        SetMarker(patch, 1, 1f, 1f);
        var map = Map(patch, PickMode.Projected);

        Assert.Equal(RingMapper.SemitonesAt(0.4f), map.Semitones[0], 3);
        Assert.Equal(RingMapper.MaxCutoffHz, map.CutoffHz[1], 0);
    }

    [Fact]
    public void A_Ring_Value_Means_What_The_Panel_Says()
    {
        Assert.Equal(0f, RingMapper.SemitonesAt(0.5f));
        Assert.Equal(-24f, RingMapper.SemitonesAt(0f));
        Assert.Equal(12f, RingMapper.SemitonesAt(0.75f));

        Assert.Equal(0.0001f, RingMapper.DelayAt(0f), 7);
        Assert.Equal(0.01f, RingMapper.DelayAt(0.5f), 5);
        Assert.Equal(1f, RingMapper.DelayAt(1f), 3);

        Assert.Equal(40f, RingMapper.CutoffAt(0f), 2);
        Assert.Equal(18000f, RingMapper.CutoffAt(1f), 0);
        Assert.Equal(MathF.Sqrt(40f * 18000f), RingMapper.CutoffAt(0.5f), 0);

        Assert.Equal(-1f, RingMapper.PanAt(0f));
        Assert.Equal(0f, RingMapper.PanAt(0.5f));
        Assert.Equal(1f, RingMapper.PanAt(1f));

        // The seven routings share the ring in equal parts, from the next voice round to the one before.
        Assert.Equal(1, RingMapper.OffsetAt(0f));
        Assert.Equal(7, RingMapper.OffsetAt(1f));
        for (var k = 0; k < 7; k++)
            Assert.Equal(k + 1, RingMapper.OffsetAt((k + 0.5f) / 7f));

        // The delay ring spans exactly what a voice's delay line can do.
        Assert.Equal(VoiceDelay.MinSeconds, RingMapper.MinDelaySeconds);
        Assert.Equal(VoiceDelay.MaxSeconds, RingMapper.MaxDelaySeconds);
    }

    [Fact]
    public void Projected_Reads_The_Field_As_A_Stage()
    {
        var patch = ParameterTable.CreateDefaults();
        foreach (var ring in PickedRings)
            SetRing(patch, ring, 0.2f, 0.6f);

        SetMarker(patch, 0, 0.3f, 0.4f);
        var here = Map(patch, PickMode.Projected);

        // To the right: further right between the speakers, and the pitch stays where it was.
        SetMarker(patch, 0, 0.6f, 0.4f);
        var right = Map(patch, PickMode.Projected);
        Assert.True(right.Pan[0] > here.Pan[0]);
        Assert.Equal(here.Semitones[0], right.Semitones[0]);

        // Up: higher, and no further left or right.
        SetMarker(patch, 0, 0.3f, 0.7f);
        var up = Map(patch, PickMode.Projected);
        Assert.True(up.Semitones[0] > here.Semitones[0]);
        Assert.Equal(here.Pan[0], up.Pan[0]);

        // Up and to the right together: a longer delay. Away from the centre: a higher cutoff.
        SetMarker(patch, 0, 0.5f, 0.6f);
        var diagonal = Map(patch, PickMode.Projected);
        Assert.True(diagonal.DelaySeconds[0] > here.DelaySeconds[0]);

        SetMarker(patch, 0, 0.5f, 0.5f);
        var centre = Map(patch, PickMode.Projected);
        SetMarker(patch, 0, 0.9f, 0.1f);
        var corner = Map(patch, PickMode.Projected);
        Assert.True(corner.CutoffHz[0] > here.CutoffHz[0] && here.CutoffHz[0] > centre.CutoffHz[0]);

        // Round the centre, clockwise from the top: the routing turns through all seven.
        var offsets = new HashSet<int>();
        for (var step = 0; step < 64; step++)
        {
            var angle = MathF.Tau * (step + 0.5f) / 64f;
            Assert.Equal((step + 0.5f) / 64f, RingMapper.Pick(RingId.Cross, PickMode.Projected, 0.5f + 0.3f * MathF.Sin(angle), 0.5f + 0.3f * MathF.Cos(angle)), 4);
            SetRing(patch, RingId.Cross, 0f, 1f);
            SetMarker(patch, 0, 0.5f + 0.3f * MathF.Sin(angle), 0.5f + 0.3f * MathF.Cos(angle));
            offsets.Add(Offset(Map(patch, PickMode.Projected), 0));
        }

        Assert.Equal(7, offsets.Count);
    }

    [Fact]
    public void Projected_Slides_As_A_Marker_Moves()
    {
        // A small move is a small change in every ring that slides (the routing is a whole
        // number and steps in either mode; the angle it is read from has its seam at the top).
        var rng = new Xoshiro128(21);
        foreach (var ring in new[] { RingId.Pitch, RingId.Delay, RingId.Filter, RingId.Width })
        {
            for (var k = 0; k < 2000; k++)
            {
                var x = rng.NextFloat();
                var y = rng.NextFloat();
                var moved = RingMapper.Pick(ring, PickMode.Projected, x + 0.001f, y + 0.001f);

                Assert.True(MathF.Abs(moved - RingMapper.Pick(ring, PickMode.Projected, x, y)) < 0.005f, $"{ring} at ({x}, {y})");
            }
        }
    }

    [Fact]
    public void The_Init_Patch_Projected_Is_Mirrored_Left_And_Right()
    {
        // The init markers sit round a circle: each pitch but the top and the bottom one is held
        // by two voices, one on either side, and every voice listens to the next one round.
        var map = Map(ParameterTable.CreateDefaults(), PickMode.Projected);
        for (var v = 1; v <= 3; v++)
        {
            var mirror = ParameterTable.VoiceCount - v;
            Assert.Equal(map.Semitones[v], map.Semitones[mirror], 1e-4f);
            Assert.Equal(map.Pan[v], -map.Pan[mirror], 1e-4f);
            Assert.Equal(map.CutoffHz[v], map.CutoffHz[mirror], 0.5f);
        }

        Assert.Equal(0f, map.Pan[0], 1e-4f);
        Assert.Equal(0f, map.Pan[4], 1e-4f);
        for (var v = 0; v < ParameterTable.VoiceCount; v++)
            Assert.Equal(1, Offset(map, v));
    }

    [Fact]
    public void Stepped_Holds_Its_Value_Inside_A_Cell_And_Uses_Every_Step()
    {
        foreach (var ring in PickedRings)
        {
            var uses = new int[RingMapper.StepsPerRing];
            for (var row = 0; row < RingMapper.CellsPerAxis; row++)
            {
                for (var column = 0; column < RingMapper.CellsPerAxis; column++)
                {
                    var x = (column + 0.5f) / RingMapper.CellsPerAxis;
                    var y = (row + 0.5f) / RingMapper.CellsPerAxis;
                    var pick = RingMapper.Pick(ring, PickMode.Stepped, x, y);

                    // One of the eight steps, and the same anywhere in the cell.
                    var step = pick * (RingMapper.StepsPerRing - 1);
                    Assert.Equal(MathF.Round(step), step, 4);
                    Assert.Equal(pick, RingMapper.Pick(ring, PickMode.Stepped, x - 0.06f, y + 0.06f));
                    Assert.Equal(pick, RingMapper.Pick(ring, PickMode.Stepped, x + 0.06f, y - 0.06f));
                    uses[(int)MathF.Round(step)]++;
                }
            }

            // A shuffle, not a pattern, and an even one: every step is held by as many cells as any other.
            Assert.All(uses, count => Assert.Equal(RingMapper.CellsPerAxis * RingMapper.CellsPerAxis / RingMapper.StepsPerRing, count));
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Mapping_Does_Not_Allocate(PickMode mode)
    {
        var patch = RandomPatch(8);
        var map = new VoiceMap();
        for (var pass = 0; pass < 2; pass++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var k = 0; k < 1000; k++)
            {
                patch[(int)ParamId.Voice1X] = (k & 15) / 16f;
                RingMapper.Map(patch, mode, map);
            }

            var after = GC.GetAllocatedBytesForCurrentThread();
            if (pass == 1)
                Assert.Equal(0, after - before);
        }
    }
}
