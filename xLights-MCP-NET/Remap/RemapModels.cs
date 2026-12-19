using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using XLightsMcp.Tools;

namespace XLightsMcp.Remap;

// Upstream's remapper/models.py: the data passed between importer, matcher, generator and the tool. Records keep
// upstream's field order and names, so a result serializes as pydantic's model_dump() does. Validation that upstream
// does in pydantic validators happens in the factory methods, with pydantic's error text.

/// <summary>Which rule produced a model mapping (upstream <c>MatchRule</c>); the values are upstream's strings.</summary>
internal static class MatchRule
{
    public const string ManualOverride = "manual_override";
    public const string ExactName = "exact_name";
    public const string SimilarWord = "similar_word";
    public const string ModelType = "model_type";
    public const string SimilarProp = "similar_prop";
    public const string PixelCountFallback = "pixel_count_fallback";
}

/// <summary>What happened to a file in a zip package (upstream <c>AssetStatus</c>).</summary>
internal static class AssetStatus
{
    public const string Extracted = "extracted";
    public const string AlreadyExists = "already_exists";
    public const string Skipped = "skipped";
}

/// <summary>A model or group that can be matched, on the imported or the user's side (upstream <c>MatchCandidate</c>).</summary>
internal sealed partial record MatchCandidate
{
    /// <summary>Positional words, articles and single digits left out of name tokens (upstream <c>FILLER_WORDS</c>).</summary>
    public static readonly IReadOnlySet<string> FillerWords = new HashSet<string>
    {
        "left", "right", "top", "bottom", "center", "centre", "middle", "upper", "lower", "inner", "outer", "front", "back",
        "a", "an", "the", "of", "and", "for", "with", "in", "on",
        "0", "1", "2", "3", "4", "5", "6", "7", "8", "9",
    };

    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("normalized_name")] public string NormalizedName { get; init; } = "";
    [JsonPropertyName("name_tokens")] public IReadOnlyList<string> NameTokens { get; init; } = [];
    [JsonPropertyName("pixel_count")] public long PixelCount { get; init; }
    [JsonPropertyName("effect_count")] public long? EffectCount { get; init; }
    [JsonPropertyName("display_as")] public string DisplayAs { get; init; } = "";
    [JsonPropertyName("is_group")] public bool IsGroup { get; init; }
    [JsonPropertyName("is_singing")] public bool IsSinging { get; init; }
    [JsonPropertyName("face_definitions")] public IReadOnlyList<string> FaceDefinitions { get; init; } = [];
    [JsonPropertyName("source")] public required string Source { get; init; }

    /// <summary>
    /// Upstream's constructor with its validators: the name must not be blank and the pixel count not negative; an
    /// empty normalized name or token list is derived from the name; face definitions make a candidate singing.
    /// </summary>
    public static MatchCandidate Create(
        string name, string source, long pixelCount = 0, long? effectCount = null, string displayAs = "",
        bool isGroup = false, bool isSinging = false, IReadOnlyList<string>? faceDefinitions = null,
        string normalizedName = "", IReadOnlyList<string>? nameTokens = null)
    {
        var errors = new PydanticErrors(nameof(MatchCandidate));
        if (PythonText.Strip(name).Length == 0)
        {
            errors.Field("name", "name must be non-empty", PythonText.Repr(name), "str");
        }

        if (pixelCount < 0)
        {
            errors.Field("pixel_count", "pixel_count must be >= 0", pixelCount.ToString(CultureInfo.InvariantCulture), "int");
        }

        errors.ThrowIfAny();
        faceDefinitions ??= [];
        return new MatchCandidate
        {
            Name = name,
            Source = source,
            PixelCount = pixelCount,
            EffectCount = effectCount,
            DisplayAs = displayAs,
            IsGroup = isGroup,
            IsSinging = isSinging || faceDefinitions.Count > 0,
            FaceDefinitions = faceDefinitions,
            NormalizedName = normalizedName.Length > 0 ? normalizedName : PythonText.Lower(PythonText.Strip(name)),
            NameTokens = nameTokens is { Count: > 0 } ? nameTokens : Tokenize(name),
        };
    }

    /// <summary>
    /// Upstream <c>_tokenize_name</c>: the stripped, lower-cased name split on runs of non-word characters, without
    /// empty tokens and filler words.
    /// </summary>
    public static List<string> Tokenize(string name) =>
        NonWord().Split(PythonText.Lower(PythonText.Strip(name))).Where(t => t.Length > 0 && !FillerWords.Contains(t)).ToList();

    // Python's \W for str patterns: anything that isn't a Unicode letter, number or underscore (marks are not word
    // characters to Python).
    [GeneratedRegex(@"[^\p{L}\p{N}_]+")]
    private static partial Regex NonWord();
}

/// <summary>An imported model matched to one of the user's (upstream <c>ModelMapping</c>).</summary>
internal sealed record ModelMapping
{
    private static readonly HashSet<string> RulesNeedingPixelRatio =
        [MatchRule.ModelType, MatchRule.SimilarProp, MatchRule.PixelCountFallback];

