using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Xml;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using XLightsMcp.Config;
using XLightsMcp.Show;

namespace XLightsMcp.Tools;

/// <summary>
/// Show folder management, mirroring upstream's tools. Like upstream, problems are returned as
/// <c>{"error": ..., "action_required": ...}</c> results rather than tool errors, so the client is told what to ask the user.
/// Parameter names are snake_case because the SDK publishes them as written, and clients expect upstream's names.
/// </summary>
internal class ShowTools(ConfigStore store)
{
    [McpServerTool(Name = "list_shows", ReadOnly = true)]
    [Description(
        "List all configured xLights show folders. " +
        "Returns the available show folders (e.g., Christmas, Halloween) and indicates which one is currently active.")]
    public JsonObject ListShows()
    {
        var config = store.Current;
        if (config.ShowFolders.Count == 0)
        {
            if (config.DetectedFolders.Count > 0)
            {
                var detected = new JsonObject();
                foreach (var (name, path) in config.DetectedFolders)
                {
                    detected[name] = PythonPath.Expand(path);
                }

                return new JsonObject
                {
                    ["status"] = "setup_required",
                    ["detected_folders"] = detected,
                    ["action_required"] =
                        "xLights show folders were detected at the paths listed above. " +
                        "Ask the user if they'd like to use these, or provide their own show directory path. " +
                        "Call add_show_folder with the path they choose.",
                };
            }

            return new JsonObject
            {
                ["error"] = "No xLights show folders found.",
                ["action_required"] =
                    "Ask the user for the full path to their xLights show directory. " +
                    "This is the folder that contains their xlights_rgbeffects.xml file. " +
                    "Once they provide it, call add_show_folder with the path.",
            };
        }

        var shows = new JsonObject();
        foreach (var (name, folder) in config.ShowFolders)
        {
            var path = PythonPath.Expand(folder);
            shows[name] = new JsonObject
            {
                ["path"] = path,
                ["exists"] = Directory.Exists(path) || File.Exists(path),
                ["active"] = name == config.ActiveShow,
            };
        }

        return new JsonObject { ["shows"] = shows, ["active"] = config.ActiveShow };
    }

    [McpServerTool(Name = "add_show_folder")]
    [Description(
        "Add an xLights show folder by path. " +
        "Use this to confirm a detected show folder or provide a custom path. " +
        "The folder must contain an xlights_rgbeffects.xml file.")]
    public JsonObject AddShowFolder(
        [Description("Full filesystem path to the xLights show folder")] string path,
        [Description("Optional display name for the show (derived from folder name if omitted)")] string? name = null)
    {
        var showPath = PythonPath.Resolve(path);
        if (!Directory.Exists(showPath) && !File.Exists(showPath))
        {
            return Error($"Path does not exist: {showPath}");
        }

        if (!Directory.Exists(showPath))
        {
            return Error($"Path is not a directory: {showPath}");
        }

        if (!File.Exists(Path.Combine(showPath, ConfigStore.RgbEffectsFile)))
        {
            return new JsonObject
            {
                ["error"] = $"Not a valid xLights show folder (missing xlights_rgbeffects.xml): {showPath}",
                ["hint"] = "The show folder should contain xlights_rgbeffects.xml, which xLights creates automatically.",
            };
        }

        var showName = string.IsNullOrEmpty(name) ? Path.GetFileName(showPath).ToLowerInvariant() : name;
        return store.Update(config =>
        {
            config.ShowFolders[showName] = showPath;
            if (config.ActiveShow.Length == 0)
            {
                config.ActiveShow = showName;
            }

            config.DetectedFolders = [];
            return new JsonObject
            {
                ["success"] = true,
                ["show_name"] = showName,
                ["path"] = showPath,
                ["active"] = config.ActiveShow == showName,
            };
        });
    }

    [McpServerTool(Name = "switch_show")]
    [Description("Switch the active xLights show folder.")]
    public JsonObject SwitchShow(
        [Description("Name of the show to activate (e.g., \"christmas\", \"halloween\")")] string show_name)
    {
        var config = store.Current;
        if (!config.ShowFolders.ContainsKey(show_name))
        {
            return Error($"Unknown show '{show_name}'. Available: {PythonList(config.ListShows())}");
        }

        return store.Update(c =>
        {
            c.ActiveShow = show_name;
            return new JsonObject { ["active_show"] = show_name, ["path"] = c.ActiveShowPath };
        });
    }

    [McpServerTool(Name = "list_models", ReadOnly = true, Idempotent = true)]
    [Description(
        "List all light models in the active xLights show. " +
        "Returns model names, types, controller assignments, and channel info.")]
    public JsonObject ListModels()
    {
        if (ActiveShowFolder() is not { } show)
        {
            return NoActiveShow();
        }

        var models = ReadShowFile(() => ShowReader.LoadModels(show.Path));
        return new JsonObject
        {
            ["show"] = show.Name,
            ["model_count"] = models.Count,
            ["models"] = JsonSerializer.SerializeToNode(models, ShowJsonContext.Default.ListLightModel),
        };
    }

