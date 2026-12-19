using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using XLightsMcp.Tools;

namespace XLightsMcp.Remap;

/// <summary>
/// Port of upstream <c>remapper/generator.py</c>: writes the remapped copy of an imported sequence into the show
/// folder as <c>&lt;name&gt; (remapped N).xsq</c>, byte for byte as lxml writes it.
/// </summary>
internal static class SequenceGenerator
{
    /// <summary>Song titles that don't name the song, so the import's file name is used instead.</summary>
    private static readonly HashSet<string> GenericTitles =
        ["sequence", "new sequence", "untitled", "untitled sequence", "generic", "unknown"];

    /// <summary>
    /// Upstream <c>next_remapped_path</c>: one more than the highest N of the files named
    /// <c>&lt;base&gt; (remapped N).xsq</c> already there. The candidates are found with a glob of the name (so glob
    /// characters in it act as wildcards) and then checked exactly, case included.
    /// </summary>
    public static string NextRemappedPath(string baseName, string showFolder)
    {
        var pattern = new Regex("^" + Regex.Escape(baseName) + @" \(remapped (\d+)\)\.xsq$");
        BigInteger max = 0;
        foreach (var file in PythonPath.Glob(showFolder, $"{baseName} (remapped *)*.xsq"))
        {
            var match = pattern.Match(PythonPath.Name(file));
            if (match.Success)
            {
                var n = match.Groups[1].Value.Aggregate(BigInteger.Zero,
                    (value, digit) => value * 10 + CharUnicodeInfo.GetDecimalDigitValue(digit));
                max = BigInteger.Max(max, n);
            }
        }

        return PythonPath.Join(showFolder, $"{baseName} (remapped {max + 1}).xsq");
    }

    /// <summary>
    /// Upstream <c>_clone_and_remap_tree</c>: a copy of the sequence with mapped models renamed and unmatched imported
    /// models removed (timing tracks and everything else kept), and Faces effects pointed at a target's only face.
    /// </summary>
    public static XElement CloneAndRemapTree(XElement root, IReadOnlyList<ModelMapping> mappings, IReadOnlySet<string> unmatchedImported)
    {
        var copy = new XElement(root);
        var renames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var mapping in mappings)
        {
            renames[mapping.ImportedName] = mapping.UserName;
        }

        foreach (var section in new[] { "DisplayElements", "ElementEffects" })
        {
            if (copy.Element(section) is not { } parent)
            {
                continue;
            }

            var remove = new List<XNode>();
            foreach (var child in Lxml.Children(parent))
            {
                if (Lxml.Get(child, "type") != "model")
                {
                    continue;
                }

                var name = Lxml.Get(child, "name") ?? "";
                if (renames.TryGetValue(name, out var userName))
                {
                    ((XElement)child).SetAttributeValue("name", userName);
                }
                else if (unmatchedImported.Contains(name))
                {
                    remove.Add(child);
                }
            }

            remove.ForEach(Lxml.Remove);
        }

