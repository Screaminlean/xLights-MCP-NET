namespace XLightsMcp.Audio.Tests;

internal static class TestSignals
{
    public static float[] Sine(double frequency, int sampleRate, double seconds, double amplitude = 0.5)
    {
        var samples = new float[(int)(sampleRate * seconds)];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / sampleRate));
        }

        return samples;
    }

    public static float[] Noise(int count, int seed = 42)
    {
        var random = new Random(seed);
        var samples = new float[count];
        for (int i = 0; i < count; i++)
        {
            samples[i] = (float)(random.NextDouble() * 2 - 1) * 0.5f;
        }

        return samples;
    }

    /// <summary>Writes a WAV file. Format 1 = PCM, 3 = IEEE float, 0xFFFE = extensible wrapper.</summary>
    public static string WriteWav(
        float[] interleaved, int channels, int sampleRate, int bits, ushort format = 1, bool extensible = false)
    {
        var path = Path.Combine(Path.GetTempPath(), $"xlights-mcp-test-{Guid.NewGuid():N}.wav");
        using var stream = File.Create(path);
        using var w = new BinaryWriter(stream);
        int width = bits / 8;
        int dataSize = interleaved.Length * width;
        int fmtSize = extensible ? 40 : 16;

        w.Write("RIFF"u8);
        w.Write(4 + 8 + fmtSize + 8 + dataSize);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(fmtSize);
        w.Write(extensible ? (ushort)0xFFFE : format);
        w.Write((ushort)channels);
        w.Write(sampleRate);
        w.Write(sampleRate * channels * width);
        w.Write((ushort)(channels * width));
        w.Write((ushort)bits);
        if (extensible)
        {
            w.Write((ushort)22);
            w.Write((ushort)bits);
            w.Write(0); // channel mask
            w.Write(format);
            w.Write(new byte[14]); // rest of the SubFormat GUID
        }

        w.Write("data"u8);
        w.Write(dataSize);
        foreach (var sample in interleaved)
        {
            switch (format, bits)
            {
                case (1, 16):
                    w.Write((short)Math.Round(Math.Clamp(sample, -1f, 1f) * 32767));
                    break;
                case (1, 24):
                    int v = (int)Math.Round(Math.Clamp(sample, -1f, 1f) * 8388607);
                    w.Write((byte)v);
                    w.Write((byte)(v >> 8));
                    w.Write((byte)(v >> 16));
                    break;
                case (3, 32):
                    w.Write(sample);
                    break;
                default:
                    throw new NotSupportedException();
            }
        }

        return path;
    }
}
