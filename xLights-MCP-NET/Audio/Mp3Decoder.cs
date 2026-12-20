using System.Buffers.Binary;
using NLayer;

namespace XLightsMcp.Audio;

/// <summary>
/// Decodes MP3 files to the samples librosa gets from them through libsndfile's mpg123 decoder.
/// </summary>
/// <remarks>
/// NLayer's <see cref="MpegFile"/> applies a LAME tag's gapless information only for some encoders, and
/// differently from mpg123 (it skips the encoder delay but not the decoder's own 529 samples). So this
/// class splits the stream into frames itself, decodes every audio frame with NLayer's
/// <see cref="MpegFrameDecoder"/> (with one table fixed, see <see cref="CreateFrameDecoder"/>), and trims as
/// mpg123 does.
/// </remarks>
internal static class Mp3Decoder
{
    /// <summary>Decodes to interleaved samples.</summary>
    /// <param name="path">The MP3 file.</param>
    /// <param name="trimGapless">
    /// Trim the encoder delay and padding as mpg123 does (librosa's samples). Demucs reads songs with sphn, whose
    /// decoder skips the Xing/Info frame too but keeps every decoded sample, so stem separation passes false.
    /// </param>
    public static (float[] Interleaved, int Channels, int SampleRate) Decode(string path, bool trimGapless = true)
    {
        var data = File.ReadAllBytes(path);
        int position = SkipId3v2(data);
        var first = FindFrame(data, position, null) ?? throw new InvalidDataException("No MPEG audio frames found.");
        position = first.Offset;

        // mpg123 reads a Xing/Info frame as metadata and does not decode it.
        var (isInfoFrame, gapless) = CheckLameTag(data, first);
        if (isInfoFrame)
        {
            position += first.Header.FrameSize;
        }

        int channels = first.Header.Channels, sampleRate = first.Header.SampleRate;
        var decoder = CreateFrameDecoder(sampleRate);
        var output = new List<float>(EstimateSamples(data.Length - position, first.Header) * channels);
        var buffer = new float[1152 * 2];
        var frame = new Frame(data);
        while (FindFrame(data, position, first.Header) is { } next)
        {
            frame.Set(next.Offset, next.Header);
            int count = decoder.DecodeFrame(frame, buffer, 0);
            Append(output, buffer.AsSpan(0, count), next.Header.Channels, channels);
            position = next.Offset + next.Header.FrameSize;
        }

        var samples = output.ToArray();
        if (trimGapless && gapless is { } info)
        {
            var (start, end) = info.TrimRange(samples.Length / channels);
            samples = samples[(int)(start * channels)..(int)(end * channels)];
        }

        return (samples, channels, sampleRate);
    }

    // Short-block scalefactor band edges (ISO 11172-3 / 13818-3), in lines per window.
    private static readonly Dictionary<int, int[]> ShortBands = new()
    {
        [44100] = [0, 4, 8, 12, 16, 22, 30, 40, 52, 66, 84, 106, 136, 192],
        [48000] = [0, 4, 8, 12, 16, 22, 28, 38, 50, 64, 80, 100, 126, 192],
        [32000] = [0, 4, 8, 12, 16, 22, 30, 42, 58, 78, 104, 138, 180, 192],
        [22050] = [0, 4, 8, 12, 18, 24, 32, 42, 56, 74, 100, 132, 174, 192],
        [24000] = [0, 4, 8, 12, 18, 26, 36, 48, 62, 80, 104, 136, 180, 192],
        [16000] = [0, 4, 8, 12, 18, 26, 36, 48, 62, 80, 104, 134, 174, 192],
        [11025] = [0, 4, 8, 12, 18, 26, 36, 48, 62, 80, 104, 134, 174, 192],
        [12000] = [0, 4, 8, 12, 18, 26, 36, 48, 62, 80, 104, 134, 174, 192],
        [8000] = [0, 8, 16, 24, 36, 52, 72, 96, 124, 160, 162, 164, 166, 192],
    };