    [JsonPropertyName("imported_name")] public required string ImportedName { get; init; }
    [JsonPropertyName("user_name")] public required string UserName { get; init; }
    [JsonPropertyName("rule")] public required string Rule { get; init; }
    [JsonPropertyName("confidence")] public double Confidence { get; init; } = 1.0;
    [JsonPropertyName("pixel_ratio")] public double? PixelRatio { get; init; }
    [JsonPropertyName("target_face_definition")] public string? TargetFaceDefinition { get; init; }
    [JsonPropertyName("shared_tokens")] public IReadOnlyList<string> SharedTokens { get; init; } = [];
    [JsonPropertyName("notes")] public string Notes { get; init; } = "";

    /// <summary>Upstream's constructor with its validators.</summary>
    public static ModelMapping Create(
        string importedName, string userName, string rule, double confidence = 1.0, double? pixelRatio = null,
        string? targetFaceDefinition = null, IReadOnlyList<string>? sharedTokens = null, string notes = "")
    {
        var errors = new PydanticErrors(nameof(ModelMapping));
        if (PythonText.Strip(importedName).Length == 0)
        {
            errors.Field("imported_name", "name must be non-empty", PythonText.Repr(importedName), "str");
        }

        if (PythonText.Strip(userName).Length == 0)
        {
            errors.Field("user_name", "name must be non-empty", PythonText.Repr(userName), "str");
        }

        if (!(confidence is >= 0.0 and <= 1.0))
        {
            errors.Field("confidence", "confidence must be between 0.0 and 1.0", PythonText.ReprFloat(confidence), "float");
        }

        if (pixelRatio is { } ratio && !(ratio is >= 0.0 and <= 1.0))
        {
            errors.Field("pixel_ratio", "pixel_ratio must be between 0.0 and 1.0", PythonText.ReprFloat(ratio), "float");
        }

        errors.ThrowIfAny();
        if (RulesNeedingPixelRatio.Contains(rule) && pixelRatio is null)
        {
            // A model validator; upstream's code never builds such a mapping.
            throw PydanticErrors.ModelError(nameof(ModelMapping), $"pixel_ratio is required for rule {rule}");
        }

        return new ModelMapping
        {
            ImportedName = importedName,
            UserName = userName,
            Rule = rule,
            Confidence = confidence,
            PixelRatio = pixelRatio,
            TargetFaceDefinition = targetFaceDefinition,
            SharedTokens = sharedTokens ?? [],
            Notes = notes,
        };
    }
}

/// <summary>A model that couldn't be matched (upstream <c>UnmatchedModel</c>).</summary>
internal sealed record UnmatchedModel
{
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("source")] public required string Source { get; init; }
    [JsonPropertyName("reason")] public string Reason { get; init; } = "";
    [JsonPropertyName("pixel_count")] public long PixelCount { get; init; }
    [JsonPropertyName("display_as")] public string DisplayAs { get; init; } = "";
    [JsonPropertyName("is_singing")] public bool IsSinging { get; init; }
    [JsonPropertyName("is_group")] public bool IsGroup { get; init; }
}

/// <summary>A file from a zip package and what happened to it (upstream <c>ExtractedAsset</c>).</summary>
internal sealed record ExtractedAsset(
    [property: JsonPropertyName("archive_path")] string ArchivePath,
    [property: JsonPropertyName("destination_path")] string DestinationPath,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("file_type")] string FileType,
    [property: JsonPropertyName("size_bytes")] long SizeBytes = 0);

/// <summary>A model or group from an imported <c>xlights_rgbeffects.xml</c> (upstream <c>ImportedModelMeta</c>).</summary>
internal sealed record ImportedModelMeta
{
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("display_as")] public string DisplayAs { get; init; } = "";
    [JsonPropertyName("pixel_count")] public long PixelCount { get; init; }
    [JsonPropertyName("face_definitions")] public IReadOnlyList<string> FaceDefinitions { get; init; } = [];
    [JsonPropertyName("is_group")] public bool IsGroup { get; init; }
    [JsonPropertyName("group_members")] public IReadOnlyList<string> GroupMembers { get; init; } = [];
}

/// <summary>What the importer read from a <c>.xsq</c> (upstream <c>ImportedSequenceData</c>).</summary>
internal sealed record ImportedSequenceData
{
    [JsonPropertyName("file_name")] public required string FileName { get; init; }
    [JsonPropertyName("song_title")] public string SongTitle { get; init; } = "";
    [JsonPropertyName("artist")] public string Artist { get; init; } = "";
    [JsonPropertyName("media_file")] public string MediaFile { get; init; } = "";

    /// <summary>Python's integer has no limit; this is never output, so a duration past a long's range saturates.</summary>
    [JsonPropertyName("duration_ms")] public long DurationMs { get; init; }

