using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using XLightsMcp.Audio.Separation;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// Stem analysis against upstream's analyze_stems (Fixtures/stem_analysis.librosa.json from
/// tools/stem_analysis_oracle.py), and the model download.
/// </summary>
public sealed class StemAnalysisTests : IDisposable
{
    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"xlights-mcp-model-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void AnalyzesStemsAsUpstreamDoes()
    {
        using var oracle = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureRoot, "stem_analysis.librosa.json")));
        var paths = oracle.RootElement.GetProperty("stems");
        string Stem(string name) => Path.Combine(FixtureRoot, paths.GetProperty(name).GetString()!);
        var stems = new StemPaths { Drums = Stem("drums"), Bass = Stem("bass"), Other = Stem("other"), Vocals = Stem("vocals"), Available = true };

        var actual = SongAnalyzer.AnalyzeStems(stems);

        var expected = oracle.RootElement.GetProperty("analysis");
        Assert.True(actual.Available);
        var expectedStems = expected.GetProperty("stems").EnumerateObject().ToArray();
        Assert.Equal(expectedStems.Select(p => p.Name), actual.Stems.Keys);
        foreach (var stem in expectedStems)
        {
            var a = actual.Stems[stem.Name];
            var e = stem.Value;
            Assert.Equal(stem.Name, a.Name);
            Assert.Equal(Doubles(e, "onset_times"), a.OnsetTimes);
            Assert.Equal(Doubles(e, "energy_times"), a.EnergyTimes);
            var energy = Doubles(e, "energy");
            Assert.Equal(energy.Length, a.Energy.Length);
            for (int i = 0; i < energy.Length; i++)
            {
                Assert.True(Math.Abs(energy[i] - a.Energy[i]) < 1e-6, $"{stem.Name} energy[{i}]: {energy[i]} vs {a.Energy[i]}");
            }

            Assert.Equal(e.GetProperty("mean_energy").GetDouble(), a.MeanEnergy, 1e-6);
        }
    }

    private static double[] Doubles(JsonElement e, string name) => [.. e.GetProperty(name).EnumerateArray().Select(v => v.GetDouble())];

    [Fact]
    public void NoStemFilesMeansNoAnalysis()
    {
        var analysis = SongAnalyzer.AnalyzeStems(new StemPaths { Vocals = Path.Combine(_dir, "missing.wav"), Available = true });
        Assert.False(analysis.Available);
        Assert.Empty(analysis.Stems);
    }

    private sealed class FakeServer(byte[] body) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    private static ModelFile FileFor(byte[] body) =>
        new("model.safetensors", new Uri("https://example.invalid/model.safetensors"), body.Length, Convert.ToHexStringLower(SHA256.HashData(body)));

    [Fact]
    public void DownloadsOnceAndChecksTheFile()
    {
        var body = RandomNumberGenerator.GetBytes(200_000);
        var server = new FakeServer(body);
        var store = new DemucsModelStore(_dir, server);

        var path = store.GetPath(FileFor(body));
        Assert.Equal(body, File.ReadAllBytes(path));
        Assert.Equal([Path.GetFileName(path)], Directory.GetFiles(_dir).Select(Path.GetFileName));

        // A second store (a restarted server) checks the saved file instead of downloading it again.
        Assert.Equal(path, new DemucsModelStore(_dir, server).GetPath(FileFor(body)));
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public void ReplacesADamagedFile()
    {
        var body = RandomNumberGenerator.GetBytes(1000);
        var file = FileFor(body);
        Directory.CreateDirectory(_dir);
        var damaged = (byte[])body.Clone();
        damaged[10] ^= 1;
        File.WriteAllBytes(Path.Combine(_dir, file.FileName), damaged);

        var server = new FakeServer(body);
        var path = new DemucsModelStore(_dir, server).GetPath(file);

        Assert.Equal(body, File.ReadAllBytes(path));
        Assert.Equal(1, server.Requests);
    }

    [Theory]
    [InlineData(0)]  // same size, different bytes
    [InlineData(1)]  // too short
    [InlineData(2)]  // too long
    public void RejectsADownloadThatDoesNotMatch(int how)
    {
        var body = RandomNumberGenerator.GetBytes(1000);
        byte[] served = how switch
        {
            0 => [.. body.Select((b, i) => i == 500 ? (byte)(b ^ 1) : b)],
            1 => body[..999],
            _ => [.. body, 0],
        };

        var store = new DemucsModelStore(_dir, new FakeServer(served));

        Assert.Throws<InvalidDataException>(() => store.GetPath(FileFor(body)));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void PinsTheHtDemucsWeights()
    {
        var file = DemucsModelStore.HtDemucs;
        Assert.Equal("https", file.Source.Scheme);
        Assert.Equal("huggingface.co", file.Source.Host);
        Assert.Contains("/adefossez/HTDemucs/resolve/cbc8a9b1a87023b7fd74e7b3412e6321c0eab003/", file.Source.AbsolutePath);
        Assert.Equal(84_025_440, file.Size);
        Assert.Matches("^[0-9a-f]{64}$", file.Sha256);
    }
}
