using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Conatus.Engine.Recording;

public enum WavSampleFormat
{
    Pcm24,
    Float32,
}

/// <summary>
/// How the instrument's samples become a WAV file's bytes, for the recorder and the bounce
/// alike: interleaved floats turn into little-endian 24-bit PCM - rounded, held at full scale,
/// a sample that is not a number written as silence - or into 32-bit floats as they are. The
/// bytes go into a buffer the caller owns, so neither path allocates for a block; the library's
/// own writer allocates for every 24-bit sample, which a twenty-minute recording cannot afford.
///
/// <para>
/// A WAV file counts its sizes in 32 bits, so it ends at 4 GB. <see cref="MaxFrames"/> is how
/// much fits, and both writers stop there by themselves rather than run into the library's
/// refusal.
/// </para>
/// </summary>
public static class WavSamples
{
    public const int Channels = 2;

    // 4 GB less room for the headers, which the writer counts against the same limit.
    private const long MaxDataBytes = uint.MaxValue - 4096L;

    public static int BytesPerSample(WavSampleFormat format) => format == WavSampleFormat.Pcm24 ? 3 : 4;

    /// <summary>The most frames one WAV file holds: about 4 h 8 min of 24-bit stereo at 48 kHz, 93 min of float at 96 kHz.</summary>
    public static long MaxFrames(WavSampleFormat format, int channels = Channels) => MaxDataBytes / (BytesPerSample(format) * channels);

    public static double MaxSeconds(WavSampleFormat format, int sampleRate, int channels = Channels) => MaxFrames(format, channels) / (double)sampleRate;

    public static WaveFormat WaveFormatFor(WavSampleFormat format, int sampleRate, int channels = Channels) =>
        format == WavSampleFormat.Pcm24 ? new WaveFormat(sampleRate, 24, channels) : WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);

    /// <summary>Converts <paramref name="samples"/> into <paramref name="destination"/> and returns the number of bytes written.</summary>
    public static int Convert(ReadOnlySpan<float> samples, WavSampleFormat format, Span<byte> destination)
    {
        if (format == WavSampleFormat.Float32)
        {
            var bytes = MemoryMarshal.AsBytes(samples);
            bytes.CopyTo(destination);

            return bytes.Length;
        }

        var p = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var v = samples[i];
            if (float.IsNaN(v))
                v = 0f;
            else if (v > 1f)
                v = 1f;
            else if (v < -1f)
                v = -1f;

            var s = (int)MathF.Round(v * 8388607f);
            destination[p] = (byte)s;
            destination[p + 1] = (byte)(s >> 8);
            destination[p + 2] = (byte)(s >> 16);
            p += 3;
        }

        return p;
    }
}
