using System.Buffers.Binary;

namespace XLightsMcp.Audio;

/// <summary>
/// Minimal RIFF/WAVE reader: PCM (8, 16, 24, 32-bit) and IEEE float (32, 64-bit),
/// including WAVE_FORMAT_EXTENSIBLE. Returns interleaved samples scaled to [-1, 1].
/// </summary>
internal static class WavReader
{
    private const ushort FormatPcm = 1;
    private const ushort FormatIeeeFloat = 3;
    private const ushort FormatExtensible = 0xFFFE;

    public static (float[] Interleaved, int Channels, int SampleRate) Read(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 12 || !Tag(data, 0, "RIFF") || !Tag(data, 8, "WAVE"))
        {
            throw new InvalidDataException($"Not a RIFF/WAVE file: {path}");
        }

        ushort format = 0;
        int channels = 0, sampleRate = 0, bitsPerSample = 0;
        bool haveFormat = false;
        int offset = 12;

        while (offset + 8 <= data.Length)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 4));
            int body = offset + 8;
            if (size < 0 || body > data.Length)
            {
                break;
            }

            // A truncated final chunk is read as far as it goes.
            size = Math.Min(size, data.Length - body);

            if (Tag(data, offset, "fmt ") && size >= 16)
            {
                var fmt = data.AsSpan(body);
                format = BinaryPrimitives.ReadUInt16LittleEndian(fmt);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(fmt[4..]);
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..]);
                if (format == FormatExtensible && size >= 26)
                {
                    // The first two bytes of the SubFormat GUID hold the real format code.
                    format = BinaryPrimitives.ReadUInt16LittleEndian(fmt[24..]);
                }

                haveFormat = true;
            }
            else if (Tag(data, offset, "data"))
            {
                if (!haveFormat)
                {
                    throw new InvalidDataException("WAV data chunk appears before its fmt chunk.");
                }

                return (Decode(data.AsSpan(body, size), format, bitsPerSample), channels, sampleRate);
            }

            offset = body + size + (size & 1); // chunks are padded to even sizes
        }

        throw new InvalidDataException($"WAV file has no data chunk: {path}");
    }

    private static float[] Decode(ReadOnlySpan<byte> bytes, ushort format, int bits)
    {
        int width = bits / 8;
        if (width == 0 || bits % 8 != 0)
        {
            throw new NotSupportedException($"Unsupported WAV bit depth: {bits}");
        }

        int count = bytes.Length / width;
        var samples = new float[count];

        switch (format, bits)
        {
            case (FormatPcm, 8):
                for (int i = 0; i < count; i++)
                {
                    samples[i] = (bytes[i] - 128) / 128f;
                }

                break;
            case (FormatPcm, 16):
                for (int i = 0; i < count; i++)
                {
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes[(i * 2)..]) / 32768f;
                }

                break;
            case (FormatPcm, 24):
                for (int i = 0; i < count; i++)
                {
                    int b = i * 3;
                    int value = (bytes[b] | (bytes[b + 1] << 8) | (bytes[b + 2] << 16)) << 8 >> 8;
                    samples[i] = value / 8388608f;
                }

                break;
            case (FormatPcm, 32):
                for (int i = 0; i < count; i++)
                {
                    samples[i] = (float)(BinaryPrimitives.ReadInt32LittleEndian(bytes[(i * 4)..]) / 2147483648.0);
                }

                break;
            case (FormatIeeeFloat, 32):
                for (int i = 0; i < count; i++)
                {
                    samples[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes[(i * 4)..]);
                }

                break;
            case (FormatIeeeFloat, 64):
                for (int i = 0; i < count; i++)
                {
                    samples[i] = (float)BinaryPrimitives.ReadDoubleLittleEndian(bytes[(i * 8)..]);
                }

                break;
            default:
                throw new NotSupportedException($"Unsupported WAV encoding: format {format}, {bits}-bit.");
        }

        return samples;
    }

    private static bool Tag(byte[] data, int offset, string tag) =>
        offset + 4 <= data.Length
        && data[offset] == tag[0] && data[offset + 1] == tag[1]
        && data[offset + 2] == tag[2] && data[offset + 3] == tag[3];
}
