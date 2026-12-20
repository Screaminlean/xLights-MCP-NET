using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ModelContextProtocol;
using XLightsMcp.Audio.Caching;
using XLightsMcp.Audio.Lyrics;
using XLightsMcp.Audio.Separation;
using XLightsMcp.Config;
using XLightsMcp.Remap;
using XLightsMcp.Show;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// Upstream's tests/test_remap_integration.py (importer, matcher and generator together), and the remap_sequence tool's
/// results and errors. The tool's output was also compared call for call with the Python server's.
/// </summary>
public sealed class RemapToolTests : IDisposable
{
    private static readonly string Upstream = Path.Combine(AppContext.BaseDirectory, "Fixtures", "remap", "upstream");
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"xlights-mcp-remap-tool-{Guid.NewGuid():N}");

    public RemapToolTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static List<MatchCandidate> UserCandidates() => ModelMatcher.CandidatesFromUserShow(
        [
            new LightModel("Mega Tree", "Tree Flat", "", 1000, "RGB Nodes", [], []),
            new LightModel("Arch Left", "Arches", "", 50, "RGB Nodes", [], []),
            new LightModel("My Snowflake", "Custom", "", 100, "RGB Nodes", [], []),
        ],
        [new ModelGroup("All Arches", ["Arch Left", "Arch Right"], "", "")]);

    private string Folder(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    // --- upstream's integration tests ---

    [Fact]
    public void XsqEndToEnd()
    {
        var source = Path.Combine(Upstream, "minimal_sequence.xsq");
        var (sequence, document) = SequenceImporter.ParseXsq(source);
        var report = ModelMatcher.MatchModels(ModelMatcher.CandidatesFromImport(sequence.ModelNames), UserCandidates(), importedSource: source);

        Assert.Equal(3, report.TotalImportedModels);
        Assert.True(report.TotalMatched >= 2);
        Assert.Contains("Mega Tree", report.Mappings.Select(m => m.ImportedName));
        Assert.Contains("Arch Left", report.Mappings.Select(m => m.ImportedName));
        Assert.Equal(report.Mappings.Count, report.TotalMatched);

        var (path, _, _) = SequenceGenerator.Generate(document.Root!, report, _root, baseName: "TestSong");
        Assert.Equal("TestSong (remapped 1).xsq", Path.GetFileName(path));
        var effects = XDocument.Load(path).Root!.Element("ElementEffects")!.Elements().ToList();
        var models = effects.Where(e => (string?)e.Attribute("type") == "model").Select(e => (string?)e.Attribute("name")).ToList();
        Assert.Contains("Mega Tree", models);
        Assert.Contains("Arch Left", models);
        Assert.Contains("Lyrics", effects.Where(e => (string?)e.Attribute("type") == "timing").Select(e => (string?)e.Attribute("name")));
    }

    [Fact]
    public void ZipEndToEnd()
    {
        var zip = Path.Combine(_root, "test_package.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntryFromFile(Path.Combine(Upstream, "minimal_sequence.xsq"), "minimal_sequence.xsq");
            archive.CreateEntryFromFile(Path.Combine(Upstream, "minimal_rgbeffects.xml"), "xlights_rgbeffects.xml");
        }

        var show = Folder("show");
        var package = SequenceImporter.ImportPackage(zip, show);
        Assert.NotEmpty(package.Sequence.ModelNames);
        Assert.NotNull(package.Metadata);
        Assert.True(package.Assets.Count >= 2);

        var report = ModelMatcher.MatchModels(
            ModelMatcher.CandidatesFromImport(package.Sequence.ModelNames, package.Metadata), UserCandidates(), hasImportedMetadata: true);
        Assert.True(report.TotalMatched >= 2);
        Assert.True(File.Exists(SequenceGenerator.Generate(package.Document.Root!, report, show, baseName: "ZipTest").OutputPath));
    }

    [Fact]
    public void SecondRunIsNumberedTwo()
    {
        var (sequence, document) = SequenceImporter.ParseXsq(Path.Combine(Upstream, "minimal_sequence.xsq"));
        var report = ModelMatcher.MatchModels(ModelMatcher.CandidatesFromImport(sequence.ModelNames), UserCandidates());
        Assert.Equal("Song (remapped 1).xsq", Path.GetFileName(SequenceGenerator.Generate(document.Root!, report, _root, "Song").OutputPath));
        Assert.Equal("Song (remapped 2).xsq", Path.GetFileName(SequenceGenerator.Generate(document.Root!, report, _root, "Song").OutputPath));
    }

    // --- the tool ---

    private SequenceTools Tools(params (string Name, string Path)[] shows)
    {
        var store = new ConfigStore(Folder("config"), []);
        foreach (var (name, path) in shows)
        {
            Directory.CreateDirectory(path);
            if (!File.Exists(Path.Combine(path, ConfigStore.RgbEffectsFile)))
            {
                File.WriteAllText(Path.Combine(path, ConfigStore.RgbEffectsFile), "<xrgb/>");
            }

            new ShowTools(store).AddShowFolder(path, name);
        }

        return new SequenceTools(new AnalysisCache(Folder("cache")), store, new DemucsModelStore(Folder("models")), new WhisperModelStore(Folder("whisper")));
    }

    private string Show(string name, string rgbEffects)
    {
        var path = Folder(name);
        File.WriteAllText(Path.Combine(path, ConfigStore.RgbEffectsFile), rgbEffects);
        return path;
    }

    private const string Layout = """
        <xrgb><models>
          <model name="Mega Tree" DisplayAs="Tree Flat" parm1="25" parm2="40"/>
          <model name="Arch Left" DisplayAs="Arches" NumArches="1" NodesPerArch="50"/>
          <model name="Singer" DisplayAs="Custom" PixelCount="100"><faceInfo Name="Only Face"/></model>
        </models><modelGroups><modelGroup name="All Arches" models="Arch Left"/></modelGroups></xrgb>
        """;

    [Fact]
    public void RemapsIntoTheShow()
    {
        var show = Show("Halloween", Layout);
        var tools = Tools(("halloween", show));

        var result = tools.RemapSequence(Path.Combine(Upstream, "minimal_sequence.xsq"));

        Assert.True(result["success"]!.GetValue<bool>());
        Assert.Equal(Path.Combine(show, "TestSong (remapped 1).xsq"), result["output_path"]!.GetValue<string>());
        Assert.Null(result["error"]);
        var report = result["mapping_report"]!;
        Assert.Equal(["exact_name", "exact_name"], report["mappings"]!.AsArray().Select(m => m!["rule"]!.GetValue<string>()));
        Assert.Equal(1.0, report["mappings"]![0]!["confidence"]!.GetValue<double>());
        Assert.Equal("Snowflake 1", report["unmatched_imported"]![0]!["name"]!.GetValue<string>());
        Assert.Equal(1, report["timing_tracks_preserved"]!.GetValue<long>());
        Assert.Empty(report["warnings"]!.AsArray()); // the media rewrite's own warnings are dropped, as upstream does
        Assert.True(File.Exists(Path.Combine(show, "TestSong (remapped 1).xsq")));
    }

    [Fact]
    public void ConfidenceStaysAFloat()
    {
        var show = Show("Halloween", Layout);
        var json = PythonOutput.ToJson(Tools(("halloween", show)).RemapSequence(Path.Combine(Upstream, "minimal_sequence.xsq")));
        Assert.Contains("\"confidence\": 1.0,", json);
        Assert.Contains("\"pixel_ratio\": null,", json);
    }

    public static TheoryData<string, string> Failures() => new()
    {
        { "missing.xsq", "File not found: {0}" },
        { "song.mp3", "Unsupported file type: .mp3. Use .xsq or .zip." },
        { "noext", "Unsupported file type: . Use .xsq or .zip." },
        { "bad.zip", "File is not a zip file" },
        { "empty.xsq", "Imported sequence contains no models with effects." },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void FailuresAreResults(string file, string error)
    {
        var tools = Tools(("halloween", Show("Halloween", Layout)));
        var path = Path.Combine(_root, file);
        if (file != "missing.xsq")
        {
            File.WriteAllText(path, file == "empty.xsq" ? "<xsequence/>" : "x");
        }

        var result = tools.RemapSequence(path);

        Assert.Equal(new JsonObject { ["success"] = false, ["output_path"] = "", ["mapping_report"] = null, ["error"] = string.Format(error, path) }.ToJsonString(),
            result.ToJsonString());
    }

    [Fact]
    public void AShowWithoutModels()
    {
        var tools = Tools(("empty", Show("Empty", "<xrgb/>")));
        Assert.Equal("No models found in user's active show.",
            tools.RemapSequence(Path.Combine(Upstream, "minimal_sequence.xsq"))["error"]!.GetValue<string>());
    }

    [Fact]
    public void ShowSelection()
    {
        var tools = Tools(("a", Show("A", Layout)), ("b", Show("B", Layout)));
        var source = Path.Combine(Upstream, "minimal_sequence.xsq");
        Assert.Equal("show_selection_required", tools.RemapSequence(source)["status"]!.GetValue<string>());
        Assert.Equal("Show 'c' not found.", tools.RemapSequence(source, show_name: "c")["error"]!.GetValue<string>());
        Assert.True(tools.RemapSequence(source, show_name: "b")["success"]!.GetValue<bool>());
    }

    [Fact]
    public void OverridesAndSingleFaces()
    {
        var show = Show("Halloween", Layout);
        var result = Tools(("halloween", show)).RemapSequence(Path.Combine(Upstream, "minimal_sequence.xsq"),
            new Dictionary<string, string> { ["snowflake 1"] = "SINGER", ["Ghost"] = "Mega Tree" });

        var report = result["mapping_report"]!;
        var first = report["mappings"]![0]!;
        Assert.Equal(("manual_override", "Snowflake 1", "Singer", "Only Face"),
            (first["rule"]!.GetValue<string>(), first["imported_name"]!.GetValue<string>(), first["user_name"]!.GetValue<string>(),
                first["target_face_definition"]!.GetValue<string>()));
        Assert.Equal(["Override ignored: imported model 'Ghost' not found in sequence"], report["warnings"]!.AsArray().Select(w => w!.GetValue<string>()));
    }

    [Fact]
    public void BlankModelNamesFailTheCall()
    {
        var path = Path.Combine(_root, "blank.xsq");
        File.WriteAllText(path, """<xsequence><ElementEffects><Element type="model" name=" "/></ElementEffects></xsequence>""");
        var error = Assert.Throws<McpException>(() => Tools(("halloween", Show("Halloween", Layout))).RemapSequence(path));
        Assert.StartsWith("1 validation error for MatchCandidate\nname\n  Value error, name must be non-empty", error.Message);
    }

    [Fact]
    public void GenerationFailuresAreResults()
    {
        var path = Path.Combine(_root, "rooted.xsq");
        File.WriteAllText(path, """<xsequence><head><song>/Rooted</song></head><ElementEffects><Element type="model" name="Mega Tree"/></ElementEffects></xsequence>""");
        Assert.Equal("Failed to generate remapped sequence: Non-relative patterns are unsupported",
            Tools(("halloween", Show("Halloween", Layout))).RemapSequence(path)["error"]!.GetValue<string>());
    }
}
