using ModelContextProtocol;
using XLightsMcp.Remap;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// Upstream's tests/test_remapper_models.py, and pydantic 2.14's error text as upstream's models give it (checked against
/// upstream with pydantic 2.14.3). RemapRequest isn't ported: upstream's server never uses it.
/// </summary>
public sealed class RemapModelsTests
{
    private const string Link = "    For further information visit https://errors.pydantic.dev/2.14/v/value_error";

    private static string Error(Action create) => Assert.Throws<McpException>(create).Message;

    // --- MatchCandidate ---

    [Fact]
    public void DerivedNormalizedName() =>
        Assert.Equal("mega tree", MatchCandidate.Create("  Mega Tree  ", "user").NormalizedName);

    [Theory]
    [InlineData("Snowflake Left 1", "snowflake")]
    [InlineData("  MEGA-Tree_02 (big)  ", "mega|tree_02|big")]
    [InlineData("Café\u0301 Ärch", "café|ärch")]
    [InlineData("İstanbul top", "i|stanbul")]
    [InlineData("a.b,c;d  e", "b|c|d|e")]
    public void DerivedNameTokens(string name, string tokens) =>
        Assert.Equal(tokens.Split('|'), MatchCandidate.Create(name, "imported").NameTokens);

    [Fact]
    public void SingingDerivedFromFaceDefinitions() =>
        Assert.True(MatchCandidate.Create("Snowman", "user", faceDefinitions: ["Singing Face"]).IsSinging);

    [Fact]
    public void Defaults()
    {
        var candidate = MatchCandidate.Create("All Arches", "user", isGroup: true);
        Assert.True(candidate.IsGroup);
        Assert.Equal(0, candidate.PixelCount);
        Assert.False(candidate.IsSinging);
    }

    [Fact]
    public void BlankName() => Assert.Equal(
        "1 validation error for MatchCandidate\nname\n  Value error, name must be non-empty [type=value_error, input_value='', input_type=str]\n" + Link,
        Error(() => MatchCandidate.Create("", "user")));

    [Fact]
    public void LongInputsAreShortened()
    {
        Assert.Equal(
            "1 validation error for MatchCandidate\nname\n  Value error, name must be non-empty [type=value_error, input_value='" +
            new string(' ', 24) + "..." + new string(' ', 23) + "', input_type=str]\n" + Link,
            Error(() => MatchCandidate.Create(new string(' ', 60), "user")));
        Assert.Equal(
            "1 validation error for MatchCandidate\nname\n  Value error, name must be non-empty [type=value_error, input_value='\\u3000\\u3000\\u3000\\u3000...t\\t\\t\\t\\t\\t\\t\\t\\t\\t\\t\\t', input_type=str]\n" + Link,
            Error(() => MatchCandidate.Create(new string('\u3000', 30) + new string('\t', 30), "user")));
    }

    [Fact]
    public void TwoErrors() => Assert.Equal(
        "2 validation errors for MatchCandidate\nname\n  Value error, name must be non-empty [type=value_error, input_value=' ', input_type=str]\n" + Link +
        "\npixel_count\n  Value error, pixel_count must be >= 0 [type=value_error, input_value=-5, input_type=int]\n" + Link,
        Error(() => MatchCandidate.Create(" ", "user", pixelCount: -5)));

    // --- ModelMapping ---

    [Fact]
    public void ExactNameNeedsNoPixelRatio() =>
        Assert.Null(ModelMapping.Create("Mega Tree", "Mega Tree", MatchRule.ExactName).PixelRatio);

    [Fact]
    public void FieldErrors()
    {
        Assert.Equal(
            "3 validation errors for ModelMapping\nimported_name\n  Value error, name must be non-empty [type=value_error, input_value='', input_type=str]\n" + Link +
            "\nuser_name\n  Value error, name must be non-empty [type=value_error, input_value=' ', input_type=str]\n" + Link +
            "\npixel_ratio\n  Value error, pixel_ratio must be between 0.0 and 1.0 [type=value_error, input_value=1e+16, input_type=float]\n" + Link,
            Error(() => ModelMapping.Create("", " ", MatchRule.ExactName, confidence: 1e-5, pixelRatio: 1e16)));
        Assert.Equal(
            "2 validation errors for ModelMapping\nconfidence\n  Value error, confidence must be between 0.0 and 1.0 [type=value_error, input_value=nan, input_type=float]\n" + Link +
            "\npixel_ratio\n  Value error, pixel_ratio must be between 0.0 and 1.0 [type=value_error, input_value=-0.0001, input_type=float]\n" + Link,
            Error(() => ModelMapping.Create("a", "b", MatchRule.ExactName, confidence: double.NaN, pixelRatio: -0.0001)));
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(-0.1)]
    public void ConfidenceRange(double confidence) =>
        Assert.Contains("between 0.0 and 1.0", Error(() => ModelMapping.Create("A", "B", MatchRule.ExactName, confidence)));

