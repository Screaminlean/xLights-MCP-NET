using XLightsMcp.Soxr;


namespace XLightsMcp.Audio;

/// <summary>Mono audio at a fixed sample rate, ready for analysis.</summary>
public sealed record AudioBuffer(float[] Samples, int SampleRate)
{
    public double DurationSeconds => (double)Samples.Length / SampleRate;
}

/// <summary>
/// Loads audio files the way <c>librosa.load(path, sr=..., mono=True)</c> does:
/// decode, average channels to mono, then resample. Pure managed code, no native dependencies. Resampling uses
/// XLightsMcp.Soxr, a separate LGPL library.
/// </summary>
public static class AudioLoader
{
    public const int DefaultSampleRate = 22050;

    public static IReadOnlyList<string> SupportedExtensions { get; } = [".mp3", ".wav"];

    public static AudioBuffer Load(string path, int sampleRate = DefaultSampleRate)
    {
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "Sample rate must be positive.");
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"File not found: {path}", path);
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        var (interleaved, channels, sourceRate) = extension switch
        {
            ".mp3" => Mp3Decoder.Decode(path),
            ".wav" => WavReader.Read(path),
            _ => throw new NotSupportedException(
                $"Unsupported audio format '{extension}'. Supported formats: MP3 and WAV. " +
                "Convert the file to MP3 or WAV and try again."),
        };

        if (channels <= 0 || sourceRate <= 0)
        {
            throw new InvalidDataException($"Invalid audio header: {channels} channels at {sourceRate} Hz.");
        }

        var mono = ToMono(interleaved, channels);
        var samples = sourceRate == sampleRate ? mono : Resample(mono, sourceRate, sampleRate);
        var buffer = new AudioBuffer(samples, sampleRate);
        Validate(buffer);
        return buffer;
    }

    /// <summary>Mirrors the upstream <c>_validate_audio</c> check.</summary>
    public static void Validate(AudioBuffer audio)
    {
        if (audio.SampleRate <= 0 || audio.Samples.Length == 0 || !audio.Samples.All(float.IsFinite))
        {
            throw new InvalidDataException("Audio must contain finite samples at a positive sample rate.");
        }
    }

    internal static float[] ToMono(float[] interleaved, int channels)
    {
        if (channels == 1)
        {
            return interleaved;
        }

        var mono = new float[interleaved.Length / channels];
        for (int i = 0; i < mono.Length; i++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++)
            {
                sum += interleaved[i * channels + c];
            }

            mono[i] = sum / channels;
        }

        return mono;
    }

    /// <summary>
    /// Resamples like <c>librosa.resample</c> with its default <c>soxr_hq</c>: soxr's output, then fixed to
    /// librosa's length of <c>ceil(n * to / from)</c>.
    /// </summary>
    internal static float[] Resample(float[] samples, int fromRate, int toRate)
    {
        var converted = SoxrResampler.Resample(samples, fromRate, toRate);
        int expected = (int)Math.Ceiling(samples.Length * ((double)toRate / fromRate));
        if (converted.Length == expected)
        {
            return converted;
        }

        var output = new float[expected];
        Array.Copy(converted, output, Math.Min(expected, converted.Length));
        return output;
    }
}
