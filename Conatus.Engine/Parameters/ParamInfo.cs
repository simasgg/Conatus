using System.Globalization;
using Conatus.Dsp.Output;

namespace Conatus.Engine.Parameters;

/// <summary>
/// How a parameter's value behaves and how hosts should present it. A Trigger is momentary:
/// writing 1 fires the action once and the engine writes it back to 0.
/// </summary>
public enum ParamKind
{
    Continuous,
    Integer,
    Toggle,
    Choice,
    Trigger,
}

/// <summary>
/// How a <see cref="ParamKind.Continuous"/> value maps onto the host's normalized 0-1 range;
/// Logarithmic means equal ratios per step (times, rate multipliers) and needs Min &gt; 0.
/// </summary>
public enum ParamScale
{
    Linear,
    Logarithmic,
}

/// <summary>The panel section a parameter belongs to; the developer panel, the editor and the plugins' parameter lists group by it.</summary>
public enum ParamGroup
{
    Rings,
    Field,
    Voice,
    Envelope,
    Scale,
    Reverb,
    Output,
    Drift,
    Randomize,
    Performance,
}

[Flags]
public enum ParamFlags
{
    None = 0,

    /// <summary>A drift loop can move it: the sixteen marker coordinates.</summary>
    Drift = 1,
}

/// <summary>
/// One row of <see cref="ParameterTable"/>: everything every layer needs to know about a parameter
/// — its identity, its names (VST2 caps host-facing names at 8 characters, hence
/// <see cref="ShortName"/>; <see cref="Name"/> is the panel's word spelled out, and the VST3 title),
/// range, default, kind and the normalized 0-1 mapping the plugins use. Values are stored and
/// exchanged in the parameter's own units (seconds, dB, Hz, a ring's 0-1 coordinate); only the host
/// boundary speaks normalized.
/// </summary>
public sealed class ParamInfo
{
    public const int MaxShortNameLength = 8;

    public ParamInfo(ParamId id, ParamGroup group, string name, string shortName, ParamKind kind, ParamScale scale, float min, float max, float defaultValue, string unit, IReadOnlyList<string>? choices, ParamFlags flags)
    {
        if (shortName.Length > MaxShortNameLength)
            throw new ArgumentException($"{id}: short name '{shortName}' exceeds {MaxShortNameLength} characters.", nameof(shortName));

        if (max < min)
            throw new ArgumentException($"{id}: max {max} is below min {min}.", nameof(max));

        if (scale == ParamScale.Logarithmic && min <= 0f)
            throw new ArgumentException($"{id}: a logarithmic range needs a positive minimum.", nameof(min));

        if (kind == ParamKind.Choice && (choices is null || choices.Count < 2 || max != choices.Count - 1))
            throw new ArgumentException($"{id}: a choice parameter needs at least two choices and max = count - 1.", nameof(choices));

        if (defaultValue < min || defaultValue > max)
            throw new ArgumentException($"{id}: default {defaultValue} is outside [{min}, {max}].", nameof(defaultValue));

        Id = id;
        Key = id.ToString();
        Group = group;
        Name = name;
        ShortName = shortName;
        Kind = kind;
        Scale = scale;
        Min = min;
        Max = max;
        Default = defaultValue;
        Unit = unit;
        Choices = choices ?? [];
        Flags = flags;
    }

    public ParamId Id { get; }

    /// <summary>The name a preset keeps the value under: the <see cref="ParamId"/> member's name.</summary>
    public string Key { get; }

    public int Index => (int)Id;
    public ParamGroup Group { get; }
    public string Name { get; }
    public string ShortName { get; }
    public ParamKind Kind { get; }
    public ParamScale Scale { get; }
    public float Min { get; }
    public float Max { get; }
    public float Default { get; }
    public string Unit { get; }
    public IReadOnlyList<string> Choices { get; }
    public ParamFlags Flags { get; }

