using System.Text.Json;
using System.Text.Json.Nodes;
using XLightsMcp.Remap;
using XLightsMcp.Show;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// Upstream's tests/test_matcher.py, and the matcher replayed against upstream's reports for the cases in
/// Fixtures/remap/matcher.json (made by tools/remap_oracle.py: hand-made cases, then 300 seeded random ones).
/// </summary>
public sealed class RemapMatcherTests
{
    private static MatchCandidate Candidate(
        string name, string source = "imported", long pixelCount = 0, long? effectCount = null, string displayAs = "",
        bool isSinging = false, bool isGroup = false, IReadOnlyList<string>? faces = null) =>
        MatchCandidate.Create(name, source, pixelCount, effectCount, displayAs, isGroup, isSinging, faces);

    private static Pool Pool(params MatchCandidate[] candidates) => ModelMatcher.ToPool(candidates);

    private static LightModel Light(string name, string displayAs = "", long pixels = 0, IReadOnlyList<string>? faces = null) =>
        new(name, displayAs, "", pixels, "RGB Nodes", [], faces ?? []);

    private static KeyValuePair<string, string>[] Overrides(params (string Imported, string User)[] pairs) =>
        [.. pairs.Select(p => KeyValuePair.Create(p.Imported, p.User))];

    // --- pixel_counts_compatible ---

    [Theory]
    [InlineData(100, 100, 0.70, true)]
    [InlineData(80, 100, 0.70, true)]
    [InlineData(50, 100, 0.70, false)]
    [InlineData(70, 100, 0.70, true)]
    [InlineData(0, 100, 0.70, false)]
    [InlineData(100, 0, 0.70, false)]
    [InlineData(0, 0, 0.70, false)]
    [InlineData(50, 100, 0.50, true)]
    public void PixelCountsCompatible(long a, long b, double threshold, bool expected) =>
        Assert.Equal(expected, ModelMatcher.PixelCountsCompatible(a, b, threshold));

    // --- build_candidates ---

    [Fact]
    public void CandidatesFromUserShow()
    {
        var candidates = ModelMatcher.CandidatesFromUserShow(
            [Light("Mega Tree", "Tree", 1000)], [new ModelGroup("All Arches", ["Arch 1"], "", "")]);
        Assert.Equal(2, candidates.Count);
        Assert.Equal("user", candidates[0].Source);
        Assert.True(candidates[1].IsGroup);
    }

    [Fact]
    public void CandidatesFromImport()
    {
        var plain = ModelMatcher.CandidatesFromImport(["A", "B"]);
        Assert.Equal(2, plain.Count);
        Assert.Equal(0, plain[0].PixelCount);

        var enriched = ModelMatcher.CandidatesFromImport(["A"], [new ImportedModelMeta { Name = "A", DisplayAs = "Tree", PixelCount = 500 }]);
        Assert.Equal(500, enriched[0].PixelCount);
        Assert.Equal("Tree", enriched[0].DisplayAs);
    }

    // --- priority 1: exact name ---

    [Theory]
    [InlineData("mega tree", "Mega Tree", 1)]
    [InlineData("  Arch Left  ", "Arch Left", 1)]
    [InlineData("Mega Tree", "Big Tree", 0)]
    public void ExactName(string imported, string user, int matches)
    {
        var mappings = ModelMatcher.MatchExactName(Pool(Candidate(imported)), Pool(Candidate(user, "user")));
        Assert.Equal(matches, mappings.Count);
        Assert.All(mappings, m => Assert.Equal(MatchRule.ExactName, m.Rule));
    }

    [Fact]
    public void ExactNameReducesPools()
    {
        var imported = Pool(Candidate("A"), Candidate("B"));
        var user = Pool(Candidate("A", "user"), Candidate("C", "user"));
        ModelMatcher.MatchExactName(imported, user);
        Assert.Equal(["B"], imported.Keys);
        Assert.Equal(["C"], user.Keys);
    }

    [Fact]
    public void ExactNameWithinOnePoolIgnoresSinging() => Assert.Single(ModelMatcher.MatchExactName(
        Pool(Candidate("Snowman", isSinging: true)), Pool(Candidate("Snowman", "user"))));

    // --- priority 2: similar word ---

    [Theory]
    [InlineData("Snowflake Left", "Large Snowflake", 1)]
    [InlineData("Something Left", "Other Left", 0)] // "left" is a filler word
    [InlineData("Alpha", "Beta", 0)]
    public void SimilarWord(string imported, string user, int matches)
    {
        var mappings = ModelMatcher.MatchSimilarWord(Pool(Candidate(imported)), Pool(Candidate(user, "user")));
        Assert.Equal(matches, mappings.Count);
        Assert.All(mappings, m => Assert.Contains("snowflake", m.SharedTokens));
    }

    // --- priority 3: model type ---

    [Theory]
    [InlineData("Arches", 90, 1)]
    [InlineData("Arches", 10, 0)]
    public void ModelType(string displayAs, long userPixels, int matches)
    {
        var mappings = ModelMatcher.MatchModelType(
            Pool(Candidate("X", pixelCount: 100, displayAs: "Arches")), Pool(Candidate("Y", "user", userPixels, displayAs: displayAs)));
        Assert.Equal(matches, mappings.Count);
        Assert.All(mappings, m => Assert.Equal(MatchRule.ModelType, m.Rule));
    }

