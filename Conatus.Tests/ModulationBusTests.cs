using Conatus.Dsp.Voices;

namespace Conatus.Tests;

/// <summary>
/// The bus the voices hear each other on: what is heard is always one sample old, so the order
/// the voices are rendered in cannot matter, and a change of source is a crossfade, never a jump.
/// </summary>
public class ModulationBusTests
{
    private const int SampleRate = 48000;
    private const int Voices = 8;

    private static ModulationBus Make()
    {
        var bus = new ModulationBus(Voices);
        bus.Prepare(SampleRate);
        bus.Reset();

        return bus;
    }

    /// <summary>One sample in which every voice puts out a constant of its own: voice v writes v + 1.</summary>
    private static void WriteConstants(ModulationBus bus)
    {
        for (var v = 0; v < Voices; v++)
            bus.Write(v, v + 1f);

        bus.Advance();
    }

    [Fact]
    public void Each_Voice_Listens_To_Its_Next_Neighbour_Until_Told_Otherwise()
    {
        var bus = Make();
        for (var v = 0; v < Voices; v++)
            Assert.Equal((v + 1) % Voices, bus.SourceOf(v));
    }

    [Fact]
    public void A_Voice_Hears_Its_Source_One_Sample_Late()
    {
        var bus = Make();
        bus.SetSource(0, 3);
        bus.Reset();

        // Nothing has been put out yet.
        Assert.Equal(0f, bus.Read(0));

        // What a source puts out in this sample is not heard in this sample, whether the listener
        // reads before the source writes or after it.
        bus.Write(3, 0.7f);
        Assert.Equal(0f, bus.Read(0));
        bus.Advance();

        Assert.Equal(0.7f, bus.Read(0));
        bus.Write(3, -0.2f);
        Assert.Equal(0.7f, bus.Read(0));
        bus.Advance();

        Assert.Equal(-0.2f, bus.Read(0));
    }

    [Fact]
    public void A_Change_Of_Source_Crossfades_Over_About_Ten_Milliseconds()
    {
        var bus = Make();
        bus.SetSource(0, 1);
        bus.Reset();
        WriteConstants(bus);
        Assert.Equal(2f, bus.Read(0));

        bus.SetSource(0, 5);
        var previous = 2f;
        var arrived = -1;
        for (var i = 0; i < SampleRate / 10; i++)
        {
            WriteConstants(bus);
            var heard = bus.Read(0);

            // From voice 2's constant to voice 6's without ever stepping back or jumping.
            Assert.InRange(heard - previous, 0f, 0.01f);
            if (heard == 6f && arrived < 0)
                arrived = i;

            previous = heard;
        }

        Assert.InRange(arrived, 0.009 * SampleRate, 0.011 * SampleRate);
        Assert.Equal(5, bus.SourceOf(0));
    }

    [Fact]
    public void A_Second_Change_Waits_For_The_First_To_End()
    {
        var bus = Make();
        bus.SetSource(0, 1);
        bus.Reset();
        WriteConstants(bus);
        bus.Read(0);

        // To voice 6, and half way there on to voice 4: it goes all the way to 6 first, then back
        // down to 4, one fade after the other.
        bus.SetSource(0, 5);
        var previous = 2f;
        var highest = 0f;
        for (var i = 0; i < SampleRate / 10; i++)
        {
            if (i == SampleRate / 200)
                bus.SetSource(0, 3);

            WriteConstants(bus);
            var heard = bus.Read(0);
            Assert.True(MathF.Abs(heard - previous) <= 0.01f, $"sample {i}: {previous} -> {heard}");
            highest = MathF.Max(highest, heard);
            previous = heard;
        }

        Assert.Equal(6f, highest);
        Assert.Equal(4f, previous);
    }

    [Fact]
    public void A_Change_Leaves_The_Other_Voices_Alone()
    {
        var bus = Make();
        WriteConstants(bus);
        bus.SetSource(2, 7);
        for (var i = 0; i < 1000; i++)
        {
            WriteConstants(bus);
            for (var v = 0; v < Voices; v++)
            {
                var heard = bus.Read(v);
                if (v != 2)
                    Assert.Equal((v + 1) % Voices + 1f, heard);
            }
        }
    }

    [Fact]
    public void Reset_Puts_A_Voice_On_Its_Source_At_Once_And_Empties_The_Bus()
    {
        var bus = Make();
        WriteConstants(bus);
        bus.SetSource(0, 6);
        bus.Read(0);
        bus.Reset();

        Assert.Equal(0f, bus.Read(0));
        WriteConstants(bus);
        Assert.Equal(7f, bus.Read(0));
    }

    [Fact]
    public void A_Source_Outside_The_Voices_Is_Held_Inside()
    {
        var bus = Make();
        bus.SetSource(0, 99);
        Assert.Equal(Voices - 1, bus.SourceOf(0));

        bus.SetSource(0, int.MinValue);
        Assert.Equal(0, bus.SourceOf(0));
    }
}
