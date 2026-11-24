using Conatus.Engine.Parameters;

namespace Conatus.Tests;

/// <summary>
/// Typed parameter text, as the harness and both plugin formats read it: units, choices,
/// switches and targets, and every row's own display text reading back to a value that displays
/// the same.
/// </summary>
public class ParameterTextTests
{
    private static float Parse(ParamId id, string text)
    {
        Assert.True(ParameterText.TryParse(ParameterTable.Get(id), text, out var value), $"'{text}' should parse for {id}");

        return value;
    }

    private static bool Parses(ParamId id, string text) => ParameterText.TryParse(ParameterTable.Get(id), text, out _);

    [Fact]
    public void Numbers_Read_Their_Unit()
    {
        Assert.Equal(432f, Parse(ParamId.TuningA4, "432 Hz"), 2);
        Assert.Equal(440f, Parse(ParamId.TuningA4, "0.44 kHz"), 2);
        Assert.Equal(0.5f, Parse(ParamId.Sustain, "50 %"), 4);
        Assert.Equal(-0.25f, Parse(ParamId.PitchSpread, "-25%"), 4);
        Assert.Equal(-12f, Parse(ParamId.Volume, "-12.0 dB"), 4);
        Assert.Equal(Units.SilenceDb, Parse(ParamId.Volume, "-inf dB"));
        Assert.Equal(1.25f, Parse(ParamId.Volume, "1,25"), 4);
        Assert.Equal(0.02f, Parse(ParamId.Attack, "20 ms"), 5);
        Assert.Equal(2.5f, Parse(ParamId.Release, "2.5 s"), 4);
        Assert.Equal(2.5f, Parse(ParamId.Release, "2.5"), 4);
        Assert.Equal(3f, Parse(ParamId.BendRange, "+3 st"));
        Assert.False(Parses(ParamId.Volume, "loud"));
        Assert.False(Parses(ParamId.Volume, "  "));
    }

    [Fact]
    public void Choices_Switches_And_Targets_Read_By_Name()
    {
        Assert.Equal(3f, Parse(ParamId.Scale, "DORIAN"));
        Assert.Equal(2f, Parse(ParamId.Scale, "2"));
        Assert.False(Parses(ParamId.Scale, "Atlantis"));
        Assert.False(Parses(ParamId.Scale, "99"));
        Assert.Equal(1f, Parse(ParamId.ScaleRoot, "c#"));
        Assert.Equal(1f, Parse(ParamId.Mute, "On"));
        Assert.Equal(0f, Parse(ParamId.Mute, "off"));
        Assert.Equal(1f, Parse(ParamId.Randomize, "Fire"));
        Assert.False(Parses(ParamId.Mute, "sideways"));

        Assert.Equal(0f, Parse(ParamId.WheelTarget, "None"));
        Assert.Equal((float)((int)ParamId.FilterPosition + 1), Parse(ParamId.WheelTarget, "Filter Position"));
        Assert.False(Parses(ParamId.WheelTarget, "9999"));
    }

    [Fact]
    public void Every_Rows_Display_Text_Reads_Back_To_Its_Value()
    {
        foreach (var info in ParameterTable.All)
        {
            foreach (var value in new[] { info.Min, info.Default, info.Max, info.FromNormalized(0.37f), info.FromNormalized(0.81f) })
            {
                var text = info.Format(value);
                Assert.True(ParameterText.TryParse(info, text, out var parsed), $"{info.Id}: '{text}' does not parse");
                Assert.True(info.Format(parsed) == text, $"{info.Id}: '{text}' reads back as {parsed}, which shows as '{info.Format(parsed)}'");
            }
        }
    }
}
