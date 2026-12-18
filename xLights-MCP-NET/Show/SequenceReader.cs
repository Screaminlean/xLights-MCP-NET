using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;
using ModelContextProtocol;
using XLightsMcp.Tools;

namespace XLightsMcp.Show;

// Same fields, order and JSON names as upstream's xlights/xsq_reader.py.

/// <summary>An effect placed in a sequence.</summary>
public sealed record EffectSummary(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("start_time_ms")] long StartTimeMs,
    [property: JsonPropertyName("end_time_ms")] long EndTimeMs,
    [property: JsonPropertyName("palette_ref")] string PaletteRef);

/// <summary>The effects placed on one model (or timing track) of a sequence.</summary>
public sealed record ModelEffects(
    [property: JsonPropertyName("model_name")] string ModelName,
    [property: JsonPropertyName("model_type")] string ModelType,
    [property: JsonPropertyName("effect_count")] int EffectCount,
    [property: JsonPropertyName("effects")] IReadOnlyList<EffectSummary> Effects);

/// <summary>A summary of an .xsq sequence file.</summary>
public sealed record SequenceSummary
{
    [JsonPropertyName("file_name")] public required string FileName { get; init; }
    [JsonPropertyName("version")] public string Version { get; init; } = "";
    [JsonPropertyName("song")] public string Song { get; init; } = "";
    [JsonPropertyName("artist")] public string Artist { get; init; } = "";
    [JsonPropertyName("album")] public string Album { get; init; } = "";
    [JsonPropertyName("media_file")] public string MediaFile { get; init; } = "";
    [JsonPropertyName("duration_seconds")] public double DurationSeconds { get; init; }
    [JsonPropertyName("timing")] public string Timing { get; init; } = "25 ms";
    [JsonPropertyName("sequence_type")] public string SequenceType { get; init; } = "";
    [JsonPropertyName("palette_count")] public int PaletteCount { get; init; }
    [JsonPropertyName("effect_db_count")] public int EffectDbCount { get; init; }
    [JsonPropertyName("model_count")] public int ModelCount { get; init; }
    [JsonPropertyName("total_effect_placements")] public int TotalEffectPlacements { get; init; }
    [JsonPropertyName("models_with_effects")] public IReadOnlyList<ModelEffects> ModelsWithEffects { get; init; } = [];
    [JsonPropertyName("effect_types_used")] public IReadOnlyList<string> EffectTypesUsed { get; init; } = [];
}

/// <summary>Reads existing .xsq sequence files, as upstream's <c>read_xsq_summary</c> does.</summary>
internal static class SequenceReader
{
    /// <summary>
    /// Summarises a sequence: header, palette and effect counts, and every effect placement per model.
    /// Malformed XML throws <see cref="XmlException"/>; a start or end time that isn't a whole number throws
    /// <see cref="McpException"/> with Python's message.
    /// </summary>
    public static SequenceSummary ReadSummary(string xsqPath)
    {
        var root = ShowReader.LoadXml(xsqPath);
        var head = root.Element("head");

        var summary = new SequenceSummary { FileName = Path.GetFileName(xsqPath) };
        if (head is not null)
        {
            summary = summary with
            {
                Version = Child(head, "version"),
                Song = Child(head, "song"),
                Artist = Child(head, "artist"),
                Album = Child(head, "album"),
                MediaFile = Child(head, "mediaFile"),
                Timing = Child(head, "sequenceTiming", "25 ms"),
                SequenceType = Child(head, "sequenceType"),
                // Upstream keeps 0.0 when float() fails; inf and nan are treated the same, as JSON can't carry them.
                DurationSeconds = PythonText.TryParseFloat(Child(head, "sequenceDuration", "0"), out var d) ? d : 0.0,
            };
        }

        int paletteCount = root.Element("ColorPalettes")?.Elements().Count() ?? 0;
        int effectDbCount = root.Element("EffectDB")?.Elements().Count() ?? 0;

        var models = new List<ModelEffects>();
        var types = new HashSet<string>();
        int total = 0;
        int modelCount = 0;
        var elementEffects = root.Element("ElementEffects");
        if (elementEffects is not null)
        {
            foreach (var element in elementEffects.Elements())
            {
                var effects = new List<EffectSummary>();
                foreach (var effect in element.Elements().SelectMany(layer => layer.Elements()))
                {
                    var name = ShowReader.Get(effect, "name");
                    effects.Add(new EffectSummary(
                        name, Int(ShowReader.Get(effect, "startTime", "0")), Int(ShowReader.Get(effect, "endTime", "0")),
                        ShowReader.Get(effect, "palette")));
                    types.Add(name);
                    total++;
                }

                if (effects.Count > 0)
                {
                    models.Add(new ModelEffects(
                        ShowReader.Get(element, "name"), ShowReader.Get(element, "type", "model"), effects.Count, effects));
                }
            }

            modelCount = elementEffects.Elements().Count();
        }

        return summary with
        {
            PaletteCount = paletteCount,
            EffectDbCount = effectDbCount,
            ModelCount = modelCount,
            TotalEffectPlacements = total,
            ModelsWithEffects = models,
            EffectTypesUsed = [.. types.Order(PythonText.CodePointComparer)],
        };
    }

    /// <summary>Upstream <c>_text</c>: a child's stripped text, or <paramref name="fallback"/> when it has none.</summary>
    private static string Child(XElement parent, string tag, string fallback = "")
    {
        var text = parent.Element(tag) is { } child ? ShowReader.Text(child) : null;
        return string.IsNullOrEmpty(text) ? fallback : PythonText.Strip(text);
    }

    private static long Int(string s) =>
        PythonText.TryParseInt(s, out var value)
            ? value
            : throw new McpException($"invalid literal for int() with base 10: {PythonText.Repr(s)}");
}
