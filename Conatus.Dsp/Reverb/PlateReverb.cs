using Conatus.Dsp.Shared;

namespace Conatus.Dsp.Reverb;

/// <summary>
/// The room behind the envelope: a stereo plate after Jon Dattorro's "Effect Design, Part 1"
/// (1997). Both channels go in as one, through four all-passes that smear them, into a tank of
/// two halves that feed each other - each a wandering all-pass, a delay, a lowpass, a second
/// all-pass and a second delay - and the two outputs are read from taps inside the tank.
///
/// <para>
/// Seven controls, each 0 to 1 but for the lean. <b>Size</b> scales every length in the tank and
/// every tap, from a quarter of the stock tunings to twice them; a new size is glided to, so the
/// tail bends in pitch and does not click, and the lengths come to rest on whole samples, where
/// a line is read exactly. <b>Decay</b> is the gain round the tank, set as the time a tail takes
/// to fall 60 dB in a room of the stock size: <see cref="MinDecaySeconds"/> to
/// <see cref="MaxDecaySeconds"/>, each step the same ratio. A larger room rings longer at the
/// same setting, as rooms do. <b>Lean</b> tilts the room to one side: the far side of what is
/// heard is turned down, to nothing at the end of the control, and more of the input goes to
/// the half of the tank that speaks first on the near side. <b>Diffuse</b> is how much the four
/// input all-passes smear: none leaves the tank's echoes bare, three quarters is the stock
/// plate. <b>Color</b> runs from dark to bright: it sets the lowpass inside the tank, which
/// makes the high end die sooner, and a second one on the way out; at the top both are out of
/// the path. <b>Wander</b> lets the two halves of the tank change length a little, each on a
/// slow random walk of its own, which bends the pitch of what recirculates: a touch keeps a
/// long tail from ringing on fixed pitches, a lot detunes it into a blur. <b>Mix</b> crossfades
/// from the sound as it came in to the room alone, at equal power.
/// </para>
///
/// <para>
/// At a mix of nothing the block is asleep: the sound passes untouched, bit for bit, and nothing
/// is computed. When it wakes it starts from an empty room, so no tail from before comes back.
/// The setters are called at every control tick and do their arithmetic only when a value has
/// changed. <see cref="Process"/> runs on the audio thread and does not allocate; every buffer
/// is sized in <see cref="Prepare"/>. The walks are seeded in <see cref="Reset"/>, so the same
/// seed gives the same tail.
/// </para>
/// </summary>
public sealed class PlateReverb
{
    public const float MinSizeScale = 0.25f;
    public const float MaxSizeScale = 2f;
    public const float MinDecaySeconds = 1f;
    public const float MaxDecaySeconds = 40f;

    /// <summary>The setting of Diffuse at which the input all-passes have the gains the plate was published with.</summary>
    public const float StockDiffuse = 0.75f;

    // The tunings are the paper's, which gives them in samples at this rate.
    private const double TuningRate = 29761.0;

    private const int FirstAllpassA = 0, FirstDelayA = 1, SecondAllpassA = 2, SecondDelayA = 3;
    private const int FirstAllpassB = 4, FirstDelayB = 5, SecondAllpassB = 6, SecondDelayB = 7;

    private static readonly int[] TankLength = [672, 4453, 1800, 3720, 908, 4217, 2656, 3163];

    // What each output hears: four places in the far half of the tank, and three in the near
    // half turned over. The left output's seven, then the right's.
    private static readonly int[] TapDistance = [266, 2974, 1913, 1996, 1990, 187, 1066, 353, 3627, 1228, 2673, 2111, 335, 121];

    private static readonly int[] DiffuserLength = [142, 107, 379, 277];
    private static readonly float[] DiffuserGain = [0.75f, 0.75f, 0.625f, 0.625f];
    private const float MaxDiffuserGain = 0.9f;
    private const float FirstAllpassGain = 0.7f;
    private const float SecondAllpassGain = 0.5f;

    // Once round one half of the tank at the stock size, in seconds: what a decay time is counted
    // in. And how long the tank's own all-passes ring on with no gain round the tank at all
    // (measured): that much of a decay time is theirs, the gain is set for the rest.
    private const float StockHalfSeconds = 0.3627f;
    private const float AllpassRingSeconds = 0.4f;

