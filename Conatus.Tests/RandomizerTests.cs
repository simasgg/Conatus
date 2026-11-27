using Conatus.Engine;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;

namespace Conatus.Tests;

/// <summary>
/// The randomizer's promises: a seed is a patch, a scope touches its own parameters and nothing
/// else, the scopes do not disturb each other's rolls, and every roll is a patch that can be
/// heard - inside every range, clear of the ends of the rings, centred between the speakers.
/// </summary>
public class RandomizerTests
{
    private static float[] Roll(ulong seed, RandomizeScope scope = RandomizeScope.All)
    {
        var bank = new ParameterBank();
        Randomizer.Randomize(bank, seed, scope);
        var values = new float[bank.Count];
        bank.CopyTo(values);

        return values;
    }

    private static float Ring(float[] patch, RingId ring, RingPart part) => patch[(int)ParameterTable.Ring(ring, part)];

    [Fact]
    public void The_Scopes_Are_The_Parameter_Tables_List()
    {
        Assert.Equal(ParameterTable.RandomizeScopes, Enum.GetNames<RandomizeScope>());
    }

    [Fact]
    public void A_Seed_Is_A_Patch()
    {
        Assert.Equal(Roll(7), Roll(7));
        Assert.NotEqual(Roll(7), Roll(8));

        // Not one seed in a hundred repeats another's rings or markers.
        var seen = new HashSet<string>();
        for (var seed = 1UL; seed <= 100; seed++)
            Assert.True(seen.Add(string.Join(' ', Roll(seed))), $"seed {seed} repeats an earlier patch");
    }

    [Theory]
    [InlineData(RandomizeScope.All, true, true)]
    [InlineData(RandomizeScope.Rings, true, false)]
    [InlineData(RandomizeScope.Field, false, true)]
    [InlineData(RandomizeScope.Sound, false, false)]
    public void A_Scope_Touches_Its_Own_Parameters_Only(RandomizeScope scope, bool rings, bool field)
    {
        var defaults = ParameterTable.CreateDefaults();
        var patch = Roll(11, scope);
        var ringsMoved = false;
        var fieldMoved = false;
        foreach (var info in ParameterTable.All)
        {
            var moved = patch[info.Index] != defaults[info.Index];
            switch (info.Group)
            {
                case ParamGroup.Rings:
                    ringsMoved |= moved;
                    break;
                case ParamGroup.Field:
                    fieldMoved |= moved;
                    break;
                default:
                    Assert.False(moved, $"{scope} changed {info.Id}");
                    break;
            }
        }

        Assert.Equal(rings, ringsMoved);
        Assert.Equal(field, fieldMoved);
    }

    [Fact]
    public void A_Scope_Rolls_The_Same_Alone_As_With_The_Others()
    {
        for (var seed = 1UL; seed <= 10; seed++)
        {
            var all = Roll(seed);
            var rings = Roll(seed, RandomizeScope.Rings);
            var field = Roll(seed, RandomizeScope.Field);
            foreach (var info in ParameterTable.All)
            {
                if (info.Group == ParamGroup.Rings)
                    Assert.Equal(all[info.Index], rings[info.Index]);

                if (info.Group == ParamGroup.Field)
                    Assert.Equal(all[info.Index], field[info.Index]);
            }
        }
    }

