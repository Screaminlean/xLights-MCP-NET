using System.Text.Json;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// Chroma, meter and downbeats against upstream's own <c>_analyze_beats</c> (run on librosa 1.0.0)
/// as saved by tools/librosa_oracle.py.
/// </summary>
public class BeatAnalyzerTests
{
    private const int Sr = 22050;
    private const int Hop = 512;
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private static readonly Lazy<JsonElement> Expected = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureDir, "rhythm.librosa.json"))).RootElement);

    public static TheoryData<string> MeterCases => ["waltz_offset", "march", "four_four", "flat", "tied_accents"];

    public static TheoryData<int> StrengthCases => [0, 1, 2, 3, 4, 5, 6];

    private static double[] Doubles(JsonElement e) => e.EnumerateArray().Select(v => v.GetDouble()).ToArray();

    private static void AssertSequence(double[] expected, double[] actual, int precision = 9)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], precision);
        }
    }

    private static void AssertBeatMap(JsonElement expected, BeatMap actual)
    {
        Assert.Equal(expected.GetProperty("tempo").GetDouble(), actual.Tempo, 9);
        AssertSequence(Doubles(expected.GetProperty("beat_times")), actual.BeatTimes);
        AssertSequence(Doubles(expected.GetProperty("downbeat_times")), actual.DownbeatTimes);
        AssertSequence(Doubles(expected.GetProperty("onset_times")), actual.OnsetTimes);
        Assert.Equal(expected.GetProperty("beats_per_bar").GetInt32(), actual.BeatsPerBar);
        Assert.Equal(expected.GetProperty("meter_confidence").GetDouble(), actual.MeterConfidence, 9);
        Assert.Equal(expected.GetProperty("downbeat_confidence").GetDouble(), actual.DownbeatConfidence, 9);
        Assert.Equal(expected.GetProperty("rhythm_method").GetString(), actual.RhythmMethod);

        var curve = expected.GetProperty("tempo_curve").EnumerateArray().ToArray();
        Assert.Equal(curve.Length, actual.TempoCurve.Length);
        for (int i = 0; i < curve.Length; i++)
        {
            Assert.Equal(curve[i].GetProperty("time").GetDouble(), actual.TempoCurve[i].Time, 9);
            Assert.Equal(curve[i].GetProperty("tempo").GetDouble(), actual.TempoCurve[i].Tempo, 9);
            Assert.Equal(curve[i].GetProperty("beat_count").GetInt32(), actual.TempoCurve[i].BeatCount);
        }

        Assert.Equal(expected.GetProperty("tempo_changes").GetArrayLength(), actual.TempoChanges.Length);
        Assert.Empty(actual.Warnings);
    }

    /// <summary>The oracle's <c>formula_chroma</c>: pitch class (t / 52) mod 12 at 1.0, the rest at 0.2.</summary>
    private static double[] FormulaChroma(int t) =>
        Enumerable.Range(0, 12).Select(c => c == t / 52 % 12 ? 1.0 : 0.2).ToArray();

    [Theory]
    [MemberData(nameof(MeterCases))]
    public void Synthetic_meters_match_upstream(string name)
    {
        var expected = Expected.Value.GetProperty("meters").GetProperty(name);
        var envelope = BeatTrackerTests.Float32s(expected.GetProperty("envelope"));
        double duration = expected.GetProperty("sample_count").GetInt32() / (double)Sr;

        var map = BeatAnalyzer.Analyze(envelope, FormulaChroma, envelope.Length, duration, Sr, Hop);
        AssertBeatMap(expected.GetProperty("beat_map"), map);
    }

    [Fact]
    public void Waltz_is_three_four_with_downbeats_on_the_accented_pulses()
    {
        var expected = Expected.Value.GetProperty("meters").GetProperty("waltz_offset");
        var envelope = BeatTrackerTests.Float32s(expected.GetProperty("envelope"));
        var map = BeatAnalyzer.Analyze(envelope, FormulaChroma, envelope.Length, envelope.Length * (double)Hop / Sr, Sr, Hop);

        Assert.Equal(3, map.BeatsPerBar);
        Assert.True(map.MeterConfidence > 0.9);

        // Accented pulses peak near 2.0, the others near 0.6.
        double Peak(double time)
        {
            int f = (int)Math.Round(time * Sr / Hop);
            return envelope[Math.Max(0, f - 1)..Math.Min(envelope.Length, f + 2)].Max();
        }

        Assert.All(map.DownbeatTimes, t => Assert.True(Peak(t) > 1.5));
        Assert.All(map.BeatTimes.Except(map.DownbeatTimes), t => Assert.True(Peak(t) < 1.5));
    }

    [Theory]
    [MemberData(nameof(StrengthCases))]
    public void Meter_and_phase_match_upstream(int index)
    {
        var expected = Expected.Value.GetProperty("strengths")[index];
        var (meter, phase, confidence) = BeatAnalyzer.MeterAndPhase(Doubles(expected.GetProperty("strengths")));

        Assert.Equal(expected.GetProperty("meter").GetInt32(), meter);
        Assert.Equal(expected.GetProperty("phase").GetInt32(), phase);
        Assert.Equal(expected.GetProperty("confidence").GetDouble(), confidence, 9);
    }

    [Fact]
    public void Test_clip_beat_map_matches_upstream_end_to_end()
    {
        var map = BeatAnalyzer.Analyze(AudioLoader.Load(Path.Combine(FixtureDir, "rhythm.wav")));
        AssertBeatMap(Expected.Value.GetProperty("beat_map"), map);
    }

    [Fact]
    public void Chroma_filter_bank_matches()
    {
        var small = Expected.Value.GetProperty("small");
        var bank = ChromaFilterBank.Create(Sr, 2048);
        Assert.Equal(1025, bank.BinCount);

        var sums = Enumerable.Range(0, 12).Select(c => Enumerable.Range(0, bank.BinCount).Sum(k => bank.Weight(c, k))).ToArray();
        AssertSequence(Doubles(small.GetProperty("chroma_row_sums")), sums, 6);
        foreach (var row in small.GetProperty("chroma_rows").EnumerateObject())
        {
            int c = int.Parse(row.Name);
            var expected = BeatTrackerTests.Float32s(row.Value);
            for (int k = 0; k < bank.BinCount; k++)
            {
                Assert.Equal(expected[k], bank.Weight(c, k), 7);
            }
        }
    }

    [Fact]
    public void Chroma_of_the_test_clip_matches()
    {
        var audio = AudioLoader.Load(Path.Combine(FixtureDir, "rhythm.wav"));
        var (harmonic, _) = Hpss.Separate(Spectrogram.Compute(audio.Samples, Sr, 2048, Hop));
        var bank = ChromaFilterBank.Create(Sr, 2048);

        var sums = harmonic.Frames.Select(f => bank.Frame(f).Sum()).ToArray();
        AssertSequence(Doubles(Expected.Value.GetProperty("chroma_frame_sums")), sums, 4);

        var frames = Expected.Value.GetProperty("column_frames").EnumerateArray().Select(v => v.GetInt32()).ToArray();
        var columns = Expected.Value.GetProperty("chroma_columns").EnumerateArray().Select(Doubles).ToArray();
        for (int i = 0; i < frames.Length; i++)
        {
            AssertSequence(columns[i], bank.Frame(harmonic.Frames[frames[i]]), 5);
        }
    }

    [Fact]
    public void Json_names_match_the_upstream_model()
    {
        var json = JsonSerializer.SerializeToElement(new BeatMap
        {
            TempoCurve = [new TempoPoint(0, 120, 8)],
            TempoChanges = [new TempoChange(10, 120, 140)],
        });

        Assert.Equal(
            ["tempo", "beat_times", "downbeat_times", "onset_times", "beats_per_bar", "meter_confidence",
             "downbeat_confidence", "rhythm_method", "tempo_curve", "tempo_changes", "warnings"],
            json.EnumerateObject().Select(p => p.Name));
        Assert.Equal(["time", "tempo", "beat_count"], json.GetProperty("tempo_curve")[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(["time", "from_tempo", "to_tempo"], json.GetProperty("tempo_changes")[0].EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public void Silence_gives_an_empty_four_four_map()
    {
        var map = BeatAnalyzer.Analyze(new AudioBuffer(new float[Sr * 3], Sr));

        Assert.Equal(0.0, map.Tempo);
        Assert.Empty(map.BeatTimes);
        Assert.Empty(map.DownbeatTimes);
        Assert.Empty(map.OnsetTimes);
        Assert.Equal(4, map.BeatsPerBar);
        Assert.Equal(0.0, map.MeterConfidence);
    }
}
