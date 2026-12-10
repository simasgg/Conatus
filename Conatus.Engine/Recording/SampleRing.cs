namespace Conatus.Engine.Recording;

/// <summary>
/// A ring of floats with one writer and one reader, for handing audio from the real-time thread
/// to a slower one - the thread that writes a recording to disk. Neither side locks, allocates
/// or waits. When the ring is full the writer drops what does not fit and says how much went
/// in, so a reader that has stalled can cost recorded samples but never a glitch in what is
/// heard.
///
/// <para>
/// The capacity is rounded up to a power of two, and the two cursors count the samples ever
/// written and ever read, so all of the capacity can be used and the cursors never start over.
/// Each side owns its cursor and publishes it with a volatile write once the data is in place,
/// which is all the ordering the other side needs.
/// </para>
/// </summary>
public sealed class SampleRing
{
    private readonly float[] buffer;
    private readonly int mask;
    private long written;
    private long read;

    public SampleRing(int minimumCapacity)
    {
        var capacity = 2;
        while (capacity < minimumCapacity)
            capacity <<= 1;

        buffer = new float[capacity];
        mask = capacity - 1;
    }

    public int Capacity => buffer.Length;

    public int Count => (int)(Volatile.Read(ref written) - Volatile.Read(ref read));

    public int Free => Capacity - Count;

    /// <summary>The writer's side: copies as much of <paramref name="source"/> as fits and returns how many samples that was.</summary>
    public int Write(ReadOnlySpan<float> source)
    {
        var w = written;
        var free = Capacity - (int)(w - Volatile.Read(ref read));
        var n = Math.Min(free, source.Length);
        if (n <= 0)
            return 0;

        var index = (int)(w & mask);
        var first = Math.Min(n, Capacity - index);
        source[..first].CopyTo(buffer.AsSpan(index, first));
        if (n > first)
            source.Slice(first, n - first).CopyTo(buffer.AsSpan(0, n - first));

        Volatile.Write(ref written, w + n);

        return n;
    }

    /// <summary>The reader's side: copies up to the length of <paramref name="destination"/>, the oldest samples first, and returns how many.</summary>
    public int Read(Span<float> destination)
    {
        var r = read;
        var available = (int)(Volatile.Read(ref written) - r);
        var n = Math.Min(available, destination.Length);
        if (n <= 0)
            return 0;

        var index = (int)(r & mask);
        var first = Math.Min(n, Capacity - index);
        buffer.AsSpan(index, first).CopyTo(destination[..first]);
        if (n > first)
            buffer.AsSpan(0, n - first).CopyTo(destination.Slice(first, n - first));

        Volatile.Write(ref read, r + n);

        return n;
    }

    /// <summary>The reader's side: throws away everything that is waiting.</summary>
    public void Clear() => Volatile.Write(ref read, Volatile.Read(ref written));
}
