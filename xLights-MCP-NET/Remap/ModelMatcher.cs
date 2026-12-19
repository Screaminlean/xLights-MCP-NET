using System.Globalization;
using XLightsMcp.Show;
using XLightsMcp.Tools;

namespace XLightsMcp.Remap;

/// <summary>
/// Port of upstream <c>remapper/matcher.py</c>: matches the imported sequence's models to the user's, by priority.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item>Manual overrides, applied first.</item>
/// <item>Exact name (case-insensitive, trimmed).</item>
/// <item>Similar word (shared significant tokens, ties broken by pixel closeness).</item>
/// <item>Model type (same display_as and compatible pixel counts).</item>
/// <item>Similar prop (a shared prop word and compatible pixel counts).</item>
/// <item>Pixel count fallback (the closest compatible pixel count).</item>
/// </list>
/// Singing models are only matched to singing models. Pools are keyed by name and keep insertion order through
/// removals, as Python's dicts do; sorts are stable, as Python's are.
/// </remarks>
internal static class ModelMatcher
{
    /// <summary>Words naming a kind of prop (upstream <c>_PROP_WORDS</c>).</summary>
    private static readonly HashSet<string> PropWords =
    [
        "snowflake", "arch", "tree", "candy", "cane", "star", "wreath", "deer", "reindeer", "snowman", "present", "gift",
        "candle", "icicle", "spiral", "spinner", "globe", "sphere", "matrix", "mega", "mini", "window", "garland",
        "fence", "bush", "net", "pixel", "stake", "flood", "spot", "leaping", "light",
    ];

    /// <summary>Upstream <c>pixel_counts_compatible</c>: both counts known and within the ratio.</summary>
    public static bool PixelCountsCompatible(long a, long b, double threshold = 0.70) =>
        a > 0 && b > 0 && (double)Math.Min(a, b) / Math.Max(a, b) >= threshold;

    private static double PixelRatio(long a, long b) => a <= 0 || b <= 0 ? 0.0 : (double)Math.Min(a, b) / Math.Max(a, b);

    /// <summary>Upstream <c>build_candidates_from_user_show</c>: the user's models, then their groups.</summary>
    public static List<MatchCandidate> CandidatesFromUserShow(IEnumerable<LightModel> models, IEnumerable<ModelGroup> groups)
    {
        var candidates = models.Select(m => MatchCandidate.Create(
            m.Name, "user", pixelCount: m.PixelCount, displayAs: m.DisplayAs, faceDefinitions: [.. m.FaceDefinitions])).ToList();
        candidates.AddRange(groups.Select(g => MatchCandidate.Create(g.Name, "user", isGroup: true)));
        return candidates;
    }

    /// <summary>
    /// Upstream <c>build_candidates_from_import</c>: the sequence's models, with type, pixel count and faces from the
    /// package's metadata when it has them.
    /// </summary>
    public static List<MatchCandidate> CandidatesFromImport(
        IEnumerable<string> modelNames, IEnumerable<ImportedModelMeta>? importedMeta = null,
        IReadOnlyDictionary<string, long>? modelEffectCounts = null)
    {
        var lookup = new Dictionary<string, ImportedModelMeta>(StringComparer.Ordinal);
        foreach (var meta in importedMeta ?? [])
        {
            lookup[meta.Name] = meta;
        }

        var candidates = new List<MatchCandidate>();
        foreach (var name in modelNames)
        {
            long? effects = modelEffectCounts is not null && modelEffectCounts.TryGetValue(name, out var count) ? count : null;
            candidates.Add(lookup.TryGetValue(name, out var meta)
                ? MatchCandidate.Create(name, "imported", pixelCount: meta.PixelCount, effectCount: effects,
                    displayAs: meta.DisplayAs, isGroup: meta.IsGroup, faceDefinitions: [.. meta.FaceDefinitions])
                : MatchCandidate.Create(name, "imported", effectCount: effects));
        }

        return candidates;
    }

    /// <summary>Upstream <c>_apply_overrides</c>: maps the named pairs and removes them from the pools.</summary>
    public static (List<ModelMapping> Mappings, List<string> Warnings) ApplyOverrides(
        IEnumerable<KeyValuePair<string, string>> overrides, Pool imported, Pool user)
    {
        var mappings = new List<ModelMapping>();
        var warnings = new List<string>();
        static string Key(string s) => PythonText.Strip(PythonText.Lower(s));

        foreach (var (importedName, userName) in overrides)
        {
            var importedKey = imported.Keys.FirstOrDefault(k => Key(k) == Key(importedName));
            var userKey = user.Keys.FirstOrDefault(k => Key(k) == Key(userName));
            if (importedKey is null)
            {
                warnings.Add($"Override ignored: imported model '{importedName}' not found in sequence");
                continue;
            }

            if (userKey is null)
            {
                warnings.Add($"Override ignored: user model '{userName}' not found in show");
                continue;
            }

            mappings.Add(ModelMapping.Create(imported[importedKey].Name, user[userKey].Name, MatchRule.ManualOverride, 1.0,
                notes: $"Manual override: '{importedName}' \u2192 '{userName}'"));
            imported.Remove(importedKey);
            user.Remove(userKey);
        }

        return (mappings, warnings);
    }

