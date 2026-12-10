using System.Globalization;
using Conatus.Engine.Parameters;

namespace Conatus.Engine.Playing;

/// <summary>
/// A pitch as a person writes it, and back: a letter, a sharp where there is one, and the
/// octave, with middle C as C4 (MIDI note 60). Every printout and every prompt that shows or
/// takes a note goes through here, so a note has one name everywhere. A pitch that is not on a
/// key is the nearest key with the cents it lies off it, which is how a tuning that is not
/// equal-tempered reads.
/// </summary>
public static class NoteNames
{
    private const float OnTheKeyCents = 0.05f;

    /// <summary>The nearest key's name, with the cents the pitch lies from it when it is not on a key: "C3", "G3 +2.0 ct".</summary>
    public static string Name(float note)
    {
        var key = (int)MathF.Round(note);
        var cents = (note - key) * 100f;
        var name = $"{ParameterTable.RootNotes[(key % 12 + 12) % 12]}{(int)Math.Floor(key / 12.0) - 1}";

        return MathF.Abs(cents) < OnTheKeyCents ? name : $"{name} {cents.ToString("+0.0;-0.0", CultureInfo.InvariantCulture)} ct";
    }

    /// <summary>Reads a MIDI note number, or a name: a letter, an optional # or b, and the octave.</summary>
    public static bool TryParse(string text, out int note)
    {
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out note))
            return note is >= 0 and <= 127;

        note = 0;
        var name = text.Trim();
        var letter = name.Length > 0 ? "C D EF G A B".IndexOf(char.ToUpperInvariant(name[0])) : -1;
        if (letter < 0)
            return false;

        var rest = name[1..];
        if (rest.StartsWith('#'))
        {
            letter++;
            rest = rest[1..];
        }
        else if (rest.StartsWith('b'))
        {
            letter--;
            rest = rest[1..];
        }

        if (!int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var octave))
            return false;

        note = (octave + 1) * 12 + letter;

        return note is >= 0 and <= 127;
    }
}
