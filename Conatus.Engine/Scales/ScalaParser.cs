using System.Globalization;

namespace Conatus.Engine.Scales;

/// <summary>
/// Reads a Scala <c>.scl</c> file into a <see cref="Scale"/>, so any of the thousands of tunings
/// kept in that format can be the instrument's scale. Lines that start with "!" are comments;
/// the first line that is not is the description, the second the number of pitches, and then
/// comes one pitch a line: cents when it has a decimal point, otherwise a ratio ("3/2") or a
/// whole number. Whatever follows a pitch on its line is ignored. The file leaves out the root
/// (1/1), which is always part of the scale; its last pitch is the period the scale repeats at
/// (usually 2/1), and every pitch inside the period becomes a degree.
///
/// <para>
/// A file that cannot be read as that throws a <see cref="FormatException"/> that says what was
/// wrong with it. Runs off the audio thread.
/// </para>
/// </summary>
public static class ScalaParser
{
    public static Scale Parse(string text, string? fallbackName = null)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => !l.TrimStart().StartsWith('!')).ToList();
        if (lines.Count < 2)
            throw new FormatException("A Scala file needs a description line and a pitch count.");

        var description = lines[0].Trim();
        var countText = lines[1].Trim().Split(' ', '\t')[0];
        if (!int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count < 0)
            throw new FormatException($"Invalid pitch count '{lines[1].Trim()}'.");

        var cents = new List<float>();
        for (var i = 0; i < count; i++)
        {
            if (2 + i >= lines.Count || string.IsNullOrWhiteSpace(lines[2 + i]))
                throw new FormatException($"Expected {count} pitches, found {i}.");

            cents.Add(ParsePitch(lines[2 + i]));
        }

        var period = cents.Count > 0 ? cents[^1] : Scale.OctaveCents;
        if (!(period > 0f) || float.IsInfinity(period))
            throw new FormatException("The last pitch is the period the scale repeats at, and it must lie above the root.");

        var name = string.IsNullOrWhiteSpace(description) ? fallbackName ?? "Scala" : description;

        return new Scale(name, cents.Take(Math.Max(0, cents.Count - 1)), period);
    }

    public static Scale ParseFile(string path) => Parse(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path));

    private static float ParsePitch(string line)
    {
        var token = line.Trim().Split(' ', '\t')[0];
        if (token.Contains('.'))
        {
            if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var cents) || !float.IsFinite(cents))
                throw new FormatException($"Invalid cents value '{token}'.");

            return cents;
        }

        var slash = token.IndexOf('/');
        if (slash >= 0)
        {
            if (!long.TryParse(token[..slash], NumberStyles.Integer, CultureInfo.InvariantCulture, out var numerator) || !long.TryParse(token[(slash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var denominator) || numerator <= 0 || denominator <= 0)
                throw new FormatException($"Invalid ratio '{token}'.");

            return (float)(1200.0 * Math.Log2((double)numerator / denominator));
        }

        if (!long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) || whole <= 0)
            throw new FormatException($"Invalid pitch '{token}'.");

        return (float)(1200.0 * Math.Log2(whole));
    }
}
