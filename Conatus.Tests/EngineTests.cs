using Conatus.Engine;
using Conatus.Engine.Parameters;

namespace Conatus.Tests;

/// <summary>
/// The real-time guarantees of the whole engine, in place before any DSP exists so the first
/// block that breaks one fails here: allocation-free rendering, a render that does not depend on
/// how it is cut into blocks, and a <c>Process</c> that writes exactly the range it was given.
/// </summary>
public class EngineTests
{
    private const int SampleRate = 48000;

    private static ConatusEngine Make(ulong seed = 1, int sampleRate = SampleRate)
    {
        var engine = new ConatusEngine();
        engine.Prepare(sampleRate, 512);
        engine.Reset(seed);

        return engine;
    }

    private static (float[] left, float[] right) Render(ConatusEngine engine, int n, int block = 512)
    {
        var l = new float[n];
        var r = new float[n];
        for (var pos = 0; pos < n; pos += block)
            engine.Process(l, r, pos, Math.Min(block, n - pos));

        return (l, r);
    }

    [Fact]
    public void The_Skeleton_Renders_Finite_Silence_At_Every_Rate()
    {
        foreach (var rate in new[] { 44100, 48000, 96000 })
        {
            var (l, r) = Render(Make(sampleRate: rate), rate);
            Assert.All(l, s => Assert.Equal(0f, s));
            Assert.All(r, s => Assert.Equal(0f, s));
        }
    }

    [Fact]
    public void Process_Does_Not_Allocate()
    {
        var engine = Make();
        var l = new float[512];
        var r = new float[512];

        // Warm up with the exact loop that is measured, so a first-call initializer is not counted.
        for (var pass = 0; pass < 2; pass++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var k = 0; k < 1000; k++)
            {
                engine.Parameters.Set(ParamId.PitchPosition, (k & 1) == 0 ? 0.3f : 0.6f);
                engine.Parameters.Set(ParameterTable.Voice(k & 7, VoiceAxis.X), (k & 1) == 0 ? 0.2f : 0.8f);
                engine.Process(l, r, l.Length);
            }

            var after = GC.GetAllocatedBytesForCurrentThread();
            if (pass == 1)
                Assert.Equal(0, after - before);
        }
    }

    [Fact]
    public void Render_Is_BlockSize_Invariant()
    {
        const int n = SampleRate * 2;
        var (oneL, oneR) = Render(Make(7), n, n);

        var engine = Make(7);
        var blkL = new float[n];
        var blkR = new float[n];
        int[] blocks = [1, 32, 512, 7, 333, 1024, 17, 31, 64];
        int pos = 0, bi = 0;
        while (pos < n)
        {
            var len = Math.Min(blocks[bi++ % blocks.Length], n - pos);
            engine.Process(blkL, blkR, pos, len);
            pos += len;
        }

        for (var i = 0; i < n; i++)
        {
            Assert.True(oneL[i] == blkL[i], $"L differs at {i}: one-shot={oneL[i]} blocked={blkL[i]}");
            Assert.True(oneR[i] == blkR[i], $"R differs at {i}: one-shot={oneR[i]} blocked={blkR[i]}");
        }
    }

    [Fact]
    public void Process_Writes_Exactly_The_Range_It_Was_Given()
    {
        var engine = Make();
        var l = new float[100];
        var r = new float[100];
        Array.Fill(l, 9f);
        Array.Fill(r, 9f);

        engine.Process(l, r, 10, 45);

        for (var i = 0; i < l.Length; i++)
        {
            var inside = i is >= 10 and < 55;
            Assert.Equal(inside, l[i] != 9f);
            Assert.Equal(inside, r[i] != 9f);
        }
    }
}
