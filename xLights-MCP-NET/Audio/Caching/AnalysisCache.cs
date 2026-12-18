using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Spectrum;
using XLightsMcp.Audio.Structure;

namespace XLightsMcp.Audio.Caching;

/// <summary>
/// On-disk cache of analysis results, modelled on upstream <c>audio/cache.py</c>. Entries are keyed by a
/// SHA-256 of the audio file's bytes plus the analysis kind, sample rate, cache version and server version,
/// so editing the song or upgrading the server never serves stale results. Unreadable entries are recomputed,
/// and failures to write are logged and ignored: the cache never makes a tool call fail.
/// There is no eviction, as upstream.
/// </summary>
public sealed class AnalysisCache
{
    /// <summary>Bump when analysis output changes without a server version change.</summary>
    public const int CacheVersion = 1;

    private static readonly string ServerVersion =
        typeof(AnalysisCache).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(AnalysisCache).Assembly.GetName().Version?.ToString()
        ?? "unknown";

    private readonly ILogger _logger;

    public AnalysisCache(string directory, ILogger<AnalysisCache>? logger = null)
    {
        Directory = directory;
        _logger = logger ?? NullLogger<AnalysisCache>.Instance;
    }

    public string Directory { get; }

    /// <summary>
    /// The cache folder: the <c>XLIGHTS_MCP_NET_CACHE_DIR</c> environment variable if set, otherwise config.json's
    /// <c>audio.cache_dir</c> (with <c>~</c> expanded), otherwise <c>~/.xlights-mcp-net/audio_cache</c>.
    /// </summary>
    public static string ResolveDirectory(string? configured)
    {
        var overridden = Environment.GetEnvironmentVariable("XLIGHTS_MCP_NET_CACHE_DIR");
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            return overridden;
        }

