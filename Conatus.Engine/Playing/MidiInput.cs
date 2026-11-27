namespace Conatus.Engine.Playing;

public enum MidiKind : byte
{
    NoteOn,
    NoteOff,
    PitchBend,
    ControlChange,
    Aftertouch,
    AllNotesOff,
}

public readonly record struct MidiMessage(MidiKind Kind, byte Data1, byte Data2);

/// <summary>
/// What the player does, as the engine hears it. Whoever has MIDI to deliver - a port's thread,
/// the computer keyboard, a host's event list, the harness - puts messages into a ring behind a
/// short lock; the audio thread takes them out at its control tick without locking and keeps
/// what the rest of the engine reads: the note that sounds, how many keys are down, the pitch
/// bend, the mod wheel and the other controllers, the pressure.
///
/// <para>
/// The instrument plays one note at a time, the key pressed last. The keys that are down are
/// kept in the order they went down, so when the newest is let go while an older one is still
/// held, the older one sounds again. When the last key is let go the note stays where it was:
/// that is the pitch a release dies away on, and the one a held drone keeps.
/// </para>
///
/// <para>
/// A full ring drops what arrives rather than make a MIDI thread wait, except that its last
/// place is kept for All Notes Off - one message, not a note-off for each key - so a panic still
/// lands behind a ring nobody was emptying. The controllers 120 and 123 are read as that
/// message.
/// </para>
/// </summary>
public sealed class MidiInput
{
    public const int ModWheelController = 1;
    public const int AllSoundOffController = 120;
    public const int AllNotesOffController = 123;

    public const int NoteCount = 128;
    public const int BendCentre = 8192;

    private const int Capacity = 256;
    private const int Mask = Capacity - 1;

    private readonly MidiMessage[] ring = new MidiMessage[Capacity];
    private readonly Lock producerLock = new();
    private int head;
    private int tail;

    // The keys that are down, the oldest first. A key is in here once at most.
    private readonly byte[] held = new byte[NoteCount];
    private readonly float[] controllers = new float[128];
    private int heldCount;
    private int note = -1;
    private float velocity;
    private float bend;
    private float aftertouch;

    /// <summary>The note that sounds: the key pressed last that is still down, or, with none down, the last that was. -1 until a key has been pressed.</summary>
    public int Note => Volatile.Read(ref note);

    /// <summary>How hard the sounding note's key was struck, 0-1.</summary>
    public float Velocity => Volatile.Read(ref velocity);

    public int HeldCount => Volatile.Read(ref heldCount);

    /// <summary>Pitch bend as -1...+1.</summary>
    public float Bend => Volatile.Read(ref bend);

    public float Wheel => Volatile.Read(ref controllers[ModWheelController]);

    public float Aftertouch => Volatile.Read(ref aftertouch);

    /// <summary>A controller's last value, 0-1.</summary>
    public float Controller(int number) => (uint)number < 128 ? Volatile.Read(ref controllers[number]) : 0f;

    public void NoteOn(int note, int velocity)
    {
        if (velocity <= 0)
        {
            NoteOff(note);
            return;
        }

        Enqueue(new MidiMessage(MidiKind.NoteOn, (byte)Math.Clamp(note, 0, NoteCount - 1), (byte)Math.Clamp(velocity, 1, 127)));
    }

    public void NoteOff(int note) => Enqueue(new MidiMessage(MidiKind.NoteOff, (byte)Math.Clamp(note, 0, NoteCount - 1), 0));

    /// <summary>14-bit pitch bend, 0...16383 with 8192 at the centre.</summary>
    public void PitchBend(int value)
    {
        var v = Math.Clamp(value, 0, 16383);
        Enqueue(new MidiMessage(MidiKind.PitchBend, (byte)(v & 0x7F), (byte)(v >> 7)));
    }

    public void ControlChange(int controller, int value)
    {
        if (controller is AllSoundOffController or AllNotesOffController)
        {
            AllNotesOff();
            return;
        }

        Enqueue(new MidiMessage(MidiKind.ControlChange, (byte)Math.Clamp(controller, 0, 127), (byte)Math.Clamp(value, 0, 127)));
    }

    public void ChannelAftertouch(int value) => Enqueue(new MidiMessage(MidiKind.Aftertouch, (byte)Math.Clamp(value, 0, 127), 0));

    public void AllNotesOff() => Enqueue(new MidiMessage(MidiKind.AllNotesOff, 0, 0));

    /// <summary>
    /// Audio thread: applies every message that has arrived, in order.
    /// </summary>
    /// <returns>True when a key went down while none was held: a note of its own, where a key pressed while another is down is tied to that one.</returns>
    internal bool Drain()
    {
        var struck = false;
        while (TryDequeue(out var message))
        {
            switch (message.Kind)
            {
                case MidiKind.NoteOn:
                    if (heldCount == 0)
                        struck = true;

                    Release(message.Data1);
                    held[heldCount] = message.Data1;
                    Volatile.Write(ref heldCount, heldCount + 1);
                    Volatile.Write(ref note, message.Data1);
                    Volatile.Write(ref velocity, message.Data2 / 127f);
                    break;
                case MidiKind.NoteOff:
                    Release(message.Data1);
                    if (heldCount > 0)
                        Volatile.Write(ref note, held[heldCount - 1]);

                    break;
                case MidiKind.PitchBend:
                    Volatile.Write(ref bend, ((message.Data1 | (message.Data2 << 7)) - BendCentre) / (float)BendCentre);
                    break;
                case MidiKind.ControlChange:
                    Volatile.Write(ref controllers[message.Data1], message.Data2 / 127f);
                    break;
                case MidiKind.Aftertouch:
                    Volatile.Write(ref aftertouch, message.Data1 / 127f);
                    break;
                case MidiKind.AllNotesOff:
                    Volatile.Write(ref heldCount, 0);
                    break;
            }
        }

        return struck;
    }

    /// <summary>Takes a key out of the held ones, wherever it stands among them, and closes the gap.</summary>
    private void Release(byte key)
    {
        for (var i = 0; i < heldCount; i++)
        {
            if (held[i] != key)
                continue;

            for (var k = i + 1; k < heldCount; k++)
                held[k - 1] = held[k];

            Volatile.Write(ref heldCount, heldCount - 1);
            return;
        }
    }

    private void Enqueue(MidiMessage message)
    {
        lock (producerLock)
        {
            var t = tail;
            var queued = (t - Volatile.Read(ref head)) & Mask;
            var room = message.Kind == MidiKind.AllNotesOff ? Mask : Mask - 1;
            if (queued >= room)
                return;

            ring[t] = message;
            Volatile.Write(ref tail, (t + 1) & Mask);
        }
    }

    private bool TryDequeue(out MidiMessage message)
    {
        var h = head;
        if (h == Volatile.Read(ref tail))
        {
            message = default;
            return false;
        }

        message = ring[h];
        Volatile.Write(ref head, (h + 1) & Mask);

        return true;
    }
}
