using System.Text.Json;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// Compares the ports against librosa 1.0.0 output saved by tools/librosa_oracle.py.
/// librosa computes in float32 and these ports in double, so values match to float32 precision.
/// </summary>
public class LibrosaParityTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static readonly Lazy<JsonElement> Expected = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureDir, "rhythm.librosa.json"))).RootElement);

    private static readonly Lazy<Spectrogram> Magnitude = new(() =>
    {
        var audio = AudioLoader.Load(Path.Combine(FixtureDir, "rhythm.wav"));
        return Spectrogram.Compute(audio.Samples, audio.SampleRate, 2048, 512);
    });

    private static readonly Lazy<(Spectrogram Harmonic, Spectrogram Percussive)> Separated =
        new(() => Hpss.Separate(Magnitude.Value));

    private static double[] Doubles(JsonElement e) => e.EnumerateArray().Select(v => v.GetDouble()).ToArray();
    private static int[] Ints(JsonElement e) => e.EnumerateArray().Select(v => v.GetInt32()).ToArray();

    /// <summary>Asserts every value is within <paramref name="relative"/> of the largest expected magnitude.</summary>
    private static void AssertClose(double[] expected, double[] actual, double relative)
    {
        Assert.Equal(expected.Length, actual.Length);
        double scale = Math.Max(expected.Max(Math.Abs), 1e-12);
        double worst = 0;
        int worstAt = -1;
        for (int i = 0; i < expected.Length; i++)
        {
            double error = Math.Abs(expected[i] - actual[i]) / scale;
            if (error > worst)
            {
                (worst, worstAt) = (error, i);
            }
        }

        Assert.True(worst <= relative,
            $"Largest error {worst:E2} of scale at index {worstAt}: expected {expected[worstAt]}, got {actual[worstAt]}");
    }

    [Fact]
    public void Stft_frame_count_matches()
    {
        Assert.Equal(Expected.Value.GetProperty("frame_count").GetInt32(), Magnitude.Value.FrameCount);
    }

    [Fact]
    public void Hpss_on_a_matrix_smaller_than_the_kernel_matches_scipy_reflect_edges()
    {
        var small = Expected.Value.GetProperty("small");
        // The fixture is (bins, frames); the port is frame-major.
        var rows = small.GetProperty("hpss_input").EnumerateArray().Select(Doubles).ToArray();
        int bins = rows.Length, frames = rows[0].Length;
        var s = Enumerable.Range(0, frames).Select(t => Enumerable.Range(0, bins).Select(k => rows[k][t]).ToArray()).ToArray();

        var (h, p) = Hpss.Separate(s);

        var expectedH = small.GetProperty("hpss_harmonic").EnumerateArray().Select(Doubles).ToArray();
        var expectedP = small.GetProperty("hpss_percussive").EnumerateArray().Select(Doubles).ToArray();
        for (int k = 0; k < bins; k++)
        {
            for (int t = 0; t < frames; t++)
            {
                Assert.Equal(expectedH[k][t], h[t][k], 6);
                Assert.Equal(expectedP[k][t], p[t][k], 6);
            }
        }
    }

    [Fact]
    public void Hpss_frame_sums_match()
    {
        var (harmonic, percussive) = Separated.Value;
        AssertClose(Doubles(Expected.Value.GetProperty("harmonic_frame_sums")), harmonic.Frames.Select(f => f.Sum()).ToArray(), 1e-5);
        AssertClose(Doubles(Expected.Value.GetProperty("percussive_frame_sums")), percussive.Frames.Select(f => f.Sum()).ToArray(), 1e-5);
    }

    [Fact]
    public void Hpss_columns_match_bin_by_bin()
    {
        var (harmonic, percussive) = Separated.Value;
        var frames = Ints(Expected.Value.GetProperty("column_frames"));
        var expectedH = Expected.Value.GetProperty("harmonic_columns").EnumerateArray().Select(Doubles).ToArray();
        var expectedP = Expected.Value.GetProperty("percussive_columns").EnumerateArray().Select(Doubles).ToArray();
        for (int i = 0; i < frames.Length; i++)
        {
            AssertClose(expectedH[i], harmonic.Frames[frames[i]], 1e-4);
            AssertClose(expectedP[i], percussive.Frames[frames[i]], 1e-4);
        }
    }

    [Fact]
    public void Mel_filter_bank_matches()
    {
        var small = Expected.Value.GetProperty("small");
        var bank = MelFilterBank.Create(22050, 2048);
        var shape = Ints(small.GetProperty("mel_shape"));
        Assert.Equal(shape[0], bank.BandCount);
        Assert.Equal(shape[1], bank.BinCount);

        var rowSums = Enumerable.Range(0, bank.BandCount)
            .Select(m => Enumerable.Range(0, bank.BinCount).Sum(k => bank.Weight(m, k))).ToArray();
        AssertClose(Doubles(small.GetProperty("mel_row_sums")), rowSums, 1e-6);
        foreach (var row in small.GetProperty("mel_rows").EnumerateObject())
        {
            int m = int.Parse(row.Name);
            AssertClose(Doubles(row.Value), Enumerable.Range(0, bank.BinCount).Select(k => bank.Weight(m, k)).ToArray(), 1e-6);
        }
    }

    [Fact]
    public void Peak_pick_matches_including_ties_and_wait()
    {
        var small = Expected.Value.GetProperty("small");
        var peaks = Onset.PeakPick(Doubles(small.GetProperty("peak_input")), 3, 3, 5, 5, 0.1, 4);
        Assert.Equal(Ints(small.GetProperty("peak_frames")), peaks);
    }

    [Fact]
    public void Percussive_onset_envelope_and_onsets_match()
    {
        var onset = Onset.Strength(Separated.Value.Percussive);
        AssertClose(Doubles(Expected.Value.GetProperty("percussive_onset_envelope")), onset, 1e-4);
        Assert.Equal(Ints(Expected.Value.GetProperty("percussive_onset_frames")), Onset.Detect(onset, 22050));
    }

    [Fact]
    public void Full_mix_onset_envelope_and_onsets_match()
    {
        var onset = Onset.Strength(Magnitude.Value);
        AssertClose(Doubles(Expected.Value.GetProperty("full_onset_envelope")), onset, 1e-4);
        Assert.Equal(Ints(Expected.Value.GetProperty("full_onset_frames")), Onset.Detect(onset, 22050));
    }

    [Fact]
    public void Rhythm_features_use_the_percussive_path_and_find_every_hit()
    {
        var features = RhythmFeatures.Prepare(Magnitude.Value);
        Assert.True(features.FromPercussive);

        var expected = Ints(Expected.Value.GetProperty("percussive_onset_frames")).Select(f => f * 512.0 / 22050).ToArray();
        Assert.Equal(expected, features.OnsetTimes(6.0));
    }

    [Fact]
    public void Spectral_rolloff_matches_bin_for_bin()
    {
        var expected = Doubles(Expected.Value.GetProperty("spectral_rolloff"));
        var actual = SpectralFeatures.Rolloff(Magnitude.Value);
        Assert.Equal(expected.Length, actual.Length);
        for (int t = 0; t < expected.Length; t++)
        {
            Assert.True(Math.Abs(expected[t] - actual[t]) < 1e-6, $"Frame {t}: expected {expected[t]}, got {actual[t]}");
        }
    }

    [Fact]
    public void Spectral_rolloff_matches_on_frames_at_the_threshold()
    {
        // Columns where float64 accumulation picks a different bin than librosa's float32 cumsum.
        var cases = Expected.Value.GetProperty("rolloff");
        Assert.True(cases.GetProperty("edge_count").GetInt32() > 0);
        var columns = cases.GetProperty("columns").EnumerateArray()
            .Select(c => c.EnumerateArray().Select(v => (double)(float)v.GetDouble()).ToArray()).ToArray();
        var expected = Doubles(cases.GetProperty("rolloff"));

        var actual = SpectralFeatures.Rolloff(new Spectrogram(columns, 2048, 512, 22050));

        Assert.Equal(expected.Length, actual.Length);
        for (int t = 0; t < expected.Length; t++)
        {
            Assert.True(Math.Abs(expected[t] - actual[t]) < 1e-6, $"Column {t}: expected {expected[t]}, got {actual[t]}");
        }
    }
}