    private const float MinDampHz = 500f;
    private const float MaxDampHz = 20000f;
    private const float MinHighCutHz = 1500f;
    private const float MaxHighCutHz = 20000f;

    // The furthest a tank all-pass is lengthened at full wander, and how long each half takes
    // from one place of its walk to the next. Two different times, so the halves never fall in step.
    private const float MaxWanderSeconds = 0.016f;
    private const double WalkSecondsA = 1.31;
    private const double WalkSecondsB = 1.73;
    private const ulong WalkStreamA = 0x9E3779B97F4A7C15UL;
    private const ulong WalkStreamB = 0xD1B54A32D192ED03UL;

    private const float SizeGlideSeconds = 0.25f;
    private const float GainGlideSeconds = 0.02f;

    // Brings the tank's taps to the level of what went in: a steady sound at the default
    // settings comes out of the room about as loud as it went in.
    private const float WetTrim = 0.5f;

    private readonly ReverbAllpass[] diffusers = [new(), new(), new(), new()];
    private readonly int[] diffuserLength = new int[4];
    private readonly ReverbAllpass firstA = new(), secondA = new(), firstB = new(), secondB = new();
    private readonly ReverbLine delay1A = new(), delay2A = new(), delay1B = new(), delay2B = new();
    private readonly OnePoleLowpass dampA = new(), dampB = new(), highCutLeft = new(), highCutRight = new();
    private readonly RandomWalk walkA = new(), walkB = new();

    private readonly Smoother[] length = new Smoother[TankLength.Length];
    private readonly Smoother[] tap = new Smoother[TapDistance.Length];
    private readonly float[] lengthNow = new float[TankLength.Length];
    private readonly float[] tapNow = new float[TapDistance.Length];
    private readonly int[] tapWhole = new int[TapDistance.Length];
    private readonly Smoother diffusion = new();
    private readonly Smoother wanderDepth = new();
    private readonly Smoother feedA = new(), feedB = new();
    private readonly Smoother balanceLeft = new(), balanceRight = new();
    private readonly Smoother dryGain = new(), wetGain = new();

    private double sampleRate = 48000.0;
    private float size = 0.6f, decay = 0.4f, lean, diffuse = StockDiffuse, color = 0.5f, wander = 0.2f, mix = 0.3f;
    private float decayGain;
    private bool sizeMoving;
    private bool asleep;

    public PlateReverb()
    {
        for (var k = 0; k < length.Length; k++)
            length[k] = new Smoother();

        for (var k = 0; k < tap.Length; k++)
            tap[k] = new Smoother();

        Prepare(sampleRate);
    }

    /// <summary>True while the mix has settled at nothing: the block passes the sound untouched and computes nothing.</summary>
    public bool IsIdle => wetGain.Current == 0f && wetGain.Target == 0f && dryGain.Current == 1f;

    /// <summary>The time a tail takes to fall 60 dB at a setting of Decay, in a room of the stock size and with nothing damped.</summary>
    public static float DecaySeconds(float decay) => MinDecaySeconds * MathF.Pow(MaxDecaySeconds / MinDecaySeconds, DspHelper.Clamp01(decay));

    /// <summary>How many times the stock tunings a setting of Size makes the room.</summary>
    public static float SizeScale(float size) => MinSizeScale * MathF.Pow(MaxSizeScale / MinSizeScale, DspHelper.Clamp01(size));

    public void SetSize(float value)
    {
        if (value == size)
            return;

        size = value;
        ApplySize();
    }

    public void SetDecay(float value)
    {
        if (value == decay)
            return;

        decay = value;
        ApplyDecay();
    }

    /// <param name="value">-1 = all the way left, 0 = even, +1 = all the way right.</param>
    public void SetLean(float value)
    {
        if (value == lean)
            return;

        lean = value;
        ApplyLean();
    }

    public void SetDiffuse(float value)
    {
        if (value == diffuse)
            return;

        diffuse = value;
        diffusion.Target = DspHelper.Clamp01(diffuse) / StockDiffuse;
    }