    [McpServerTool(Name = "list_controllers", ReadOnly = true, Idempotent = true)]
    [Description(
        "List all controllers configured in the active xLights show. " +
        "Returns controller names, IPs, protocols, and channel counts.")]
    public JsonObject ListControllers()
    {
        if (ActiveShowFolder() is not { } show)
        {
            return NoActiveShow();
        }

        var controllers = ReadShowFile(() => ShowReader.LoadControllers(show.Path));
        return new JsonObject
        {
            ["show"] = show.Name,
            ["controller_count"] = controllers.Count,
            ["controllers"] = JsonSerializer.SerializeToNode(controllers, ShowJsonContext.Default.ListController),
        };
    }

    [McpServerTool(Name = "list_sequences", ReadOnly = true, Idempotent = true)]
    [Description("List all sequences (.xsq files) in the active show folder.")]
    public JsonObject ListSequences()
    {
        if (ActiveShowFolder() is not { } show)
        {
            return NoActiveShow();
        }

        var sequences = new JsonArray();
        foreach (var xsq in ShowReader.FindSequences(show.Path))
        {
            sequences.Add(new JsonObject { ["name"] = PythonPath.Stem(xsq), ["path"] = xsq });
        }

        return new JsonObject
        {
            ["show"] = show.Name,
            ["sequence_count"] = sequences.Count,
            ["sequences"] = sequences,
        };
    }

    [McpServerTool(Name = "inspect_sequence", ReadOnly = true, Idempotent = true)]
    [Description(
        "Inspect an existing xLights sequence file. " +
        "Shows the song info, duration, models used, and effect summary.")]
    public JsonObject InspectSequence(
        [Description("Name of the sequence (without .xsq extension)")] string sequence_name)
    {
        // Unlike the other show tools, upstream only checks that a show is set here, not that its folder exists.
        var showPath = store.Current.ActiveShowPath;
        if (showPath is null)
        {
            return Error("No active show configured");
        }

        var xsqPath = PythonPath.Join(showPath, sequence_name + ".xsq");
        if (!File.Exists(xsqPath) && !Directory.Exists(xsqPath))
        {
            var match = ShowReader.FindSequences(showPath).FirstOrDefault(p => PythonPath.Stem(p) == sequence_name);
            if (match is null)
            {
                return Error($"Sequence not found: {sequence_name}");
            }

            xsqPath = match;
        }

        SequenceSummary summary;
        try
        {
            summary = SequenceReader.ReadSummary(xsqPath);
        }
        catch (XmlException ex)
        {
            return Error($"Failed to parse {xsqPath}: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new McpException(ex.Message, ex);
        }

        return JsonSerializer.SerializeToNode(summary, ShowJsonContext.Default.SequenceSummary)!.AsObject();
    }

    [McpServerTool(Name = "list_effects", ReadOnly = true, Idempotent = true)]
    [Description(
        "List all available xLights effects with descriptions. " +
        "Returns effect names, descriptions, and which model types they work best on.")]
    public JsonObject ListEffects() => new()
    {
        ["effects"] = JsonSerializer.SerializeToNode(EffectLibrary.Effects, ShowJsonContext.Default.IReadOnlyListEffectDef),
    };

    /// <summary>The active show's name and folder, when one is set and its folder exists.</summary>
    private (string Name, string Path)? ActiveShowFolder()
    {
        var config = store.Current;
        var path = config.ActiveShowPath;
        return path is not null && (Directory.Exists(path) || File.Exists(path)) ? (config.ActiveShow, path) : null;
    }

    private static JsonObject NoActiveShow() => new()
    {
        ["error"] = "No active show folder configured.",
        ["action_required"] = "Ask the user for the path to their xLights show directory and call add_show_folder.",
    };

    /// <summary>
    /// Runs a read of the show's files. As upstream lets them propagate, a file that can't be read or parsed
    /// fails the tool call, but with the reason in the message.
    /// </summary>
    private static T ReadShowFile<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    private static JsonObject Error(string message) => new() { ["error"] = message };

    /// <summary>Python's <c>repr</c> of a list of strings, as upstream's messages show it: <c>['a', 'b']</c>.</summary>
    internal static string PythonList(IEnumerable<string> items) =>
        "[" + string.Join(", ", items.Select(PythonText.Repr)) + "]";
}

[JsonSerializable(typeof(List<LightModel>))]
[JsonSerializable(typeof(List<Controller>))]
[JsonSerializable(typeof(SequenceSummary))]
[JsonSerializable(typeof(IReadOnlyList<EffectDef>))]
internal sealed partial class ShowJsonContext : JsonSerializerContext;