    public bool CanDrift => (Flags & ParamFlags.Drift) != 0;
    public bool IsDiscrete => Kind is ParamKind.Integer or ParamKind.Toggle or ParamKind.Choice or ParamKind.Trigger;

    /// <summary>The number of steps a discrete parameter has minus one (VST3's stepCount); 0 for continuous.</summary>
    public int StepCount => IsDiscrete ? (int)(Max - Min) : 0;

    public float Clamp(float value)
    {
        if (float.IsNaN(value))
            return Default;

        var v = value < Min ? Min : value > Max ? Max : value;

        return IsDiscrete ? MathF.Round(v) : v;
    }

    public float ToNormalized(float value)
    {
        var v = Clamp(value);
        if (Max <= Min)
            return 0f;

        if (Kind == ParamKind.Continuous && Scale == ParamScale.Logarithmic)
            return MathF.Log(v / Min) / MathF.Log(Max / Min);

        return (v - Min) / (Max - Min);
    }

    public float FromNormalized(float normalized)
    {
        var n = float.IsNaN(normalized) ? 0f : normalized < 0f ? 0f : normalized > 1f ? 1f : normalized;
        if (Kind == ParamKind.Continuous && Scale == ParamScale.Logarithmic)
            return Min * MathF.Pow(Max / Min, n);

        return Clamp(Min + n * (Max - Min));
    }

    public string Format(float value)
    {
        var v = Clamp(value);
        var inv = CultureInfo.InvariantCulture;
        switch (Kind)
        {
            case ParamKind.Toggle:
                return v >= 0.5f ? "On" : "Off";
            case ParamKind.Trigger:
                return v >= 0.5f ? "Fire" : "-";
            case ParamKind.Choice:
                return Choices[(int)v];
        }

        switch (Unit)
        {
            case Units.Hertz:
                return v >= 1000f ? (v / 1000f).ToString("0.00", inv) + " kHz" : v.ToString("0.0", inv) + " Hz";
            case Units.Seconds:
                return FormatTime(v);
            case Units.Decibels:
                return v <= Min && Min <= Units.SilenceDb ? "-inf dB" : v.ToString("+0.0;-0.0;0.0", inv) + " dB";
            case Units.Semitones:
                return Kind == ParamKind.Integer ? v.ToString("+0;-0;0", inv) + " st" : v.ToString("+0.00;-0.00;0.00", inv) + " st";
            case Units.Multiplier:
                return v.ToString("0.00", inv) + "x";
            case Units.Percent:
                return (v * 100f).ToString("0", inv) + " %";
            case Units.Target:
                return v <= 0f ? "None" : ParameterTable.Get((ParamId)((int)v - 1)).Name;
            default:
                return Kind == ParamKind.Integer ? v.ToString("0", inv) : v.ToString("0.00", inv);
        }
    }

    /// <summary>
    /// A time stored in seconds, shown in the unit a person would say it in: tenths of a
    /// millisecond below 100 ms, whole milliseconds below a second, seconds from there up.
    /// </summary>
    private static string FormatTime(float seconds)
    {
        var inv = CultureInfo.InvariantCulture;
        if (seconds < 0.09995f)
            return (seconds * 1000f).ToString("0.0", inv) + " ms";

        if (seconds < 0.9995f)
            return (seconds * 1000f).ToString("0", inv) + " ms";

        return seconds.ToString("0.00", inv) + " s";
    }
}

/// <summary>The unit strings <see cref="ParamInfo.Unit"/> uses; <see cref="ParamInfo.Format"/> switches on them.</summary>
public static class Units
{
    public const string None = "";
    public const string Hertz = "Hz";
    public const string Seconds = "s";
    public const string Decibels = "dB";
    public const string Semitones = "st";
    public const string Multiplier = "x";
    public const string Percent = "%";
    public const string Target = "target";

    /// <summary>A decibel range whose minimum is at or below this reads "-inf" at the bottom and means silence.</summary>
    public const float SilenceDb = OutputStage.SilenceDb;
}
