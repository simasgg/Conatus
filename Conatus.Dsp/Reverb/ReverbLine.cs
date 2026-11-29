using System.Runtime.CompilerServices;

namespace Conatus.Dsp.Reverb;

/// <summary>
/// One delay line of the reverb: a ring of samples that is written at one end and can be read
/// anywhere behind it, so the tank reads a line at its length while the output taps read the same
/// line at shorter distances. A distance may fall between two samples, which is what lets the
/// room change size without a click: the read then slides. At a whole distance the read is that
/// sample exactly, so a room at rest loses nothing to the sliding. Sized once, off the audio
/// thread.
/// </summary>
internal sealed class ReverbLine
{
    private float[] buffer = new float[4];
    private int position;

    /// <param name="longestRead">The greatest distance, in samples, that will ever be read.</param>
    public void SetCapacity(int longestRead)
    {
        var needed = Math.Max(1, longestRead) + 3;
        if (buffer.Length != needed)
            buffer = new float[needed];

        position = 0;
    }

    public void Clear()
    {
        Array.Clear(buffer);
        position = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push(float input)
    {
        if (++position >= buffer.Length)
            position = 0;

        buffer[position] = input;
    }

    /// <param name="back">How many samples ago; 0 is the sample pushed last.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Read(int back)
    {
        var index = position - back;
        if (index < 0)
            index += buffer.Length;

        return buffer[index];
    }

    /// <summary>The line at a distance that may fall between two samples, read along the straight line between them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Read(float back)
    {
        var whole = (int)back;
        var near = Read(whole);

        return near + (Read(whole + 1) - near) * (back - whole);
    }
}
