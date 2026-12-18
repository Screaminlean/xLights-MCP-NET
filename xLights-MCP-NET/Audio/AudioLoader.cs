using System.Collections.Concurrent;
using NLayer;
using NWaves.Operations;
using NWaves.Signals;

namespace XLightsMcp.Audio;

/// <summary>Mono audio at a fixed sample rate, ready for analysis.</summary>
public sealed record AudioBuffer(float[] Samples, int SampleRate)
{
    public double DurationSeconds => (double)Samples.Length / SampleRate;
}

/// <summary>
/// Loads audio files the way <c>librosa.load(path, sr=..., mono=True)</c> does:
/// decode, average channels to mono, then resample. Pure managed code, no native dependencies.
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
            ".mp3" => ReadMp3(path),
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

    private static (float[] Interleaved, int Channels, int SampleRate) ReadMp3(string path)
    {
        using var file = new MpegFile(path);
        var chunks = new List<float[]>();
        var buffer = new float[64 * 1024];
        int total = 0, read;
        while ((read = file.ReadSamples(buffer, 0, buffer.Length)) > 0)
        {
            chunks.Add(buffer[..read]);
            total += read;
        }

        var samples = new float[total];
        int offset = 0;
        foreach (var chunk in chunks)
        {
            chunk.CopyTo(samples, offset);
            offset += chunk.Length;
        }

        return (samples, file.Channels, file.SampleRate);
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

    private static readonly ConcurrentDictionary<(int From, int To), int> FilterDelays = new();

    internal static float[] Resample(float[] samples, int fromRate, int toRate)
    {
        var convert = Converter(fromRate, toRate);
        int delay = FilterDelays.GetOrAdd((fromRate, toRate), key => MeasureDelay(Converter(key.From, key.To), key.From, key.To));
        var converted = convert(new DiscreteSignal(fromRate, samples)).Samples;

        // NWaves' anti-aliasing filter delays the output; drop those leading samples so timings are
        // unshifted, and keep the exact length librosa produces: ceil(n * to / from).
        int expected = (int)Math.Ceiling((long)samples.Length * toRate / (double)fromRate);
        var output = new float[expected];
        int available = Math.Clamp(converted.Length - delay, 0, expected);
        Array.Copy(converted, delay, output, 0, available);
        return output;
    }

    /// <summary>
    /// Integer ratios (44.1 kHz and 88.2 kHz to 22.05 kHz) use decimation, which is about 40 times faster
    /// than NWaves' general resampler and filters identically. Other ratios use the general resampler.
    /// </summary>
    private static Func<DiscreteSignal, DiscreteSignal> Converter(int fromRate, int toRate)
    {
        var resampler = new Resampler();
        return fromRate % toRate == 0
            ? signal => resampler.Decimate(signal, fromRate / toRate)
            : signal => resampler.Resample(signal, toRate);
    }

    /// <summary>Output samples by which the converter delays an impulse, measured once per rate pair.</summary>
    private static int MeasureDelay(Func<DiscreteSignal, DiscreteSignal> convert, int fromRate, int toRate)
    {
        int position = fromRate / 2;
        var impulse = new float[fromRate];
        impulse[position] = 1;
        var response = convert(new DiscreteSignal(fromRate, impulse)).Samples;

        int peak = 0;
        for (int i = 1; i < response.Length; i++)
        {
            if (response[i] > response[peak])
            {
                peak = i;
            }
        }

        return Math.Max(0, peak - (int)Math.Round((long)position * toRate / (double)fromRate));
    }
}
