using System.Text.Json;
using XLightsMcp.Audio.Spectrum;

namespace XLightsMcp.Audio.Tests;

public class SpectrumAnalyzerTests
{
    private const int Sr = 22050;

    [Fact]
    public void Bass_tone_then_treble_tone_shows_in_the_right_bands()
    {
        // Two seconds of 100 Hz, then two seconds of 6 kHz.
        var samples = TestSignals.Sine(100, Sr, 2.0).Concat(TestSignals.Sine(6000, Sr, 2.0)).ToArray();
        var result = SpectrumAnalyzer.Analyze(new AudioBuffer(samples, Sr));

        Assert.Equal(4.0, result.DurationSeconds, 6);
        Assert.Equal(["bass", "mids", "highs"], result.Bands.Select(b => b.Name));

        var bass = result.Bands[0];
        var highs = result.Bands[2];
        int early = (int)(1.0 * Sr / 512), late = (int)(3.0 * Sr / 512);

        // Relative checks: the splice at 2 s is a broadband click that can set a band's maximum.
        Assert.True(bass.Energy[early] > 20 * bass.Energy[late]);
        Assert.True(highs.Energy[late] > 20 * highs.Energy[early]);
        Assert.Equal(result.RmsEnergy.Length, bass.Energy.Length);
        Assert.Equal(result.RmsEnergy.Length, result.SpectralCentroid.Length);
    }

    [Fact]
    public void Seven_band_mode_keeps_every_band_at_22_khz()
    {
        var result = SpectrumAnalyzer.Analyze(new AudioBuffer(TestSignals.Noise(Sr), Sr), useSimpleBands: false);

        // At 22.05 kHz the 8-16 kHz "brilliance" band still has bins up to 11.025 kHz.
        Assert.Equal(7, result.Bands.Length);
    }

    [Fact]
    public void Loudness_summary_follows_the_rms_curve()
    {
        // Quiet first half, loud second half.
        var samples = TestSignals.Sine(440, Sr, 2.0, 0.1).Concat(TestSignals.Sine(440, Sr, 2.0, 0.8)).ToArray();
        var result = SpectrumAnalyzer.Analyze(new AudioBuffer(samples, Sr));

        Assert.InRange(result.PeakLoudnessTime, 2.0, 4.0);
        Assert.Equal(1.0, result.RmsEnergy.Max(), 6);
        Assert.InRange(result.DynamicRange, 1.5, 2.0); // max / mean of 0.1 and 0.8 halves
        Assert.All(result.EnergyLong, v => Assert.InRange(v, 0, 1));
    }

    [Theory]
    [InlineData(0.25, 11)] // round(10.77) = 11, already odd
    [InlineData(2.0, 85)]  // round(86.13) = 86, made odd
    [InlineData(8.0, 345)] // round(344.53) = 345
    public void Smoothing_window_matches_upstream_width(double seconds, int expectedWidth)
    {
        // A single spike spreads over exactly `width` frames with height 1/width.
        var values = new double[1001];
        values[500] = 1.0;
        var smoothed = SpectrumAnalyzer.SmoothEnergy(values, seconds, Sr);

        Assert.Equal(expectedWidth, smoothed.Count(v => v > 0));
        Assert.Equal(1.0 / expectedWidth, smoothed[500], 9);
    }

    [Fact]
    public void Find_peaks_respects_threshold_and_spacing()
    {
        double[] data = [0, 1, 0, 0.9, 0, 0, 0, 0.8, 0, 0.5, 0, 0.95, 0];

        // 3 is too close to 1, 9 is below 0.7 of the max.
        Assert.Equal([1, 7, 11], SpectrumAnalyzer.FindPeaks(data, 0.7));
    }

    [Fact]
    public void Json_uses_the_upstream_field_names()
    {
        var result = SpectrumAnalyzer.Analyze(new AudioBuffer(TestSignals.Sine(440, Sr, 0.5), Sr));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result));
        var names = json.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet();

        string[] expected =
        [
            "duration_seconds", "rms_energy", "rms_times", "bands", "peak_loudness_time", "average_loudness",
            "dynamic_range", "spectral_flux", "spectral_centroid", "spectral_bandwidth", "spectral_rolloff",
            "spectral_flatness", "energy_short", "energy_medium", "energy_long",
        ];
        Assert.Equal(expected.ToHashSet(), names);

        var band = json.RootElement.GetProperty("bands")[0];
        Assert.Equal(new[] { "name", "freq_range", "energy", "frame_times", "peak_times" }.ToHashSet(),
            band.EnumerateObject().Select(p => p.Name).ToHashSet());
    }
}
