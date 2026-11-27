using Conatus.Engine.Playing;

namespace Conatus.Tests;

/// <summary>
/// What the engine reads of the player: the key pressed last sounds, an older key that is still
/// down comes back when the newer one is let go, a key struck with none down is told apart from
/// a tied one, and a ring that fills up drops notes rather than block - but never the panic.
/// </summary>
public class MidiInputTests
{
    [Fact]
    public void It_Tracks_The_Note_The_Bend_The_Wheel_And_The_Pressure()
    {
        var midi = new MidiInput();
        Assert.Equal(-1, midi.Note);
        Assert.Equal(0, midi.HeldCount);
        Assert.False(midi.Drain());

        midi.NoteOn(60, 100);
        midi.NoteOn(64, 80);
        midi.PitchBend(0);
        midi.ControlChange(MidiInput.ModWheelController, 127);
        midi.ControlChange(74, 64);
        midi.ChannelAftertouch(64);

        // Nothing is heard of a message until the audio thread has taken it out.
        Assert.Equal(-1, midi.Note);
        Assert.True(midi.Drain());

        Assert.Equal(64, midi.Note);
        Assert.Equal(80 / 127f, midi.Velocity);
        Assert.Equal(2, midi.HeldCount);
        Assert.Equal(-1f, midi.Bend);
        Assert.Equal(1f, midi.Wheel);
        Assert.Equal(64 / 127f, midi.Controller(74));
        Assert.Equal(0f, midi.Controller(75));
        Assert.Equal(0f, midi.Controller(500));
        Assert.Equal(64 / 127f, midi.Aftertouch);

        midi.PitchBend(MidiInput.BendCentre);
        midi.Drain();
        Assert.Equal(0f, midi.Bend);

        midi.PitchBend(16383);
        midi.Drain();
        Assert.InRange(midi.Bend, 0.999f, 1f);
    }

    [Fact]
    public void The_Key_Pressed_Last_Sounds_And_An_Older_One_Comes_Back_When_It_Is_Let_Go()
    {
        var midi = new MidiInput();
        midi.NoteOn(60, 100);
        midi.NoteOn(64, 100);
        midi.NoteOn(67, 100);
        midi.Drain();
        Assert.Equal(67, midi.Note);

        // The middle key goes: nothing changes. The newest goes: the oldest is what is left.
        midi.NoteOff(64);
        midi.Drain();
        Assert.Equal(67, midi.Note);
        Assert.Equal(2, midi.HeldCount);

        midi.NoteOff(67);
        midi.Drain();
        Assert.Equal(60, midi.Note);
        Assert.Equal(1, midi.HeldCount);

        // With no key left the note stays: a release dies away on it.
        midi.NoteOff(60);
        midi.Drain();
        Assert.Equal(60, midi.Note);
        Assert.Equal(0, midi.HeldCount);
    }

    [Fact]
    public void A_Key_Struck_With_None_Down_Is_Told_Apart_From_A_Tied_One()
    {
        var midi = new MidiInput();
        midi.NoteOn(60, 100);
        Assert.True(midi.Drain());

        // Pressed while the first is down, and the first then let go: tied.
        midi.NoteOn(62, 100);
        midi.NoteOff(60);
        Assert.False(midi.Drain());
        Assert.Equal(62, midi.Note);

        // Let go and then pressed, both before the engine looked: a note of its own all the same.
        midi.NoteOff(62);
        midi.NoteOn(65, 100);
        Assert.True(midi.Drain());
        Assert.Equal(65, midi.Note);
        Assert.Equal(1, midi.HeldCount);

        // Letting a key go is never a strike.
        midi.NoteOff(65);
        Assert.False(midi.Drain());
    }

    [Fact]
    public void A_Velocity_Of_Zero_Lets_The_Key_Go_And_A_Key_Is_Never_Down_Twice()
    {
        var midi = new MidiInput();
        midi.NoteOn(60, 100);
        midi.NoteOn(60, 90);
        midi.NoteOn(62, 100);
        midi.NoteOn(60, 70);
        midi.Drain();
        Assert.Equal(2, midi.HeldCount);
        Assert.Equal(60, midi.Note);
        Assert.Equal(70 / 127f, midi.Velocity);

        midi.NoteOn(60, 0);
        midi.Drain();
        Assert.Equal(1, midi.HeldCount);
        Assert.Equal(62, midi.Note);

        // A key that was not down is let go: nothing happens.
        midi.NoteOff(90);
        midi.Drain();
        Assert.Equal(1, midi.HeldCount);
        Assert.Equal(62, midi.Note);
    }

