using Conatus.Engine.Parameters;
using Conatus.Engine.Scales;

namespace Conatus.Engine.Presets;

/// <summary>
/// Gliding from the patch that sounds to another one over a set time. Every continuous parameter
/// moves along its own scale - a time or a rate by equal ratios, a ring by equal steps - and what
/// can only switch (a choice, a toggle, a whole number) switches halfway, together with the
/// scale a Scala file gave the target. A parameter that is the same in both patches is left
/// alone, so it stays the player's to move while the others travel.
///
/// <para>
/// The two ends are worked out off the audio thread as one glide that never changes again, and
/// are handed over with a single reference write. The control tick only reads that glide and
/// writes the parameter bank, which every block then follows with its own smoothing. The tick
/// keeps the time for itself and starts it again whenever it meets a glide it has not seen, so a
/// morph begun over a running one, or stopped, never leaves the tick with half of each; and it
/// looks again before every value it writes, so a glide that was just stopped writes no more.
/// </para>
/// </summary>
internal sealed class PresetMorph
{
    private sealed class Glide(float[] fromNormalized, float[] toNormalized, float[] fromRaw, float[] toRaw, Scale? scale, double seconds)
    {
        public readonly float[] FromNormalized = fromNormalized;
        public readonly float[] ToNormalized = toNormalized;
        public readonly float[] FromRaw = fromRaw;
        public readonly float[] ToRaw = toRaw;
        public readonly Scale? Scale = scale;
        public readonly double Seconds = seconds;
        public float Progress;
        public bool Turned;
    }

    private Glide? glide;
    private Glide? ticking;
    private double elapsed;

    public bool IsActive => Volatile.Read(ref glide) is not null;

    /// <summary>0 at the start of a morph, 1 when it has arrived or when none is running.</summary>
    public float Progress => Volatile.Read(ref glide) is { } current ? Volatile.Read(ref current.Progress) : 1f;

    /// <param name="scale">The target's own scale, taken over halfway; null for none.</param>
    public void Start(float[] from, float[] to, Scale? scale, float seconds)
    {
        var all = ParameterTable.All;
        var fromNormalized = new float[all.Count];
        var toNormalized = new float[all.Count];
        for (var i = 0; i < all.Count; i++)
        {
            fromNormalized[i] = all[i].ToNormalized(from[i]);
            toNormalized[i] = all[i].ToNormalized(to[i]);
        }

        Volatile.Write(ref glide, new Glide(fromNormalized, toNormalized, from, to, scale, Math.Max(0.001, seconds)));
    }

    public void Cancel() => Volatile.Write(ref glide, null);

    /// <summary>Audio thread: one step of the glide. True on the step that arrives.</summary>
    internal bool Tick(double seconds, ParameterBank bank, ref Scale? userScale)
    {
        var current = Volatile.Read(ref glide);
        if (!ReferenceEquals(current, ticking))
        {
            ticking = current;
            elapsed = 0.0;
        }

        if (current is null)
            return false;

        elapsed += seconds;
        var t = (float)Math.Min(1.0, elapsed / current.Seconds);
        var all = ParameterTable.All;
        for (var i = 0; i < all.Count; i++)
        {
            var info = all[i];
            if (info.Kind == ParamKind.Trigger || current.FromRaw[i] == current.ToRaw[i])
                continue;

            if (!ReferenceEquals(Volatile.Read(ref glide), current))
                return false;

            if (info.IsDiscrete)
                bank.Set(info.Id, t < 0.5f ? current.FromRaw[i] : current.ToRaw[i]);
            else if (t >= 1f)
                bank.Set(info.Id, current.ToRaw[i]);
            else
                bank.Set(info.Id, info.FromNormalized(current.FromNormalized[i] + (current.ToNormalized[i] - current.FromNormalized[i]) * t));
        }

        if (t >= 0.5f && !current.Turned && ReferenceEquals(Volatile.Read(ref glide), current))
        {
            current.Turned = true;
            Volatile.Write(ref userScale, current.Scale);
        }

        Volatile.Write(ref current.Progress, t);
        if (t < 1f)
            return false;

        // Only this glide retires itself: one started meanwhile stays for the next tick.
        Interlocked.CompareExchange(ref glide, null, current);

        return true;
    }
}
