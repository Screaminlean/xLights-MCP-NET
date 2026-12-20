using System.Text.Json.Nodes;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Caching;
using XLightsMcp.Audio.Lyrics;
using XLightsMcp.Audio.Separation;
using XLightsMcp.Audio.Spectrum;
using XLightsMcp.Audio.Structure;
using XLightsMcp.Config;
using XLightsMcp.Sequencer;
using XLightsMcp.Show;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// The sequencer against upstream's own output: Fixtures/sequence comes from tools/sequence_oracle.py, which runs
/// upstream's engine on a synthetic analysis.
/// </summary>
public sealed class SequenceEngineTests : IDisposable
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "sequence");
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"xlights-mcp-seq-{Guid.NewGuid():N}");

    public SequenceEngineTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static SongAnalysis LoadAnalysis(string? stems = null)
    {
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "analysis.json")))!;
        var stemAnalysis = stems is null
            ? new StemAnalysis()
            : System.Text.Json.JsonSerializer.Deserialize<StemAnalysis>(data["stem_analyses"]![stems]!.ToJsonString())!;
        return new SongAnalysis
        {
            FilePath = "Jingle Test.mp3",
            FileName = "Jingle Test.mp3",
            DurationSeconds = (double)data["duration_seconds"]!,
            Beats = new BeatMap
            {
                Tempo = (double)data["tempo"]!,
                BeatTimes = data["beat_times"]!.AsArray().Select(t => (double)t!).ToArray(),
                DownbeatTimes = data["downbeat_times"]!.AsArray().Select(t => (double)t!).ToArray(),
            },
            Spectrum = new SpectrumAnalysis(),
            Sections = data["sections"]!.AsArray().Select(s => new SongSection
            {
                Label = (string)s!["label"]!,
                StartTime = (double)s["start_time"]!,
                EndTime = (double)s["end_time"]!,
                EnergyLevel = (double)s["energy_level"]!,
            }).ToArray(),
            StemAnalysis = stemAnalysis,
        };
    }

    private string CopyShow(string show)
    {
        var folder = Path.Combine(_root, show);
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(Fixtures, show, ShowReader.RgbEffectsFile), Path.Combine(folder, ShowReader.RgbEffectsFile));
        return folder;
    }

    private static JsonObject Expected(string key) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "results.json")))![key]!.AsObject();

    /// <summary>Line endings follow the platform (Python writes in text mode), so compare without them.</summary>
    private static string Text(string path) => File.ReadAllText(path).Replace("\r\n", "\n");

    private static void AssertSameJson(JsonObject expected, JsonObject actual)
    {
        Assert.Equal(expected.Select(p => p.Key), actual.Select(p => p.Key));
        Assert.True(JsonNode.DeepEquals(expected, actual), $"expected {expected.ToJsonString()}\nactual   {actual.ToJsonString()}");
    }

    [Theory]
    [InlineData("groups", null, "groups-default", null)]
    [InlineData("groups", "Spooky Halloween", "groups-spooky_halloween", null)]
    [InlineData("prefix", null, "prefix-default", null)]
    [InlineData("groups", null, "groups-default-stems", "stems")]
    [InlineData("prefix", "Spooky Halloween", "prefix-spooky_halloween-stems-partial", "stems-partial")]
    public void AutoModeMatchesUpstreamByteForByte(string show, string? theme, string expected, string? stems)
    {
        var folder = CopyShow(show);

        var result = SequenceEngine.GenerateAuto(LoadAnalysis(stems), ShowReader.LoadShowConfig(folder), "Jingle Test.mp3", theme);

        var output = (string)result["output_path"]!;
        Assert.Equal(Path.Combine(folder, "Jingle Test.xsq"), output);
        Assert.Equal(Text(Path.Combine(Fixtures, expected + ".xsq")), Text(output));
        result.Remove("output_path");
        AssertSameJson(Expected(expected), result);
    }

    [Fact]
    public void WrittenFileUsesPlatformLineEndingsWithoutBom()
    {
        var folder = CopyShow("prefix");
        SequenceEngine.GenerateAuto(LoadAnalysis(), ShowReader.LoadShowConfig(folder), "Jingle Test.mp3", null);

        var bytes = File.ReadAllBytes(Path.Combine(folder, "Jingle Test.xsq"));
        Assert.Equal((byte)'<', bytes[0]);
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Equal(OperatingSystem.IsWindows(), text.Contains("\r\n"));
        Assert.EndsWith("</xsequence>", text);
    }

    [Fact]
    public void NeverOverwritesAnExistingSequence()
    {
        var folder = CopyShow("prefix");
        var show = ShowReader.LoadShowConfig(folder);
        var analysis = LoadAnalysis();
        File.WriteAllText(Path.Combine(folder, "Jingle Test.xsq"), "mine");

        var first = SequenceEngine.GenerateAuto(analysis, show, "Jingle Test.mp3", null);
        var second = SequenceEngine.GenerateAuto(analysis, show, "Jingle Test.mp3", null);

        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, "Jingle Test.xsq")));
        Assert.EndsWith("Jingle Test (generated 1).xsq", (string?)first["output_path"]);
        Assert.EndsWith("Jingle Test (generated 2).xsq", (string?)second["output_path"]);
        Assert.Equal("Sequence created: Jingle Test (generated 2).xsq. Open in xLights to preview and render.", (string?)second["message"]);
    }

    [Fact]
    public void GuidedModeMatchesUpstream() =>
        AssertSameJson(Expected("guided"), SequenceEngine.GuidedPreview(LoadAnalysis(), ShowReader.LoadShowConfig(CopyShow("groups"))));

    [Fact]
    public void GenerateChecksTheShowBeforeAnalysing()
    {
        SongAnalysis Fail() => throw new InvalidOperationException("analysis shouldn't run");

        Assert.Equal("Show path not found: None", (string?)SequenceEngine.Generate("a.mp3", null, "auto", null, Fail)["error"]);
        var missing = Path.Combine(_root, "gone");
        Assert.Equal($"Show path not found: {missing}", (string?)SequenceEngine.Generate("a.mp3", missing, "auto", null, Fail)["error"]);

        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(empty);
        File.WriteAllText(Path.Combine(empty, ShowReader.RgbEffectsFile), "<xrgb><models/></xrgb>");
        Assert.Equal("No models found in show configuration", (string?)SequenceEngine.Generate("a.mp3", empty, "auto", null, Fail)["error"]);

        var folder = CopyShow("groups");
        Assert.Equal(
            "Template mode not yet implemented. Use 'auto' or 'guided'.",
            (string?)SequenceEngine.Generate("a.mp3", folder, "template", null, () => LoadAnalysis())["error"]);
    }

    [Fact]
    public void ToolChecksFileModeAndShow()
    {
        var store = new ConfigStore(Path.Combine(_root, "config"), []);
        var tools = new SequenceTools(
            new AnalysisCache(Path.Combine(_root, "cache")), store, new DemucsModelStore(Path.Combine(_root, "models")),
            new WhisperModelStore(Path.Combine(_root, "whisper")));
        var song = Path.Combine(_root, "song.mp3");

        Assert.Equal($"File not found: {song}", (string?)tools.CreateSequence(song)["error"]);
        Assert.Equal($"File not found: {song}", (string?)tools.PreviewPlan(song)["error"]);

        File.WriteAllText(song, "not really audio");
        Assert.Equal("Invalid mode 'x'. Use: auto, guided, template", (string?)tools.CreateSequence(song, mode: "x")["error"]);

        var none = tools.CreateSequence(song);
        Assert.Equal("No show folders configured.", (string?)none["error"]);
        Assert.NotNull(none["action_required"]);

        var shows = new ShowTools(store);
        shows.AddShowFolder(CopyShow("groups"), "christmas");
        shows.AddShowFolder(CopyShow("prefix"), "halloween");

        var unknown = tools.CreateSequence(song, show_name: "easter");
        Assert.Equal("Show 'easter' not found.", (string?)unknown["error"]);
        Assert.Equal(["christmas", "halloween"], unknown["available_shows"]!.AsArray().Select(n => (string?)n));

        var choose = tools.PreviewPlan(song);
        Assert.Equal(["status", "available_shows", "active_show", "action_required"], choose.Select(p => p.Key));
        Assert.Equal("show_selection_required", (string?)choose["status"]);
        Assert.Equal("christmas", (string?)choose["active_show"]);
    }

    /// <summary>The lyric tracks the oracle gave upstream's engine in place of Whisper's.</summary>
    private static List<LyricTrack> LyricTracks() =>
        System.Text.Json.JsonSerializer.Deserialize<List<LyricTrack>>(
            JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "results.json")))!["lyric_tracks"]!.ToJsonString())!;

    private static Dictionary<string, string>? Assignments(string? json) =>
        json is null ? null : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json);

    [Theory]
    [InlineData("singers", null, "lyrics-all", "{\"all\": \"Full Mix Vocals\"}")]
    [InlineData("singers", "stems", "lyrics-some", "{\"Snowman\": \"Full Mix Vocals\", \"Nobody\": \"Vocals\"}")]
    [InlineData("groups", null, "lyrics-unknown", "{\"Snowman\": \"Missing\", \"all\": \"\"}")]
    [InlineData("prefix", null, "lyrics-empty", "{}")]
    public void SingingFacesMatchUpstreamByteForByte(string show, string? stems, string expected, string assignments)
    {
        var folder = CopyShow(show);

        var result = SequenceEngine.GenerateAuto(
            LoadAnalysis(stems), ShowReader.LoadShowConfig(folder), "Jingle Test.mp3", null, Assignments(assignments), LyricTracks);

        var output = (string)result["output_path"]!;
        Assert.Equal(Text(Path.Combine(Fixtures, expected + ".xsq")), Text(output));
        result.Remove("output_path");
        AssertSameJson(Expected(expected), result);
    }

    [Fact]
    public void AsksWhichTrackEachSingingModelSingsWithoutWriting()
    {
        var folder = CopyShow("singers");

        var result = SequenceEngine.GenerateAuto(LoadAnalysis(), ShowReader.LoadShowConfig(folder), "Jingle Test.mp3", null, null, LyricTracks);

        AssertSameJson(Expected("lyrics-ask"), result);
        Assert.Empty(Directory.GetFiles(folder, "*.xsq"));
    }

    [Fact]
    public void SingingModelsAreCustomPropsWithoutLyrics()
    {
        var folder = CopyShow("groups");
        List<LyricTrack> Unusable() => [.. LyricTracks().Where(t => t.Phonemes.Count == 0)];

        var result = SequenceEngine.GenerateAuto(
            LoadAnalysis(), ShowReader.LoadShowConfig(folder), "Jingle Test.mp3", null, new Dictionary<string, string> { ["all"] = "Vocals" }, Unusable);

        Assert.Equal(Text(Path.Combine(Fixtures, "groups-default.xsq")), Text((string)result["output_path"]!));
        result.Remove("output_path");
        AssertSameJson(Expected("groups-default"), result);
    }

    [Fact]
    public void LyricsAreOnlyTranscribedForShowsWithSingingModels()
    {
        var folder = CopyShow("groups");
        var show = ShowReader.LoadShowConfig(folder);
        var noSingers = show with { Models = [.. show.Models.Where(m => m.FaceDefinitions.Count == 0)] };

        SequenceEngine.GenerateAuto(LoadAnalysis(), noSingers, "Jingle Test.mp3", null, null,
            () => throw new InvalidOperationException("lyrics shouldn't be transcribed"));
    }

    [Fact]
    public void PhonemesMatchUpstream()
    {
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "phonemes.json")))!;
        foreach (var (word, expected) in data["sequences"]!.AsObject())
        {
            Assert.Equal(expected!.AsArray().Select(p => (string)p!), LyricsExtractor.WordToPhonemeSequence(word));
        }

        var words = data["words"]!.AsArray().Select(w => new LyricWord((string)w![0]!, (double)w[1]!, (double)w[2]!)).ToList();
        var events = LyricsExtractor.WordsToPhonemes(words);
        var expectedEvents = data["events"]!.AsArray();
        Assert.Equal(expectedEvents.Count, events.Count);
        for (int i = 0; i < events.Count; i++)
        {
            var e = expectedEvents[i]!;
            Assert.Equal(
                new PhonemeEvent((string)e["phoneme"]!, (long)e["start_time_ms"]!, (long)e["end_time_ms"]!, (string)e["word"]!),
                events[i]);
        }
    }

    [Fact]
    public void PalettesMatchUpstream()
    {
        Assert.Equal(10, Palettes.ForTheme(null).Count);
        Assert.Equal(7, Palettes.ForTheme("HALLOWEEN party").Count);
        Assert.Equal(
            "C_BUTTON_Palette1=#FF0000,C_BUTTON_Palette2=#00FF00,C_BUTTON_Palette3=#FFFFFF,C_BUTTON_Palette4=#0000FF," +
            "C_BUTTON_Palette5=#FFFF00,C_BUTTON_Palette6=#000000,C_BUTTON_Palette7=#00FFFF,C_BUTTON_Palette8=#FF00FF," +
            "C_CHECKBOX_Palette1=1,C_CHECKBOX_Palette2=1,C_CHECKBOX_Palette3=1",
            Palettes.ForTheme(null)[0].ToXLightsString());
        Assert.Equal(
            "C_BUTTON_Palette1=#FFFFFF,C_BUTTON_Palette2=#FF0000,C_BUTTON_Palette3=#00FF00,C_BUTTON_Palette4=#0000FF," +
            "C_BUTTON_Palette5=#FFFF00,C_BUTTON_Palette6=#000000,C_BUTTON_Palette7=#00FFFF,C_BUTTON_Palette8=#FF00FF," +
            "C_SLIDER_SparkleFrequency=5,C_COLOURPICKERCTRL_SparklesColour=#FFFFFF",
            new ColorPalette([], [], 5, "#FFFFFF").ToXLightsString());
    }
}
