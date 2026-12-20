using System.Text.Json.Nodes;
using XLightsMcp.Audio.Caching;
using XLightsMcp.Config;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

public sealed class ShowToolsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"xlights-mcp-config-{Guid.NewGuid():N}");

    private string ConfigDir => Path.Combine(_root, "config");
    private string ShowsRoot => Path.Combine(_root, "shows");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string MakeShow(string name, bool withRgbEffects = true)
    {
        var folder = Path.Combine(ShowsRoot, name);
        Directory.CreateDirectory(folder);
        if (withRgbEffects)
        {
            File.WriteAllText(Path.Combine(folder, ConfigStore.RgbEffectsFile), "<xrgb/>");
        }

        return folder;
    }

    private ConfigStore Store() => new(ConfigDir, [ShowsRoot]);

    private JsonObject ReadConfigFile() => JsonNode.Parse(File.ReadAllText(Path.Combine(ConfigDir, "config.json")))!.AsObject();

    [Fact]
    public void FirstRunDetectsShowFoldersAndOffersThem()
    {
        var christmas = MakeShow("Christmas");
        MakeShow("Scratch", withRgbEffects: false);

        var result = new ShowTools(Store()).ListShows();

        Assert.Equal("setup_required", (string?)result["status"]);
        var detected = result["detected_folders"]!.AsObject();
        Assert.Single(detected);
        Assert.Equal(christmas, (string?)detected["christmas"]);
        Assert.Contains("add_show_folder", (string?)result["action_required"]);

        // Saved, so a later process sees the same offer.
        Assert.Equal(christmas, (string?)ReadConfigFile()["detected_folders"]!["christmas"]);
    }

    [Fact]
    public void NothingDetectedAsksForAPath()
    {
        var result = new ShowTools(Store()).ListShows();

        Assert.Equal("No xLights show folders found.", (string?)result["error"]);
        Assert.StartsWith("Ask the user for the full path", (string?)result["action_required"]);
    }

    [Fact]
    public void ConfigFileHasUpstreamShape()
    {
        _ = Store().Current;
        var json = ReadConfigFile();

        Assert.Equal(["show_folders", "active_show", "detected_folders", "fpp", "audio"], json.Select(p => p.Key));
        Assert.Equal(["host", "port", "timeout", "username", "password"], json["fpp"]!.AsObject().Select(p => p.Key));
        Assert.Equal(
            ["cache_dir", "demucs_model", "sample_rate", "frame_rate_ms", "use_madmom", "enable_stems"],
            json["audio"]!.AsObject().Select(p => p.Key));
        Assert.Equal("fpp.local", (string?)json["fpp"]!["host"]);
        Assert.Equal(22050, (int?)json["audio"]!["sample_rate"]);
        Assert.Equal(ConfigStore.DefaultCacheDirectory(), (string?)json["audio"]!["cache_dir"]);
    }

    [Fact]
    public void AddShowFolderRejectsBadPaths()
    {
        var tools = new ShowTools(Store());
        var missing = Path.Combine(ShowsRoot, "nope");
        Assert.Equal($"Path does not exist: {missing}", (string?)tools.AddShowFolder(missing)["error"]);

        Directory.CreateDirectory(ShowsRoot);
        var file = Path.Combine(ShowsRoot, "file.txt");
        File.WriteAllText(file, "x");
        Assert.Equal($"Path is not a directory: {file}", (string?)tools.AddShowFolder(file)["error"]);

        var empty = MakeShow("Empty", withRgbEffects: false);
        var result = tools.AddShowFolder(empty);
        Assert.Equal($"Not a valid xLights show folder (missing xlights_rgbeffects.xml): {empty}", (string?)result["error"]);
        Assert.NotNull(result["hint"]);
    }

    [Fact]
    public void AddShowFolderSavesAndActivatesTheFirstShow()
    {
        var christmas = MakeShow("Christmas");
        var halloween = MakeShow("Halloween");
        var tools = new ShowTools(Store());

        var first = tools.AddShowFolder(christmas + Path.DirectorySeparatorChar);
        Assert.True((bool?)first["success"]);
        Assert.Equal("christmas", (string?)first["show_name"]);
        Assert.Equal(christmas, (string?)first["path"]);
        Assert.True((bool?)first["active"]);

        var second = tools.AddShowFolder(halloween, "spooky");
        Assert.Equal("spooky", (string?)second["show_name"]);
        Assert.False((bool?)second["active"]);

        var saved = ReadConfigFile();
        Assert.Equal("christmas", (string?)saved["active_show"]);
        Assert.Equal(halloween, (string?)saved["show_folders"]!["spooky"]);
        Assert.Empty(saved["detected_folders"]!.AsObject());

        // A new process reads the saved file.
        var listed = new ShowTools(Store()).ListShows();
        Assert.Equal("christmas", (string?)listed["active"]);
        Assert.True((bool?)listed["shows"]!["christmas"]!["active"]);
        Assert.False((bool?)listed["shows"]!["spooky"]!["active"]);
        Assert.True((bool?)listed["shows"]!["spooky"]!["exists"]);
    }

    [Fact]
    public void SwitchShow()
    {
        var tools = new ShowTools(Store());
        tools.AddShowFolder(MakeShow("Christmas"));
        var halloween = MakeShow("Halloween");
        tools.AddShowFolder(halloween);

        Assert.Equal(
            "Unknown show 'easter'. Available: ['christmas', 'halloween']",
            (string?)tools.SwitchShow(show_name: "easter")["error"]);

        var result = tools.SwitchShow(show_name: "halloween");
        Assert.Equal("halloween", (string?)result["active_show"]);
        Assert.Equal(halloween, (string?)result["path"]);
        Assert.Equal("halloween", (string?)ReadConfigFile()["active_show"]);
    }

    [Theory]
    [InlineData(new string[0], "[]")]
    [InlineData(new[] { "a", "b" }, "['a', 'b']")]
    [InlineData(new[] { "it's" }, "[\"it's\"]")]
    [InlineData(new[] { "it's \"x\"" }, "['it\\'s \"x\"']")]
    [InlineData(new[] { @"c:\x" }, @"['c:\\x']")]
    public void PythonListMatchesRepr(string[] items, string expected) =>
        Assert.Equal(expected, ShowTools.PythonList(items));

    [Fact]
    public void RedetectsWhenNoConfiguredShowExists()
    {
        var gone = MakeShow("Old");
        var tools = new ShowTools(Store());
        tools.AddShowFolder(gone);
        Directory.Delete(gone, recursive: true);
        var current = MakeShow("New");

        var result = new ShowTools(Store()).ListShows();

        Assert.Equal("setup_required", (string?)result["status"]);
        Assert.Equal(current, (string?)result["detected_folders"]!["new"]);
        var saved = ReadConfigFile();
        Assert.Empty(saved["show_folders"]!.AsObject());
        Assert.Equal("", (string?)saved["active_show"]);
    }

    [Fact]
    public void InvalidConfigThrowsAndIsLeftAlone()
    {
        Directory.CreateDirectory(ConfigDir);
        var path = Path.Combine(ConfigDir, "config.json");
        File.WriteAllText(path, "{ not json");

        Assert.Throws<InvalidDataException>(() => Store().Current);
        Assert.Equal("{ not json", File.ReadAllText(path));
    }

    [Fact]
    public void ReadsUpstreamConfigWithMissingSections()
    {
        var show = MakeShow("Xmas");
        Directory.CreateDirectory(ConfigDir);
        File.WriteAllText(
            Path.Combine(ConfigDir, "config.json"),
            $$"""{"show_folders": {"xmas": {{System.Text.Json.JsonSerializer.Serialize(show)}}}, "active_show": "xmas"}""");

        var config = Store().Current;

        Assert.Equal(show, config.ActiveShowPath);
        Assert.Equal(80, config.Fpp.Port);
        Assert.Equal(25, config.Audio.FrameRateMs);
    }

    [Fact]
    public void CacheDirectoryPriority()
    {
        const string variable = "XLIGHTS_MCP_NET_CACHE_DIR";
        var before = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, null);
            Assert.Equal(ConfigStore.DefaultCacheDirectory(), AnalysisCache.ResolveDirectory(null));
            Assert.Equal(ConfigStore.DefaultCacheDirectory(), AnalysisCache.ResolveDirectory(" "));
            Assert.Equal(PythonPath.Expand("~/cache"), AnalysisCache.ResolveDirectory("~/cache"));

            Environment.SetEnvironmentVariable(variable, _root);
            Assert.Equal(_root, AnalysisCache.ResolveDirectory("~/cache"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, before);
        }
    }
}