    /// <summary>
    /// An NLayer frame decoder with its Layer III short-block table corrected.
    /// </summary>
    /// <remarks>
    /// NLayer 3.0.1's <c>LayerIIIDecoder.PrepTables</c> records which window each short-block line belongs to only
    /// for scalefactor bands 0–11, so every line of band 12 is treated as window 0 and windows 1 and 2 there get
    /// window 0's subblock gain. Band 12 starts above 15 kHz, so librosa's 22.05 kHz analysis never hears it, but the
    /// stem separator reads songs at full rate. The frame decoder creates its Layer III decoder only when it has
    /// none, so this gives it one whose table is already complete; PrepTables rewrites bands 0–11 with the same
    /// values and leaves band 12 alone. NLayer is pinned at 3.0.1, and a test checks the fix is in place.
    /// </remarks>
    internal static MpegFrameDecoder CreateFrameDecoder(int sampleRate)
    {
        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var decoder = new MpegFrameDecoder();
        if (!ShortBands.TryGetValue(sampleRate, out var bands))
        {
            return decoder;
        }

        var layerIIIType = typeof(MpegFrameDecoder).Assembly.GetType("NLayer.Decoder.LayerIIIDecoder");
        var slot = typeof(MpegFrameDecoder).GetField("_layerIIIDecoder", Private);
        var tableField = layerIIIType?.GetField("_cbwLookupS", Private);
        if (layerIIIType is null || slot is null || tableField is null)
        {
            throw new InvalidOperationException("This NLayer version is not the one the MP3 decoder's short-block fix was written for.");
        }

        var layerIII = Activator.CreateInstance(layerIIIType, nonPublic: true)!;
        var table = (byte[])tableField.GetValue(layerIII)!;
        int line = 0;
        for (int band = 0; band < bands.Length - 1; band++)
        {
            int width = bands[band + 1] - bands[band];
            for (int window = 0; window < 3; window++)
            {
                for (int j = 0; j < width; j++)
                {
                    table[line++] = (byte)window;
                }
            }
        }

        slot.SetValue(decoder, layerIII);
        return decoder;
    }

    /// <summary>The gapless trimming mpg123 sets up from the file's first frame, if it is a Xing/Info frame.</summary>
    public static Mp3GaplessInfo? ReadGaplessInfo(string path)
    {
        var data = File.ReadAllBytes(path);
        return FindFrame(data, SkipId3v2(data), null) is { } first ? CheckLameTag(data, first).Gapless : null;
    }

    private static int EstimateSamples(int bytes, FrameHeader header) =>
        (int)Math.Min(int.MaxValue / 4, (long)bytes / Math.Max(1, header.FrameSize) * header.SamplesPerFrame + header.SamplesPerFrame);

    private static void Append(List<float> output, ReadOnlySpan<float> decoded, int frameChannels, int channels)
    {
        if (frameChannels == channels)
        {
            output.AddRange(decoded);
        }
        else if (channels == 2)
        {
            // A mono frame in a stereo stream: mpg123 duplicates it to both channels.
            foreach (var sample in decoded)
            {
                output.Add(sample);
                output.Add(sample);
            }
        }
        else
        {
            // A stereo frame in a mono stream: mix to mono.
            for (int i = 0; i + 1 < decoded.Length; i += 2)
            {
                output.Add((decoded[i] + decoded[i + 1]) * .5f);
            }
        }
    }

    private static int SkipId3v2(byte[] data)
    {
        int position = 0;
        while (position + 10 <= data.Length && data[position] == 'I' && data[position + 1] == 'D' && data[position + 2] == '3')
        {
            int size = (data[position + 6] & 0x7F) << 21 | (data[position + 7] & 0x7F) << 14 |
                       (data[position + 8] & 0x7F) << 7 | (data[position + 9] & 0x7F);
            position += 10 + size + ((data[position + 5] & 0x10) != 0 ? 10 : 0);
        }

        return position;
    }

    private readonly record struct LocatedFrame(int Offset, FrameHeader Header);

