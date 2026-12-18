using System.ComponentModel;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using XLightsMcp.Audio;
using XLightsMcp.Audio.Caching;
using XLightsMcp.Config;
using XLightsMcp.Sequencer;

namespace XLightsMcp.Tools;

/// <summary>
/// Sequence generation, mirroring upstream's <c>create_sequence</c> and <c>preview_plan</c>.
/// Parameter names are snake_case because the SDK publishes them as written, and clients expect upstream's names.
/// </summary>
internal class SequenceTools(AnalysisCache cache, ConfigStore store)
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
            "to all singing models, or map individual models like {\"Snowman\": \"Vocals\"}. " +
            "Lyrics aren't available in this server, so singing models are sequenced as regular props.")]
        Dictionary<string, string>? vocal_assignments = null,
        [Description(
            "Which show folder to generate the sequence in (e.g., \"christmas\", \"halloween\"). If omitted and " +
            "multiple shows exist, returns available shows so you can ask the user which one to use.")]
        string? show_name = null)
    {
        // palette_hint and vocal_assignments are accepted for compatibility; upstream doesn't use the first, and the
        // second needs lyrics.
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
            () => SequenceEngine.Generate(path, showPath, mode, theme, () => Analyze(path)));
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

    private SongAnalysis Analyze(string path) =>
        SongAnalyzer.ToSongAnalysis(path, AudioTools.Core(cache, path, store.Current.Audio.SampleRate));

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
