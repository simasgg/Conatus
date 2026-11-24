using System.Globalization;

namespace Conatus.Engine.Parameters;

/// <summary>
/// Reads text a person typed for a parameter — into a host's generic editor, an automation
/// lane's value box or the harness's <c>--set</c> — back into the parameter's own units, as the
/// inverse of <see cref="ParamInfo.Format"/>: a number with an optional unit (a "kHz" multiplies
/// by 1000, an "ms" divides a time by 1000, a percent divides by 100, "-inf" is the bottom of a
/// silence-capable dB range), a choice by name or index, a switch as on/off and a wheel target by
/// parameter name. Everything that takes typed values parses through here, so they mean the same
/// thing everywhere.
/// </summary>
public static class ParameterText
{
    public static bool TryParse(ParamInfo info, string? text, out float value)
    {
        value = 0f;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        switch (info.Kind)
        {
            case ParamKind.Choice:
                return TryParseChoice(info, trimmed, out value);
            case ParamKind.Toggle or ParamKind.Trigger:
                return TryParseSwitch(trimmed, out value);
        }

        if (info.Unit == Units.Target)
            return TryParseTarget(trimmed, out value);

        if (info.Unit == Units.Decibels && trimmed.StartsWith("-inf", StringComparison.OrdinalIgnoreCase))
        {
            value = info.Min;
            return true;
        }

        var end = 0;
        while (end < trimmed.Length && (char.IsDigit(trimmed[end]) || trimmed[end] is '-' or '+' or '.' or ','))
            end++;

        if (end == 0 || !float.TryParse(trimmed[..end].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return false;

        var suffix = trimmed[end..].TrimStart();
        if (info.Unit == Units.Hertz && suffix.StartsWith("kHz", StringComparison.OrdinalIgnoreCase))
            value *= 1000f;
        else if (info.Unit == Units.Seconds && suffix.StartsWith("ms", StringComparison.OrdinalIgnoreCase))
            value /= 1000f;
        else if (info.Unit == Units.Percent)
            value /= 100f;

        return true;
    }

    private static bool TryParseChoice(ParamInfo info, string text, out float value)
    {
        for (var i = 0; i < info.Choices.Count; i++)
        {
            if (string.Equals(info.Choices[i], text, StringComparison.OrdinalIgnoreCase))
            {
                value = i;
                return true;
            }
        }

        var parsed = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) && index >= 0 && index < info.Choices.Count;
        value = parsed ? index : 0f;

        return parsed;
    }

    private static bool TryParseSwitch(string text, out float value)
    {
        if (text.Equals("on", StringComparison.OrdinalIgnoreCase) || text.Equals("fire", StringComparison.OrdinalIgnoreCase) || text == "1")
        {
            value = 1f;
            return true;
        }

        value = 0f;

        return text.Equals("off", StringComparison.OrdinalIgnoreCase) || text == "0" || text == "-";
    }

    /// <summary>A wheel target: "None" or a parameter's name, stored as its index + 1.</summary>
    private static bool TryParseTarget(string text, out float value)
    {
        value = 0f;
        if (text.Equals("None", StringComparison.OrdinalIgnoreCase))
            return true;

        if (ParameterTable.Find(text) is { } target)
        {
            value = target.Index + 1;
            return true;
        }

        var parsed = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stored) && stored >= 0 && stored <= ParameterTable.Count;
        value = parsed ? stored : 0f;

        return parsed;
    }
}
