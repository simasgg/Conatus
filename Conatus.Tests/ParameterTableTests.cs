using Conatus.Engine.Parameters;

namespace Conatus.Tests;

/// <summary>
/// The parameter table is the contract every layer builds on, so these pin it down: one row per
/// enum member in enum order, unique host-safe names, sane ranges, an exact normalized round trip,
/// and the arithmetic layout the engine addresses rings and voices with.
/// </summary>
public class ParameterTableTests
{
    [Fact]
    public void Rows_Match_Enum_In_Order()
    {
        var ids = Enum.GetValues<ParamId>();
        Assert.Equal(ids.Length, ParameterTable.Count);
        for (var i = 0; i < ids.Length; i++)
            Assert.Equal(ids[i], ParameterTable.All[i].Id);
    }

    [Fact]
    public void Names_Are_Unique_And_Short_Names_Fit_Vst2()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var shortNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in ParameterTable.All)
        {
            Assert.True(names.Add(p.Name), $"duplicate name '{p.Name}'");
            Assert.True(shortNames.Add(p.ShortName), $"duplicate short name '{p.ShortName}' ({p.Id})");
            Assert.True(p.ShortName.Length <= ParamInfo.MaxShortNameLength, $"{p.Id}: short name '{p.ShortName}' too long");
        }
    }

    [Fact]
    public void Defaults_Are_In_Range_And_Discrete_Defaults_Are_Whole()
    {
        foreach (var p in ParameterTable.All)
        {
            Assert.InRange(p.Default, p.Min, p.Max);
            if (p.IsDiscrete)
                Assert.Equal(MathF.Round(p.Default), p.Default);
        }
    }

    [Fact]
    public void Normalized_Round_Trip_Is_Exact_Enough()
    {
        foreach (var p in ParameterTable.All)
        {
            foreach (var value in new[] { p.Min, p.Default, p.Max })
            {
                var back = p.FromNormalized(p.ToNormalized(value));
                var tolerance = p.IsDiscrete ? 0f : 1e-4f * MathF.Max(1f, MathF.Abs(value));
                Assert.True(MathF.Abs(back - value) <= tolerance, $"{p.Id}: {value} -> {p.ToNormalized(value)} -> {back}");
            }

            Assert.Equal(0f, p.ToNormalized(p.Min));
            Assert.Equal(1f, p.ToNormalized(p.Max), 5);
        }
    }

    [Fact]
    public void Block_Arithmetic_Matches_The_Enum_Names()
    {
        Assert.Equal(ParamId.PitchPosition, ParameterTable.Ring(RingId.Pitch, RingPart.Position));
        Assert.Equal(ParamId.PitchSpread, ParameterTable.Ring(RingId.Pitch, RingPart.Spread));
        Assert.Equal(ParamId.DelayPosition, ParameterTable.Ring(RingId.Delay, RingPart.Position));
        Assert.Equal(ParamId.FilterSpread, ParameterTable.Ring(RingId.Filter, RingPart.Spread));
        Assert.Equal(ParamId.CrossPosition, ParameterTable.Ring(RingId.Cross, RingPart.Position));
        Assert.Equal(ParamId.DepthSpread, ParameterTable.Ring(RingId.Depth, RingPart.Spread));
        Assert.Equal(ParamId.WidthPosition, ParameterTable.Ring(RingId.Width, RingPart.Position));
        Assert.Equal(ParamId.WidthSpread, ParameterTable.Ring(RingId.Width, RingPart.Spread));

        Assert.Equal(ParamId.Voice1X, ParameterTable.Voice(0, VoiceAxis.X));
        Assert.Equal(ParamId.Voice1Y, ParameterTable.Voice(0, VoiceAxis.Y));
        Assert.Equal(ParamId.Voice4X, ParameterTable.Voice(3, VoiceAxis.X));
        Assert.Equal(ParamId.Voice8Y, ParameterTable.Voice(7, VoiceAxis.Y));

        Assert.Equal(ParameterTable.RingCount, Enum.GetValues<RingId>().Length);
        Assert.Equal(ParameterTable.RingPartCount, Enum.GetValues<RingPart>().Length);
        Assert.Equal(ParameterTable.VoiceAxisCount, Enum.GetValues<VoiceAxis>().Length);

        // Each ring's rows say which ring they are, so a host's list reads like the panel.
        foreach (var ring in Enum.GetValues<RingId>())
        {
            Assert.Equal($"{ring} Position", ParameterTable.Get(ParameterTable.Ring(ring, RingPart.Position)).Name);
            Assert.Equal($"{ring} Spread", ParameterTable.Get(ParameterTable.Ring(ring, RingPart.Spread)).Name);
        }
    }

    [Fact]
    public void Only_The_Marker_Coordinates_Can_Drift()
    {
        var drifting = ParameterTable.All.Where(p => p.CanDrift).Select(p => p.Id).ToHashSet();
        Assert.Equal(ParameterTable.VoiceCount * ParameterTable.VoiceAxisCount, drifting.Count);
        for (var v = 0; v < ParameterTable.VoiceCount; v++)
        {
            Assert.Contains(ParameterTable.Voice(v, VoiceAxis.X), drifting);
            Assert.Contains(ParameterTable.Voice(v, VoiceAxis.Y), drifting);
        }
    }

    [Fact]
    public void Init_Markers_Sit_Evenly_Round_A_Circle_With_Voice_One_On_Top()
    {
        const float radius = 0.35f;
        for (var v = 0; v < ParameterTable.VoiceCount; v++)
        {
            var angle = MathF.PI / 2f - v * MathF.Tau / ParameterTable.VoiceCount;
            var x = ParameterTable.Get(ParameterTable.Voice(v, VoiceAxis.X)).Default;
            var y = ParameterTable.Get(ParameterTable.Voice(v, VoiceAxis.Y)).Default;
            Assert.Equal(0.5f + radius * MathF.Cos(angle), x, 0.0005f);
            Assert.Equal(0.5f + radius * MathF.Sin(angle), y, 0.0005f);
        }
    }

    [Fact]
    public void Every_Group_Has_A_Host_Name_And_At_Least_One_Row()
    {
        foreach (var group in Enum.GetValues<ParamGroup>())
        {
            Assert.False(string.IsNullOrWhiteSpace(ParameterTable.GroupName(group)));
            Assert.Contains(ParameterTable.All, p => p.Group == group);
        }
    }

    [Fact]
    public void Choice_Lists_Keep_Their_Anchors()
    {
        Assert.Equal(12, ParameterTable.RootNotes.Count);
        Assert.Equal("Chromatic", ParameterTable.Scales[0]);
        Assert.Equal("User", ParameterTable.Scales[^1]);
        Assert.Equal(ParameterTable.Scales.Count, ParameterTable.Scales.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("All", ParameterTable.RandomizeScopes[0]);
        Assert.Equal(ParameterTable.Count, (int)ParameterTable.Get(ParamId.WheelTarget).Max);
    }

    [Fact]
    public void Formatting_Reads_Like_A_Panel()
    {
        Assert.Equal("440.0 Hz", ParameterTable.Get(ParamId.TuningA4).Format(440f));
        Assert.Equal("-inf dB", ParameterTable.Get(ParamId.Volume).Format(-60f));
        Assert.Equal("+3.0 dB", ParameterTable.Get(ParamId.Volume).Format(3f));
        Assert.Equal("0.0 dB", ParameterTable.Get(ParamId.EqLow).Format(0f));
        Assert.Equal("5.0 ms", ParameterTable.Get(ParamId.Attack).Format(0.005f));
        Assert.Equal("300 ms", ParameterTable.Get(ParamId.Decay).Format(0.3f));
        Assert.Equal("1.50 s", ParameterTable.Get(ParamId.Release).Format(1.5f));
        Assert.Equal("25 %", ParameterTable.Get(ParamId.PitchSpread).Format(0.25f));
        Assert.Equal("-50 %", ParameterTable.Get(ParamId.WidthSpread).Format(-0.5f));
        Assert.Equal("+2 st", ParameterTable.Get(ParamId.BendRange).Format(2f));
        Assert.Equal("1.00x", ParameterTable.Get(ParamId.DriftRate).Format(1f));
        Assert.Equal("0.10", ParameterTable.Get(ParamId.Resonance).Format(0.1f));
        Assert.Equal("7", ParameterTable.Get(ParamId.RandomizeSeed).Format(7f));
        Assert.Equal("Dorian", ParameterTable.Get(ParamId.Scale).Format(3f));
        Assert.Equal("On", ParameterTable.Get(ParamId.Mute).Format(1f));
        Assert.Equal("None", ParameterTable.Get(ParamId.WheelTarget).Format(0f));
        Assert.Equal("Pitch Position", ParameterTable.Get(ParamId.WheelTarget).Format(1f));
    }

    [Fact]
    public void Find_Accepts_Enum_And_Display_Names()
    {
        Assert.Equal(ParamId.Voice3X, ParameterTable.Find("Voice3X")!.Id);
        Assert.Equal(ParamId.Voice3X, ParameterTable.Find("voice 3 x")!.Id);
        Assert.Equal(ParamId.ReverbWander, ParameterTable.Find("Reverb Wander")!.Id);
        Assert.Null(ParameterTable.Find("no such parameter"));
    }

    [Fact]
    public void Bank_Clamps_And_Rounds_On_Write()
    {
        var bank = new ParameterBank();
        Assert.Equal(ParameterTable.Count, bank.Count);

        bank.Set(ParamId.BendRange, 3.4f);
        Assert.Equal(3f, bank.Get(ParamId.BendRange));

        bank.Set(ParamId.PitchPosition, 2f);
        Assert.Equal(1f, bank.Get(ParamId.PitchPosition));

        bank.Set(ParamId.PitchSpread, -7f);
        Assert.Equal(-1f, bank.Get(ParamId.PitchSpread));

        bank.Set(ParamId.Scale, 99);
        Assert.Equal(ParameterTable.Scales.Count - 1, bank.GetInt(ParamId.Scale));

        bank.SetNormalized(ParamId.Release, 1f);
        Assert.Equal(30f, bank.Get(ParamId.Release), 2);

        bank.Set(ParamId.Volume, float.NaN);
        Assert.Equal(ParameterTable.Get(ParamId.Volume).Default, bank.Get(ParamId.Volume));

        bank.Set(ParamId.Mute, true);
        Assert.True(bank.GetBool(ParamId.Mute));

        bank.ResetToDefaults();
        Assert.Equal(ParameterTable.Get(ParamId.PitchPosition).Default, bank.Get(ParamId.PitchPosition));
        Assert.False(bank.GetBool(ParamId.Mute));
    }
}
