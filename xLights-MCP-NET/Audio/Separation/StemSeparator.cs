using System.Buffers.Binary;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace XLightsMcp.Audio.Separation;

/// <summary>
/// Upstream's <c>separate_stems</c> (audio/separator.py): splits a song into drums, bass, other and vocals with
/// htdemucs and saves each as a 16-bit WAV in <c>stems/&lt;song&gt;/</c> beside the song, reusing them next time.
/// </summary>
/// <remarks>
/// It follows <c>demucs.api.Separator.separate_audio_file</c>: the song is read as Demucs reads it, brought to the
/// model's channels and sample rate, normalized, separated in overlapping segments and scaled back. Upstream's
/// Separator also shifts the audio by a random amount first; this port does not, so the stems are repeatable.
/// </remarks>
internal static class StemSeparator
{
    private static readonly string[] StemNames = ["vocals", "drums", "bass", "other"];

    /// <summary>Where upstream saves a song's stems: <c>&lt;song folder&gt;/stems/&lt;song name&gt;</c>.</summary>
    public static string DefaultOutputDirectory(string audioPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(audioPath))!, "stems", Path.GetFileNameWithoutExtension(audioPath));

    /// <summary>
    /// Separates <paramref name="audioPath"/>, or returns the stems already saved for it. As upstream, a failure is
    /// logged and returned as unavailable stems; only creating the output folder and cancellation throw.
    /// </summary>
    /// <param name="audioPath">The song.</param>
    /// <param name="loadModel">Loads the separation model; called only when the stems are not saved yet.</param>
    /// <param name="outputDirectory">Where to save the stems; <see cref="DefaultOutputDirectory"/> when null.</param>
    /// <param name="progress">Reports the fraction of segments separated.</param>
    /// <param name="logger">Receives upstream's log messages.</param>
    /// <param name="cancellationToken">Stops the separation between segments.</param>
    public static StemPaths SeparateStems(
        string audioPath,
        Func<HtDemucs> loadModel,
        string? outputDirectory = null,
        IProgress<double>? progress = null,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        logger ??= NullLogger.Instance;
        outputDirectory ??= DefaultOutputDirectory(audioPath);
        Directory.CreateDirectory(outputDirectory);

        // Saved stems are reused when vocals.wav exists; it is the one stem upstream requires.
        var paths = new Dictionary<string, string>();
        string Expected(string name) => Path.Combine(outputDirectory, name + ".wav");
        if (File.Exists(Expected("vocals")))
        {
            logger.LogInformation("Using cached stems");
            foreach (var name in StemNames)
            {
                if (File.Exists(Expected(name)))
                {
                    paths[name] = Expected(name);
                }
            }

            return ToStemPaths(paths, available: true);
        }

        logger.LogInformation("Separating stems with {Model}: {Path}", "htdemucs", audioPath);
        bool available = true;
        try
        {
            var model = loadModel();
            var config = model.Config;
            var wav = LoadMix(audioPath, config.SampleRate, config.AudioChannels);
            var separated = Separate(model, wav, progress, cancellationToken);
            for (int s = 0; s < config.Sources.Length; s++)
            {
                string name = config.Sources[s];
                string path = Expected(name);
                WriteWav(path, separated.AsSpan(s * wav.Length, wav.Length), config.SampleRate);

                // Upstream stores each path on its StemPaths model, which has no field for any other source.
                if (!StemNames.Contains(name))
                {
                    throw new InvalidOperationException($"\"StemPaths\" object has no field \"{name}\"");
                }

                paths[name] = path;
            }

            logger.LogInformation("Stems saved to {Directory}", outputDirectory);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError("Stem separation failed: {Error}", e.Message);
            available = false;
        }

        return ToStemPaths(paths, available);
    }

    private static StemPaths ToStemPaths(Dictionary<string, string> paths, bool available) => new()
    {
        Vocals = paths.GetValueOrDefault("vocals", ""),
        Drums = paths.GetValueOrDefault("drums", ""),
        Bass = paths.GetValueOrDefault("bass", ""),
        Other = paths.GetValueOrDefault("other", ""),
        Available = available,
    };

    /// <summary>
    /// Reads a song as <c>Separator._load_audio</c> does: sphn's decoding (every decoded MP3 sample, no gapless
    /// trimming), then <c>convert_audio</c> to <paramref name="channels"/> channels at <paramref name="sampleRate"/>.
    /// </summary>
    internal static float[][] LoadMix(string path, int sampleRate, int channels)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"File not found: {path}", path);
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        var (interleaved, sourceChannels, sourceRate) = extension switch
        {
            ".mp3" => Mp3Decoder.Decode(path, trimGapless: false),
            ".wav" => WavReader.Read(path),
            _ => throw new NotSupportedException(
                $"Unsupported audio format '{extension}'. Supported formats: MP3 and WAV."),
        };

        if (sourceChannels <= 0 || sourceRate <= 0)
        {
            throw new InvalidDataException($"Invalid audio header: {sourceChannels} channels at {sourceRate} Hz.");
        }

        int length = interleaved.Length / sourceChannels;
        var wav = ConvertChannels(interleaved, sourceChannels, length, channels);
        var resampler = new JuliusResampler(sourceRate, sampleRate);
        for (int c = 0; c < wav.Length; c++)
        {
            wav[c] = resampler.Apply(wav[c]);
        }

        return wav;
    }

    /// <summary>Demucs's <c>convert_audio_channels</c>, from interleaved samples to one array per channel.</summary>
    internal static float[][] ConvertChannels(float[] interleaved, int sourceChannels, int length, int channels)
    {
        float[] Channel(int c)
        {
            var x = new float[length];
            for (int i = 0; i < length; i++)
            {
                x[i] = interleaved[i * sourceChannels + c];
            }

            return x;
        }

        if (sourceChannels == channels)
        {
            return [.. Enumerable.Range(0, channels).Select(Channel)];
        }

        if (channels == 1)
        {
            // Downmix: the mean of all channels.
            var mono = new float[length];
            for (int i = 0; i < length; i++)
            {
                float sum = 0;
                for (int c = 0; c < sourceChannels; c++)
                {
                    sum += interleaved[i * sourceChannels + c];
                }

                mono[i] = sum / sourceChannels;
            }

            return [mono];
        }

        if (sourceChannels == 1)
        {
            // Mono is repeated on every channel.
            var mono = Channel(0);
            return [.. Enumerable.Range(0, channels).Select(_ => (float[])mono.Clone())];
        }

        if (sourceChannels > channels)
        {
            // The first channels are kept.
            return [.. Enumerable.Range(0, channels).Select(Channel)];
        }

        throw new InvalidDataException("The audio file has less channels than requested but is not mono.");
    }

    /// <summary>
    /// <c>Separator.separate_tensor</c> on audio already at the model's rate: normalizes by the mean and standard
    /// deviation of the channel average, separates, and scales back. Returns sources × channels arrays.
    /// </summary>
    internal static float[][] Separate(HtDemucs model, float[][] wav, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        int channels = wav.Length, length = wav[0].Length;

        // ref = wav.mean(0); mean = ref.mean(); std = ref.std() + 1e-8 (unbiased)
        var reference = new float[length];
        for (int i = 0; i < length; i++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++)
            {
                sum += wav[c][i];
            }

            reference[i] = sum / channels;
        }

        double total = 0;
        foreach (var v in reference)
        {
            total += v;
        }

        float mean = (float)(total / length);
        double squares = 0;
        foreach (var v in reference)
        {
            double d = v - (double)mean;
            squares += d * d;
        }

        float std = (float)Math.Sqrt(squares / (length - 1)) + 1e-8f;

        var normalized = new float[channels][];
        for (int c = 0; c < channels; c++)
        {
            normalized[c] = new float[length];
            for (int i = 0; i < length; i++)
            {
                normalized[c][i] = (wav[c][i] - mean) / std;
            }
        }

        var output = SegmentBlender.Apply(model, normalized, progress, cancellationToken);
        foreach (var o in output)
        {
            for (int i = 0; i < length; i++)
            {
                o[i] = o[i] * std + mean;
            }
        }

        return output;
    }

    /// <summary>
    /// Saves channels as soundfile's <c>sf.write(path, data, rate)</c> does by default for a .wav: 16-bit PCM with a
    /// 44-byte header, each sample <c>floor(x * 32768)</c> clipped to the 16-bit range (libsndfile 1.2).
    /// </summary>
    internal static void WriteWav(string path, ReadOnlySpan<float[]> channels, int sampleRate)
    {
        int count = channels.Length, length = channels[0].Length;
        long dataBytes = (long)length * count * 2;
        if (dataBytes > uint.MaxValue - 36)
        {
            throw new InvalidDataException("The stem is too long for a WAV file.");
        }

        var header = new byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)(36 + dataBytes));
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22), (short)count);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), sampleRate * count * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32), (short)(count * 2));
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), 16);
        "data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), (uint)dataBytes);

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        stream.Write(header);
        var buffer = new byte[8192 * count * 2];
        for (int start = 0; start < length; start += 8192)
        {
            int n = Math.Min(8192, length - start), b = 0;
            for (int i = start; i < start + n; i++)
            {
                for (int c = 0; c < count; c++)
                {
                    BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(b), ToPcm16(channels[c][i]));
                    b += 2;
                }
            }

            stream.Write(buffer, 0, b);
        }
    }

    internal static short ToPcm16(float x)
    {
        double scaled = Math.Floor(x * 32768.0);
        return scaled >= short.MaxValue ? short.MaxValue : scaled <= short.MinValue ? short.MinValue : (short)scaled;
    }
}
