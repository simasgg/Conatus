using Conatus.Dsp.Shared;
using Conatus.Engine;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;

namespace Conatus.Tests;

/// <summary>
/// The randomizer's promises: a seed is a patch, a scope touches its own parameters and nothing
/// else, the scopes do not disturb each other's rolls, and every roll is a patch that can be
/// heard - inside every range, clear of the ends of the rings, centred between the speakers, a
/// held note that stays in hearing, a room that is neither nothing nor everything. Then what
/// stands between a roll and the patch: the amount, the locks, and the trigger as a host fires it.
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

    private static float[] Values(ParameterBank bank)
    {
        var values = new float[bank.Count];
        bank.CopyTo(values);

        return values;
    }

    private static readonly ParamId[] SoundSettings =
    [
        ParamId.PulseWidth, ParamId.Resonance, ParamId.DelayFeedback,
        ParamId.Attack, ParamId.Decay, ParamId.Sustain, ParamId.Release,
        ParamId.ReverbSize, ParamId.ReverbDecay, ParamId.ReverbLean, ParamId.ReverbDiffuse, ParamId.ReverbColor, ParamId.ReverbWander, ParamId.ReverbMix,
    ];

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
    [InlineData(RandomizeScope.All, true, true, true)]
    [InlineData(RandomizeScope.Rings, true, false, false)]
    [InlineData(RandomizeScope.Field, false, true, false)]
    [InlineData(RandomizeScope.Sound, false, false, true)]
    public void A_Scope_Touches_Its_Own_Parameters_Only(RandomizeScope scope, bool rings, bool field, bool sound)
    {
        var defaults = ParameterTable.CreateDefaults();
        var patch = Roll(11, scope);
        var ringsMoved = false;
        var fieldMoved = false;
        var soundMoved = false;
        foreach (var info in ParameterTable.All)
        {
            var moved = patch[info.Index] != defaults[info.Index];
            if (info.Group == ParamGroup.Rings)
                ringsMoved |= moved;
            else if (info.Group == ParamGroup.Field)
                fieldMoved |= moved;
            else if (SoundSettings.Contains(info.Id))
                soundMoved |= moved;
            else
                Assert.False(moved, $"{scope} changed {info.Id}");
        }

        Assert.Equal(rings, ringsMoved);
        Assert.Equal(field, fieldMoved);
        Assert.Equal(sound, soundMoved);
    }

    [Fact]
    public void What_Is_The_Players_Is_Never_Rolled()
    {
        // The scale, the tuning, the EQ, the volume and every switch of playing and setup stay
        // where they are put, whatever the seed.
        var bank = new ParameterBank();
        foreach (var info in ParameterTable.All)
        {
            if (info.Kind != ParamKind.Trigger)
                bank.SetNormalized(info.Id, info.IsDiscrete ? 1f : 0.37f);
        }

        var before = Values(bank);
        for (var seed = 1UL; seed <= 200; seed++)
            Randomizer.Randomize(bank, seed);

        var after = Values(bank);
        foreach (var info in ParameterTable.All)
        {
            if (info.Group is ParamGroup.Rings or ParamGroup.Field || SoundSettings.Contains(info.Id))
                Assert.NotEqual(before[info.Index], after[info.Index]);
            else
                Assert.Equal(before[info.Index], after[info.Index]);
        }
    }

    [Fact]
    public void A_Scope_Rolls_The_Same_Alone_As_With_The_Others()
    {
        for (var seed = 1UL; seed <= 10; seed++)
        {
            var all = Roll(seed);
            var rings = Roll(seed, RandomizeScope.Rings);
            var field = Roll(seed, RandomizeScope.Field);
            var sound = Roll(seed, RandomizeScope.Sound);
            foreach (var info in ParameterTable.All)
            {
                if (info.Group == ParamGroup.Rings)
                    Assert.Equal(all[info.Index], rings[info.Index]);

                if (info.Group == ParamGroup.Field)
                    Assert.Equal(all[info.Index], field[info.Index]);

                if (SoundSettings.Contains(info.Id))
                    Assert.Equal(all[info.Index], sound[info.Index]);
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

    [Fact]
    public void A_Rolled_Sound_Can_Be_Played()
    {
        var evenRooms = 0;
        var lowest = new float[ParameterTable.Count];
        var highest = new float[ParameterTable.Count];
        Array.Fill(lowest, float.MaxValue);
        Array.Fill(highest, float.MinValue);
        const int rolls = 2000;
        for (var seed = 1UL; seed <= rolls; seed++)
        {
            var patch = Roll(seed, RandomizeScope.Sound);
            for (var i = 0; i < patch.Length; i++)
            {
                lowest[i] = MathF.Min(lowest[i], patch[i]);
                highest[i] = MathF.Max(highest[i], patch[i]);
            }

            // A key gets an answer within a second and a half, a held note stays well in
            // hearing, and the voices are neither lost in the room nor left without one.
            Assert.InRange(patch[(int)ParamId.Attack], 0.002f, 1.5f + 1e-4f);
            Assert.InRange(patch[(int)ParamId.Sustain], 0.4f, 1f);
            Assert.InRange(patch[(int)ParamId.Release], 0.1f, 6f + 1e-3f);
            Assert.InRange(patch[(int)ParamId.ReverbMix], 0.1f, 0.6f);
            Assert.InRange(patch[(int)ParamId.PulseWidth], 0.1f, 0.9f);
            Assert.InRange(patch[(int)ParamId.Resonance], 0f, 0.7f);
            Assert.InRange(patch[(int)ParamId.DelayFeedback], 0f, 0.9f);
            Assert.InRange(patch[(int)ParamId.ReverbLean], -0.6f, 0.6f);
            if (patch[(int)ParamId.ReverbLean] == 0f)
                evenRooms++;
        }

        // Each setting covers what it is meant to, and the room stands straight most of the time.
        Assert.InRange(evenRooms, rolls * 0.63, rolls * 0.77);
        Assert.True(lowest[(int)ParamId.ReverbLean] < -0.4f && highest[(int)ParamId.ReverbLean] > 0.4f);
        Assert.True(lowest[(int)ParamId.Attack] < 0.003f && highest[(int)ParamId.Attack] > 1f);
        Assert.True(lowest[(int)ParamId.Sustain] < 0.45f && highest[(int)ParamId.Sustain] > 0.95f);
        Assert.True(lowest[(int)ParamId.PulseWidth] < 0.15f && highest[(int)ParamId.PulseWidth] > 0.85f);
        Assert.True(lowest[(int)ParamId.ReverbSize] < 0.25f && highest[(int)ParamId.ReverbSize] > 0.95f);
        Assert.True(lowest[(int)ParamId.ReverbDecay] < 0.15f && highest[(int)ParamId.ReverbDecay] > 0.55f);
        Assert.True(lowest[(int)ParamId.ReverbMix] < 0.12f && highest[(int)ParamId.ReverbMix] > 0.58f);
    }

    [Fact]
    public void The_Amount_Is_How_Far_The_Patch_Goes_Toward_The_Roll()
    {
        var start = ParameterTable.CreateDefaults();
        var roll = Roll(21);

        // None of the way: nothing moves. All of the way: the roll itself, whatever was there.
        var none = new ParameterBank();
        Randomizer.Randomize(none, 21, RandomizeScope.All, 0f);
        Assert.Equal(start, Values(none));

        var whole = new ParameterBank();
        Randomizer.Randomize(whole, 5);
        Randomizer.Randomize(whole, 21, RandomizeScope.All, 1f);
        Assert.Equal(roll, Values(whole));

        // Part of the way: each parameter that far along its own scale, so a time moves by a
        // ratio and a ring by a distance.
        var part = new ParameterBank();
        Randomizer.Randomize(part, 21, RandomizeScope.All, 0.25f);
        var quarter = Values(part);
        var moved = 0;
        foreach (var info in ParameterTable.All)
        {
            var from = info.ToNormalized(start[info.Index]);
            var to = info.ToNormalized(roll[info.Index]);
            Assert.Equal(from + (to - from) * 0.25f, info.ToNormalized(quarter[info.Index]), 1e-4f);
            if (quarter[info.Index] != start[info.Index])
                moved++;
        }

        Assert.True(moved >= 36, $"only {moved} parameters moved");
        Assert.Equal(0.005f * MathF.Pow(roll[(int)ParamId.Attack] / 0.005f, 0.25f), quarter[(int)ParamId.Attack], 1e-5f);

        // The same seed again and again closes in on its roll.
        for (var i = 0; i < 40; i++)
            Randomizer.Randomize(part, 21, RandomizeScope.All, 0.25f);

        var arrived = Values(part);
        foreach (var info in ParameterTable.All)
            Assert.Equal(info.ToNormalized(roll[info.Index]), info.ToNormalized(arrived[info.Index]), 1e-3f);
    }

    [Fact]
    public void A_Locked_Parameter_Is_Left_Alone_And_Changes_Nothing_Else()
    {
        var locks = new bool[ParameterTable.Count];
        ParamId[] locked = [ParamId.PitchPosition, ParamId.PitchSpread, ParamId.Voice4X, ParamId.Attack, ParamId.ReverbMix];
        foreach (var id in locked)
            locks[(int)id] = true;

        var start = ParameterTable.CreateDefaults();
        for (var seed = 1UL; seed <= 20; seed++)
        {
            var free = Roll(seed);
            var bank = new ParameterBank();
            Randomizer.Randomize(bank, seed, RandomizeScope.All, 1f, locks);
            var held = Values(bank);
            foreach (var info in ParameterTable.All)
                Assert.Equal(locks[info.Index] ? start[info.Index] : free[info.Index], held[info.Index]);
        }
    }

    [Fact]
    public void The_Trigger_Rolls_With_What_The_Parameters_Say()
    {
        var engine = new ConatusEngine();
        var bank = engine.Parameters;
        var seeds = new Xoshiro128(99);

        // A seed that is set is the seed that is rolled, and it gives the roll again.
        bank.Set(ParamId.RandomizeSeed, 1234);
        var version = engine.SnapshotVersion;
        Assert.Equal(1234UL, Randomizer.RandomizeFromPanel(engine, seeds));
        Assert.Equal(Roll(1234), Values(bank).Select((value, i) => i == (int)ParamId.RandomizeSeed ? 0f : value).ToArray());
        Assert.NotEqual(version, engine.SnapshotVersion);
        Assert.Equal("Randomized: seed 1234, All, 100 %", Randomizer.Describe(engine, 1234));

        // No seed set: a new one every time, each of them one that can be typed back in.
        bank.Set(ParamId.RandomizeSeed, 0);
        var drawn = new HashSet<ulong>();
        for (var i = 0; i < 50; i++)
        {
            var seed = Randomizer.RandomizeFromPanel(engine, seeds);
            Assert.InRange(seed, 1UL, (ulong)ParameterTable.MaxSeed);
            Assert.Equal(Roll(seed), Values(bank));
            drawn.Add(seed);
        }

        Assert.True(drawn.Count > 45);

        // The scope and the amount are the bank's, and the engine's locks are kept.
        bank.ResetToDefaults();
        bank.Set(ParamId.RandomizeScope, (int)RandomizeScope.Field);
        bank.Set(ParamId.RandomizeAmount, 0.5f);
        bank.Set(ParamId.RandomizeSeed, 77);
        engine.Locks[(int)ParamId.Voice1X] = true;
        Randomizer.RandomizeFromPanel(engine, seeds);
        var defaults = ParameterTable.CreateDefaults();
        var field = Roll(77, RandomizeScope.Field);
        Assert.Equal(defaults[(int)ParamId.Voice1X], bank.Get(ParamId.Voice1X));
        Assert.Equal(0.5f * (defaults[(int)ParamId.Voice2Y] + field[(int)ParamId.Voice2Y]), bank.Get(ParamId.Voice2Y), 1e-5f);
        Assert.Equal(defaults[(int)ParamId.PitchSpread], bank.Get(ParamId.PitchSpread));
        Assert.Equal("Randomized: seed 77, Field, 50 %", Randomizer.Describe(engine, 77));
    }

    [Fact]
    public void Firing_The_Parameter_Only_Asks_For_A_Roll()
    {
        // The audio thread cannot roll - a roll allocates - so the trigger is put back and the
        // request is left for whoever may.
        var engine = new ConatusEngine();
        var before = Values(engine.Parameters);
        Assert.False(engine.ConsumeRandomizeRequest());

        engine.Parameters.Set(ParamId.Randomize, 1f);
        var l = new float[64];
        var r = new float[64];
        engine.Process(l, r, 64);

        Assert.Equal(0f, engine.Parameters.Get(ParamId.Randomize));
        Assert.Equal(before, Values(engine.Parameters));
        Assert.True(engine.ConsumeRandomizeRequest());
        Assert.False(engine.ConsumeRandomizeRequest());

        engine.RequestRandomize();
        Assert.True(engine.ConsumeRandomizeRequest());
    }
}
