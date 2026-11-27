using System.Runtime.CompilerServices;
using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Voices;

/// <summary>
/// One of the eight voices, whole: pulse oscillator, delay, lowpass, a soft clip, a DC blocker and
/// a place between left and right. Its pitch and its level can each be bent by a signal from
/// outside - in the instrument, another voice.
///
/// <para>
/// The clip is what keeps a voice from running away: whatever the delay's feedback and the
/// filter's resonance build up, it holds the voice within -1...+1. A plain pulse arrives at half
/// that (<see cref="Headroom"/>), exactly at the clip's knee, so an ordinary voice passes
/// untouched and only what is louder than the pulse itself is bent.
/// </para>
///
/// <para>
/// The DC blocker comes last, after everything that can bend the wave unevenly, so a voice is
/// centred at every setting: nothing shifts under the envelope that will follow the sum, and a
/// voice used to modulate another's pitch does not detune it. Taking an offset out can lift the
/// peaks by as much as was removed, so a clipped, lopsided wave may leave the voice a little over
/// 1; twice that is the limit in theory.
/// </para>
///
/// <para>
/// Everything set here is a target: pitch, time, cutoff, the place in the stereo field and the
/// three settings all voices share glide to it per sample, so a jump never clicks. The pan is
/// equal-power. <see cref="Process"/> runs on the audio thread and does not allocate.
/// </para>
/// </summary>
internal sealed class VoiceUnit
{
    /// <summary>The gain between the voice's chain and its clip: a plain pulse leaves the voice at this level.</summary>
    public const float Headroom = 0.5f;

    public const float ClipCeiling = 1f;

    private const float DcCutoffHz = 5f;
    private const float PanGlideSeconds = 0.02f;

    private readonly PulseOscillator oscillator = new();
    private readonly VoiceDelay delay = new();
    private readonly VoiceFilter filter = new();
    private readonly DcBlocker dcBlocker = new();
    private readonly Smoother panLeft = new();
    private readonly Smoother panRight = new();

    private float pan = float.NaN;

    public VoiceUnit() => SetPan(0f);

    public void Prepare(double sampleRate)
    {
        var sr = sampleRate <= 0 ? 48000.0 : sampleRate;
        oscillator.Prepare(sr);
        delay.Prepare(sr);
        filter.Prepare(sr);
        dcBlocker.SetCutoff(sr, DcCutoffHz);
        panLeft.SetTime(sr, PanGlideSeconds);
        panRight.SetTime(sr, PanGlideSeconds);
    }

    /// <summary>Empties the voice and puts every setting on its target, without a glide.</summary>
    /// <param name="startPhase">Where in its cycle the oscillator starts, 0-1.</param>
    public void Reset(double startPhase)
    {
        oscillator.Reset(startPhase);
        delay.Reset();
        filter.Reset();
        dcBlocker.Clear();
        panLeft.Snap();
        panRight.Snap();
    }

    public void SetFrequency(float hz) => oscillator.SetFrequency(hz);

    public void SnapFrequency() => oscillator.SnapFrequency();

    public void SetDelayTime(float seconds) => delay.SetTime(seconds);

    public void SetCutoff(float hz) => filter.SetCutoff(hz);

    /// <param name="value">-1 left, 0 centre, +1 right.</param>
    public void SetPan(float value)
    {
        if (value == pan)
            return;

        pan = value;
        var angle = (DspHelper.Clamp(value, -1f, 1f) + 1f) * (MathF.PI / 4f);
        panLeft.Target = MathF.Cos(angle);
        panRight.Target = MathF.Sin(angle);
    }

    public void SetPulseWidth(float width) => oscillator.SetWidth(width);

    public void SetResonance(float amount) => filter.SetResonance(amount);

    public void SetDelayFeedback(float amount) => delay.SetFeedback(amount);

    /// <summary>
    /// Renders one sample, adds it to <paramref name="left"/> and <paramref name="right"/> at the
    /// voice's place between them, and returns it as it is before that placing.
    /// </summary>
    /// <param name="fm">Frequency modulation, added to 1 to scale the pitch.</param>
    /// <param name="am">Amplitude modulation, added to 1 to scale the level.</param>
    /// <param name="wave">The oscillator by itself: before the amplitude modulation, the delay and the filter.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float fm, float am, ref float left, ref float right, out float wave)
    {
        // The level is scaled here and not inside the oscillator, so the bare wave stays available.
        wave = oscillator.Process(fm, 0f);
        var x = delay.Process(wave * (1f + am));
        x = filter.Process(x);
        var y = dcBlocker.Process(DspHelper.SoftClip(x * Headroom, Headroom, ClipCeiling));
        left += y * panLeft.Next();
        right += y * panRight.Next();

        return y;
    }
}
