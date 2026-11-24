namespace Conatus.Engine.Parameters;

/// <summary>
/// Every parameter the instrument exposes, in a fixed order. The numeric value is the parameter's
/// identity everywhere: the index into <see cref="ParameterBank"/>'s live values, the VST2
/// parameter index, the VST3 parameter ID minus one, and the name is the key presets are matched
/// by. <b>Never reorder or remove a member — only append at the end</b>, or every saved project
/// and preset silently shifts. The two repeated blocks (six rings of two parts, eight voices of
/// two axes) are laid out contiguously so <see cref="ParameterTable"/> can address them
/// arithmetically; a test pins that layout to these names.
/// </summary>
public enum ParamId
{
    // ---- Rings: each sets where a range sits (position) and how far it reaches (spread) ----
    PitchPosition, PitchSpread,
    DelayPosition, DelaySpread,
    FilterPosition, FilterSpread,
    CrossPosition, CrossSpread,
    DepthPosition, DepthSpread,
    WidthPosition, WidthSpread,

    // ---- Voices: each voice's marker on the field picks its place inside every ring's range ----
    Voice1X, Voice1Y,
    Voice2X, Voice2Y,
    Voice3X, Voice3Y,
    Voice4X, Voice4Y,
    Voice5X, Voice5Y,
    Voice6X, Voice6Y,
    Voice7X, Voice7Y,
    Voice8X, Voice8Y,

    // ---- Voice unit: what all eight voices share ----
    PulseWidth, Resonance, DelayFeedback,

    // ---- Envelope and playing ----
    Attack, Decay, Sustain, Release, Glide, Hold, BendRange,

    // ---- Scale: every voice pitch is quantized to it ----
    ScaleRoot, Scale, TuningA4,

    // ---- Reverb ----
    ReverbSize, ReverbDecay, ReverbLean, ReverbDiffuse, ReverbColor, ReverbWander, ReverbMix,

    // ---- Output ----
    EqLow, EqHigh, Volume, Mute,

    // ---- Drift: the markers moving by themselves ----
    DriftOn, DriftRate, DriftDistance, DriftRestart,

    // ---- Randomizer ----
    Randomize, RandomizeScope, RandomizeAmount, RandomizeSeed,

    // ---- Performance inputs ----
    VelocityDepth, WheelTarget, WheelMin, WheelMax,
}
