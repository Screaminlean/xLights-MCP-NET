using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using XLightsMcp.Tools;

namespace XLightsMcp.Config;

/// <summary>
/// Loads, auto-detects and saves <c>config.json</c>, as upstream's <c>load_config</c> / <c>save_config</c> do.
/// The config is read once and then kept in memory; every change is written straight back.
/// </summary>
public sealed class ConfigStore
{
    public const string RgbEffectsFile = "xlights_rgbeffects.xml";

    private readonly object _gate = new();
    private readonly IReadOnlyList<string> _detectionRoots;
    private readonly ILogger _logger;
    private ServerConfig? _config;

    /// <param name="directory">Folder holding config.json.</param>
    /// <param name="detectionRoots">Folders whose subfolders are searched for shows; defaults to upstream's list.</param>
    public ConfigStore(string directory, IReadOnlyList<string>? detectionRoots = null, ILogger<ConfigStore>? logger = null)
    {
        Directory = directory;
        _detectionRoots = detectionRoots ?? DefaultDetectionRoots();
        _logger = logger ?? NullLogger<ConfigStore>.Instance;
    }

    public string Directory { get; }

    public string ConfigPath => Path.Combine(Directory, "config.json");

    /// <summary><c>~/.xlights-mcp-net</c>, or the <c>XLIGHTS_MCP_NET_CONFIG_DIR</c> environment variable.</summary>
    public static string DefaultDirectory()
    {
        var overridden = Environment.GetEnvironmentVariable("XLIGHTS_MCP_NET_CONFIG_DIR");
        return string.IsNullOrWhiteSpace(overridden) ? Path.Combine(Home, ".xlights-mcp-net") : overridden;
    }

    /// <summary>The default <c>audio.cache_dir</c>: <c>~/.xlights-mcp-net/audio_cache</c>.</summary>
    public static string DefaultCacheDirectory() => Path.Combine(Home, ".xlights-mcp-net", "audio_cache");

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// The configuration, loaded on first use. A config.json that can't be parsed throws
    /// <see cref="InvalidDataException"/> and is left untouched for the user to fix.
    /// </summary>
    public ServerConfig Current
    {
        get
        {
            lock (_gate)
            {
                return _config ??= Load();
            }
        }
    }

    /// <summary>Applies a change to the configuration and saves it, as one step.</summary>
    public T Update<T>(Func<ServerConfig, T> change)
    {
        lock (_gate)
        {
            var config = _config ??= Load();
            var result = change(config);
            Save(config);
            return result;
        }
    }

    /// <summary>
    /// Upstream <c>load_config</c>: read config.json if it exists, and re-detect if none of its show folders still
    /// exist. On first run, detect show folders but only offer them (as <c>detected_folders</c>), then save.
    /// </summary>
    private ServerConfig Load()
    {
        if (File.Exists(ConfigPath))
        {
            ServerConfig config;
            try
            {
                config = JsonSerializer.Deserialize(File.ReadAllText(ConfigPath), ConfigJsonContext.Default.ServerConfig)
                    ?? throw new JsonException("config.json is empty");
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"Cannot read {ConfigPath}: {ex.Message}. Fix or delete the file and try again.", ex);
            }

            config.ShowFolders ??= [];
            config.DetectedFolders ??= [];
            config.Fpp ??= new();
            config.Audio ??= new();

            if (config.ShowFolders.Count > 0 && !config.ShowFolders.Values.Any(p => System.IO.Directory.Exists(PythonPath.Expand(p))))
            {
                var detected = DetectShowFolders();
                if (detected.Count > 0)
                {
                    config.DetectedFolders = detected;
                    config.ShowFolders = [];
                    config.ActiveShow = "";
                    Save(config);
                }
            }

            return config;
        }

        var fresh = new ServerConfig { DetectedFolders = DetectShowFolders() };
        Save(fresh);
        return fresh;
    }

    /// <summary>
    /// Upstream <c>_find_xlights_show_folders</c>: each subfolder of the detection roots that contains
    /// xlights_rgbeffects.xml, keyed by its lower-cased name (later roots win on a clash).
    /// </summary>
    internal Dictionary<string, string> DetectShowFolders()
    {
        var folders = new Dictionary<string, string>();
        var order = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        foreach (var root in _detectionRoots)
        {
            try
            {
                if (!System.IO.Directory.Exists(root))
                {
                    continue;
                }

                foreach (var child in System.IO.Directory.GetDirectories(root).Order(order))
                {
                    if (File.Exists(Path.Combine(child, RgbEffectsFile)))
                    {
                        folders[Path.GetFileName(child).ToLowerInvariant()] = child;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Cannot search {Root} for xLights show folders", root);
            }
        }

        return folders;
    }

    /// <summary>
    /// Upstream's locations, plus the Windows Documents folder when it isn't <c>~/Documents</c>
    /// (for example when OneDrive has moved it).
    /// </summary>
    private static List<string> DefaultDetectionRoots()
    {
        var roots = new List<string>
        {
            Path.Combine(Home, "Library", "Mobile Documents", "com~apple~CloudDocs", "xLights"), // macOS iCloud
            Path.Combine(Home, "Documents", "xLights"), // macOS/Windows default
        };
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (documents.Length > 0)
        {
            var moved = Path.Combine(documents, "xLights");
            if (!roots.Contains(moved, StringComparer.OrdinalIgnoreCase))
            {
                roots.Add(moved);
            }
        }

        roots.Add(Path.Combine(Home, "xLights")); // Linux / simple
        roots.Add("/opt/xLights"); // Linux system-wide
        return roots;
    }

    /// <summary>
    /// Writes to a temporary file, then renames it, so a crash never leaves half a config.json. As upstream does, on
    /// Linux and macOS the folder is made private to the user (0700) and the file readable only by them (0600), since
    /// it may hold the FPP password.
    /// </summary>
    private void Save(ServerConfig config)
    {
        const UnixFileMode privateFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode privateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        bool unix = !OperatingSystem.IsWindows();
        if (unix)
        {
            System.IO.Directory.CreateDirectory(Directory, privateFolder);
            File.SetUnixFileMode(Directory, privateFolder);
        }
        else
        {
            System.IO.Directory.CreateDirectory(Directory);
        }

        var temporary = Path.Combine(Directory, $".config-{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (unix)
            {
                options.UnixCreateMode = privateFile;
            }

            using (var writer = new StreamWriter(new FileStream(temporary, options), new System.Text.UTF8Encoding(false)))
            {
                writer.Write(JsonSerializer.Serialize(config, ConfigJsonContext.Default.ServerConfig));
            }

            if (unix)
            {
                File.SetUnixFileMode(temporary, privateFile);
            }

            File.Move(temporary, ConfigPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