    /// <param name="value">0 = dark, 1 = bright: nothing damped and nothing cut.</param>
    public void SetColor(float value)
    {
        if (value == color)
            return;

        color = value;
        ApplyColor();
    }

    public void SetWander(float value)
    {
        if (value == wander)
            return;

        wander = value;
        wanderDepth.Target = DspHelper.Clamp01(wander) * MaxWanderSeconds * (float)sampleRate;
    }

    public void SetMix(float value)
    {
        if (value == mix)
            return;

        mix = value;
        ApplyMix();
    }

    /// <summary>Sizes every line for a sample rate. Called off the audio thread; ends with a <see cref="Reset"/>.</summary>
    public void Prepare(double sampleRate)
    {
        this.sampleRate = sampleRate <= 0 ? 48000.0 : sampleRate;
        var perTuning = (float)(this.sampleRate / TuningRate);
        var longestWander = (int)(MaxWanderSeconds * this.sampleRate) + 2;

        for (var d = 0; d < diffusers.Length; d++)
        {
            diffuserLength[d] = Math.Max(1, (int)MathF.Round(DiffuserLength[d] * perTuning));
            diffusers[d].SetCapacity(diffuserLength[d]);
        }

        firstA.SetCapacity(Longest(FirstAllpassA, perTuning) + longestWander);
        firstB.SetCapacity(Longest(FirstAllpassB, perTuning) + longestWander);
        secondA.SetCapacity(Longest(SecondAllpassA, perTuning));
        secondB.SetCapacity(Longest(SecondAllpassB, perTuning));
        delay1A.SetCapacity(Longest(FirstDelayA, perTuning));
        delay2A.SetCapacity(Longest(SecondDelayA, perTuning));
        delay1B.SetCapacity(Longest(FirstDelayB, perTuning));
        delay2B.SetCapacity(Longest(SecondDelayB, perTuning));

        for (var k = 0; k < length.Length; k++)
            length[k].SetTime(this.sampleRate, SizeGlideSeconds);

        for (var k = 0; k < tap.Length; k++)
            tap[k].SetTime(this.sampleRate, SizeGlideSeconds);

        wanderDepth.SetTime(this.sampleRate, SizeGlideSeconds);
        diffusion.SetTime(this.sampleRate, GainGlideSeconds);
        feedA.SetTime(this.sampleRate, GainGlideSeconds);
        feedB.SetTime(this.sampleRate, GainGlideSeconds);
        balanceLeft.SetTime(this.sampleRate, GainGlideSeconds);
        balanceRight.SetTime(this.sampleRate, GainGlideSeconds);
        dryGain.SetTime(this.sampleRate, GainGlideSeconds);
        wetGain.SetTime(this.sampleRate, GainGlideSeconds);
        walkA.SetPeriod(this.sampleRate, WalkSecondsA);
        walkB.SetPeriod(this.sampleRate, WalkSecondsB);

        ApplySize();
        ApplyDecay();
        ApplyLean();
        ApplyColor();
        ApplyMix();
        diffusion.Target = DspHelper.Clamp01(diffuse) / StockDiffuse;
        wanderDepth.Target = DspHelper.Clamp01(wander) * MaxWanderSeconds * (float)this.sampleRate;
        Reset(1);
    }

    /// <summary>Empties the room, takes every setting without gliding and starts the two walks from <paramref name="seed"/>.</summary>
    public void Reset(ulong seed)
    {
        Empty();
        SettleGlides();
        dryGain.Snap();
        wetGain.Snap();
        walkA.Reset(seed ^ WalkStreamA);
        walkB.Reset(seed ^ WalkStreamB);
        asleep = false;
    }

