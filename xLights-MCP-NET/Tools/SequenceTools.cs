using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using XLightsMcp.Audio;
using XLightsMcp.Audio.Caching;
using XLightsMcp.Audio.Lyrics;
using XLightsMcp.Audio.Separation;
using XLightsMcp.Config;
using XLightsMcp.Remap;
using XLightsMcp.Sequencer;
using XLightsMcp.Show;

namespace XLightsMcp.Tools;

/// <summary>
/// Sequence generation and remapping, mirroring upstream's <c>create_sequence</c>, <c>preview_plan</c> and
/// <c>remap_sequence</c>.
/// Parameter names are snake_case because the SDK publishes them as written, and clients expect upstream's names.
/// </summary>
internal class SequenceTools(
    AnalysisCache cache, ConfigStore store, DemucsModelStore models, WhisperModelStore whisper, ILogger<SequenceTools>? logger = null)
{
    private static readonly string[] Modes = ["auto", "guided", "template"];

    [McpServerTool(Name = "create_sequence")]
    [Description(
        "Create an xLights sequence from a music file. " +
        "Analyzes the audio and generates a .xsq file with effects placed on your light models according to the " +
        "selected generation mode. An existing sequence is never overwritten.")]
    public JsonObject CreateSequence(
        [Description("Path to the .mp3 file")] string mp3_path,
        [Description("Generation mode: \"auto\" (AI picks everything), \"guided\" (interactive), or \"template\" (apply saved recipes)")]
        string mode = "auto",
        [Description("Optional color hint (e.g., \"red and green\", \"orange and purple\")")] string? palette_hint = null,
        [Description("Optional theme hint (e.g., \"christmas\", \"halloween\", \"energetic\")")] string? theme = null,
        [Description(
            "Optional mapping of model names to vocal track names. Use {\"all\": \"<track_name>\"} to assign one track " +
            "to all singing models, or map individual models like {\"Snowman\": \"Vocals\", \"Bulb Blue\": \"Full Mix Vocals\"}. " +
            "If omitted and singing models are detected, returns available models and tracks so you can prompt the user " +
            "for assignments.")]
        Dictionary<string, string>? vocal_assignments = null,
        [Description(
            "Which show folder to generate the sequence in (e.g., \"christmas\", \"halloween\"). If omitted and " +
            "multiple shows exist, returns available shows so you can ask the user which one to use.")]
        string? show_name = null)
    {
        // palette_hint is accepted for compatibility; upstream doesn't use it.
        var path = PythonPath.Expand(mp3_path);
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return Error($"File not found: {path}");
        }

        if (!Modes.Contains(mode))
        {
            return Error($"Invalid mode '{mode}'. Use: auto, guided, template");
        }

        var (showPath, problem) = ResolveShow(show_name);
        if (problem is not null)
        {
            return problem;
        }

        return AudioTools.Run("Sequence generation",
            () => SequenceEngine.Generate(path, showPath, mode, theme, () => Analyze(path), vocal_assignments, () => VocalTracks(path)));
    }

    [McpServerTool(Name = "preview_plan", ReadOnly = true, Idempotent = true)]
    [Description(
        "Preview the sequence generation plan without creating a file. " +
        "Shows the song's sections, tempo and duration, and how many models and controllers the show has.")]
    public JsonObject PreviewPlan(
        [Description("Path to the .mp3 file")] string mp3_path,
        [Description("Generation mode: \"auto\", \"guided\", or \"template\"")] string mode = "auto",
        [Description(
            "Which show folder to preview against. If omitted and multiple shows exist, returns available shows " +
            "so you can ask the user.")]
        string? show_name = null)
    {
        var path = PythonPath.Expand(mp3_path);
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return Error($"File not found: {path}");
        }

        var (showPath, problem) = ResolveShow(show_name);
        if (problem is not null)
        {
            return problem;
        }

        return AudioTools.Run("Sequence preview", () => SequenceEngine.Preview(path, showPath, () => Analyze(path)));
    }

    [McpServerTool(Name = "remap_sequence")]
    [Description(
        "Import a sequence from a different show layout and remap it to your models. " +
        "Accepts a .xsq file or .zip package from the xLights community. Automatically matches imported models to " +
        "your show's models using name similarity, model type, and pixel count. Generates a new .xsq with effects " +
        "remapped to your layout.")]
    public JsonObject RemapSequence(
        [Description("Path to the .xsq or .zip file to import.")] string import_path,
        [Description(
            "Optional dict mapping imported model names to your model names. These take precedence over automatic " +
            "matching.")]
        Dictionary<string, string>? overrides = null,
        [Description(
            "Similarity threshold for pixel count matching (0.0-1.0). Default 0.70 means models must have at least " +
            "70% pixel count similarity.")]
        double pixel_threshold = 0.70,
        [Description(
            "Which show folder to import into (e.g., \"christmas\", \"halloween\"). If omitted and multiple shows " +
            "exist, returns available shows so you can ask the user which one to use.")]
        string? show_name = null)
    {
        var importFile = PythonPath.Expand(import_path);
        if (!File.Exists(importFile) && !Directory.Exists(importFile))
        {
            return Remapped(RemapResult.Failure($"File not found: {importFile}"));
        }

        var ext = PythonText.Lower(PythonPath.Suffix(PythonPath.Name(importFile)));
        if (ext is not (".xsq" or ".zip"))
        {
            return Remapped(RemapResult.Failure($"Unsupported file type: {ext}. Use .xsq or .zip."));
        }

        var (showPath, problem) = ResolveShow(show_name);
        if (problem is not null)
        {
            return problem;
        }

        ShowConfig show;
        try
        {
            show = ShowReader.LoadShowConfig(showPath!);
        }
        catch (Exception ex)
        {
            return Remapped(RemapResult.Failure($"Failed to load show config: {ex.Message}"));
        }

        if (show.Models.Count == 0 && show.ModelGroups.Count == 0)
        {
            return Remapped(RemapResult.Failure("No models found in user's active show."));
        }

        ImportedPackage package;
        try
        {
            package = SequenceImporter.ImportPackage(importFile, showPath!);
        }
        catch (Exception ex) when (ex is not McpException)
        {
            return Remapped(RemapResult.Failure(ex.Message));
        }

        if (package.Sequence.ModelNames.Count == 0)
        {
            return Remapped(RemapResult.Failure("Imported sequence contains no models with effects."));
        }

        // Candidates that fail upstream's validation (a blank name) raise, as upstream's do, so the call errors.
        var user = ModelMatcher.CandidatesFromUserShow(show.Models, show.ModelGroups);
        var imported = ModelMatcher.CandidatesFromImport(
            package.Sequence.ModelNames, package.Metadata, package.Sequence.ModelEffectCounts);
        var report = ModelMatcher.MatchModels(imported, user, pixel_threshold, overrides ?? [],
            importedSource: importFile, hasImportedMetadata: package.Metadata is not null,
            timingTracksPreserved: package.Sequence.TimingTrackNames.Count, extractedAssets: package.Assets);

        string outputPath;
        try
        {
            (outputPath, var missing, var warnings) = SequenceGenerator.Generate(
                package.Document.Root!, report, showPath!, fallbackName: PythonPath.Stem(importFile));
            report.MissingAssets = missing;
            report.Warnings.AddRange(warnings);
        }
        catch (Exception ex) when (ex is not McpException)
        {
            return Remapped(RemapResult.Failure($"Failed to generate remapped sequence: {ex.Message}"));
        }

        return Remapped(new RemapResult(true, outputPath, report));
    }

    /// <summary>A RemapResult as upstream's <c>model_dump()</c>, with floats kept as floats.</summary>
    private static JsonObject Remapped(RemapResult result) =>
        JsonNode.Parse(JsonSerializer.Serialize(result, PythonOutput.SerializerOptions))!.AsObject();

    /// <summary>Upstream <c>full_analysis</c>, stems included when <c>audio.enable_stems</c> is on.</summary>
    private SongAnalysis Analyze(string path) => AudioTools.FullAnalysis(cache, store, models, path, logger);

    /// <summary>The song's vocal tracks, loading Whisper once for both.</summary>
    private List<LyricTrack> VocalTracks(string path)
    {
        var model = new Lazy<WhisperModel>(() => whisper.LoadBase());
        return LyricsExtractor.TryExtractVocalTracks(path, () => model.Value, () => models.LoadHtDemucs(), logger);
    }

    /// <summary>
    /// Upstream <c>_resolve_show</c>: the named show, or the only one configured. Otherwise an error, or a request to
    /// ask the user which show to use.
    /// </summary>
    private (string? Path, JsonObject? Problem) ResolveShow(string? showName)
    {
        var config = store.Current;
        if (!string.IsNullOrEmpty(showName))
        {
            var path = config.GetShowPath(showName);
            if (path is null || !(Directory.Exists(path) || File.Exists(path)))
            {
                return (null, new JsonObject
                {
                    ["error"] = $"Show '{showName}' not found.",
                    ["available_shows"] = Names(config.ListShows()),
                    ["action_required"] = "Ask the user which show folder to use.",
                });
            }

            return (path, null);
        }

        var shows = config.ListShows();
        if (shows.Count == 0)
        {
            return (null, new JsonObject
            {
                ["error"] = "No show folders configured.",
                ["action_required"] = "Ask the user for their xLights show directory and call add_show_folder.",
            });
        }

        if (shows.Count == 1)
        {
            return (config.GetShowPath(shows[0]), null);
        }

        return (null, new JsonObject
        {
            ["status"] = "show_selection_required",
            ["available_shows"] = Names(shows),
            ["active_show"] = config.ActiveShow,
            ["action_required"] =
                "Multiple show folders are configured. Ask the user which show this sequence should go into. " +
                "Then call this tool again with the show_name parameter set.",
        });
    }

    private static JsonArray Names(IEnumerable<string> names) => [.. names.Select(n => (JsonNode)n)];

    private static JsonObject Error(string message) => new() { ["error"] = message };
}
