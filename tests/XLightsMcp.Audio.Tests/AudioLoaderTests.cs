using System.Text.Json;
using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Tests;

public class AudioLoaderTests
{
    [Theory]
    [InlineData(16, 1, false, 1e-4)]
    [InlineData(24, 1, false, 1e-6)]
    [InlineData(32, 3, false, 0)]
    [InlineData(16, 1, true, 1e-4)]
    public void Wav_formats_decode_to_the_original_samples(int bits, ushort format, bool extensible, double tolerance)
    {
        var original = TestSignals.Sine(440, 22050, 0.1);
        var path = TestSignals.WriteWav(original, 1, 22050, bits, format, extensible);
        try
        {
            var audio = AudioLoader.Load(path);

            Assert.Equal(22050, audio.SampleRate);
            Assert.Equal(original.Length, audio.Samples.Length);
            for (int i = 0; i < original.Length; i++)
            {
                Assert.True(Math.Abs(original[i] - audio.Samples[i]) <= tolerance, $"sample {i}");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Stereo_is_averaged_to_mono()
    {
        float[] interleaved = [0.5f, -0.5f, 0.2f, 0.4f, 1f, 0f];
        var path = TestSignals.WriteWav(interleaved, 2, 22050, 32, format: 3);
        try
        {
            var audio = AudioLoader.Load(path);
            Assert.Equal([0f, 0.3f, 0.5f], audio.Samples, (a, b) => Math.Abs(a - b) < 1e-6);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Resampling_keeps_length_pitch_and_level()
    {
        var original = TestSignals.Sine(1000, 44100, 1.0, amplitude: 0.5);
        var path = TestSignals.WriteWav(original, 1, 44100, 32, format: 3);
        try
        {
            var audio = AudioLoader.Load(path, 22050);

            Assert.Equal(22050, audio.SampleRate);
            Assert.Equal(22050, audio.Samples.Length); // ceil(44100 * 22050 / 44100)

            // Ignore the edges, where the resampling filter ramps in and out.
            var middle = audio.Samples[2048..^2048];
            double rms = Math.Sqrt(middle.Average(s => (double)s * s));
            Assert.InRange(rms, 0.5 / Math.Sqrt(2) * 0.98, 0.5 / Math.Sqrt(2) * 1.02);

            var spectrogram = Spectrogram.Compute(middle, 22050, 2048, 512);
            var centroid = SpectralFeatures.Centroid(spectrogram);
            Assert.InRange(centroid[centroid.Length / 2], 950, 1050);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(44100)] // one decimating FIR stage
    [InlineData(88200)] // half-band stage, then FIR
    [InlineData(48000)] // FIR, then rational polyphase
    [InlineData(32000)] // upsampling FIR, then polyphase
    public void Resampling_does_not_shift_timing(int fromRate)
    {
        // A click at exactly 0.5 s must still be at 0.5 s (sample 11025) after resampling.
        var click = new float[fromRate];
        click[fromRate / 2] = 1;

        var output = AudioLoader.Resample(click, fromRate, 22050);

        Assert.Equal(22050, output.Length);
        int peak = Array.IndexOf(output, output.Max());
        Assert.InRange(peak, 11024, 11026);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void Resampling_keeps_the_passband_and_removes_what_would_alias(int fromRate)
    {
        static double Rms(float[] x) => Math.Sqrt(x[2048..^2048].Average(v => (double)v * v));
        double sineRms = 0.5 / Math.Sqrt(2);

        var kept = AudioLoader.Resample(TestSignals.Sine(8000, fromRate, 1.0), fromRate, 22050);
        var removed = AudioLoader.Resample(TestSignals.Sine(15000, fromRate, 1.0), fromRate, 22050);

        Assert.InRange(Rms(kept) / sineRms, 0.98, 1.02);
        Assert.InRange(Rms(removed) / sineRms, 0, 0.01); // 15 kHz would fold to ~7 kHz without filtering
    }

    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static readonly Lazy<JsonElement> Oracle = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureDir, "loader.librosa.json"))).RootElement);

    private static float[] Floats(JsonElement e) => e.EnumerateArray().Select(v => (float)v.GetDouble()).ToArray();

    private static void AssertSamplesClose(float[] expected, float[] actual, double tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        int worst = 0;
        for (int i = 1; i < expected.Length; i++)
        {
            if (Math.Abs(expected[i] - actual[i]) > Math.Abs(expected[worst] - actual[worst]))
            {
                worst = i;
            }
        }

        Assert.True(Math.Abs(expected[worst] - actual[worst]) <= tolerance,
            $"sample {worst}: expected {expected[worst]}, got {actual[worst]}");
    }

    [Theory]
    [InlineData(0)] // 44.1 kHz
    [InlineData(1)] // 48 kHz
    [InlineData(2)] // 32 kHz
    [InlineData(3)] // 8 kHz
    [InlineData(4)] // 96 kHz
    [InlineData(5)] // 44,056 Hz: irrational ratio
    public void Resampling_matches_soxr_hq(int index)
    {
        var testCase = Oracle.Value.GetProperty("resample")[index];
        int rate = testCase.GetProperty("rate").GetInt32();

        var output = AudioLoader.Resample(Floats(testCase.GetProperty("input")), rate, 22050);

        // soxr convolves by FFT in single precision; the port sums directly, so only rounding differs.
        AssertSamplesClose(Floats(testCase.GetProperty("output")), output, 1e-6);
    }

    [Fact]
    public void Mp3_loads_like_librosa_with_gapless_trimming()
    {
        var expected = Oracle.Value.GetProperty("mp3");

        var audio = AudioLoader.Load(Path.Combine(FixtureDir, "gapless.mp3"));

        // NLayer and mpg123 decode to within float rounding of each other.
        Assert.Equal(22050, audio.SampleRate);
        AssertSamplesClose(Floats(expected.GetProperty("samples")), audio.Samples, 1e-5);
    }

    [Fact]
    public void Lame_tag_gives_the_samples_mpg123_keeps()
    {
        var expected = Oracle.Value.GetProperty("mp3");

        var info = Mp3Decoder.ReadGaplessInfo(Path.Combine(FixtureDir, "gapless.mp3"));

        Assert.NotNull(info);
        Assert.Equal(576, info.EncoderDelay);
        Assert.Equal(1152, info.SamplesPerFrame);
        var (start, end) = info.TrimRange(info.TrackFrames * info.SamplesPerFrame);
        Assert.Equal(576 + Mp3GaplessInfo.DecoderDelay, start);
        Assert.Equal(expected.GetProperty("native_length").GetInt64(), end - start);
    }

    [Fact]
    public void Mp3_without_an_info_frame_is_not_trimmed()
    {
        // Drop the Info frame: the first frame is then plain audio, and mpg123 keeps every decoded sample.
        var bytes = File.ReadAllBytes(Path.Combine(FixtureDir, "gapless.mp3"));
        const int infoFrameSize = 144 * 128000 / 44100;
        var path = Path.Combine(Path.GetTempPath(), $"xlights-mcp-test-{Guid.NewGuid():N}.mp3");
        File.WriteAllBytes(path, bytes[infoFrameSize..]);
        try
        {
            Assert.Null(Mp3Decoder.ReadGaplessInfo(path));
            var audio = AudioLoader.Load(path, 44100);
            Assert.Equal(0, audio.Samples.Length % 1152);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(".ogg")]
    [InlineData(".m4a")]
    [InlineData(".flac")]
    public void Unsupported_formats_say_what_is_supported(string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), $"xlights-mcp-test-{Guid.NewGuid():N}{extension}");
        File.WriteAllBytes(path, [0, 1, 2, 3]);
        try
        {
            var error = Assert.Throws<NotSupportedException>(() => AudioLoader.Load(path));
            Assert.Contains("MP3 and WAV", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_file_is_reported()
    {
        Assert.Throws<FileNotFoundException>(() => AudioLoader.Load(@"C:\does\not\exist.mp3"));
    }

    [Fact]
    public void Non_finite_samples_are_rejected()
    {
        Assert.Throws<InvalidDataException>(() => AudioLoader.Validate(new AudioBuffer([0f, float.NaN], 22050)));
        Assert.Throws<InvalidDataException>(() => AudioLoader.Validate(new AudioBuffer([], 22050)));
    }
}