    [JsonPropertyName("model_names")] public IReadOnlyList<string> ModelNames { get; init; } = [];
    [JsonPropertyName("model_effect_counts")] public IReadOnlyDictionary<string, long> ModelEffectCounts { get; init; } = new Dictionary<string, long>();
    [JsonPropertyName("timing_track_names")] public IReadOnlyList<string> TimingTrackNames { get; init; } = [];
    [JsonPropertyName("total_effects")] public long TotalEffects { get; init; }
    [JsonPropertyName("palette_count")] public long PaletteCount { get; init; }
    [JsonPropertyName("effect_db_count")] public long EffectDbCount { get; init; }
}

/// <summary>The full mapping result, with statistics and where it came from (upstream <c>MappingReport</c>).</summary>
internal sealed record MappingReport
{
    [JsonPropertyName("mappings")] public List<ModelMapping> Mappings { get; init; } = [];
    [JsonPropertyName("unmatched_imported")] public List<UnmatchedModel> UnmatchedImported { get; init; } = [];
    [JsonPropertyName("unmatched_user")] public List<UnmatchedModel> UnmatchedUser { get; init; } = [];
    [JsonPropertyName("extracted_assets")] public List<ExtractedAsset> ExtractedAssets { get; init; } = [];
    [JsonPropertyName("missing_assets")] public List<string> MissingAssets { get; set; } = [];
    [JsonPropertyName("warnings")] public List<string> Warnings { get; init; } = [];
    [JsonPropertyName("total_imported_models")] public long TotalImportedModels { get; init; }
    [JsonPropertyName("total_user_models")] public long TotalUserModels { get; init; }
    [JsonPropertyName("total_matched")] public long TotalMatched { get; init; }
    [JsonPropertyName("match_rule_distribution")] public Dictionary<string, long> MatchRuleDistribution { get; init; } = [];
    [JsonPropertyName("imported_source")] public string ImportedSource { get; init; } = "";
    [JsonPropertyName("has_imported_metadata")] public bool HasImportedMetadata { get; init; }
    [JsonPropertyName("timing_tracks_preserved")] public long TimingTracksPreserved { get; init; }

    /// <summary>Upstream's model validator: the counts must agree with the lists.</summary>
    public MappingReport Validated()
    {
        if (TotalMatched != Mappings.Count)
        {
            throw PydanticErrors.ModelError(nameof(MappingReport),
                $"total_matched ({TotalMatched}) must equal len(mappings) ({Mappings.Count})");
        }

        long expectedImported = Mappings.Count + UnmatchedImported.Count;
        if (TotalImportedModels != expectedImported)
        {
            throw PydanticErrors.ModelError(nameof(MappingReport),
                $"total_imported_models ({TotalImportedModels}) must equal len(mappings) + len(unmatched_imported) ({expectedImported})");
        }

        long distributionSum = MatchRuleDistribution.Values.Sum();
        if (distributionSum != TotalMatched)
        {
            throw PydanticErrors.ModelError(nameof(MappingReport),
                $"match_rule_distribution sum ({distributionSum}) must equal total_matched ({TotalMatched})");
        }

        return this;
    }
}

/// <summary>The remap_sequence tool's result (upstream <c>RemapResult</c>).</summary>
internal sealed record RemapResult(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("output_path")] string OutputPath = "",
    [property: JsonPropertyName("mapping_report")] MappingReport? MappingReport = null,
    [property: JsonPropertyName("error")] string? Error = null)
{
    public static RemapResult Failure(string error) => new(false, Error: error);
}

/// <summary>
/// Collects pydantic 2.14 "value_error" messages for one model and throws them as an MCP error, worded as the
/// Python server reports a <c>ValidationError</c>.
/// </summary>
internal sealed class PydanticErrors(string model)
{
    private const string Link = "    For further information visit https://errors.pydantic.dev/2.14/v/value_error";
    private readonly List<string> _lines = [];
    private int _count;

    public void Field(string field, string message, string inputRepr, string inputType)
    {
        _count++;
        _lines.Add(field);
        _lines.Add($"  Value error, {message} [type=value_error, input_value={Truncate(inputRepr)}, input_type={inputType}]");
        _lines.Add(Link);
    }

    public void ThrowIfAny()
    {
        if (_count > 0)
        {
            throw new McpException($"{_count} validation error{(_count == 1 ? "" : "s")} for {model}\n{string.Join('\n', _lines)}");
        }
    }

    /// <summary>
    /// A model validator's error. pydantic also shows the input as a dict repr; upstream's own code never triggers
    /// these, so the input is left out.
    /// </summary>
    public static McpException ModelError(string model, string message) =>
        new($"1 validation error for {model}\n  Value error, {message} [type=value_error]\n{Link}");

    /// <summary>pydantic-core shortens an input repr longer than 50 characters to its first 25 and last 24.</summary>
    private static string Truncate(string repr)
    {
        var points = repr.EnumerateRunes().Select(r => r.ToString()).ToList();
        return points.Count <= 50 ? repr : string.Concat(points.Take(25)) + "..." + string.Concat(points.Skip(points.Count - 24));
    }
}
