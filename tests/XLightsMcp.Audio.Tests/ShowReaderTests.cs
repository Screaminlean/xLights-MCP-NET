using System.Text.Json.Nodes;
using System.Xml.Linq;
using ModelContextProtocol;
using XLightsMcp.Config;
using XLightsMcp.Show;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

/// <summary>Upstream's tests/test_show.py and tests/test_list_sequences.py, plus the Python parsing rules they rely on.</summary>
public sealed class ShowReaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"xlights-mcp-show-{Guid.NewGuid():N}");

    public ShowReaderTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string ShowPath => Path.Combine(_root, "show");

    private string Write(string relative, string content)
    {
        var path = Path.Combine(ShowPath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private ShowTools Tools()
    {
        Write(ConfigStore.RgbEffectsFile, "<xrgb/>");
        var store = new ConfigStore(Path.Combine(_root, "config"), []);
        var tools = new ShowTools(store);
        tools.AddShowFolder(ShowPath, "test");
        return tools;
    }

    private static long Pixels(string xml) => ShowReader.ModelPixelCount(XElement.Parse(xml));

    [Theory]
    [InlineData("""<model name="Cane" PixelCount="99" parm1="21" parm2="47"/>""", 99)]
    [InlineData("""<model name="Eaves" DisplayAs="Single Line" parm1="1" parm2="47"/>""", 47)]
    [InlineData("""<model name="Eaves" DisplayAs="Single Line" NumStrings="1" NodesPerString="47"/>""", 47)]
    [InlineData("""<model name="Roof" DisplayAs="Poly Line" PolyStrings="1" NodesPerString="332"/>""", 332)]
    [InlineData("""<model name="Arch" NumStrings="4" NodesPerString="50"/>""", 200)]
    [InlineData("""<model name="X"/>""", 0)]
    [InlineData("""<model name="X" PixelCount="" parm1="a" parm2="2" NumStrings="2" NodesPerString="3"/>""", 6)]
    [InlineData("""<model name="X" PixelCount=" 1_000 "/>""", 1000)]
    [InlineData("""<model name="X" PixelCount="١٢"/>""", 12)]
    [InlineData("""<model name="X" PixelCount="1__0" parm1="+2" parm2="3"/>""", 6)]
    [InlineData("""<model DisplayAs="Single Line" PixelCount="12" CustomModelCompressed="99,0,0"/>""", 12)]
    public void PixelCount(string xml, long expected) => Assert.Equal(expected, Pixels(xml));

    // Upstream's test_xlights_2026_special_layouts, then the fall-through and parsing edges.
    [Theory]
    [InlineData("""NumArches="1" NodesPerArch="30" """, 30)]
    [InlineData("""NumArches="3" NodesPerArch="30" """, 90)]
    [InlineData("""NumArches="bad" NodesPerArch="30" """, 0)]
    [InlineData("""TopNodes="36" SideNodes="24" BottomNodes="36" """, 120)]
    [InlineData("""TopNodes="36" SideNodes="24" BottomNodes="84" """, 168)]
    [InlineData("""TopNodes="bad" SideNodes="24" BottomNodes="36" """, 84)]
    [InlineData("""NumArches="1" NodesPerArch="30" PixelCount="7" """, 30)]
    [InlineData("""NumArches="bad" NodesPerArch="30" PixelCount="7" """, 7)]
    [InlineData("""NumArches="-1" NodesPerArch="30" parm1="2" parm2="25" """, 50)]
    [InlineData("""NumArches=" +2 " NodesPerArch="1_5" """, 30)]
    [InlineData("""NumArches="9223372036854775807" NodesPerArch="2" PixelCount="7" """, 7)]
    [InlineData("""TopNodes="" SideNodes="10" """, 20)]
    [InlineData("""TopNodes="0" SideNodes="0" BottomNodes="0" PixelCount="5" """, 5)]
    [InlineData("""TopNodes="-50" SideNodes="10" BottomNodes="5" """, 0)]
    public void Xlights2026Layouts(string attributes, long expected)
    {
        var displayAs = attributes.Contains("NumArches") ? "Arches" : "Window Frame";
        Assert.Equal(expected, Pixels($"""<model DisplayAs="{displayAs}" {attributes}/>"""));
    }

    [Fact]
    public void LayoutAttributesOnlyCountForTheirOwnType() =>
        Assert.Equal(0, Pixels("""<model DisplayAs="Single Line" NumArches="1" NodesPerArch="30" TopNodes="5"/>"""));

    [Theory]
    [InlineData("""CustomModelCompressed="1,0,0;100,2,3;4,1000,2000,1" """, 100)]
    [InlineData("""PixelCount="370" CustomModelCompressed="1,0,0;373,1,1" """, 373)]
    [InlineData("""CustomModelCompressed="3,0,0;7,0,0;5,0,1" """, 7)]
    [InlineData("""CustomModelCompressed="99,0,0;2,0,0;5,0,1" """, 5)]
    [InlineData("""CustomModel="1,,5;3,2,|7,4," """, 7)]
    [InlineData("""CustomModel="99" CustomModelCompressed="1,0,0;4,1,1" """, 4)]
    [InlineData("""PixelCount="42" CustomModelCompressed="bad;999,1;-5,0,0;6,-1,0" """, 42)]
    [InlineData("""CustomModel="1,,8" CustomModelCompressed="bad" """, 8)]
    [InlineData("""PixelCount="12" CustomModel=",;|" """, 12)]
    [InlineData("""CustomModelCompressed="bad" """, 0)]
    public void CustomModelGrid(string attributes, long expected) =>
        Assert.Equal(expected, Pixels($"""<model DisplayAs="Custom" {attributes}/>"""));

    [Fact]
    public void LoadModelsUsesCustomGridAndCollectsChildren()
    {
        Write(ShowReader.RgbEffectsFile, """
            <xrgb><models>
              <model name="Snowman" DisplayAs="Custom" PixelCount="99" CustomModelCompressed="1,0,0;100,1,2">
                <faceInfo Name="Singing Face"/><faceInfo Name=""/>
                <subModel name="Hat"/><strandNames name="s"/>
                <stateInfo name="Eyes"/><other/>
              </model>
              <modelGroup name="G" models="Snowman"/>
              <model name="Line" StringType=""/>
            </models></xrgb>
            """);

        var models = ShowReader.LoadModels(ShowPath);

        Assert.Equal(2, models.Count);
        Assert.Equal(100, models[0].PixelCount);
        Assert.Equal(["Singing Face"], models[0].FaceDefinitions);
        Assert.Equal([new SubModel("Hat", "Snowman"), new SubModel("Eyes", "Snowman")], models[0].Submodels);
        Assert.Equal("RGB Nodes", models[0].StringType);
        Assert.Equal("", models[1].StringType);
        Assert.Equal("custom", models[0].ModelCategory);
    }

    [Fact]
    public void GroupsInModelGroupsSectionThenModels()
    {
        Write(ShowReader.RgbEffectsFile, """
            <xrgb><models><model name="A"/><modelGroup name="Nested" models="A"/></models>
            <modelGroups><modelGroup name="All" models="A, B,, " GridSize="400"/></modelGroups></xrgb>
            """);

        var groups = ShowReader.LoadModelGroups(ShowPath);

        Assert.Equal(["All", "Nested"], groups.Select(g => g.Name));
        Assert.Equal(["A", "B"], groups[0].Members);
        Assert.Equal("400", groups[0].GridSize);
    }

    [Fact]
    public void ControllersSumTheirNetworks()
    {
        Write(ShowReader.NetworksFile, """
            <Networks>
              <Controller Id="3" Name="F16" Type="Ethernet" Vendor="Falcon" Model="F16V5" IP="10.0.0.2" Protocol="DDP" ActiveState="Active">
                <network MaxChannels="510"/><network MaxChannels="x"/><network/><network MaxChannels="2"/>
              </Controller>
              <Other Name="ignored"/>
            </Networks>
            """);

        var controller = Assert.Single(ShowReader.LoadControllers(ShowPath));

        Assert.Equal(new Controller("3", "F16", "", "Ethernet", "Falcon", "F16V5", "10.0.0.2", "DDP", 512, "Active"), controller);
    }

    [Fact]
    public void MissingFilesGiveEmptyLists()
    {
        Directory.CreateDirectory(ShowPath);
        Assert.Empty(ShowReader.LoadModels(ShowPath));
        Assert.Empty(ShowReader.LoadControllers(ShowPath));
        Assert.Empty(ShowReader.LoadModelGroups(ShowPath));
    }

    [Fact]
    public void ListSequencesIncludesSubfoldersAndSkipsBackups()
    {
        var tools = Tools();
        Write("Top Level.xsq", "<xsequence/>");
        var jingle = Write(Path.Combine("Sequences", "2025", "Jingle", "Jingle Bells.xsq"), "<xsequence/>");
        Write(Path.Combine("Backup", "2025-12-01_OnStart", "Jingle Bells.xsq"), "<xsequence/>");
        Write(Path.Combine("RenderCache", "Cached.xsq"), "<xsequence/>");
        Write(Path.Combine("__macosx", "Lower.xsq"), "<xsequence/>"); // the skip list is case-sensitive (upstream skips __MACOSX)
        Write("notes.txt", "");

        var result = tools.ListSequences();

        Assert.Equal("test", (string?)result["show"]);
        Assert.Equal(3, (int?)result["sequence_count"]);
        var sequences = result["sequences"]!.AsArray();
        // Python sorts paths case-insensitively on Windows and by code point elsewhere, where "__macosx" comes last.
        Assert.Equal(
            OperatingSystem.IsWindows() ? ["Lower", "Jingle Bells", "Top Level"] : ["Jingle Bells", "Top Level", "Lower"],
            sequences.Select(s => (string?)s!["name"]));
        Assert.Equal(jingle, (string?)sequences.Single(s => (string?)s!["name"] == "Jingle Bells")!["path"]);
    }

    [Fact]
    public void InspectSequenceFindsNestedSequenceAndSummarisesIt()
    {
        var tools = Tools();
        Write(Path.Combine("Songs", "Jingle Bells.xsq"), """
            <xsequence>
              <head><version>2024.01</version><song>  Jingle Bells  </song><artist/><sequenceDuration>12.5</sequenceDuration>
                <sequenceTiming> </sequenceTiming><mediaFile>a<!-- c -->b</mediaFile></head>
              <ColorPalettes><ColorPalette>x</ColorPalette><ColorPalette>y</ColorPalette></ColorPalettes>
              <EffectDB><Effect>a</Effect></EffectDB>
              <ElementEffects>
                <Element type="model" name="Arch"><EffectLayer>
                  <Effect name="On" startTime="0" endTime="500" palette="0"/>
                  <Effect name="Bars" startTime="500" endTime="1000"/>
                </EffectLayer><EffectLayer><Effect name="On" startTime="1000" endTime="1500"/></EffectLayer></Element>
                <Element type="timing" name="Beats"/>
              </ElementEffects>
            </xsequence>
            """);

        var r = tools.InspectSequence("Jingle Bells");

        Assert.Equal("Jingle Bells.xsq", (string?)r["file_name"]);
        Assert.Equal("Jingle Bells", (string?)r["song"]);
        Assert.Equal("", (string?)r["artist"]);
        Assert.Equal("", (string?)r["timing"]); // white space only isn't missing: it strips to ""
        Assert.Equal("ab", (string?)r["media_file"]);
        Assert.Equal(12.5, (double?)r["duration_seconds"]);
        Assert.Equal("", (string?)r["sequence_type"]);
        Assert.Equal(2, (int?)r["palette_count"]);
        Assert.Equal(1, (int?)r["effect_db_count"]);
        Assert.Equal(2, (int?)r["model_count"]);
        Assert.Equal(3, (int?)r["total_effect_placements"]);
        Assert.Equal(["Bars", "On"], r["effect_types_used"]!.AsArray().Select(t => (string?)t));
        var arch = Assert.Single(r["models_with_effects"]!.AsArray())!;
        Assert.Equal("Arch", (string?)arch["model_name"]);
        Assert.Equal(3, (int?)arch["effect_count"]);
        Assert.Equal(1500, (long?)arch["effects"]![2]!["end_time_ms"]);
        Assert.Equal("0", (string?)arch["effects"]![0]!["palette_ref"]);
        Assert.Equal(
            ["file_name", "version", "song", "artist", "album", "media_file", "duration_seconds", "timing", "sequence_type",
             "palette_count", "effect_db_count", "model_count", "total_effect_placements", "models_with_effects",
             "effect_types_used"],
            r.Select(p => p.Key));
    }

    [Fact]
    public void InspectSequenceErrors()
    {
        var tools = Tools();
        Assert.Equal("Sequence not found: Nope", (string?)tools.InspectSequence("Nope")["error"]);

        var bad = Write("Bad.xsq", "<xsequence><head>");
        Assert.StartsWith($"Failed to parse {bad}: ", (string?)tools.InspectSequence("Bad")["error"]);

        Write("Times.xsq", """<xsequence><ElementEffects><E><L><Effect startTime="1.5"/></L></E></ElementEffects></xsequence>""");
        var ex = Assert.Throws<McpException>(() => tools.InspectSequence("Times"));
        Assert.Equal("invalid literal for int() with base 10: '1.5'", ex.Message);
    }

    [Fact]
    public void ShowToolsNeedAnActiveShow()
    {
        var tools = new ShowTools(new ConfigStore(Path.Combine(_root, "config"), []));

        foreach (var result in new[] { tools.ListModels(), tools.ListControllers(), tools.ListSequences() })
        {
            Assert.Equal("No active show folder configured.", (string?)result["error"]);
            Assert.NotNull(result["action_required"]);
        }

        Assert.Equal("No active show configured", (string?)tools.InspectSequence("x")["error"]);
    }

    [Fact]
    public void ListModelsAndControllersShape()
    {
        var tools = Tools();
        Write(ShowReader.RgbEffectsFile, """<xrgb><models><model name="A" DisplayAs="Arches" parm1="2" parm2="25"/></models></xrgb>""");

        var models = tools.ListModels();
        Assert.Equal(["show", "model_count", "models"], models.Select(p => p.Key));
        Assert.Equal(
            ["name", "display_as", "controller", "pixel_count", "string_type", "submodels", "face_definitions"],
            models["models"]![0]!.AsObject().Select(p => p.Key));
        Assert.Equal(50, (long?)models["models"]![0]!["pixel_count"]);

        var controllers = tools.ListControllers();
        Assert.Equal(["show", "controller_count", "controllers"], controllers.Select(p => p.Key));
        Assert.Equal(0, (int?)controllers["controller_count"]);

        Write(ShowReader.RgbEffectsFile, "<xrgb><models>");
        Assert.Throws<McpException>(() => tools.ListModels());
    }

    // Upstream's test_submodels_are_listed_under_their_parents.
    [Fact]
    public void SubmodelsAreListedUnderTheirParents()
    {
        var tools = Tools();
        Write(ShowReader.RgbEffectsFile,
            """<xrgb><models><model name="Snowflake"><subModel name="Arm 1"/><subModel name="Ring 1"/><subModel/>"""
            + """<strandNames name="strands"/><nodeNames name="nodes"/><faceInfo Name="Singing"/><ControllerConnection/></model>"""
            + """<model name="Window"><subModel name="Frame"/></model><model name="Empty"/></models></xrgb>""");

        var result = tools.ListModels();

        Assert.Equal(3, (int?)result["model_count"]);
        Assert.Equal(
            """[[{"name":"Arm 1","parent":"Snowflake"},{"name":"Ring 1","parent":"Snowflake"}],[{"name":"Frame","parent":"Window"}],[]]""",
            new JsonArray([.. result["models"]!.AsArray().Select(m => m!["submodels"]!.DeepClone())]).ToJsonString());
        Assert.Equal("""["Singing"]""", result["models"]![0]!["face_definitions"]!.ToJsonString());
    }

    [Fact]
    public void ListEffectsMatchesUpstreamLibrary()
    {
        var effects = new ShowTools(new ConfigStore(Path.Combine(_root, "config"), [])).ListEffects()["effects"]!.AsArray();

        Assert.Equal(23, effects.Count);
        var on = effects[0]!.AsObject();
        Assert.Equal(["name", "description", "best_for", "musical_use", "default_settings"], on.Select(p => p.Key));
        Assert.Equal("Solid color fill — static on state", (string?)on["description"]);
        Assert.Empty(on["default_settings"]!.AsObject());
        Assert.Equal("Galaxy", (string?)effects[22]!["name"]);
        Assert.Equal(["ColorWash", "Twinkle", "On", "Shimmer"], EffectLibrary.ForModel("unknown"));
    }

    [Theory]
    [InlineData("12", 12L)]
    [InlineData(" -7\t", -7L)]
    [InlineData("+1_000", 1000L)]
    [InlineData("\u001c5\u3000", 5L)]
    [InlineData("𝟑", 3L)]
    [InlineData("", null)]
    [InlineData("1_", null)]
    [InlineData("_1", null)]
    [InlineData("1.0", null)]
    [InlineData("0x10", null)]
    [InlineData("99999999999999999999", null)]
    public void PythonInt(string text, long? expected)
    {
        bool ok = PythonText.TryParseInt(text, out var value);
        Assert.Equal(expected.HasValue, ok);
        if (ok)
        {
            Assert.Equal(expected, value);
        }
    }

    [Theory]
    [InlineData("12.5", 12.5)]
    [InlineData(" 1. ", 1.0)]
    [InlineData(".5", 0.5)]
    [InlineData("1_0.2_5e1", 102.5)]
    [InlineData("-3E-1", -0.3)]
    [InlineData("inf", null)]
    [InlineData("nan", null)]
    [InlineData("1e400", null)]
    [InlineData(".", null)]
    [InlineData("1._5", null)]
    [InlineData("1,5", null)]
    public void PythonFloat(string text, double? expected)
    {
        bool ok = PythonText.TryParseFloat(text, out var value);
        Assert.Equal(expected.HasValue, ok);
        if (ok)
        {
            Assert.Equal(expected!.Value, value, 12);
        }
    }

    [Theory]
    [InlineData(@"C:\a b\x.xsq", @"C:\a\x.xsq", 1)] // component by component: "a" sorts before "a b"
    [InlineData(@"C:\B.xsq", @"C:\a.xsq", 1)] // lower-cased on Windows
    [InlineData(@"C:\a", @"C:\a\b", -1)]
    public void WindowsPathOrder(string a, string b, int sign) =>
        Assert.Equal(sign, Math.Sign(PythonPath.Compare(a, b, windows: true)));

    [Theory]
    [InlineData(@"D:\show", "x.xsq", @"D:\show\x.xsq")]
    [InlineData(@"D:\show", @"sub/x.xsq", @"D:\show\sub\x.xsq")]
    [InlineData(@"D:\show", @"C:\x.xsq", @"C:\x.xsq")]
    [InlineData(@"D:\show", @"\x.xsq", @"D:\x.xsq")]
    [InlineData(@"\\srv\share\show", @"\x.xsq", @"\\srv\share\x.xsq")]
    [InlineData(@"D:\", "x.xsq", @"D:\x.xsq")]
    public void WindowsJoin(string left, string right, string expected) =>
        Assert.Equal(expected, PythonPath.Join(left, right, windows: true));

    [Theory]
    [InlineData("Song.xsq", "Song")]
    [InlineData("a.b.xsq", "a.b")]
    [InlineData(".xsq", ".xsq")]
    [InlineData("name.", "name.")]
    public void Stem(string name, string expected) => Assert.Equal(expected, PythonPath.Stem(Path.Combine("s", name)));

    [Fact]
    public void CodePointOrderPutsAstralAfterPrivateUse() =>
        Assert.True(PythonText.CompareCodePoints("\U0001F600", "\uE000") > 0);
}
