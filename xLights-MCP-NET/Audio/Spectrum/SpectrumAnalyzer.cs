using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Spectrum;

/// <summary>Port of upstream <c>audio/spectrum.py</c>.</summary>
public static class SpectrumAnalyzer
{
    public const int HopLength = 512;
    public const int FrameLength = 2048;

    /// <summary>Standard 7-band split.</summary>
    public static IReadOnlyList<(string Name, int Low, int High)> FrequencyBands { get; } =
    [
        ("sub_bass", 20, 60),
        ("bass", 60, 250),
        ("low_mids", 250, 500),
        ("mids", 500, 2000),
        ("high_mids", 2000, 4000),
        ("highs", 4000, 8000),
        ("brilliance", 8000, 16000),
    ];

    /// <summary>Simplified 3-band split for effect mapping.</summary>
    public static IReadOnlyList<(string Name, int Low, int High)> SimpleBands { get; } =
    [
        ("bass", 20, 250),
        ("mids", 250, 4000),
        ("highs", 4000, 16000),
    ];

    public static SpectrumAnalysis Analyze(
        string audioPath, int sampleRate = AudioLoader.DefaultSampleRate, bool useSimpleBands = true)
    {
        var audio = AudioLoader.Load(audioPath, sampleRate);
        return Analyze(audio, useSimpleBands);
    }

    /// <summary>
    /// Upstream <c>_analyze_spectrum</c>. Pass a precomputed spectrogram or RMS curve to share them
    /// with other analysis steps.
    /// </summary>
    public static SpectrumAnalysis Analyze(
        AudioBuffer audio,
        bool useSimpleBands = true,
        Spectrogram? magnitude = null,
        double[]? rms = null)
    {
        AudioLoader.Validate(audio);
        int sr = audio.SampleRate;

        rms ??= SpectralFeatures.Rms(audio.Samples, FrameLength, HopLength);
        var rmsTimes = Framing.FrameTimes(rms.Length, HopLength, sr);
        double rmsMax = rms.Max();
        var rmsNormalized = rms.Select(v => v / (rmsMax + 1e-8)).ToArray();

        int peakIndex = Array.IndexOf(rms, rmsMax);
        double peakTime = rmsTimes.Length > 0 ? rmsTimes[peakIndex] : 0.0;
        double averageLoudness = rms.Average();
        double dynamicRange = rmsMax / (averageLoudness + 1e-8);

        var s = magnitude ?? Spectrogram.Compute(audio.Samples, sr, FrameLength, HopLength);
        var freqs = s.Frequencies();
        var frameTimes = s.FrameTimes();

        var bands = new List<BandEnergy>();
        foreach (var (name, low, high) in useSimpleBands ? SimpleBands : FrequencyBands)
        {
            var bins = Enumerable.Range(0, freqs.Length).Where(k => freqs[k] >= low && freqs[k] < high).ToArray();
            if (bins.Length == 0)
            {
                continue;
            }

            var bandEnergy = new double[s.FrameCount];
            for (int t = 0; t < s.FrameCount; t++)
            {
                double sum = 0;
                foreach (int k in bins)
                {
                    sum += s.Frames[t][k];
                }

                bandEnergy[t] = sum / bins.Length;
            }

            double maxEnergy = bandEnergy.Max() + 1e-8;
            bands.Add(new BandEnergy
            {
                Name = name,
                FreqRange = [low, high],
                Energy = bandEnergy.Select(e => e / maxEnergy).ToArray(),
                FrameTimes = frameTimes,
                PeakTimes = FindPeaks(bandEnergy, 0.7)
                    .Where(i => i < frameTimes.Length)
                    .Select(i => frameTimes[i])
                    .ToArray(),
            });
        }

        var centroid = SpectralFeatures.Centroid(s);
        return new SpectrumAnalysis
        {
            DurationSeconds = audio.DurationSeconds,
            RmsEnergy = rmsNormalized,
            RmsTimes = rmsTimes,
            Bands = [.. bands],
            PeakLoudnessTime = peakTime,
            AverageLoudness = averageLoudness,
            DynamicRange = dynamicRange,
            SpectralFlux = SpectralFeatures.NormalizedFlux(s),
            SpectralCentroid = centroid,
            SpectralBandwidth = SpectralFeatures.Bandwidth(s, centroid),
            SpectralRolloff = SpectralFeatures.Rolloff(s),
            SpectralFlatness = SpectralFeatures.Flatness(s),
            EnergyShort = SmoothEnergy(rmsNormalized, 0.25, sr),
            EnergyMedium = SmoothEnergy(rmsNormalized, 2.0, sr),
            EnergyLong = SmoothEnergy(rmsNormalized, 8.0, sr),
        };
    }

    /// <summary>
    /// Upstream <c>_smooth_energy</c>: moving average over an odd window with edge padding,
    /// clipped to 0-1.
    /// </summary>
    internal static double[] SmoothEnergy(double[] values, double seconds, int sampleRate)
    {
        if (values.Length == 0)
        {
            return [];
        }

        // Math.Round defaults to round-half-to-even, like Python's round().
        int width = Math.Min(values.Length, Math.Max(1, (int)Math.Round(seconds * sampleRate / HopLength)));
        width = width % 2 == 1 ? width : Math.Max(1, width - 1);
        int half = width / 2;

        var result = new double[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            double sum = 0;
            for (int j = i - half; j <= i + half; j++)
            {
                sum += values[Math.Clamp(j, 0, values.Length - 1)];
            }

            result[i] = Math.Clamp(sum / width, 0, 1);
        }

        return result;
    }

    /// <summary>
    /// Upstream <c>_find_peaks</c>: local maxima above a fraction of the maximum, at least
    /// <paramref name="minDistance"/> frames apart.
    /// </summary>
    internal static List<int> FindPeaks(double[] data, double threshold = 0.7, int minDistance = 4)
    {
        var peaks = new List<int>();
        if (data.Length == 0)
        {
            return peaks;
        }

        double absoluteThreshold = threshold * data.Max();
        for (int i = 1; i < data.Length - 1; i++)
        {
            if (data[i] > absoluteThreshold
                && data[i] > data[i - 1]
                && data[i] > data[i + 1]
                && (peaks.Count == 0 || i - peaks[^1] >= minDistance))
            {
                peaks.Add(i);
            }
        }

        return peaks;
    }
}
