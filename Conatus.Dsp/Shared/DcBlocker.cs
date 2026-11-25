using System.Runtime.CompilerServices;

namespace Conatus.Dsp.Shared;

/// <summary>
/// First-order DC blocker (<c>y = x - x1 + R*y1</c>), a few hertz wide. A voice gathers an offset
/// wherever its signal is bent unevenly: amplitude modulation by a source that follows the
/// carrier, a frequency that swings within one cycle, a soft clip that catches one side of a
/// lopsided wave. Each voice takes that offset out before it reaches the sum, so eight small
/// offsets never add up.
/// </summary>
internal sealed class DcBlocker
{
    private float x1, y1;
    private float r = 0.999f;

    public void SetCutoff(double sampleRate, float cutoffHz) => r = 1f - DspHelper.TwoPi * cutoffHz / (float)sampleRate;

    public void Clear()
    {
        x1 = 0f;
        y1 = 0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float x)
    {
        var y = x - x1 + r * y1;
        x1 = x;
        y1 = DspHelper.Undenormalize(y);

        return y;
    }
}
