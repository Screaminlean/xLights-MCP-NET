using System.Buffers.Binary;
using System.Text.Json.Nodes;
using XLightsMcp.Audio.Separation;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// The steps around the separation model, against Fixtures/separation/pipeline from tools/demucs_oracle.py: sphn's
/// MP3 decoding, julius's resampling, and upstream's separate_stems with the small model.
/// </summary>
public sealed class StemSeparatorTests : IDisposable
{
    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static readonly string Pipeline = Path.Combine(FixtureRoot, "separation", "pipeline");
    private static readonly Lazy<HtDemucs> Model = new(() => HtDemucs.Load(Path.Combine(FixtureRoot, "separation", "tiny.safetensors")));
    private static readonly JsonNode Cases = JsonNode.Parse(File.ReadAllText(Path.Combine(Pipeline, "cases.json")))!;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"xlights-mcp-stems-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static float[] ReadFlat(string name)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Pipeline, name + ".bin"));
        var all = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, all, 0, bytes.Length);
        return all;
    }

    private static double Snr(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        double signal = 0, error = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            double d = expected[i] - actual[i];
            signal += (double)expected[i] * expected[i];
            error += d * d;
        }

        return 10 * Math.Log10(signal / Math.Max(error, 1e-300));
    }

    [Fact]
    public void DecodesMp3AsSphnDoes()
    {
        // sphn keeps the encoder delay and padding that librosa's decoder trims. The file switches to short blocks
        // with different subblock gains per window, which NLayer gets wrong above 15 kHz unless its table is fixed.
        var (interleaved, channels, rate) = Mp3Decoder.Decode(Path.Combine(FixtureRoot, "gapless.mp3"), trimGapless: false);
        var shape = Cases["gapless.sphn"]!.AsArray().Select(d => (int)d!).ToArray();
        Assert.Equal(shape[0], channels);
        Assert.Equal((int)Cases["gapless.sphn.rate"]!, rate);

        var expected = ReadFlat("gapless.sphn");
        var planar = StemSeparator.ConvertChannels(interleaved, channels, interleaved.Length / channels, channels);
        Assert.Equal(shape[1], planar[0].Length);
        for (int c = 0; c < channels; c++)
        {
            double snr = Snr(expected.AsSpan(c * shape[1], shape[1]), planar[c]);
            Assert.True(snr > 100, $"Channel {c}: SNR {snr:F1} dB");
        }
    }

    [Theory]
    [InlineData(48000, 44100)]
    [InlineData(22050, 44100)]
    [InlineData(32000, 44100)]
    [InlineData(44100, 22050)]
    public void ResamplesAsJuliusDoes(int from, int to)
    {
        var output = new JuliusResampler(from, to).Apply(ReadFlat("resample.input"));
        double snr = Snr(ReadFlat($"resample.{from}.{to}"), output);
        Assert.True(snr > 110, $"SNR {snr:F1} dB");
    }

    [Fact]
    public void SameRateIsLeftAlone()
    {
        var x = new float[] { 1, 2, 3 };
        Assert.Same(x, new JuliusResampler(44100, 44100).Apply(x));
    }

    [Theory]
    [InlineData("gapless.mp3")]
    [InlineData("separation/pipeline/tone48k.wav")]
    public void SavesTheStemsUpstreamSaves(string song)
    {
        var songPath = Path.Combine(FixtureRoot, song);
        var output = Path.Combine(_dir, "out");
        var stems = StemSeparator.SeparateStems(songPath, () => Model.Value, output);

        Assert.True(stems.Available);
        string name = Path.GetFileNameWithoutExtension(song);
        foreach (var (stem, path) in new[] { ("drums", stems.Drums), ("bass", stems.Bass), ("other", stems.Other), ("vocals", stems.Vocals) })
        {
            Assert.Equal(Path.Combine(output, stem + ".wav"), path);
            var expected = File.ReadAllBytes(Path.Combine(Pipeline, $"{name}.{stem}.wav"));
            var actual = File.ReadAllBytes(path);
            Assert.Equal(expected.AsSpan(0, 44).ToArray(), actual.AsSpan(0, 44).ToArray());
            Assert.Equal(expected.Length, actual.Length);

            // The model matches PyTorch to about 1e-5, so a sample can land one step either side of a rounding edge.
            int differ = 0;
            for (int i = 44; i < expected.Length; i += 2)
            {
                int d = BinaryPrimitives.ReadInt16LittleEndian(expected.AsSpan(i)) - BinaryPrimitives.ReadInt16LittleEndian(actual.AsSpan(i));
                Assert.InRange(d, -1, 1);
                differ += d != 0 ? 1 : 0;
            }

            Assert.True(differ < (expected.Length - 44) / 2 / 100, $"{stem}: {differ} samples differ");
        }
    }

    [Fact]
    public void ReusesSavedStemsWhenVocalsExist()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(Path.Combine(_dir, "vocals.wav"), []);
        File.WriteAllBytes(Path.Combine(_dir, "drums.wav"), []);

        var stems = StemSeparator.SeparateStems("song.mp3", () => throw new InvalidOperationException("not loaded"), _dir);

        Assert.True(stems.Available);
        Assert.Equal(Path.Combine(_dir, "vocals.wav"), stems.Vocals);
        Assert.Equal(Path.Combine(_dir, "drums.wav"), stems.Drums);
        Assert.Equal("", stems.Bass);
        Assert.Equal("", stems.Other);
    }

    [Fact]
    public void FailureIsReportedAsUnavailable()
    {
        var song = Path.Combine(_dir, "song.ogg");
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(song, [1, 2, 3]);

        var stems = StemSeparator.SeparateStems(song, () => Model.Value);

        Assert.False(stems.Available);
        Assert.Equal("", stems.Vocals);
        // As upstream, the folder is made before separating.
        Assert.True(Directory.Exists(Path.Combine(_dir, "stems", "song")));
    }

    [Fact]
    public void DefaultFolderIsBesideTheSong()
    {
        var song = Path.Combine(_dir, "Monster Mash.mp3");
        Assert.Equal(Path.Combine(_dir, "stems", "Monster Mash"), StemSeparator.DefaultOutputDirectory(song));
    }

    [Theory]
    [InlineData(0f, 0)]
    [InlineData(1.5f / 32768, 1)]
    [InlineData(-0.5f / 32768, -1)]
    [InlineData(0.999f, 32735)]
    [InlineData(1f, 32767)]
    [InlineData(2.5f, 32767)]
    [InlineData(-1f, -32768)]
    [InlineData(-1.2f, -32768)]
    public void ConvertsTo16BitAsSoundfileDoes(float x, short expected) =>
        Assert.Equal(expected, StemSeparator.ToPcm16(x));

    [Fact]
    public void ConvertsChannelsAsDemucsDoes()
    {
        float[] three = [1, 2, 3, 4, 5, 6];
        var firstTwo = StemSeparator.ConvertChannels(three, 3, 2, 2);
        Assert.Equal([1f, 4f], firstTwo[0]);
        Assert.Equal([2f, 5f], firstTwo[1]);

        var repeated = StemSeparator.ConvertChannels([7, 8], 1, 2, 2);
        Assert.Equal([7f, 8f], repeated[0]);
        Assert.Equal([7f, 8f], repeated[1]);

        Assert.Throws<InvalidDataException>(() => StemSeparator.ConvertChannels(three, 3, 2, 4));
    }
}
