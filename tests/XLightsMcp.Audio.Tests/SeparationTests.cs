using System.Text.Json.Nodes;
using XLightsMcp.Audio.Separation;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// The htdemucs port against PyTorch: Fixtures/separation comes from tools/demucs_oracle.py, which runs Demucs 4.1.0
/// on a small randomly initialised model saved the way Demucs's own models are published.
/// </summary>
public sealed class SeparationTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "separation");
    private static readonly Lazy<HtDemucs> Model = new(() => HtDemucs.Load(Path.Combine(Fixtures, "tiny.safetensors")));
    private static readonly JsonNode Cases = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "cases.json")))!;

    private static float[][] Read(string name)
    {
        var shape = Cases[name]!.AsArray().Select(d => (int)d!).ToArray();
        var bytes = File.ReadAllBytes(Path.Combine(Fixtures, name + ".bin"));
        var all = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, all, 0, bytes.Length);
        int length = shape[^1];
        return Enumerable.Range(0, all.Length / length).Select(i => all.AsSpan(i * length, length).ToArray()).ToArray();
    }

    /// <summary>Signal-to-error ratio in dB of <paramref name="actual"/> against <paramref name="expected"/>.</summary>
    private static double Snr(float[][] expected, float[][] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        double signal = 0, error = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Length, actual[i].Length);
            for (int j = 0; j < expected[i].Length; j++)
            {
                double d = expected[i][j] - actual[i][j];
                signal += (double)expected[i][j] * expected[i][j];
                error += d * d;
            }
        }

        return 10 * Math.Log10(signal / Math.Max(error, 1e-300));
    }

    [Fact]
    public void ReadsTheModelSettings()
    {
        var config = Model.Value.Config;
        Assert.Equal(["drums", "bass", "other", "vocals"], config.Sources);
        Assert.Equal(22050, config.SegmentLength);
        Assert.Equal([8, 16, 32, 64], config.LayerChannels);
        Assert.Equal(32, config.TransformerChannels);
    }

    [Theory]
    [InlineData("full")]
    [InlineData("short")]
    public void OneSegmentMatchesPyTorch(string name)
    {
        var output = Model.Value.Forward(Read($"{name}.input"));
        Assert.True(Snr(Read($"{name}.output"), output) > 90, $"SNR {Snr(Read($"{name}.output"), output):F1} dB");
    }

    [Fact]
    public void OverlappingSegmentsBlendAsApplyModelDoes()
    {
        var expected = Read("split.output");
        var output = SegmentBlender.Apply(Model.Value, Read("split.input"));
        Assert.True(Snr(expected, output) > 90, $"SNR {Snr(expected, output):F1} dB");
    }

    [Theory]
    [InlineData("demucs.hdemucs.HDemucs", """{}""", "Unsupported Demucs model class")]
    [InlineData("demucs.htdemucs.HTDemucs", """{"sources": ["a"], "dconv_mode": 3, "cac": false}""", "cac")]
    [InlineData("demucs.htdemucs.HTDemucs", """{"sources": ["a"], "dconv_mode": 3, "t_emb": "cape"}""", "t_emb")]
    [InlineData("demucs.htdemucs.HTDemucs", """{"sources": ["a"], "dconv_mode": 3, "depth": 6, "norm_starts": 6}""", "depth")]
    [InlineData("demucs.htdemucs.HTDemucs", """{"sources": ["a"]}""", "dconv_mode")]
    public void RejectsSettingsThatAreNotPorted(string klass, string kwargs, string message)
    {
        var ex = Assert.Throws<NotSupportedException>(() => HtDemucsConfig.Parse(klass, kwargs));
        Assert.Contains(message, ex.Message);
    }
}
