using System.ComponentModel;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using XLightsMcp.Config;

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

    private static JsonObject Error(string message) => new() { ["error"] = message };

    /// <summary>Python's <c>repr</c> of a list of strings, as upstream's messages show it: <c>['a', 'b']</c>.</summary>
    internal static string PythonList(IEnumerable<string> items) =>
        "[" + string.Join(", ", items.Select(PythonRepr)) + "]";

    private static string PythonRepr(string s)
    {
        // Python quotes with ' unless the string contains ' and no ".
        char quote = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
        var escaped = s.Replace("\\", "\\\\");
        if (quote == '\'')
        {
            escaped = escaped.Replace("'", "\\'");
        }

        return quote + escaped + quote;
    }
}
