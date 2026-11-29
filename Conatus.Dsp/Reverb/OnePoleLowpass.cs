using System.Runtime.CompilerServices;
using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Reverb;

/// <summary>
/// A one-pole lowpass, 6 dB per octave: inside the tank it makes the high end of a tail die
/// sooner than the rest, and on the way out it darkens the whole tail. Its corner is set in
/// hertz, so a setting sounds the same at every sample rate. Fully open it is not a filter at
/// all - the input is passed on as it is - so the bright end of the control costs nothing and
/// colours nothing. The state is flushed once it is past hearing: it sits in a loop that decays.
/// </summary>
internal sealed class OnePoleLowpass
{
    private float state;
    private float coefficient = 1f;

    public void SetOpen() => coefficient = 1f;

    public void SetCutoff(double sampleRate, float cutoffHz) => coefficient = 1f - MathF.Exp(-DspHelper.TwoPi * cutoffHz / (float)sampleRate);

    public void Clear() => state = 0f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float input)
    {
        if (coefficient >= 1f)
        {
            state = input;

            return input;
        }

        state = DspHelper.Undenormalize(state + coefficient * (input - state));

        return state;
    }
}