    [Fact]
    public void ModelTypeNeedsImportedTypes() => Assert.Empty(ModelMatcher.MatchModelType(
        Pool(Candidate("X")), Pool(Candidate("Y", "user", displayAs: "Arches"))));

    // --- priority 4: similar prop (never reached through match_models: similar word pairs these first) ---

    [Theory]
    [InlineData(90, 1)]
    [InlineData(10, 0)]
    public void SimilarProp(long userPixels, int matches)
    {
        var mappings = ModelMatcher.MatchSimilarProp(
            Pool(Candidate("My Snowflake", pixelCount: 100)), Pool(Candidate("Big Snowflake", "user", userPixels)));
        Assert.Equal(matches, mappings.Count);
        Assert.All(mappings, m =>
        {
            Assert.Equal(["snowflake"], m.SharedTokens);
            Assert.Equal("Shared prop word(s): snowflake, pixel ratio 100/90=0.90", m.Notes);
            Assert.Equal(0.9, m.PixelRatio);
        });
    }

    // --- priority 5: pixel count fallback ---

    [Fact]
    public void FallbackPicksTheClosestPixelCount()
    {
        var mappings = ModelMatcher.MatchPixelCountFallback(
            Pool(Candidate("A", pixelCount: 100)), Pool(Candidate("X", "user", 95), Candidate("Y", "user", 80)));
        Assert.Equal("X", Assert.Single(mappings).UserName);
    }

    [Theory]
    [InlineData(100, 10)]
    [InlineData(0, 100)]
    public void FallbackNeedsCompatibleCounts(long importedPixels, long userPixels) => Assert.Empty(
        ModelMatcher.MatchPixelCountFallback(Pool(Candidate("A", pixelCount: importedPixels)), Pool(Candidate("X", "user", userPixels))));

    [Fact]
    public void FallbackUsesWhatEarlierRulesLeft()
    {
        var imported = Pool(Candidate("A", pixelCount: 100));
        var user = Pool(Candidate("X", "user", 95));
        ModelMatcher.MatchExactName(imported, user);
        Assert.Single(imported);
        Assert.Single(ModelMatcher.MatchPixelCountFallback(imported, user));
    }

    // --- manual overrides ---

    [Fact]
    public void ValidOverride()
    {
        var imported = Pool(Candidate("Their Tree"));
        var user = Pool(Candidate("My Tree", "user"));
        var (mappings, _) = ModelMatcher.ApplyOverrides(Overrides(("Their Tree", "My Tree")), imported, user);
        Assert.Equal(MatchRule.ManualOverride, Assert.Single(mappings).Rule);
        Assert.Empty(imported);
        Assert.Empty(user);
    }

    [Theory]
    [InlineData("Nonexistent", "B", "Override ignored: imported model 'Nonexistent' not found in sequence")]
    [InlineData("A", "Nonexistent", "Override ignored: user model 'Nonexistent' not found in show")]
    public void InvalidOverride(string importedName, string userName, string warning)
    {
        var (mappings, warnings) = ModelMatcher.ApplyOverrides(
            Overrides((importedName, userName)), Pool(Candidate("A")), Pool(Candidate("B", "user")));
        Assert.Empty(mappings);
        Assert.Equal([warning], warnings);
    }

    [Fact]
    public void OverrideComesBeforeAutomaticMatching()
    {
        var imported = Pool(Candidate("A"), Candidate("B"));
        var user = Pool(Candidate("X", "user"), Candidate("Y", "user"));
        Assert.Single(ModelMatcher.ApplyOverrides(Overrides(("A", "X")), imported, user).Mappings);
        Assert.DoesNotContain("A", imported.Keys);
        Assert.DoesNotContain("X", user.Keys);
    }

    // --- match_models ---

    [Fact]
    public void BasicExactMatch()
    {
        var report = ModelMatcher.MatchModels([Candidate("Mega Tree")], [Candidate("Mega Tree", "user")]);
        Assert.Equal(1, report.TotalMatched);
        Assert.Equal(MatchRule.ExactName, report.Mappings[0].Rule);
    }

    [Fact]
    public void PrefersPopulatedSourceAndSkipsEmptySource()
    {
        var report = ModelMatcher.MatchModels(
            [
                Candidate("Candy Cane", pixelCount: 99, effectCount: 0, displayAs: "Custom"),
                Candidate("Candy Cane Group", pixelCount: 99, effectCount: 1, displayAs: "Custom"),
                Candidate("Candy Cane Prop", pixelCount: 99, effectCount: 20, displayAs: "Custom"),
            ],
            [Candidate("Candy Cane", "user", 99, displayAs: "Custom")]);
        Assert.Equal([("Candy Cane Prop", "Candy Cane")], report.Mappings.Select(m => (m.ImportedName, m.UserName)));
        Assert.Equal(["Candy Cane", "Candy Cane Group"], report.UnmatchedImported.Select(m => m.Name).Order());
    }

