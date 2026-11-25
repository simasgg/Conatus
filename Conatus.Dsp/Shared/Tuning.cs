namespace Conatus.Dsp.Shared;

/// <summary>
/// Pitch arithmetic in one place: MIDI note numbers (fractions allowed) to hertz and back, in
/// twelve-tone equal temperament around a movable A4. Everything that turns a note into a
/// frequency goes through here, so the whole instrument agrees on where A4 is.
/// </summary>
public static class Tuning
{
    public const int A4 = 69;
    public const float DefaultA4Hz = 440f;

    public static float NoteToHz(float midiNote, float a4Hz = DefaultA4Hz) => a4Hz * MathF.Pow(2f, (midiNote - A4) / 12f);

    public static float HzToNote(float hz, float a4Hz = DefaultA4Hz) => A4 + 12f * MathF.Log2(hz / a4Hz);
}