    [Fact]
    public void Every_Key_Of_The_Keyboard_Can_Be_Down_At_Once()
    {
        var midi = new MidiInput();
        for (var note = 0; note < MidiInput.NoteCount; note++)
        {
            midi.NoteOn(note, 100);
            midi.Drain();
        }

        Assert.Equal(MidiInput.NoteCount, midi.HeldCount);
        Assert.Equal(127, midi.Note);

        for (var note = MidiInput.NoteCount - 1; note > 0; note--)
        {
            midi.NoteOff(note);
            midi.Drain();
            Assert.Equal(note - 1, midi.Note);
        }

        // Out of range is brought to the nearest key rather than refused.
        midi.NoteOn(300, 100);
        midi.NoteOn(-4, 100);
        midi.Drain();
        Assert.Equal(0, midi.Note);
        Assert.Equal(2, midi.HeldCount);
    }

    [Fact]
    public void A_Full_Ring_Drops_Notes_Rather_Than_Block()
    {
        var midi = new MidiInput();
        for (var i = 0; i < 1000; i++)
            midi.NoteOn(i % 100, 100);

        midi.Drain();
        Assert.InRange(midi.HeldCount, 1, 100);
    }

    [Fact]
    public void All_Notes_Off_Is_One_Message_That_Gets_Through_A_Full_Ring()
    {
        var midi = new MidiInput();
        for (var note = 0; note < 100; note++)
            midi.NoteOn(note, 100);

        // Two panics and what follows them in one go: nothing after them is crowded out.
        midi.AllNotesOff();
        midi.AllNotesOff();
        midi.ControlChange(MidiInput.ModWheelController, 127);
        midi.NoteOn(72, 100);
        Assert.True(midi.Drain());
        Assert.Equal(1, midi.HeldCount);
        Assert.Equal(72, midi.Note);
        Assert.Equal(1f, midi.Wheel);

        // A ring nobody emptied fills up; the panic still lands behind it.
        for (var i = 0; i < 1000; i++)
            midi.NoteOn(i % 128, 100);

        midi.AllNotesOff();
        midi.Drain();
        Assert.Equal(0, midi.HeldCount);
    }

    [Theory]
    [InlineData(MidiInput.AllNotesOffController)]
    [InlineData(MidiInput.AllSoundOffController)]
    public void The_Two_Panic_Controllers_Let_Every_Key_Go(int controller)
    {
        var midi = new MidiInput();
        midi.NoteOn(60, 100);
        midi.NoteOn(64, 100);
        midi.Drain();

        midi.ControlChange(controller, 0);
        Assert.False(midi.Drain());
        Assert.Equal(0, midi.HeldCount);
        Assert.Equal(64, midi.Note);
    }

    [Fact]
    public void Taking_Messages_Out_Does_Not_Allocate()
    {
        var midi = new MidiInput();
        for (var pass = 0; pass < 2; pass++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 1000; i++)
            {
                midi.NoteOn(40 + i % 50, 100);
                midi.PitchBend(i * 16);
                midi.ControlChange(1, i % 128);
                if ((i & 3) == 3)
                    midi.NoteOff(40 + (i - 2) % 50);

                midi.Drain();
            }

            midi.AllNotesOff();
            midi.Drain();
            if (pass == 1)
                Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    [Fact]
    public async Task Messages_From_Several_Threads_All_Arrive()
    {
        // Four senders, each pressing its own keys, while the audio side keeps taking them out:
        // every key that was pressed ends up down, and none twice.
        var midi = new MidiInput();
        var senders = Enumerable.Range(0, 4).Select(t => Task.Run(() =>
        {
            for (var k = 0; k < 30; k++)
            {
                midi.NoteOn(t * 30 + k, 100);
                Thread.Yield();
            }
        })).ToArray();

        var all = Task.WhenAll(senders);
        while (!all.IsCompleted)
            midi.Drain();

        await all;
        midi.Drain();
        Assert.Equal(120, midi.HeldCount);
    }
}
