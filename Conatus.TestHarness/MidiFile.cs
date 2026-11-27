using Conatus.Engine.Playing;

namespace Conatus.TestHarness;

/// <summary>One message of a MIDI file and when it is due, in seconds from the file's start. A pitch bend carries its 14-bit value in <see cref="Data1"/>.</summary>
internal readonly record struct TimedMidi(double Seconds, MidiKind Kind, int Data1, int Data2);

/// <summary>
/// Minimal reader for standard MIDI files, so the harness can play a phrase into the engine with
/// no MIDI dependency: every track of a format 0 or 1 file, merged into one list in time order,
/// with the tempo changes applied. It keeps what the engine listens to - notes, pitch bend,
/// controllers and channel pressure, from every channel alike, since the instrument plays one
/// note at a time - and steps over the rest. Messages due at the same moment stay in the order
/// the file has them, so a note-off written before a note-on is still applied first.
/// </summary>
internal static class MidiFile
{
    private const int DefaultMicrosecondsPerQuarter = 500000;

    public static List<TimedMidi> Read(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 14 || !IsChunk(data, 0, "MThd"))
            throw new FormatException("Not a standard MIDI file: it does not start with an MThd chunk.");

        var division = (data[12] << 8) | data[13];
        var raw = new List<(long Tick, MidiKind Kind, int Data1, int Data2)>();
        var tempos = new List<(long Tick, int Microseconds)>();
        var position = 8 + ReadUInt32(data, 4);
        while (position + 8 <= data.Length)
        {
            var end = Math.Min(data.Length, position + 8 + ReadUInt32(data, position + 4));
            if (IsChunk(data, (int)position, "MTrk"))
                ReadTrack(data, (int)position + 8, (int)end, raw, tempos);

            position = end;
        }

        // A stable sort: what is due on the same tick keeps the order it was read in.
        var ordered = raw.OrderBy(e => e.Tick).ToList();
        var result = new List<TimedMidi>(ordered.Count);
        if ((division & 0x8000) != 0)
        {
            // Time-code division: so many frames a second, so many ticks a frame; no tempo.
            var framesPerSecond = 256 - (division >> 8);
            var secondsPerTick = 1.0 / ((framesPerSecond == 29 ? 29.97 : framesPerSecond) * Math.Max(1, division & 0xFF));
            foreach (var e in ordered)
                result.Add(new TimedMidi(e.Tick * secondsPerTick, e.Kind, e.Data1, e.Data2));

            return result;
        }

        var ticksPerQuarter = Math.Max(1, division);
        var changes = tempos.OrderBy(t => t.Tick).ToList();
        var seconds = 0.0;
        var lastTick = 0L;
        var microseconds = (double)DefaultMicrosecondsPerQuarter;
        var next = 0;
        foreach (var e in ordered)
        {
            for (; next < changes.Count && changes[next].Tick <= e.Tick; next++)
            {
                seconds += (changes[next].Tick - lastTick) * microseconds / 1e6 / ticksPerQuarter;
                lastTick = changes[next].Tick;
                microseconds = changes[next].Microseconds;
            }

            result.Add(new TimedMidi(seconds + (e.Tick - lastTick) * microseconds / 1e6 / ticksPerQuarter, e.Kind, e.Data1, e.Data2));
        }

        return result;
    }

    private static void ReadTrack(byte[] data, int position, int end, List<(long Tick, MidiKind Kind, int Data1, int Data2)> events, List<(long Tick, int Microseconds)> tempos)
    {
        var tick = 0L;
        var status = 0;
        while (position < end)
        {
            tick += ReadVariable(data, ref position, end);
            if (position >= end)
                break;

            var first = data[position];
            if (first == 0xFF)
            {
                // A meta event: its type, its length, its bytes. Only the tempo and the end of the track matter here.
                if (position + 2 > end)
                    break;

                var type = data[position + 1];
                position += 2;
                var length = (int)ReadVariable(data, ref position, end);
                if (type == 0x51 && length >= 3 && position + 3 <= end)
                    tempos.Add((tick, (data[position] << 16) | (data[position + 1] << 8) | data[position + 2]));

                position += length;
                if (type == 0x2F)
                    break;

                continue;
            }

            if (first is 0xF0 or 0xF7)
            {
                position++;
                position += (int)ReadVariable(data, ref position, end);
                continue;
            }

            // A message that starts with a data byte repeats the status of the one before it.
            if (first >= 0x80)
            {
                status = first;
                position++;
            }

            if (status is < 0x80 or >= 0xF0)
                throw new FormatException($"The MIDI file has a message it cannot have at byte {position}.");

            var kind = status & 0xF0;
            var data1 = position < end ? data[position++] & 0x7F : 0;
            var data2 = 0;
            if (kind is not (0xC0 or 0xD0))
                data2 = position < end ? data[position++] & 0x7F : 0;

            switch (kind)
            {
                case 0x90:
                    events.Add((tick, data2 > 0 ? MidiKind.NoteOn : MidiKind.NoteOff, data1, data2));
                    break;
                case 0x80:
                    events.Add((tick, MidiKind.NoteOff, data1, 0));
                    break;
                case 0xB0:
                    events.Add((tick, MidiKind.ControlChange, data1, data2));
                    break;
                case 0xD0:
                    events.Add((tick, MidiKind.Aftertouch, data1, 0));
                    break;
                case 0xE0:
                    events.Add((tick, MidiKind.PitchBend, data1 | (data2 << 7), 0));
                    break;
            }
        }
    }

    /// <summary>A variable-length quantity: seven bits a byte, the high bit set on every byte but the last.</summary>
    private static long ReadVariable(byte[] data, ref int position, int end)
    {
        var value = 0L;
        while (position < end)
        {
            var b = data[position++];
            value = (value << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0)
                break;
        }

        return value;
    }

    private static long ReadUInt32(byte[] data, long position) => ((long)data[position] << 24) | ((long)data[position + 1] << 16) | ((long)data[position + 2] << 8) | data[position + 3];

    private static bool IsChunk(byte[] data, int position, string id) => data[position] == id[0] && data[position + 1] == id[1] && data[position + 2] == id[2] && data[position + 3] == id[3];
}