        RemapFaceDefinitions(copy, mappings);
        return copy;
    }

    /// <summary>
    /// Upstream <c>_remap_face_definitions</c>: a Faces effect on a model mapped to a target with one face definition
    /// gets a copy of its EffectDB entry using that face, shared by every effect needing the same change.
    /// </summary>
    private static void RemapFaceDefinitions(XElement root, IReadOnlyList<ModelMapping> mappings)
    {
        var faces = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var mapping in mappings)
        {
            if (!string.IsNullOrEmpty(mapping.TargetFaceDefinition))
            {
                faces[mapping.UserName] = mapping.TargetFaceDefinition;
            }
        }

        if (faces.Count == 0 || root.Element("ElementEffects") is not { } elementEffects || root.Element("EffectDB") is not { } effectDb)
        {
            return;
        }

        var database = effectDb.Elements("Effect").ToList();
        var clonedRefs = new Dictionary<(int, string), int>();
        foreach (var child in Lxml.Children(elementEffects))
        {
            if (child is not XElement element || Lxml.Get(element, "type") != "model"
                || !faces.TryGetValue(Lxml.Get(element, "name") ?? "", out var targetFace))
            {
                continue;
            }

            foreach (var effect in element.Descendants("Effect"))
            {
                if (!PythonText.TryParseInt(Lxml.Get(effect, "ref") ?? "", out var reference)
                    || reference < 0 || reference >= database.Count)
                {
                    continue;
                }

                var pairs = new List<string>();
                bool changed = false;
                foreach (var pair in (Lxml.Text(database[(int)reference]) ?? "").Split(','))
                {
                    int eq = pair.IndexOf('=');
                    if (eq >= 0 && pair[..eq] == "E_CHOICE_Faces_FaceDefinition")
                    {
                        changed |= pair[(eq + 1)..] != targetFace;
                        pairs.Add($"{pair[..eq]}={targetFace}");
                    }
                    else
                    {
                        pairs.Add(pair);
                    }
                }

                if (!changed)
                {
                    continue;
                }

                if (!clonedRefs.TryGetValue(((int)reference, targetFace), out var newRef))
                {
                    var clone = Lxml.AppendCopy(effectDb, database[(int)reference]);
                    Lxml.SetText(clone, string.Join(',', pairs));
                    newRef = database.Count;
                    database.Add(clone);
                    clonedRefs[((int)reference, targetFace)] = newRef;
                }

                effect.SetAttributeValue("ref", newRef.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>
    /// Upstream <c>_detect_missing_assets</c>: the FILEPICKERCTRL paths in the EffectDB whose file name isn't in the show
    /// folder, each once, with a warning for each.
    /// </summary>
    private static (List<string> Missing, List<string> Warnings) DetectMissingAssets(XElement root, string showFolder)
    {
        var missing = new List<string>();
        var warnings = new List<string>();
        if (root.Element("EffectDB") is not { } effectDb)
        {
            return (missing, warnings);
        }

        foreach (var effect in Lxml.Children(effectDb))
        {
            foreach (var pair in (Lxml.Text(effect) ?? "").Split(','))
            {
                int eq = pair.IndexOf('=');
                if (!pair.Contains("FILEPICKERCTRL", StringComparison.Ordinal) || eq < 0)
                {
                    continue;
                }

                var value = PythonText.Strip(pair[(eq + 1)..]);
                if (value.Length == 0)
                {
                    continue;
                }

                var name = PythonPath.Name(value);
                if (!PathRewriter.Exists(PythonPath.Join(showFolder, name)) && !missing.Contains(value))
                {
                    missing.Add(value);
                    warnings.Add($"Effect references missing media: {name}");
                }
            }
        }

        return (missing, warnings);
    }

    /// <summary>
    /// Upstream <c>generate_remapped_sequence</c>: remaps a copy of the sequence, points its media at the show
    /// folder, and writes it as the next <c>(remapped N)</c> file named after the song (or
    /// <paramref name="fallbackName"/> when the title is empty or generic). Returns the path written and the missing
    /// media with their warnings.
    /// </summary>
    public static (string OutputPath, List<string> MissingAssets, List<string> Warnings) Generate(
        XElement root, MappingReport report, string showFolder, string? baseName = null, string? fallbackName = null)
    {
        if (string.IsNullOrEmpty(baseName))
        {
            if (root.Element("head") is { } head)
            {
                baseName = PythonText.Strip(Lxml.FindText(head, "song") ?? "");
            }

            if (!string.IsNullOrEmpty(baseName) && GenericTitles.Contains(Casefold(baseName)))
            {
                baseName = "";
            }

            if (string.IsNullOrEmpty(baseName))
            {
                baseName = string.IsNullOrEmpty(fallbackName) ? "Sequence" : fallbackName;
            }
        }

        var unmatched = report.UnmatchedImported.Select(u => u.Name).ToHashSet(StringComparer.Ordinal);
        var remapped = CloneAndRemapTree(root, report.Mappings, unmatched);
        PathRewriter.RewriteEffectPaths(remapped, showFolder); // upstream doesn't use these warnings
        var (missing, warnings) = DetectMissingAssets(remapped, showFolder);

        var outputPath = NextRemappedPath(baseName, showFolder);
        var bytes = Lxml.ToBytes(remapped);
        try
        {
            File.WriteAllBytes(outputPath, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw PythonOsError.From(ex, outputPath);
        }

        return (outputPath, missing, warnings);
    }

    /// <summary>
    /// Python's <c>str.casefold()</c>, as far as it can matter here: lower-casing, plus the full case foldings that
    /// can turn a word into plain ASCII letters (ſ to s, ß to ss, and the Latin ligatures).
    /// </summary>
    internal static string Casefold(string s) => PythonText.Lower(s)
        .Replace("\u017F", "s").Replace("\u00DF", "ss").Replace("\u1E9E", "ss")
        .Replace("\uFB00", "ff").Replace("\uFB01", "fi").Replace("\uFB02", "fl").Replace("\uFB03", "ffi")
        .Replace("\uFB04", "ffl").Replace("\uFB05", "st").Replace("\uFB06", "st");
}
