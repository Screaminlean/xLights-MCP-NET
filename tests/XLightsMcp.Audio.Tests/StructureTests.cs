using System.Text.Json;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Dsp;
using XLightsMcp.Audio.Structure;

namespace XLightsMcp.Audio.Tests;

/// <summary>Song structure against upstream's <c>structure.py</c> (librosa 1.0.0), saved by tools/librosa_oracle.py.</summary>
public class StructureTests
{
    private const int Sr = 22050;
    private const int Hop = 512;
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private static readonly Lazy<JsonElement> Expected = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureDir, "rhythm.librosa.json"))).RootElement);

    private static JsonElement Cases => Expected.Value.GetProperty("structure");

    private static double[] Doubles(JsonElement e) => e.EnumerateArray().Select(v => v.GetDouble()).ToArray();

    private static void AssertSequence(double[] expected, double[] actual, int precision = 9)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], precision);
        }
    }

    private static double[][] Features() => Cases.GetProperty("features").EnumerateArray().Select(Doubles).ToArray();

    [Fact]
    public void Novelty_matches_upstream()
    {
        AssertSequence(Doubles(Cases.GetProperty("novelty")), StructureAnalyzer.Novelty(Features()));
        AssertSequence(Doubles(Cases.GetProperty("short_novelty")), StructureAnalyzer.Novelty(Features().Select(r => r[..5]).ToArray()));
    }

    [Theory]
    [InlineData("boundaries_confident", 0.9, 120.0, false)]
    [InlineData("boundaries_unsure", 0.0, 120.0, false)]
    [InlineData("boundaries_short", 0.0, 40.0, true)]
    public void Section_boundaries_match_upstream(string name, double downbeatConfidence, double tempo, bool shortSong)
    {
        var beats = new BeatMap
        {
            Tempo = tempo,
            DownbeatTimes = shortSong ? [] : Doubles(Cases.GetProperty("downbeats")),
            DownbeatConfidence = downbeatConfidence,
        };
        double duration = shortSong ? 17.0 : Cases.GetProperty("duration").GetDouble();

        var boundaries = StructureAnalyzer.SectionBoundaries(
            Doubles(Cases.GetProperty("novelty")), Doubles(Cases.GetProperty("times")), beats, duration);
        AssertSequence(Doubles(Cases.GetProperty(name)), boundaries);
    }

    [Fact]
    public void Energy_boundaries_match_upstream()
    {
        var rms = BeatTrackerTests.Float32s(Cases.GetProperty("rms"));
        var boundaries = StructureAnalyzer.EnergyBoundaries(rms, Sr, Cases.GetProperty("energy_duration").GetDouble());
        AssertSequence(Doubles(Cases.GetProperty("energy_boundaries")), boundaries);
    }

    [Fact]
    public void Mfcc_matches_librosa()
    {
        var audio = AudioLoader.Load(Path.Combine(FixtureDir, "rhythm.wav"));
        var magnitude = Spectrogram.Compute(audio.Samples, Sr, 2048, Hop);
        var power = magnitude.Frames.Select(f => f.Select(v => v * v).ToArray()).ToArray();
        var mfcc = Mfcc.FromLogMel(MelFilterBank.PowerToDb(MelFilterBank.Create(Sr, 2048).Apply(power)), 13);

        var frames = Expected.Value.GetProperty("column_frames").EnumerateArray().Select(v => v.GetInt32()).ToArray();
        var columns = Expected.Value.GetProperty("mfcc_columns").EnumerateArray().Select(Doubles).ToArray();
        for (int i = 0; i < frames.Length; i++)
        {
            AssertSequence(columns[i], mfcc[frames[i]], 3); // dB-scale values in the hundreds; float32 in librosa
        }
    }

    [Fact]
    public void Test_clip_sections_match_upstream_end_to_end()
    {
        var core = SongAnalyzer.AnalyzeCore(AudioLoader.Load(Path.Combine(FixtureDir, "rhythm.wav")));
        var expected = Expected.Value.GetProperty("sections").EnumerateArray().ToArray();

        Assert.Equal(expected.Length, core.Sections.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            var (e, a) = (expected[i], core.Sections[i]);
            Assert.Equal(e.GetProperty("label").GetString(), a.Label);
            Assert.Equal(e.GetProperty("start_time").GetDouble(), a.StartTime, 9);
            Assert.Equal(e.GetProperty("end_time").GetDouble(), a.EndTime, 9);
            Assert.Equal(e.GetProperty("energy_level").GetDouble(), a.EnergyLevel, 5);
            Assert.Equal(e.GetProperty("confidence").GetDouble(), a.Confidence, 9);
        }
    }

    [Fact]
    public void Silence_gives_one_unlabelled_section()
    {
        var core = SongAnalyzer.AnalyzeCore(new AudioBuffer(new float[Sr * 3], Sr));

        var section = Assert.Single(core.Sections);
        Assert.Equal(("unknown", 0.0, 3.0, 0.0), (section.Label, section.StartTime, section.EndTime, section.EnergyLevel));
    }

    [Fact]
    public void Song_analysis_json_matches_the_upstream_model()
    {
        var core = SongAnalyzer.AnalyzeCore(new AudioBuffer(TestSignals.Sine(440, Sr, 1.0), Sr));
        var json = JsonSerializer.SerializeToElement(SongAnalyzer.ToSongAnalysis(Path.Combine("music", "song.mp3"), core));

        Assert.Equal(
            ["file_path", "file_name", "duration_seconds", "beats", "spectrum", "sections", "stems", "stem_analysis"],
            json.EnumerateObject().Select(p => p.Name));
        Assert.Equal("song.mp3", json.GetProperty("file_name").GetString());
        Assert.Equal(["label", "start_time", "end_time", "energy_level", "confidence"],
            json.GetProperty("sections")[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(["vocals", "drums", "bass", "other", "available"], json.GetProperty("stems").EnumerateObject().Select(p => p.Name));
        Assert.False(json.GetProperty("stem_analysis").GetProperty("available").GetBoolean());
        Assert.Empty(json.GetProperty("stem_analysis").GetProperty("stems").EnumerateObject());
    }
}