    /// <summary>Upstream <c>_match_exact_name</c>.</summary>
    public static List<ModelMapping> MatchExactName(Pool imported, Pool user)
    {
        var userByNormalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, candidate) in user)
        {
            userByNormalized[candidate.NormalizedName] = key;
        }

        var mappings = new List<ModelMapping>();
        var matchedImported = new List<string>();
        var matchedUser = new List<string>();
        foreach (var (key, candidate) in imported)
        {
            if (userByNormalized.TryGetValue(candidate.NormalizedName, out var userKey) && !matchedUser.Contains(userKey))
            {
                mappings.Add(ModelMapping.Create(candidate.Name, user[userKey].Name, MatchRule.ExactName, 1.0,
                    notes: "Exact name match (case-insensitive)"));
                matchedImported.Add(key);
                matchedUser.Add(userKey);
            }
        }

        RemoveAll(imported, matchedImported);
        RemoveAll(user, matchedUser);
        return mappings;
    }

    /// <summary>Upstream <c>_match_similar_word</c>.</summary>
    public static List<ModelMapping> MatchSimilarWord(Pool imported, Pool user)
    {
        if (imported.Count == 0 || user.Count == 0)
        {
            return [];
        }

        var userByToken = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (key, candidate) in user)
        {
            foreach (var token in candidate.NameTokens)
            {
                (userByToken.TryGetValue(token, out var keys) ? keys : userByToken[token] = []).Add(key);
            }
        }

        // Each (imported, user) pair once, in the order first found.
        var seen = new HashSet<(string, string)>();
        var pairs = new List<(string Imported, string User, List<string> Shared, double Confidence)>();
        foreach (var (importedKey, importedCandidate) in imported)
        {
            foreach (var token in importedCandidate.NameTokens)
            {
                foreach (var userKey in userByToken.GetValueOrDefault(token) ?? [])
                {
                    var userCandidate = user[userKey];
                    var shared = SortedIntersection(importedCandidate.NameTokens, userCandidate.NameTokens);
                    if (shared.Count > 0 && seen.Add((importedKey, userKey)))
                    {
                        int maxTokens = Math.Max(Math.Max(importedCandidate.NameTokens.Count, userCandidate.NameTokens.Count), 1);
                        pairs.Add((importedKey, userKey, shared, (double)shared.Count / maxTokens));
                    }
                }
            }
        }

        // More shared tokens first, then pixel closeness, then the most sequenced source.
        var ordered = pairs
            .OrderBy(p => -p.Confidence)
            .ThenBy(p => -PixelRatio(imported[p.Imported].PixelCount, user[p.User].PixelCount))
            .ThenBy(p => -(imported[p.Imported].EffectCount ?? 0))
            .ToList();

        var mappings = new List<ModelMapping>();
        var usedImported = new List<string>();
        var usedUser = new List<string>();
        foreach (var (importedKey, userKey, shared, confidence) in ordered)
        {
            if (usedImported.Contains(importedKey) || usedUser.Contains(userKey))
            {
                continue;
            }

            var importedCandidate = imported[importedKey];
            var userCandidate = user[userKey];
            double ratio = PixelRatio(importedCandidate.PixelCount, userCandidate.PixelCount);
            var notes = $"Shared word(s): {string.Join(", ", shared)}";
            if (ratio > 0)
            {
                notes += $", pixel ratio {importedCandidate.PixelCount}/{userCandidate.PixelCount}={PythonText.FormatFixed(ratio, 2)}";
            }

            mappings.Add(ModelMapping.Create(importedCandidate.Name, userCandidate.Name, MatchRule.SimilarWord,
                PythonText.Round(confidence, 2), sharedTokens: shared, notes: notes));
            usedImported.Add(importedKey);
            usedUser.Add(userKey);
        }

        RemoveAll(imported, usedImported);
        RemoveAll(user, usedUser);
        return mappings;
    }

    /// <summary>
    /// Upstream <c>_match_model_type</c>: same display type and the closest compatible pixel count; skipped when no
    /// imported model has a type (no package metadata).
    /// </summary>
    public static List<ModelMapping> MatchModelType(Pool imported, Pool user, double threshold = 0.70)
    {
        if (imported.Count == 0 || user.Count == 0 || !imported.Values.Any(c => c.DisplayAs.Length > 0))
        {
            return [];
        }

        var userByType = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (key, candidate) in user)
        {
            if (candidate.DisplayAs.Length > 0)
            {
                var type = PythonText.Lower(candidate.DisplayAs);
                (userByType.TryGetValue(type, out var keys) ? keys : userByType[type] = []).Add(key);
            }
        }

        var mappings = new List<ModelMapping>();
        var usedUser = new List<string>();
        var usedImported = new List<string>();
        foreach (var (importedKey, importedCandidate) in MostSequencedFirst(imported))
        {
            if (importedCandidate.DisplayAs.Length == 0)
            {
                continue;
            }

            string? bestKey = null;
            double bestRatio = 0.0;
            foreach (var userKey in userByType.GetValueOrDefault(PythonText.Lower(importedCandidate.DisplayAs)) ?? [])
            {
                var userCandidate = user[userKey];
                if (usedUser.Contains(userKey)
                    || !PixelCountsCompatible(importedCandidate.PixelCount, userCandidate.PixelCount, threshold))
                {
                    continue;
                }

                double ratio = PixelRatio(importedCandidate.PixelCount, userCandidate.PixelCount);
                if (ratio > bestRatio)
                {
                    bestRatio = ratio;
                    bestKey = userKey;
                }
            }

            if (bestKey is not null)
            {
                var userCandidate = user[bestKey];
                mappings.Add(ModelMapping.Create(importedCandidate.Name, userCandidate.Name, MatchRule.ModelType,
                    PythonText.Round(bestRatio, 2), PythonText.Round(bestRatio, 4),
                    notes: $"Same type '{importedCandidate.DisplayAs}', pixel ratio " +
                        $"{importedCandidate.PixelCount}/{userCandidate.PixelCount}={PythonText.FormatFixed(bestRatio, 2)}"));
                usedImported.Add(importedKey);
                usedUser.Add(bestKey);
            }
        }

        RemoveAll(imported, usedImported);
        RemoveAll(user, usedUser);
        return mappings;
    }

    /// <summary>Upstream <c>_match_similar_prop</c>: a shared prop word and the closest compatible pixel count.</summary>
    public static List<ModelMapping> MatchSimilarProp(Pool imported, Pool user, double threshold = 0.70)
    {
        if (imported.Count == 0 || user.Count == 0)
        {
            return [];
        }

        var userByProp = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (key, candidate) in user)
        {
            foreach (var token in candidate.NameTokens.Where(PropWords.Contains))
            {
                (userByProp.TryGetValue(token, out var keys) ? keys : userByProp[token] = []).Add(key);
            }
        }

        var mappings = new List<ModelMapping>();
        var usedImported = new List<string>();
        var usedUser = new List<string>();
        foreach (var (importedKey, importedCandidate) in imported.OrderByDescending(p => p.Value.EffectCount ?? 0).ToList())
        {
            var importedProps = importedCandidate.NameTokens.Where(PropWords.Contains).ToList();
            if (importedProps.Count == 0)
            {
                continue;
            }

            string? bestKey = null;
            double bestRatio = 0.0;
            List<string> bestShared = [];
            foreach (var prop in importedProps)
            {
                foreach (var userKey in userByProp.GetValueOrDefault(prop) ?? [])
                {
                    var userCandidate = user[userKey];
                    if (usedUser.Contains(userKey)
                        || !PixelCountsCompatible(importedCandidate.PixelCount, userCandidate.PixelCount, threshold))
                    {
                        continue;
                    }

                    double ratio = PixelRatio(importedCandidate.PixelCount, userCandidate.PixelCount);
                    var shared = SortedIntersection(importedProps, userCandidate.NameTokens.Where(PropWords.Contains).ToList());
                    if (ratio > bestRatio && shared.Count > 0)
                    {
                        bestRatio = ratio;
                        bestKey = userKey;
                        bestShared = shared;
                    }
                }
            }

            if (bestKey is not null)
            {
                var userCandidate = user[bestKey];
                mappings.Add(ModelMapping.Create(importedCandidate.Name, userCandidate.Name, MatchRule.SimilarProp,
                    PythonText.Round(bestRatio, 2), PythonText.Round(bestRatio, 4), sharedTokens: bestShared,
                    notes: $"Shared prop word(s): {string.Join(", ", bestShared)}, pixel ratio " +
                        $"{importedCandidate.PixelCount}/{userCandidate.PixelCount}={PythonText.FormatFixed(bestRatio, 2)}"));
                usedImported.Add(importedKey);
                usedUser.Add(bestKey);
            }
        }

        RemoveAll(imported, usedImported);
        RemoveAll(user, usedUser);
        return mappings;
    }

    /// <summary>Upstream <c>_match_pixel_count_fallback</c>: the closest compatible pixel count.</summary>
    public static List<ModelMapping> MatchPixelCountFallback(Pool imported, Pool user, double threshold = 0.70)
    {
        if (imported.Count == 0 || user.Count == 0)
        {
            return [];
        }

        var mappings = new List<ModelMapping>();
        var usedImported = new List<string>();
        var usedUser = new List<string>();
        foreach (var (importedKey, importedCandidate) in MostSequencedFirst(imported))
        {
            if (importedCandidate.PixelCount <= 0)
            {
                continue;
            }

            string? bestKey = null;
            Int128? bestDiff = null; // float("inf") at first
            double bestRatio = 0.0;
            foreach (var (userKey, userCandidate) in user)
            {
                if (usedUser.Contains(userKey) || userCandidate.PixelCount <= 0
                    || !PixelCountsCompatible(importedCandidate.PixelCount, userCandidate.PixelCount, threshold))
                {
                    continue;
                }

                var diff = Int128.Abs((Int128)importedCandidate.PixelCount - userCandidate.PixelCount);
                if (bestDiff is null || diff < bestDiff)
                {
                    bestDiff = diff;
                    bestRatio = PixelRatio(importedCandidate.PixelCount, userCandidate.PixelCount);
                    bestKey = userKey;
                }
            }

            if (bestKey is not null)
            {
                var userCandidate = user[bestKey];
                mappings.Add(ModelMapping.Create(importedCandidate.Name, userCandidate.Name, MatchRule.PixelCountFallback,
                    PythonText.Round(bestRatio, 2), PythonText.Round(bestRatio, 4),
                    notes: $"Pixel count fallback: {importedCandidate.PixelCount}\u2192{userCandidate.PixelCount} " +
                        $"(ratio {PythonText.FormatFixed(bestRatio, 2)})"));
                usedImported.Add(importedKey);
                usedUser.Add(bestKey);
            }
        }

        RemoveAll(imported, usedImported);
        RemoveAll(user, usedUser);
        return mappings;
    }

    /// <summary>Upstream <c>_generate_unmatched_reasons</c>.</summary>
    public static (List<UnmatchedModel> Imported, List<UnmatchedModel> User) UnmatchedReasons(
        Pool imported, Pool user, double threshold)
    {
        bool userHasSinging = user.Values.Any(u => u.IsSinging);
        var unmatchedImported = imported.Values.Select(c => new UnmatchedModel
        {
            Name = c.Name,
            Source = "imported",
            Reason = c.IsSinging && !userHasSinging ? "Singing model with no singing target in user show"
                : c.PixelCount <= 0 ? "No pixel count data available for matching"
                : $"No compatible user model: no name overlap, pixel count {c.PixelCount} below " +
                    $"{PythonText.FormatPercent(threshold, 0)} threshold with remaining candidates",
            PixelCount = c.PixelCount,
            DisplayAs = c.DisplayAs,
            IsSinging = c.IsSinging,
            IsGroup = c.IsGroup,
        }).ToList();

        var unmatchedUser = user.Values.Select(c => new UnmatchedModel
        {
            Name = c.Name,
            Source = "user",
            Reason = "No imported model matched this user model",
            PixelCount = c.PixelCount,
            DisplayAs = c.DisplayAs,
            IsSinging = c.IsSinging,
            IsGroup = c.IsGroup,
        }).ToList();
        return (unmatchedImported, unmatchedUser);
    }

    /// <summary>
    /// Upstream <c>match_models</c>: overrides, then priorities 1 to 5 on the singing models and then the rest, and the
    /// report. Imported models with no effects are only mapped by an override.
    /// </summary>
    public static MappingReport MatchModels(
        IReadOnlyList<MatchCandidate> importedCandidates, IReadOnlyList<MatchCandidate> userCandidates,
        double threshold = 0.70, IEnumerable<KeyValuePair<string, string>>? overrides = null, string importedSource = "",
        bool hasImportedMetadata = false, long timingTracksPreserved = 0, List<ExtractedAsset>? extractedAssets = null)
    {
        var importedPool = ToPool(importedCandidates);
        var userPool = ToPool(userCandidates);
        int totalImported = importedPool.Count, totalUser = userPool.Count;

        var mappings = new List<ModelMapping>();
        var warnings = new List<string>();
        if (overrides is not null)
        {
            var (overrideMappings, overrideWarnings) = ApplyOverrides(overrides, importedPool, userPool);
            mappings.AddRange(overrideMappings);
            warnings.AddRange(overrideWarnings);
        }

        var emptyEffectImported = Filter(importedPool, c => c.EffectCount == 0);
        importedPool = Filter(importedPool, c => c.EffectCount != 0);

        var singingImported = Filter(importedPool, c => c.IsSinging);
        var otherImported = Filter(importedPool, c => !c.IsSinging);
        var singingUser = Filter(userPool, c => c.IsSinging);
        var otherUser = Filter(userPool, c => !c.IsSinging);

        mappings.AddRange(RunPipeline(singingImported, singingUser, threshold));
        mappings.AddRange(RunPipeline(otherImported, otherUser, threshold));

        var remainingImported = Merge(emptyEffectImported, singingImported, otherImported);
        var remainingUser = Merge(singingUser, otherUser);
        var (unmatchedImported, unmatchedUser) = UnmatchedReasons(remainingImported, remainingUser, threshold);

        var userByName = new Dictionary<string, MatchCandidate>(StringComparer.Ordinal);
        foreach (var candidate in userCandidates)
        {
            userByName[candidate.Name] = candidate;
        }

        for (int i = 0; i < mappings.Count; i++)
        {
            if (userByName.TryGetValue(mappings[i].UserName, out var target) && target.FaceDefinitions.Count == 1)
            {
                mappings[i] = mappings[i] with { TargetFaceDefinition = target.FaceDefinitions[0] };
            }
        }

        var distribution = new Dictionary<string, long>();
        foreach (var mapping in mappings)
        {
            distribution[mapping.Rule] = distribution.GetValueOrDefault(mapping.Rule) + 1;
        }

        return new MappingReport
        {
            Mappings = mappings,
            UnmatchedImported = unmatchedImported,
            UnmatchedUser = unmatchedUser,
            ExtractedAssets = extractedAssets ?? [],
            Warnings = warnings,
            TotalImportedModels = totalImported,
            TotalUserModels = totalUser,
            TotalMatched = mappings.Count,
            MatchRuleDistribution = distribution,
            ImportedSource = importedSource,
            HasImportedMetadata = hasImportedMetadata,
            TimingTracksPreserved = timingTracksPreserved,
        }.Validated();
    }

    /// <summary>Candidates keyed by name as <c>{c.name: c for c in ...}</c>: a repeated name keeps its first place and its last value.</summary>
    public static Pool ToPool(IEnumerable<MatchCandidate> candidates)
    {
        var pool = new Pool(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            pool[candidate.Name] = candidate;
        }

        return pool;
    }

    private static List<ModelMapping> RunPipeline(Pool imported, Pool user, double threshold) =>
    [
        .. MatchExactName(imported, user),
        .. MatchSimilarWord(imported, user),
        .. MatchModelType(imported, user, threshold),
        .. MatchSimilarProp(imported, user, threshold),
        .. MatchPixelCountFallback(imported, user, threshold),
    ];

    // sorted(..., key=(effect_count or 0, pixel_count), reverse=True), which keeps equal items in order.
    private static List<KeyValuePair<string, MatchCandidate>> MostSequencedFirst(Pool pool) =>
        pool.OrderByDescending(p => p.Value.EffectCount ?? 0).ThenByDescending(p => p.Value.PixelCount).ToList();

    private static List<string> SortedIntersection(IEnumerable<string> a, IEnumerable<string> b)
    {
        var shared = new HashSet<string>(a, StringComparer.Ordinal);
        shared.IntersectWith(b);
        return [.. shared.Order(PythonText.CodePointComparer)];
    }

    private static Pool Filter(Pool pool, Func<MatchCandidate, bool> keep)
    {
        var result = new Pool(StringComparer.Ordinal);
        foreach (var (key, candidate) in pool)
        {
            if (keep(candidate))
            {
                result.Add(key, candidate);
            }
        }

        return result;
    }

    private static Pool Merge(params Pool[] pools)
    {
        var result = new Pool(StringComparer.Ordinal);
        foreach (var (key, candidate) in pools.SelectMany(p => p))
        {
            result[key] = candidate;
        }

        return result;
    }

    private static void RemoveAll(Pool pool, IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            pool.Remove(key);
        }
    }
}

/// <summary>A pool of candidates keyed by name, in insertion order (a Python dict).</summary>
internal sealed class Pool(IEqualityComparer<string> comparer) : OrderedDictionary<string, MatchCandidate>(comparer);
