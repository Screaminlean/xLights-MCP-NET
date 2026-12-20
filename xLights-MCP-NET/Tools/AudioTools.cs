using System.ComponentModel;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using XLightsMcp.Audio;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Caching;
using XLightsMcp.Audio.Separation;
using XLightsMcp.Audio.Spectrum;
using XLightsMcp.Audio.Structure;
using XLightsMcp.Config;

namespace XLightsMcp.Tools;
/// <summary>Audio analysis tools, mirroring the upstream server's tool names.</summary>
/// <remarks>
/// Results are cached on disk per audio file (see <see cref="AnalysisCache"/>). Parameter names are snake_case
/// because the SDK publishes them as written, and clients expect upstream's argument names.
/// </remarks>
internal class AudioTools(AnalysisCache cache, ConfigStore config, DemucsModelStore models, ILogger<AudioTools>? logger = null)
{
    [McpServerTool(Name = "analyze_song", ReadOnly = true, Idempotent = true)]
    [Description(
        "Analyze a music file for light show sequencing. " +
        "Performs full audio analysis: beat detection, song structure, frequency spectrum, energy profile, and " +
        "optionally source separation. Supports MP3 and WAV files.")]
    public object AnalyzeSong(
        [Description("Path to the .mp3 or .wav file to analyze")] string mp3_path)
        => Analyze("Audio analysis", mp3_path, path => FullAnalysis(cache, config, models, path, logger));

    [McpServerTool(Name = "get_song_structure", ReadOnly = true, Idempotent = true)]
    [Description(
        "Get the verse/chorus/bridge structure of a song: labelled sections with start and end times in seconds " +
        "and relative energy. Supports MP3 and WAV files.")]
    public object GetSongStructure(
        [Description("Path to the .mp3 or .wav file")] string mp3_path)
        => Analyze("Structure analysis", mp3_path, path =>
        {
            // Sections need beats and the spectrogram anyway, so a miss runs (and caches) the whole core analysis.
            var sections = cache.GetOrCompute(path, SampleRate, () => Core(path).Sections);
            return new SongStructure(sections);
        });

    [McpServerTool(Name = "get_energy_profile", ReadOnly = true, Idempotent = true)]
    [Description(
        "Get energy and frequency band analysis for a song. " +
        "Returns loudness curve and bass/mid/high energy over time. Supports MP3 and WAV files.")]
    public object GetEnergyProfile(
        [Description("Path to the .mp3 or .wav file")] string mp3_path)
        => Analyze("Energy analysis", mp3_path, path =>
        {
            int sr = SampleRate;
            return cache.GetOrCompute(path, sr, () => SpectrumAnalyzer.Analyze(path, sr));
        });

    [McpServerTool(Name = "get_beat_map", ReadOnly = true, Idempotent = true)]
    [Description(
        "Get beat and downbeat timestamps for a song. " +
        "Returns tempo, beat, downbeat and onset times in seconds, beats per bar, and tempo over time. " +
        "Supports MP3 and WAV files.")]
    public object GetBeatMap(
        [Description("Path to the .mp3 or .wav file")] string mp3_path)
        => Analyze("Beat analysis", mp3_path, path =>
        {
            int sr = SampleRate;
            return cache.GetOrCompute(path, sr, () => BeatAnalyzer.Analyze(path, sr));
        });

    private CoreAnalysis Core(string path)
    {
        return Core(cache, path, SampleRate);
    }

    /// <summary>
    /// Upstream <c>full_analysis</c>: the core analysis (cached), then, when <c>audio.enable_stems</c> is on, the
    /// song's stems (separated and saved beside it the first time) and their onsets and energy.
    /// </summary>
    internal static SongAnalysis FullAnalysis(AnalysisCache cache, ConfigStore config, DemucsModelStore models, string path, ILogger? logger = null)
    {
        logger ??= NullLogger.Instance;
        var audio = config.Current.Audio;
        var core = Core(cache, path, audio.SampleRate);

        // Upstream always separates with htdemucs; its demucs_model setting is not passed on.
        var stems = new StemPaths();
        var stemAnalysis = new StemAnalysis();
        if (audio.EnableStems)
        {
            try
            {
                stems = StemSeparator.SeparateStems(path, () => models.LoadHtDemucs(), logger: logger);
                if (stems.Available)
                {
                    stemAnalysis = SongAnalyzer.AnalyzeStems(stems, audio.SampleRate, logger);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogInformation("Stem analysis unavailable: {Error}", e.Message);
            }
        }

        return SongAnalyzer.ToSongAnalysis(path, core, stems, stemAnalysis);
    }

    /// <summary>Upstream <c>full_analysis</c> without stems: beats, spectrum and sections, from the cache when it can.</summary>
    internal static CoreAnalysis Core(AnalysisCache cache, string path, int sr) =>
        cache.GetOrCompute(path, sr, () => SongAnalyzer.AnalyzeCore(AudioLoader.Load(path, sr)));

    /// <summary>config.json's <c>audio.sample_rate</c> (22,050 Hz by default), as upstream uses.</summary>
    private int SampleRate => config.Current.Audio.SampleRate;

    /// <summary>
    /// Upstream's audio tools: <c>{"error": "File not found: ..."}</c> when nothing is at the path, the analysis's
    /// result, or <c>{"error": "{what} failed: ..."}</c> when it fails.
    /// </summary>
    private static object Analyze(string what, string mp3Path, Func<string, object> analysis)
    {
        var path = PythonPath.Expand(mp3Path);
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return new JsonObject { ["error"] = $"File not found: {path}" };
        }

        try
        {
            return analysis(path);
        }
        catch (Exception ex)
        {
            return new JsonObject { ["error"] = $"{what} failed: {ex.Message}" };
        }
    }

    /// <summary>Runs an analysis, turning failures into messages the client sees.</summary>
    internal static T Run<T>(string what, Func<T> analysis)
    {
        try
        {
            return analysis();
        }
        catch (Exception ex) when (ex is FileNotFoundException or NotSupportedException or InvalidDataException)
        {
            // McpException messages reach the client; other exceptions are reported generically.
            throw new McpException(ex.Message, ex);
        }
        catch (Exception ex)
        {
            throw new McpException($"{what} failed: {ex.Message}", ex);
        }
    }
}