    /// <summary>
    /// The next whole frame at or after <paramref name="position"/>. A candidate found by searching must be
    /// followed by another frame header (or the end of the data), and must match <paramref name="like"/>'s
    /// version, layer and sample rate once the stream's format is known.
    /// </summary>
    private static LocatedFrame? FindFrame(byte[] data, int position, FrameHeader? like)
    {
        for (int i = position; i + 4 <= data.Length; i++)
        {
            if (FrameHeader.Parse(data.AsSpan(i)) is not { } header || header.FrameSize > data.Length - i)
            {
                continue;
            }

            if (like is { } format && (header.Version != format.Version || header.Layer != format.Layer || header.SampleRate != format.SampleRate))
            {
                continue;
            }

            int next = i + header.FrameSize;
            bool confirmed = i == position || next + 4 > data.Length || FrameHeader.Parse(data.AsSpan(next)) is not null;
            if (confirmed)
            {
                return new LocatedFrame(i, header);
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the stream's first frame as mpg123's <c>check_lame_tag</c> (parse.c) does. Returns whether the
    /// frame is a Xing/Info frame, which mpg123 skips instead of decoding, and the gapless trimming that
    /// <c>frame_gapless_init</c> would set up from it, if any.
    /// </summary>
    private static (bool IsInfoFrame, Mp3GaplessInfo? Gapless) CheckLameTag(byte[] data, LocatedFrame frame)
    {
        var header = frame.Header;
        if (header.Layer != 3)
        {
            return (false, null);
        }

        // mpg123's bsbuf: the frame after its 4-byte header. Its offsets ignore any CRC word.
        var body = data.AsSpan(frame.Offset + 4, header.FrameSize - 4);
        bool mpeg1 = header.Version == MpegVersion.Version1;
        int offset = header.Channels == 2 ? (mpeg1 ? 32 : 17) : (mpeg1 ? 17 : 9);
        if (body.Length < offset + 8 || body[2..offset].ContainsAnyExcept((byte)0))
        {
            return (false, null);
        }

        var magic = body.Slice(offset, 4);
        if (!magic.SequenceEqual("Info"u8) && !magic.SequenceEqual("Xing"u8))
        {
            return (false, null);
        }

        uint flags = BinaryPrimitives.ReadUInt32BigEndian(body[(offset + 4)..]);
        offset += 8;
        long trackFrames = 0;
        Mp3GaplessInfo? FramesOnly() => trackFrames > 0 ? new Mp3GaplessInfo(trackFrames, header.SamplesPerFrame, 0, 0) : null;

        // check_bytes_left: when a field does not fit, the frame is still an Info frame, but parsing stops.
        if ((flags & 1) != 0)
        {
            if (body.Length < offset + 4) return (true, null);
            trackFrames = BinaryPrimitives.ReadUInt32BigEndian(body[offset..]);
            offset += 4;
        }

        if ((flags & 2) != 0)
        {
            if (body.Length < offset + 4) return (true, FramesOnly());
            offset += 4; // byte count
        }

        if ((flags & 4) != 0)
        {
            if (body.Length < offset + 100) return (true, FramesOnly());
            offset += 100; // seek table
        }

        if ((flags & 8) != 0)
        {
            if (body.Length < offset + 4) return (true, FramesOnly());
            offset += 4; // VBR quality
        }

        // The LAME tag: an encoder string, then encoder delay and padding as two 12-bit values at byte 21.
        if (body.Length < offset + 24 || body[offset] == 0)
        {
            return (true, FramesOnly());
        }

        var delays = body.Slice(offset + 21, 3);
        int delay = delays[0] << 4 | delays[1] >> 4;
        int padding = (delays[1] & 0x0F) << 8 | delays[2];
        return (true, trackFrames > 0 ? new Mp3GaplessInfo(trackFrames, header.SamplesPerFrame, delay, padding) : null);
    }

    private sealed record FrameHeader(
        MpegVersion Version, int Layer, int BitRateIndex, int SampleRateIndex, int SampleRate, int BitRate,
        bool HasCrc, int Padding, MpegChannelMode ChannelMode, int ChannelModeExtension, bool IsCopyrighted,
        int FrameSize, int SamplesPerFrame)
    {
        private static readonly int[][] Bitrates =
        [
            [0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448], // MPEG-1 Layer I
            [0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384], // MPEG-1 Layer II
            [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320], // MPEG-1 Layer III
            [0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256], // MPEG-2/2.5 Layer I
            [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160], // MPEG-2/2.5 Layers II and III
        ];

        private static readonly int[] Mpeg1SampleRates = [44100, 48000, 32000];

        public int Channels => ChannelMode == MpegChannelMode.Mono ? 1 : 2;

        public static FrameHeader? Parse(ReadOnlySpan<byte> b)
        {
            if (b.Length < 4 || b[0] != 0xFF || (b[1] & 0xE0) != 0xE0)
            {
                return null;
            }

            int versionBits = (b[1] >> 3) & 3; // 0: MPEG 2.5, 1: reserved, 2: MPEG 2, 3: MPEG 1
            int layer = 4 - ((b[1] >> 1) & 3);
            int bitRateIndex = b[2] >> 4, sampleRateIndex = (b[2] >> 2) & 3;
            if (versionBits == 1 || layer == 4 || bitRateIndex is 0 or 15 || sampleRateIndex == 3)
            {
                return null; // free-format streams (bit rate index 0) are not supported
            }

            var version = versionBits switch { 3 => MpegVersion.Version1, 2 => MpegVersion.Version2, _ => MpegVersion.Version25 };
            bool mpeg1 = version == MpegVersion.Version1;
            int sampleRate = Mpeg1SampleRates[sampleRateIndex] >> (mpeg1 ? 0 : versionBits == 2 ? 1 : 2);
            int table = mpeg1 ? layer - 1 : layer == 1 ? 3 : 4;
            int bitRate = Bitrates[table][bitRateIndex] * 1000;
            int padding = (b[2] >> 1) & 1;
            int frameSize = layer switch
            {
                1 => (12 * bitRate / sampleRate + padding) * 4,
                2 => 144 * bitRate / sampleRate + padding,
                _ => (mpeg1 ? 144 : 72) * bitRate / sampleRate + padding,
            };
            int samplesPerFrame = layer == 1 ? 384 : layer == 3 && !mpeg1 ? 576 : 1152;

            return new FrameHeader(
                version, layer, bitRateIndex, sampleRateIndex, sampleRate, bitRate, (b[1] & 1) == 0, padding,
                (MpegChannelMode)(b[3] >> 6), (b[3] >> 4) & 3, (b[3] & 8) != 0, frameSize, samplesPerFrame);
        }
    }

    /// <summary>One frame of the file, read the way NLayer's own frames are read.</summary>
    private sealed class Frame(byte[] data) : IMpegFrame
    {
        private int _offset, _readOffset, _bitsRead;
        private ulong _bitBucket;
        private FrameHeader _header = null!;

        public void Set(int offset, FrameHeader header)
        {
            _offset = offset;
            _header = header;
            Reset();
        }

        public int SampleRate => _header.SampleRate;
        public int SampleRateIndex => _header.SampleRateIndex;
        public int FrameLength => _header.FrameSize;
        public int BitRate => _header.BitRate;
        public MpegVersion Version => _header.Version;
        public MpegLayer Layer => (MpegLayer)_header.Layer;
        public MpegChannelMode ChannelMode => _header.ChannelMode;
        public int ChannelModeExtension => _header.ChannelModeExtension;
        public int SampleCount => _header.SamplesPerFrame;
        public int BitRateIndex => _header.BitRateIndex;
        public bool IsCopyrighted => _header.IsCopyrighted;
        public bool HasCrc => _header.HasCrc;
        public bool IsCorrupted => false;

        /// <summary>As NLayer's <c>MpegFrame.Reset</c>: reading starts after the header and any CRC.</summary>
        public void Reset()
        {
            _readOffset = 4 + (_header.HasCrc ? 2 : 0);
            _bitBucket = 0;
            _bitsRead = 0;
        }

        /// <summary>As NLayer's <c>MpegFrame.ReadBits</c>: most significant bit first, within the frame.</summary>
        public int ReadBits(int bitCount)
        {
            if (bitCount < 1 || bitCount > 32)
            {
                throw new ArgumentOutOfRangeException(nameof(bitCount));
            }

            while (_bitsRead < bitCount)
            {
                if (_readOffset >= _header.FrameSize)
                {
                    throw new EndOfStreamException();
                }

                _bitBucket = (_bitBucket << 8) | data[_offset + _readOffset++];
                _bitsRead += 8;
            }

            int value = (int)((_bitBucket >> (_bitsRead - bitCount)) & ((1UL << bitCount) - 1));
            _bitsRead -= bitCount;
            return value;
        }
    }
}

/// <summary>Gapless-playback details from an MP3's Xing/Info frame and LAME tag.</summary>
/// <param name="TrackFrames">MPEG frames of audio, not counting the Info frame.</param>
/// <param name="SamplesPerFrame">1152 for MPEG-1 Layer III, 576 for MPEG-2 and 2.5.</param>
/// <param name="EncoderDelay">Samples the encoder added at the start.</param>
/// <param name="Padding">Samples the encoder added at the end.</param>
internal sealed record Mp3GaplessInfo(long TrackFrames, int SamplesPerFrame, int EncoderDelay, int Padding)
{
    /// <summary>mpg123's GAPLESS_DELAY: the Layer III decoder's own delay, in samples.</summary>
    public const int DecoderDelay = 529;

    /// <summary>
    /// The sample frames mpg123 keeps out of <paramref name="decodedFrames"/> decoded ones, as
    /// <c>frame_gapless_init</c> computes them: [delay + 529, frames * spf - padding + 529).
    /// </summary>
    public (long Start, long End) TrimRange(long decodedFrames)
    {
        long start = Math.Min(EncoderDelay + DecoderDelay, decodedFrames);
        long end = TrackFrames * SamplesPerFrame - Padding + DecoderDelay;
        return (start, Math.Clamp(end, start, decodedFrames));
    }
}
