using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using XLightsMcp.Audio;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Caching;
using XLightsMcp.Audio.Spectrum;
using XLightsMcp.Audio.Structure;
using XLightsMcp.Config;

namespace XLightsMcp.Tools;
/// <summary>Audio analysis tools, mirroring the upstream server's tool names.</summary>
/// <remarks>
/// Results are cached on disk per audio file (see <see cref="AnalysisCache"/>). Parameter names are snake_case
/// because the SDK publishes them as written, and clients expect upstream's argument names.
/// </remarks>
internal class AudioTools(AnalysisCache cache, ConfigStore config)
{
    [McpServerTool(Name = "analyze_song", ReadOnly = true, Idempotent = true)]
    [Description(
        "Analyze a music file for light show sequencing. " +
        "Performs full audio analysis: beat detection, song structure, frequency spectrum and energy profile. " +
        "Source separation (stems) is not available in this server. Supports MP3 and WAV files.")]
    public SongAnalysis AnalyzeSong(
        [Description("Path to the .mp3 or .wav file to analyze")] string mp3_path)
        => Run("Audio analysis", () =>
        {
            var path = PythonPath.Expand(mp3_path);
            return SongAnalyzer.ToSongAnalysis(path, Core(path));
        });

    [McpServerTool(Name = "get_song_structure", ReadOnly = true, Idempotent = true)]
    [Description(
        "Get the verse/chorus/bridge structure of a song: labelled sections with start and end times in seconds " +
        "and relative energy. Supports MP3 and WAV files.")]
    public SongStructure GetSongStructure(
        [Description("Path to the .mp3 or .wav file")] string mp3_path)
        => Run("Structure analysis", () =>
        {
            var path = PythonPath.Expand(mp3_path);
            // Sections need beats and the spectrogram anyway, so a miss runs (and caches) the whole core analysis.
            var sections = cache.GetOrCompute(path, SampleRate, () => Core(path).Sections);
            return new SongStructure(sections);
        });

    [McpServerTool(Name = "get_energy_profile", ReadOnly = true, Idempotent = true)]
    [Description(
        "Get energy and frequency band analysis for a song. " +
        "Returns loudness curve and bass/mid/high energy over time. Supports MP3 and WAV files.")]
    public SpectrumAnalysis GetEnergyProfile(
        [Description("Path to the .mp3 or .wav file")] string mp3_path)
        => Run("Energy analysis", () =>
        {
            var path = PythonPath.Expand(mp3_path);
            int sr = SampleRate;
            return cache.GetOrCompute(path, sr, () => SpectrumAnalyzer.Analyze(path, sr));
        });

    [McpServerTool(Name = "get_beat_map", ReadOnly = true, Idempotent = true)]
    [Description(
        "Get beat and downbeat timestamps for a song. " +
        "Returns tempo, beat, downbeat and onset times in seconds, beats per bar, and tempo over time. " +
        "Supports MP3 and WAV files.")]
    public BeatMap GetBeatMap(
        [Description("Path to the .mp3 or .wav file")] string mp3_path)
        => Run("Beat analysis", () =>
        {
            var path = PythonPath.Expand(mp3_path);
            int sr = SampleRate;
            return cache.GetOrCompute(path, sr, () => BeatAnalyzer.Analyze(path, sr));
        });

    private CoreAnalysis Core(string path)
    {
        return Core(cache, path, SampleRate);
    }

    /// <summary>Upstream <c>full_analysis</c> without stems: beats, spectrum and sections, from the cache when it can.</summary>
    internal static CoreAnalysis Core(AnalysisCache cache, string path, int sr) =>
        cache.GetOrCompute(path, sr, () => SongAnalyzer.AnalyzeCore(AudioLoader.Load(path, sr)));

    /// <summary>config.json's <c>audio.sample_rate</c> (22,050 Hz by default), as upstream uses.</summary>
    private int SampleRate => config.Current.Audio.SampleRate;

    /// <summary>Runs an analysis, turning failures into messages the client sees, as upstream's error dicts do.</summary>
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