    [Theory]
    [InlineData(MatchRule.ModelType)]
    [InlineData(MatchRule.SimilarProp)]
    [InlineData(MatchRule.PixelCountFallback)]
    public void PixelRatioRequired(string rule) =>
        Assert.Contains($"pixel_ratio is required for rule {rule}", Error(() => ModelMapping.Create("A", "B", rule, 0.8)));

    [Fact]
    public void SharedTokens() => Assert.Equal(["snowflake"],
        ModelMapping.Create("Snowflake Left", "Large Snowflake", MatchRule.SimilarWord, 0.8, sharedTokens: ["snowflake"]).SharedTokens);

    // --- MappingReport ---

    private static MappingReport Report(int matched, int imported, long distribution, int mappings = 1) => new MappingReport
    {
        Mappings = [.. Enumerable.Repeat(ModelMapping.Create("A", "B", MatchRule.ExactName), mappings)],
        TotalImportedModels = imported,
        TotalUserModels = 1,
        TotalMatched = matched,
        MatchRuleDistribution = distribution == 0 ? [] : new() { [MatchRule.ExactName] = distribution },
    }.Validated();

    [Fact]
    public void ValidReport()
    {
        var report = new MappingReport
        {
            Mappings = [ModelMapping.Create("A", "B", MatchRule.ExactName)],
            UnmatchedImported = [new UnmatchedModel { Name = "C", Source = "imported", Reason = "No match" }],
            TotalImportedModels = 2,
            TotalUserModels = 1,
            TotalMatched = 1,
            MatchRuleDistribution = new() { [MatchRule.ExactName] = 1 },
            ImportedSource = "/test.xsq",
        }.Validated();
        Assert.Equal(1, report.TotalMatched);
        Assert.Equal(0, Report(0, 0, 0, mappings: 0).TotalMatched);
    }

    [Fact]
    public void ReportInvariants()
    {
        Assert.Contains("total_matched (1) must equal len(mappings) (0)", Error(() => Report(1, 0, 0, mappings: 0)));
        Assert.Contains("total_imported_models", Error(() => Report(1, 5, 1)));
        Assert.Contains("match_rule_distribution sum", Error(() => Report(1, 1, 2)));
    }

    // --- the rest ---

    [Fact]
    public void Results()
    {
        Assert.Null(new RemapResult(true, "/out.xsq").Error);
        Assert.Null(RemapResult.Failure("File not found").MappingReport);
    }

    [Fact]
    public void SequenceDataDefaults()
    {
        var data = new ImportedSequenceData { FileName = "test.xsq" };
        Assert.Equal("", data.SongTitle);
        Assert.Empty(data.ModelNames);
        Assert.Equal(0, data.DurationMs);
    }

    // --- Python text rules the models rely on ---

    [Theory]
    [InlineData("  Mega Tree  ", "  mega tree  ")]
    [InlineData("İ", "i\u0307")]
    [InlineData("ΣΑΣ", "σας")]
    [InlineData("Σ", "σ")]
    [InlineData("ΑΣ.", "ας.")]
    [InlineData("ΑΣ'Α", "ασ'α")]
    [InlineData("ΑΣ\u0301", "ας\u0301")]
    [InlineData("1Σ", "1σ")]
    public void Lower(string text, string lower) => Assert.Equal(lower, PythonText.Lower(text));

    [Theory]
    [InlineData(1.0, "1.0")]
    [InlineData(0.1, "0.1")]
    [InlineData(1e-5, "1e-05")]
    [InlineData(0.0001, "0.0001")]
    [InlineData(1e16, "1e+16")]
    [InlineData(1234567890123456.0, "1234567890123456.0")]
    [InlineData(-0.0, "-0.0")]
    [InlineData(double.NaN, "nan")]
    [InlineData(double.NegativeInfinity, "-inf")]
    public void ReprFloat(double value, string repr) => Assert.Equal(repr, PythonText.ReprFloat(value));

    [Theory]
    [InlineData("a.xsq", ".xsq")]
    [InlineData("a.tar.gz", ".gz")]
    [InlineData(".xsq", "")]
    [InlineData("a.", "")]
    [InlineData("a. ", ". ")]
    [InlineData("noext", "")]
    public void Suffix(string name, string suffix) => Assert.Equal(suffix, PythonPath.Suffix(name));

    [Theory]
    [InlineData("a/b/c", "a|b|c")]
    [InlineData("a//b/./c/", "a|b|c")]
    [InlineData("/a", "/|a")]
    [InlineData("//a", "//|a")]
    [InlineData("///a", "/|a")]
    [InlineData("../a", "..|a")]
    public void PosixParts(string path, string parts) => Assert.Equal(parts.Split('|'), PythonPath.PosixParts(path));
}
