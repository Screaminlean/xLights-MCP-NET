using System.Text.Json.Serialization;

namespace XLightsMcp.Config;

// Same shape and JSON names as upstream's config.py, for parity. The file itself lives only in ~/.xlights-mcp-net.

/// <summary>Falcon Pi Player connection settings (upstream <c>FPPConfig</c>).</summary>
public sealed class FppConfig
{
    [JsonPropertyName("host")] public string Host { get; set; } = "fpp.local";
    [JsonPropertyName("port")] public int Port { get; set; } = 80;
    [JsonPropertyName("timeout")] public double Timeout { get; set; } = 10.0;

    // Not in upstream: for a player with its UI password turned on, which also guards the API. Sent as HTTP Basic
    // authentication when a username is set; left out of config.json when unset, so the file keeps upstream's shape.
    [JsonPropertyName("username"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Username { get; set; }

    [JsonPropertyName("password"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Password { get; set; }
}

/// <summary>Audio analysis settings (upstream <c>AudioConfig</c>).</summary>
public sealed class AudioConfig
{
    /// <summary>Where analysis results are cached. <c>XLIGHTS_MCP_NET_CACHE_DIR</c> overrides it.</summary>
    [JsonPropertyName("cache_dir")] public string CacheDir { get; set; } = ConfigStore.DefaultCacheDirectory();

    /// <summary>Kept for upstream compatibility; stem separation is not ported.</summary>
    [JsonPropertyName("demucs_model")] public string DemucsModel { get; set; } = "htdemucs";

    [JsonPropertyName("sample_rate")] public int SampleRate { get; set; } = 22050;

    /// <summary>xLights' standard frame: 25 ms (40 fps).</summary>
    [JsonPropertyName("frame_rate_ms")] public int FrameRateMs { get; set; } = 25;

    /// <summary>Kept for upstream compatibility; the madmom model is not ported.</summary>
    [JsonPropertyName("use_madmom")] public bool UseMadmom { get; set; }

    /// <summary>Kept for upstream compatibility; stem separation is not ported.</summary>
    [JsonPropertyName("enable_stems")] public bool EnableStems { get; set; } = true;
}

/// <summary>Main server configuration (upstream <c>ServerConfig</c>).</summary>
public sealed class ServerConfig
{
    /// <summary>Show name to folder path.</summary>
    [JsonPropertyName("show_folders")] public Dictionary<string, string> ShowFolders { get; set; } = [];

    [JsonPropertyName("active_show")] public string ActiveShow { get; set; } = "";

    /// <summary>Folders found by auto-detection, offered to the user until they add one.</summary>
    [JsonPropertyName("detected_folders")] public Dictionary<string, string> DetectedFolders { get; set; } = [];

    [JsonPropertyName("fpp")] public FppConfig Fpp { get; set; } = new();
    [JsonPropertyName("audio")] public AudioConfig Audio { get; set; } = new();

    /// <summary>The active show's folder, or null when none is set.</summary>
    [JsonIgnore]
    public string? ActiveShowPath => GetShowPath(ActiveShow);

    public string? GetShowPath(string showName) =>
        ShowFolders.TryGetValue(showName, out var folder) && folder.Length > 0
            ? Tools.PythonPath.Expand(folder)
            : null;

    public IReadOnlyList<string> ListShows() => [.. ShowFolders.Keys];
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ServerConfig))]
internal sealed partial class ConfigJsonContext : JsonSerializerContext;