    /// <summary>Adds the room to <paramref name="count"/> stereo samples in place, starting at <paramref name="offset"/>.</summary>
    public void Process(float[] left, float[] right, int offset, int count)
    {
        if (IsIdle)
        {
            asleep = true;
            return;
        }

        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            var dry = dryGain.Next();
            var wet = wetGain.Next();
            if (wet == 0f && dry == 1f && wetGain.Target == 0f)
            {
                // The mix came to rest at nothing inside this run: asleep from this sample on.
                asleep = true;
                continue;
            }

            if (asleep)
            {
                // Nothing sounds in an empty room, so nothing can click: every setting that was
                // moved meanwhile is simply there.
                Empty();
                SettleGlides();
                asleep = false;
            }

            if (sizeMoving)
                GlideSize();

            var inLeft = left[i];
            var inRight = right[i];

            var smear = diffusion.Next();
            var feed = 0.5f * (inLeft + inRight);
            for (var d = 0; d < diffusers.Length; d++)
                feed = diffusers[d].Process(feed, diffuserLength[d], MathF.Min(MaxDiffuserGain, DiffuserGain[d] * smear));

            // Each half takes what the other one sent a moment ago, so the two can be worked
            // out one after the other.
            var depth = wanderDepth.Next();
            var fromA = delay2A.Read(lengthNow[SecondDelayA]);
            var fromB = delay2B.Read(lengthNow[SecondDelayB]);

            var a = firstA.Process(feed * feedA.Next() + decayGain * fromB, lengthNow[FirstAllpassA] + depth * walkA.Next(), FirstAllpassGain);
            delay1A.Push(a);
            a = secondA.Process(decayGain * dampA.Process(delay1A.Read(lengthNow[FirstDelayA])), lengthNow[SecondAllpassA], SecondAllpassGain);
            delay2A.Push(a);

            var b = firstB.Process(feed * feedB.Next() + decayGain * fromA, lengthNow[FirstAllpassB] + depth * walkB.Next(), FirstAllpassGain);
            delay1B.Push(b);
            b = secondB.Process(decayGain * dampB.Process(delay1B.Read(lengthNow[FirstDelayB])), lengthNow[SecondAllpassB], SecondAllpassGain);
            delay2B.Push(b);

            // The taps of a room at rest stand on whole samples and are read as they are; only
            // while the size moves do they slide between two.
            float wetLeft, wetRight;
            if (sizeMoving)
            {
                wetLeft = delay1B.Read(tapNow[0]) + delay1B.Read(tapNow[1]) - secondB.Read(tapNow[2]) + delay2B.Read(tapNow[3])
                    - delay1A.Read(tapNow[4]) - secondA.Read(tapNow[5]) - delay2A.Read(tapNow[6]);
                wetRight = delay1A.Read(tapNow[7]) + delay1A.Read(tapNow[8]) - secondA.Read(tapNow[9]) + delay2A.Read(tapNow[10])
                    - delay1B.Read(tapNow[11]) - secondB.Read(tapNow[12]) - delay2B.Read(tapNow[13]);
            }
            else
            {
                wetLeft = delay1B.Read(tapWhole[0]) + delay1B.Read(tapWhole[1]) - secondB.Read(tapWhole[2]) + delay2B.Read(tapWhole[3])
                    - delay1A.Read(tapWhole[4]) - secondA.Read(tapWhole[5]) - delay2A.Read(tapWhole[6]);
                wetRight = delay1A.Read(tapWhole[7]) + delay1A.Read(tapWhole[8]) - secondA.Read(tapWhole[9]) + delay2A.Read(tapWhole[10])
                    - delay1B.Read(tapWhole[11]) - secondB.Read(tapWhole[12]) - delay2B.Read(tapWhole[13]);
            }

            wetLeft = highCutLeft.Process(wetLeft * WetTrim) * balanceLeft.Next();
            wetRight = highCutRight.Process(wetRight * WetTrim) * balanceRight.Next();
            left[i] = inLeft * dry + wetLeft * wet;
            right[i] = inRight * dry + wetRight * wet;
        }
    }

    private static int Longest(int line, float perTuning) => (int)MathF.Ceiling(TankLength[line] * perTuning * MaxSizeScale) + 2;

    private void ApplySize()
    {
        // Whole samples: a line at rest is then read exactly, and loses none of its high end
        // to a read between two samples.
        var scale = (float)(sampleRate / TuningRate) * SizeScale(size);
        for (var k = 0; k < length.Length; k++)
            length[k].Target = MathF.Max(2f, MathF.Round(TankLength[k] * scale));

        for (var k = 0; k < tap.Length; k++)
            tap[k].Target = MathF.Max(1f, MathF.Round(TapDistance[k] * scale));

        sizeMoving = true;
    }

    // The gain stands twice in each half of the tank - where the other half comes in, and in
    // front of the second all-pass - so once round a half the sound has lost it squared.
    private void ApplyDecay() => decayGain = MathF.Pow(10f, -1.5f * StockHalfSeconds / (DecaySeconds(decay) - AllpassRingSeconds));

    private void ApplyLean()
    {
        var tilt = DspHelper.Clamp(lean, -1f, 1f);
        balanceLeft.Target = tilt > 0f ? 1f - tilt : 1f;
        balanceRight.Target = tilt < 0f ? 1f + tilt : 1f;

        // The first half of the tank is the one that speaks first on the right. The two feeds
        // keep their power between them, and even they are exactly one each.
        if (tilt == 0f)
        {
            feedA.Target = 1f;
            feedB.Target = 1f;
            return;
        }

        var angle = (tilt + 1f) * (MathF.PI / 4f);
        feedA.Target = MathF.Sqrt(2f) * MathF.Sin(angle);
        feedB.Target = MathF.Sqrt(2f) * MathF.Cos(angle);
    }

    private void ApplyColor()
    {
        var bright = DspHelper.Clamp01(color);
        if (bright >= 1f)
        {
            dampA.SetOpen();
            dampB.SetOpen();
            highCutLeft.SetOpen();
            highCutRight.SetOpen();
            return;
        }

        var damp = MinDampHz * MathF.Pow(MaxDampHz / MinDampHz, bright);
        var cut = MinHighCutHz * MathF.Pow(MaxHighCutHz / MinHighCutHz, bright);
        dampA.SetCutoff(sampleRate, damp);
        dampB.SetCutoff(sampleRate, damp);
        highCutLeft.SetCutoff(sampleRate, cut);
        highCutRight.SetCutoff(sampleRate, cut);
    }

    private void ApplyMix()
    {
        // The two ends are exact: no room at all, and the room alone.
        var amount = DspHelper.Clamp01(mix);
        if (amount <= 0f)
        {
            dryGain.Target = 1f;
            wetGain.Target = 0f;
            return;
        }

        if (amount >= 1f)
        {
            dryGain.Target = 0f;
            wetGain.Target = 1f;
            return;
        }

        dryGain.Target = MathF.Cos(amount * (MathF.PI / 2f));
        wetGain.Target = MathF.Sin(amount * (MathF.PI / 2f));
    }

    private void GlideSize()
    {
        var moving = false;
        for (var k = 0; k < length.Length; k++)
        {
            lengthNow[k] = length[k].Next();
            moving |= lengthNow[k] != length[k].Target;
        }

        for (var k = 0; k < tap.Length; k++)
        {
            tapNow[k] = tap[k].Next();
            tapWhole[k] = (int)tapNow[k];
            moving |= tapNow[k] != tap[k].Target;
        }

        sizeMoving = moving;
    }

    private void Empty()
    {
        for (var d = 0; d < diffusers.Length; d++)
            diffusers[d].Clear();

        firstA.Clear();
        secondA.Clear();
        firstB.Clear();
        secondB.Clear();
        delay1A.Clear();
        delay2A.Clear();
        delay1B.Clear();
        delay2B.Clear();
        dampA.Clear();
        dampB.Clear();
        highCutLeft.Clear();
        highCutRight.Clear();
    }

    /// <summary>Everything but the mix, which is what wakes the block and has to come up smoothly.</summary>
    private void SettleGlides()
    {
        for (var k = 0; k < length.Length; k++)
        {
            length[k].Snap();
            lengthNow[k] = length[k].Target;
        }

        for (var k = 0; k < tap.Length; k++)
        {
            tap[k].Snap();
            tapNow[k] = tap[k].Target;
            tapWhole[k] = (int)tapNow[k];
        }

        sizeMoving = false;
        diffusion.Snap();
        wanderDepth.Snap();
        feedA.Snap();
        feedB.Snap();
        balanceLeft.Snap();
        balanceRight.Snap();
    }
}