    [Fact]
    public void OverrideCanMapAnEmptySource()
    {
        var report = ModelMatcher.MatchModels(
            [Candidate("Empty Source", effectCount: 0)], [Candidate("Target", "user")],
            overrides: Overrides(("Empty Source", "Target")));
        Assert.Equal(1, report.TotalMatched);
        Assert.Equal(MatchRule.ManualOverride, report.Mappings[0].Rule);
    }

    [Fact]
    public void SingingModelsOnlyMatchSingingModels() => Assert.Equal(0, ModelMatcher.MatchModels(
        [Candidate("Snowman", isSinging: true, faces: ["Face"])], [Candidate("Snowman", "user")]).TotalMatched);

    [Fact]
    public void OverridesThenExactNames()
    {
        var report = ModelMatcher.MatchModels(
            [Candidate("A"), Candidate("B")], [Candidate("X", "user"), Candidate("B", "user")], overrides: Overrides(("A", "X")));
        Assert.Equal(2, report.TotalMatched);
        Assert.Equal("A", report.Mappings.Single(m => m.Rule == MatchRule.ManualOverride).ImportedName);
    }

    [Fact]
    public void ReportCountsAndReasons()
    {
        var report = ModelMatcher.MatchModels([Candidate("A")], [Candidate("B", "user")]);
        Assert.Equal((1, 1, 0), (report.TotalImportedModels, report.TotalUserModels, report.TotalMatched));
        Assert.Equal("No pixel count data available for matching", Assert.Single(report.UnmatchedImported).Reason);
        Assert.Equal("No imported model matched this user model", Assert.Single(report.UnmatchedUser).Reason);

        var both = ModelMatcher.MatchModels(
            [Candidate("Mega Tree"), Candidate("Arch Left")], [Candidate("Mega Tree", "user"), Candidate("Arch Left", "user")]);
        Assert.Equal(2, both.MatchRuleDistribution[MatchRule.ExactName]);
    }

    // --- Python number rules the matcher relies on ---

    [Theory]
    [InlineData(0.625, 2, 0.62)]
    [InlineData(0.875, 2, 0.88)]
    [InlineData(0.53125, 4, 0.5312)]
    [InlineData(2.675, 2, 2.67)] // just below 2.675 in binary
    [InlineData(0.5, 0, 0.0)]
    [InlineData(1.5, 0, 2.0)]
    public void Round(double value, int digits, double expected) => Assert.Equal(expected, PythonText.Round(value, digits));

    [Theory]
    [InlineData(0.7, "70%")]
    [InlineData(0.705, "70%")]
    [InlineData(0.115, "12%")]
    [InlineData(double.NaN, "nan%")]
    [InlineData(double.PositiveInfinity, "inf%")]
    public void FormatPercent(double value, string expected) => Assert.Equal(expected, PythonText.FormatPercent(value, 0));

    // --- upstream's reports ---

    private static readonly Lazy<JsonArray> Oracle = new(() => JsonNode.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "remap", "matcher.json")))!.AsArray());

    public static TheoryData<int> OracleCases() => [.. Enumerable.Range(0, Oracle.Value.Count)];

    [Theory]
    [MemberData(nameof(OracleCases))]
    public void MatchesUpstream(int index)
    {
        var c = Oracle.Value[index]!;
        static List<string> Strings(JsonNode? node) => [.. node!.AsArray().Select(n => n!.GetValue<string>())];

        var meta = c["imported_meta"] is JsonArray metaArray
            ? metaArray.Select(m => new ImportedModelMeta
            {
                Name = m!["name"]!.GetValue<string>(),
                DisplayAs = m["display_as"]!.GetValue<string>(),
                PixelCount = m["pixel_count"]!.GetValue<long>(),
                FaceDefinitions = Strings(m["face_definitions"]),
                IsGroup = m["is_group"]!.GetValue<bool>(),
                GroupMembers = Strings(m["group_members"]),
            }).ToList()
            : null;
        var effects = c["effect_counts"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<long>());
        var imported = ModelMatcher.CandidatesFromImport(Strings(c["imported_names"]), meta, effects);
        var user = ModelMatcher.CandidatesFromUserShow(
            c["user_models"]!.AsArray().Select(m => Light(
                m!["name"]!.GetValue<string>(), m["display_as"]!.GetValue<string>(), m["pixel_count"]!.GetValue<long>(),
                Strings(m["face_definitions"]))),
            c["user_groups"]!.AsArray().Select(g => new ModelGroup(g!["name"]!.GetValue<string>(), Strings(g["members"]), "", "")));
        var overrides = c["overrides"]!.AsObject().Select(p => KeyValuePair.Create(p.Key, p.Value!.GetValue<string>())).ToList();

        var report = ModelMatcher.MatchModels(imported, user, c["threshold"]!.GetValue<double>(),
            overrides.Count > 0 ? overrides : null);

        var expected = c["report"]!;
        var actual = JsonSerializer.SerializeToNode(report);
        Assert.True(JsonNode.DeepEquals(expected, actual), $"expected {expected.ToJsonString()}\nactual   {actual?.ToJsonString()}");
    }
}