    [Fact]
    public void Every_Roll_Is_A_Patch_That_Can_Be_Heard()
    {
        var unisons = 0;
        var oneRouting = 0;
        var deepPitch = 0;
        var map = new VoiceMap();
        const int rolls = 2000;
        for (var seed = 1UL; seed <= rolls; seed++)
        {
            var patch = Roll(seed);

            // Markers keep clear of the field's edge.
            for (var v = 0; v < ParameterTable.VoiceCount; v++)
            {
                Assert.InRange(patch[(int)ParameterTable.Voice(v, VoiceAxis.X)], 0.05f, 0.95f);
                Assert.InRange(patch[(int)ParameterTable.Voice(v, VoiceAxis.Y)], 0.05f, 0.95f);
            }

            // The rings that have ends keep their whole reach between them, so no voices pile
            // up on a ring's last value; the filter's reach stays where it is heard.
            foreach (var ring in new[] { RingId.Delay, RingId.Filter, RingId.Cross, RingId.Width })
            {
                var position = Ring(patch, ring, RingPart.Position);
                var end = position + Ring(patch, ring, RingPart.Spread);
                Assert.InRange(position, 0f, 1f);
                Assert.InRange(end, -1e-6f, 1f + 1e-6f);
            }

            Assert.True(Ring(patch, RingId.Filter, RingPart.Position) >= 0.4f - 1e-6f && Ring(patch, RingId.Filter, RingPart.Position) + Ring(patch, RingId.Filter, RingPart.Spread) >= 0.4f - 1e-6f);
            Assert.True(Ring(patch, RingId.Delay, RingPart.Position) <= 0.8f + 1e-6f && Ring(patch, RingId.Delay, RingPart.Position) + Ring(patch, RingId.Delay, RingPart.Spread) <= 0.8f + 1e-6f);

            // The voices are spread evenly about the centre, over at least a fifth of the width.
            Assert.Equal(0.5f, Ring(patch, RingId.Width, RingPart.Position) + 0.5f * Ring(patch, RingId.Width, RingPart.Spread), 4);
            Assert.True(MathF.Abs(Ring(patch, RingId.Width, RingPart.Spread)) >= 0.2f - 1e-6f);

            Assert.InRange(Ring(patch, RingId.Depth, RingPart.Position), 0f, 0.6f);
            Assert.InRange(Ring(patch, RingId.Depth, RingPart.Spread), 0f, 0.8f);

            if (Ring(patch, RingId.Pitch, RingPart.Spread) == 0f)
                unisons++;

            if (Ring(patch, RingId.Cross, RingPart.Spread) == 0f)
                oneRouting++;

            if (Ring(patch, RingId.Depth, RingPart.Position) > 0.3f)
                deepPitch++;

            // And the patch maps: every voice somewhere inside every range.
            foreach (var mode in Enum.GetValues<PickMode>())
            {
                RingMapper.Map(patch, mode, map);
                for (var v = 0; v < ParameterTable.VoiceCount; v++)
                {
                    Assert.InRange(map.CutoffHz[v], 450f, RingMapper.MaxCutoffHz);
                    Assert.InRange(map.DelaySeconds[v], RingMapper.MinDelaySeconds, 0.16f);
                    Assert.InRange(map.Pan[v], -1f, 1f);
                    Assert.NotEqual(v, map.Source[v]);
                }
            }
        }

        // The mix a roll is drawn from: some unisons, many single routings, few deep pitch depths.
        Assert.InRange(unisons, rolls * 0.10, rolls * 0.20);
        Assert.InRange(oneRouting, rolls * 0.33, rolls * 0.47);
        Assert.InRange(deepPitch, rolls * 0.13, rolls * 0.27);
    }

    [Fact]
    public void Rolled_Values_Fill_Their_Ranges()
    {
        // Over many seeds each rolled value covers what it is meant to, on both sides where it has two.
        var lowest = ParameterTable.CreateDefaults();
        var highest = ParameterTable.CreateDefaults();
        Array.Fill(lowest, float.MaxValue);
        Array.Fill(highest, float.MinValue);
        for (var seed = 1UL; seed <= 2000; seed++)
        {
            var patch = Roll(seed);
            for (var i = 0; i < patch.Length; i++)
            {
                lowest[i] = MathF.Min(lowest[i], patch[i]);
                highest[i] = MathF.Max(highest[i], patch[i]);
            }
        }

        foreach (var ring in new[] { RingId.Pitch, RingId.Delay, RingId.Filter, RingId.Cross, RingId.Width })
        {
            var spread = (int)ParameterTable.Ring(ring, RingPart.Spread);
            Assert.True(lowest[spread] < -0.3f && highest[spread] > 0.3f, $"{ring} spread runs from {lowest[spread]} to {highest[spread]}");
        }

        for (var v = 0; v < ParameterTable.VoiceCount; v++)
        {
            foreach (var axis in Enum.GetValues<VoiceAxis>())
            {
                var id = (int)ParameterTable.Voice(v, axis);
                Assert.True(lowest[id] < 0.1f && highest[id] > 0.9f, $"voice {v + 1} {axis} runs from {lowest[id]} to {highest[id]}");
            }
        }
    }
}