        return string.IsNullOrWhiteSpace(configured)
            ? Config.ConfigStore.DefaultCacheDirectory()
            : Tools.PythonPath.Expand(configured);
    }

    public BeatMap GetOrCompute(string audioPath, int sampleRate, Func<BeatMap> compute)
        => GetOrCompute(Beats, audioPath, sampleRate, compute);

    public SpectrumAnalysis GetOrCompute(string audioPath, int sampleRate, Func<SpectrumAnalysis> compute)
        => GetOrCompute(Spectrum, audioPath, sampleRate, compute);

    public SongSection[] GetOrCompute(string audioPath, int sampleRate, Func<SongSection[]> compute)
        => GetOrCompute(Sections, audioPath, sampleRate, compute);

    /// <summary>
    /// Beats, spectrum and sections together, as upstream's <c>CoreAnalysis</c>. They are stored as three
    /// entries, so the single-analysis tools reuse them. Like upstream, results with warnings are not stored.
    /// </summary>
    public CoreAnalysis GetOrCompute(string audioPath, int sampleRate, Func<CoreAnalysis> compute)
    {
        var fileHash = HashFile(audioPath);
        if (fileHash is not null
            && Load(Beats, fileHash, sampleRate) is { } beats
            && Load(Spectrum, fileHash, sampleRate) is { } spectrum
            && Load(Sections, fileHash, sampleRate) is { } sections)
        {
            return new CoreAnalysis(beats, spectrum, sections);
        }

        var core = compute();
        if (fileHash is not null && core.Beats.Warnings.Length == 0)
        {
            Save(Beats, fileHash, sampleRate, core.Beats);
            Save(Spectrum, fileHash, sampleRate, core.Spectrum);
            Save(Sections, fileHash, sampleRate, core.Sections);
        }

        return core;
    }

    /// <summary>
    /// Returns the cached result for this file and settings, or runs <paramref name="compute"/> and stores it.
    /// The file is hashed first, so a missing file throws <see cref="FileNotFoundException"/> as the analysis would.
    /// </summary>
    private T GetOrCompute<T>(Kind<T> kind, string audioPath, int sampleRate, Func<T> compute) where T : class
    {
        var fileHash = HashFile(audioPath);
        if (fileHash is not null && Load(kind, fileHash, sampleRate) is { } cached)
        {
            return cached;
        }

        var result = compute();
        if (fileHash is not null)
        {
            Save(kind, fileHash, sampleRate, result);
        }

        return result;
    }

    /// <summary>An analysis type: its file-name prefix and JSON metadata.</summary>
    private sealed record Kind<T>(string Name, JsonTypeInfo<T> TypeInfo);

    private static readonly Kind<BeatMap> Beats = new("beats", AnalysisJsonContext.Default.BeatMap);
    private static readonly Kind<SpectrumAnalysis> Spectrum = new("spectrum", AnalysisJsonContext.Default.SpectrumAnalysis);
    private static readonly Kind<SongSection[]> Sections = new("sections", AnalysisJsonContext.Default.SongSectionArray);

    internal string EntryPath(string kind, string key) => Path.Combine(Directory, $"{kind}-v{CacheVersion}-{key}.json");

    /// <summary>
    /// SHA-256 of the file's bytes, or null (analyze without the cache) if it can't be read.
    /// A missing file throws <see cref="FileNotFoundException"/> as the analysis would.
    /// </summary>
    private string? HashFile(string audioPath)
    {
        if (!File.Exists(audioPath))
        {
            throw new FileNotFoundException($"File not found: {audioPath}", audioPath);
        }

        try
        {
            using var stream = File.OpenRead(audioPath);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Cannot hash {AudioPath} for the analysis cache; analyzing without it", audioPath);
            return null;
        }
    }

    /// <summary>The entry key: SHA-256 over the file hash and the settings that change results.</summary>
    internal static string Key(string fileHash, string kind, int sampleRate)
    {
        var settings = $"{{\"cache_version\":{CacheVersion},\"file_sha256\":\"{fileHash}\",\"kind\":\"{kind}\",\"sample_rate\":{sampleRate},\"server_version\":\"{ServerVersion}\"}}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(settings)));
    }

    private T? Load<T>(Kind<T> kind, string fileHash, int sampleRate) where T : class
    {
        var path = EntryPath(kind.Name, Key(fileHash, kind.Name, sampleRate));
        var value = Load(path, kind.TypeInfo);
        if (value is not null)
        {
            _logger.LogDebug("Analysis cache hit: {Path}", path);
        }

        return value;
    }

    private void Save<T>(Kind<T> kind, string fileHash, int sampleRate, T value)
        => Save(EntryPath(kind.Name, Key(fileHash, kind.Name, sampleRate)), value, kind.TypeInfo);

    private T? Load<T>(string path, JsonTypeInfo<T> typeInfo) where T : class
    {
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, typeInfo);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Cannot read analysis cache {Path}; recomputing", path);
            return null;
        }
    }

    /// <summary>Writes to a temporary file in the cache folder, then renames it, so readers never see half an entry.</summary>
    private void Save<T>(string path, T value, JsonTypeInfo<T> typeInfo)
    {
        string? temporary = null;
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            temporary = Path.Combine(Directory, $".analysis-{Guid.NewGuid():N}.tmp");
            using (var stream = File.Create(temporary))
            {
                JsonSerializer.Serialize(stream, value, typeInfo);
            }

            File.Move(temporary, path, overwrite: true);
            temporary = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            _logger.LogWarning(ex, "Cannot write analysis cache {Path}", path);
        }
        finally
        {
            if (temporary is not null)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Cannot remove temporary analysis cache {Path}", temporary);
                }
            }
        }
    }
}

/// <summary>Source-generated JSON metadata, so the cache works in trimmed single-file builds.</summary>
[JsonSerializable(typeof(BeatMap))]
[JsonSerializable(typeof(SpectrumAnalysis))]
[JsonSerializable(typeof(SongSection[]))]
internal sealed partial class AnalysisJsonContext : JsonSerializerContext;
