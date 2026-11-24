using System.Text;

namespace Conatus.TestHarness;

/// <summary>
/// Minimal RIFF/WAVE writer for the offline harness: 24-bit PCM stereo, samples clamped to full
/// scale. Not a general-purpose WAV library — it exists so a render can be listened to and
/// measured without any audio dependency in the harness.
/// </summary>
internal sealed class WavFile
{
    public int SampleRate { get; set; } = 48000;
    public float[] Left { get; set; } = [];
    public float[] Right { get; set; } = [];
    public int Length => Left.Length;

    public void Write(string path)
    {
        const int channels = 2;
        const int bits = 24;
        const int bytesPerSample = bits / 8;
        var dataSize = Length * channels * bytesPerSample;

        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);

        WriteId(bw, "RIFF");
        bw.Write(36 + dataSize);
        WriteId(bw, "WAVE");
        WriteId(bw, "fmt ");
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)channels);
        bw.Write(SampleRate);
        bw.Write(SampleRate * channels * bytesPerSample);
        bw.Write((short)(channels * bytesPerSample));
        bw.Write((short)bits);
        WriteId(bw, "data");
        bw.Write(dataSize);

        for (var i = 0; i < Length; i++)
        {
            WritePcm24(bw, Left[i]);
            WritePcm24(bw, Right[i]);
        }
    }

    private static void WritePcm24(BinaryWriter bw, float v)
    {
        v = v switch
        {
            > 1f => 1f,
            < -1f => -1f,
            _ => v,
        };

        var s = (int)MathF.Round(v * 8388607f);
        bw.Write((byte)s);
        bw.Write((byte)(s >> 8));
        bw.Write((byte)(s >> 16));
    }

    private static void WriteId(BinaryWriter bw, string id) => bw.Write(Encoding.ASCII.GetBytes(id));
}
