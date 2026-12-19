using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using XLightsMcp.Remap;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// Upstream's tests/test_generator.py and tests/test_path_rewriter.py, lxml's serialization, and the generator
/// replayed against upstream's output for the cases in Fixtures/remap/generator (made by tools/remap_oracle.py).
/// </summary>
public sealed class RemapGeneratorTests : IDisposable
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "remap");
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"xlights-mcp-gen-{Guid.NewGuid():N}");

    public RemapGeneratorTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static XElement Minimal() =>
        SequenceImporter.ParseXsq(Path.Combine(FixtureDir, "upstream", "minimal_sequence.xsq")).Document.Root!;

    private static ModelMapping Map(string imported, string user, string? face = null) =>
        ModelMapping.Create(imported, user, MatchRule.ExactName, targetFaceDefinition: face);

    private static MappingReport Report(IEnumerable<ModelMapping>? mappings = null, IEnumerable<string>? unmatched = null) => new()
    {
        Mappings = [.. mappings ?? []],
        UnmatchedImported = [.. (unmatched ?? []).Select(n => new UnmatchedModel { Name = n, Source = "imported" })],
    };

    private static List<string?> ModelNames(XElement root, string section) =>
        [.. root.Element(section)!.Elements().Where(e => (string?)e.Attribute("type") == "model").Select(e => (string?)e.Attribute("name"))];

    private string Touch(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, "");
        return path;
    }

    // --- next_remapped_path ---

    [Theory]
    [InlineData("", "TestSong (remapped 1).xsq")]
    [InlineData("TestSong (remapped 1).xsq", "TestSong (remapped 2).xsq")]
    [InlineData("TestSong (remapped 1).xsq|TestSong (remapped 3).xsq", "TestSong (remapped 4).xsq")]
    [InlineData("OtherSong (remapped 5).xsq", "TestSong (remapped 1).xsq")]
    public void NextRemappedPath(string existing, string expected)
    {
        foreach (var name in existing.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            Touch(name);
        }

        Assert.Equal(expected, Path.GetFileName(SequenceGenerator.NextRemappedPath("TestSong", _root)));
    }

    // --- _clone_and_remap_tree ---

    [Fact]
    public void LeavesTheOriginalAlone()
    {
        var root = Minimal();
        SequenceGenerator.CloneAndRemapTree(root, [Map("Mega Tree", "My Tree")], new HashSet<string>());
        Assert.Contains("Mega Tree", ModelNames(root, "DisplayElements"));
    }

    [Fact]
    public void RenamesAndRemoves()
    {
        var root = SequenceGenerator.CloneAndRemapTree(Minimal(),
            [Map("Mega Tree", "My Big Tree"), Map("Arch Left", "Arch Right")], new HashSet<string> { "Snowflake 1" });
        Assert.Equal(["My Big Tree", "Arch Right"], ModelNames(root, "DisplayElements"));
        Assert.Equal(["My Big Tree", "Arch Right"], ModelNames(root, "ElementEffects"));
        Assert.Contains("Lyrics", root.Element("ElementEffects")!.Elements().Select(e => (string?)e.Attribute("name")));
    }

    [Fact]
    public void FacesDefinitionGetsItsOwnCopy()
    {
        var root = XElement.Parse("""
            <xsequence>
              <EffectDB>
                <Effect>E_CHOICE_Faces_FaceDefinition=Source Face,Name=Faces</Effect>
              </EffectDB>
              <DisplayElements><Element type="model" name="Imported Singer"/></DisplayElements>
              <ElementEffects>
                <Element type="model" name="Imported Singer"><EffectLayer><Effect ref="0"/></EffectLayer></Element>
                <Element type="model" name="Other Model"><EffectLayer><Effect ref="0"/></EffectLayer></Element>
              </ElementEffects>
            </xsequence>
            """, LoadOptions.PreserveWhitespace);

        var remapped = SequenceGenerator.CloneAndRemapTree(root, [Map("Imported Singer", "My Singer", "Target Face")], new HashSet<string>());

        var effects = remapped.Element("ElementEffects")!.Elements().ToList();
        Assert.Equal("1", (string?)effects[0].Descendants("Effect").Single().Attribute("ref"));
        Assert.Equal("0", (string?)effects[1].Descendants("Effect").Single().Attribute("ref"));
        var database = remapped.Element("EffectDB")!.Elements("Effect").Select(e => e.Value).ToList();
        Assert.StartsWith("E_CHOICE_Faces_FaceDefinition=Source Face", database[0]);
        Assert.StartsWith("E_CHOICE_Faces_FaceDefinition=Target Face", database[1]);
    }

    // --- generate_remapped_sequence ---

    [Fact]
    public void WritesValidXml()
    {
        var (path, _, _) = SequenceGenerator.Generate(Minimal(),
            Report([Map("Mega Tree", "My Tree")], ["Arch Left", "Snowflake 1"]), _root, baseName: "TestSong");
        Assert.Equal("xsequence", XDocument.Load(path).Root!.Name.LocalName);
    }

    [Fact]
    public void IncrementsTheName()
    {
        Assert.Equal("Song (remapped 1).xsq", Path.GetFileName(SequenceGenerator.Generate(Minimal(), Report(), _root, "Song").OutputPath));
        Assert.Equal("Song (remapped 2).xsq", Path.GetFileName(SequenceGenerator.Generate(Minimal(), Report(), _root, "Song").OutputPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sequence")]
    [InlineData("Untitled")]
    [InlineData("\u017Fequence")] // casefolds to "sequence"
    public void FallsBackToTheImportName(string title)
    {
        var root = Minimal();
        root.Element("head")!.Element("song")!.Value = title;
        var (path, _, _) = SequenceGenerator.Generate(root, Report(), _root, fallbackName: "Imported Filename");
        Assert.Equal("Imported Filename (remapped 1).xsq", Path.GetFileName(path));
    }

    // --- path rewriting ---

    [Fact]
    public void FilePickerPathsPointAtTheShowFolder()
    {
        var warnings = new List<string>();
        var result = PathRewriter.RewriteSettingsString(
            "E_CHOICE_Chase_Type1=Left-Right,E_FILEPICKERCTRL_Video_Filename=/Users/xtreme/Desktop/xLights/Videos/intro.mp4,E_SLIDER_Chase_Rotations=10",
            _root, warnings);
        Assert.Equal($"E_CHOICE_Chase_Type1=Left-Right,E_FILEPICKERCTRL_Video_Filename={Path.Combine(_root, "intro.mp4")},E_SLIDER_Chase_Rotations=10", result);
        Assert.Equal(["Referenced media not found: intro.mp4"], warnings);
    }

    [Theory]
    [InlineData("E_0FILEPICKERCTRL_Video=/old/path/video.mp4", 0)]
    [InlineData("E_SLIDER_Brightness=100,E_CHOICE_Mode=Normal", 0)]
    [InlineData("E_FILEPICKERCTRL_Video=", 0)]
    [InlineData("E_FILEPICKERCTRL_IFS=/some/path/shader.fs", 1)]
    public void MissingMediaWarnings(string settings, int count)
    {
        Touch("video.mp4");
        var warnings = new List<string>();
        var result = PathRewriter.RewriteSettingsString(settings, _root, warnings);
        Assert.Equal(count, warnings.Count);
        if (!settings.Contains('/'))
        {
            Assert.Equal(settings, result);
        }
    }

    [Fact]
    public void RewritesTheEffectDbAndMediaFile()
    {
        var root = XElement.Parse("""
            <xsequence>
            <head><mediaFile>/Users/other/show/song.mp3</mediaFile></head>
            <EffectDB><Effect>E_FILEPICKERCTRL_Video=/foreign/path/vid.mp4,E_SLIDER_X=5</Effect></EffectDB>
            </xsequence>
            """);
        var warnings = PathRewriter.RewriteEffectPaths(root, _root);
        Assert.Contains(Path.Combine(_root, "vid.mp4"), root.Element("EffectDB")!.Value);
        Assert.Equal(Path.Combine(_root, "song.mp3"), root.Element("head")!.Element("mediaFile")!.Value);
        Assert.Contains(warnings, w => w.Contains("song.mp3"));
    }

    // --- lxml's serialization ---

    [Theory]
    [InlineData("<x><a><b/><c>t</c></a><f/></x>", "<x>\n  <a>\n    <b/>\n    <c>t</c>\n  </a>\n  <f/>\n</x>")]
    [InlineData("<x>\n  <a>\n    <b/>\n  </a>\n  <c><d/><e/></c>\n</x>", "<x>\n  <a>\n    <b/>\n  </a>\n  <c><d/><e/></c>\n</x>")]
    [InlineData("<x><a>t<b><c/></b></a><!--n--><?p d?><?q?></x>", "<x>\n  <a>t<b><c/></b></a>\n  <!--n-->\n  <?p d?>\n  <?q?>\n</x>")]
    [InlineData("<x a=\"&#10;&#9;&#13;&quot;&lt;&gt;&amp;'é\">&#13;&gt;<![CDATA[<c>]]></x>", "<x a=\"&#10;&#9;&#13;&quot;&lt;&gt;&amp;'é\">&#13;&gt;&lt;c&gt;</x>")]
    [InlineData("<x></x>", "<x/>")]
    public void SerializesAsLxml(string xml, string expected)
    {
        var root = Lxml.Load(new MemoryStream(Encoding.UTF8.GetBytes(xml))).Root!;
        Assert.Equal("<?xml version='1.0' encoding='utf-8'?>\n" + expected + "\n", Encoding.UTF8.GetString(Lxml.ToBytes(root)));
    }

    [Fact]
    public void RemovedNodesTakeTheirTail()
    {
        var root = Lxml.Load(new MemoryStream("<x>\n  <a/>\n  <b/>\n  <c/>\n</x>"u8.ToArray())).Root!;
        Lxml.Remove(root.Elements().ElementAt(1));
        Lxml.AppendCopy(root, root.Elements().Last());
        Assert.Equal("<?xml version='1.0' encoding='utf-8'?>\n<x>\n  <a/>\n  <c/>\n<c/>\n</x>\n", Encoding.UTF8.GetString(Lxml.ToBytes(root)));
    }

    [Theory]
    [InlineData("C:\\a\\b.mp3", true, "b.mp3")]
    [InlineData("C:b.mp3", true, "b.mp3")]
    [InlineData("C:", true, "")]
    [InlineData("C:\\", true, "")]
    [InlineData("\\\\server\\share\\", true, "")]
    [InlineData("\\\\server\\share\\x.mp4", true, "x.mp4")]
    [InlineData("a/b\\c.mp3", true, "c.mp3")]
    [InlineData("a/b\\c.mp3", false, "b\\c.mp3")]
    [InlineData("..", true, "..")]
    [InlineData("", true, "")]
    public void PathName(string path, bool windows, string name) => Assert.Equal(name, PythonPath.Name(path, windows));

    // Checked against Python 3.13's ntpath.join, normalized as pathlib does.
    [Theory]
    [InlineData("C:\\a\\Show", "c:x.png", "c:\\a\\Show\\x.png")]
    [InlineData("C:\\a", "D:x", "D:x")]
    [InlineData("C:", "C:x", "C:x")]
    [InlineData("C:\\a", "C:", "C:\\a")]
    [InlineData("a", "C:x", "C:x")]
    [InlineData("C:\\a", "C:\\b", "C:\\b")]
    [InlineData("C:\\a", "\\b", "C:\\b")]
    public void WindowsJoin(string left, string right, string joined) => Assert.Equal(joined, PythonPath.Join(left, right, windows: true));

    // --- upstream's results ---

    private static readonly Lazy<JsonArray> Oracle = new(() => JsonNode.Parse(
        File.ReadAllText(Path.Combine(FixtureDir, "generator", "generator.json")))!.AsArray());

    public static TheoryData<string> OracleCases() => [.. Oracle.Value.Select(c => c!["name"]!.GetValue<string>())];

    /// <summary>
    /// The file written (byte for byte), its name, the missing media and warnings or the error, and the files left
    /// behind, as upstream gave them on Windows, where the reference was made.
    /// </summary>
    [Theory]
    [MemberData(nameof(OracleCases))]
    public void MatchesUpstream(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var c = Oracle.Value.Single(x => x!["name"]!.GetValue<string>() == name)!;
        var root = Path.Combine(_root, name);
        var show = Path.Combine(root, c["folder"]!.GetValue<string>());
        Directory.CreateDirectory(show);
        foreach (var (relative, content) in c["show"]!.AsObject())
        {
            var file = Path.Combine(show, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content!.GetValue<string>());
        }

        string Clean(string value) => value.Replace(show.Replace("\\", "\\\\"), "<SHOW>").Replace(show, "<SHOW>");
        static List<string> Strings(JsonNode? node) => [.. node!.AsArray().Select(n => n!.GetValue<string>())];

        var document = SequenceImporter.ParseXsq(Path.Combine(FixtureDir, "generator", "inputs", $"{name}.xsq")).Document;
        var report = Report(
            c["mappings"]!.AsArray().Select(m => Map(m!["imported_name"]!.GetValue<string>(), m["user_name"]!.GetValue<string>(),
                m["target_face_definition"]?.GetValue<string>())),
            Strings(c["unmatched"]));

        try
        {
            var (path, missing, warnings) = SequenceGenerator.Generate(document.Root!, report, show,
                c["base_name"]?.GetValue<string>(), c["fallback"]?.GetValue<string>());
            Assert.Null(c["error"]);
            Assert.Equal(c["output_path"]!.GetValue<string>(), Clean(path));
            Assert.Equal(c["output"]!.GetValue<string>(), Clean(Encoding.UTF8.GetString(File.ReadAllBytes(path))));
            Assert.Equal(Strings(c["missing_assets"]), missing.Select(Clean));
            Assert.Equal(Strings(c["warnings"]), warnings);
        }
        catch (Exception ex) when (c["error"] is not null)
        {
            Assert.Equal(c["error_type"]!.GetValue<string>() == "NotImplementedError" ? typeof(NotSupportedException) : typeof(PythonOsError), ex.GetType());
            Assert.Equal(c["error"]!.GetValue<string>(), Clean(ex.Message));
        }

        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.GetDirectoryName(root)!, "*", SearchOption.TopDirectoryOnly))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);
        Assert.Equal(Strings(c["files_after"]).Order(StringComparer.Ordinal), files);
    }
}
