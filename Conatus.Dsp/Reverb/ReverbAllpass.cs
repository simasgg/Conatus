using System.Runtime.CompilerServices;
using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Reverb;

/// <summary>
/// An all-pass round a <see cref="ReverbLine"/>: it passes every frequency at the same level and
/// smears them in time, which is how the reverb turns one sound into many without colouring it.
/// The length is given with every sample, so it can slide - with the size of the room, and in
/// the tank's first all-pass with the slow wander that keeps a long tail from ringing on fixed
/// pitches. What recirculates is flushed once it is past hearing, so a tail ends at an exact
/// zero and never runs on denormal numbers.
/// </summary>
internal sealed class ReverbAllpass
{
    private readonly ReverbLine line = new();

    public void SetCapacity(int longestRead) => line.SetCapacity(longestRead);

    public void Clear() => line.Clear();

    /// <summary>The inside of the all-pass, for an output tap.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Read(float back) => line.Read(back);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Read(int back) => line.Read(back);

    /// <summary>The all-pass at a length of whole samples, which is read without sliding.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float input, int length, float gain)
    {
        var delayed = line.Read(length);
        var fed = DspHelper.Undenormalize(input + gain * delayed);
        line.Push(fed);

        return delayed - gain * fed;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float input, float length, float gain)
    {
        var delayed = line.Read(length);
        var fed = DspHelper.Undenormalize(input + gain * delayed);
        line.Push(fed);

        return delayed - gain * fed;
    }
}
