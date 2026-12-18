using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using XLightsMcp.Audio;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Caching;
using XLightsMcp.Audio.Spectrum;
using XLightsMcp.Audio.Structure;

namespace XLightsMcp.Tools;
/// <summary>Audio analysis tools, mirroring the upstream server's tool names.</summary>
/// <remarks>Results are cached on disk per audio file (see <see cref="AnalysisCache"/>).</remarks>
internal class AudioTools(AnalysisCache cache)
{
    [McpServerTool(Name = "analyze_song", ReadOnly = true, Idempotent = true)]
    [Description(
        "Analyze a music file for light show sequencing. " +
        "Performs full audio analysis: beat detection, song structure, frequency spectrum and energy profile. " +
        "Source separation (stems) is not available in this server. Supports MP3 and WAV files.")]
    public SongAnalysis AnalyzeSong(
        [Description("Path to the .mp3 or .wav file to analyze")] string mp3Path)
        => Run("Audio analysis", () =>
        {
            var path = ExpandPath(mp3Path);
            return SongAnalyzer.ToSongAnalysis(path, Core(path));
        });

    [McpServerTool(Name = "get_song_structure", ReadOnly = true, Idempotent = true)]
    [Description(
        "Get the verse/chorus/bridge structure of a song: labelled sections with start and end times in seconds " +
        "and relative energy. Supports MP3 and WAV files.")]
    public SongStructure GetSongStructure(
        [Description("Path to the .mp3 or .wav file")] string mp3Path)
        => Run("Structure analysis", () =>
        {
            var path = ExpandPath(mp3Path);
            // Sections need beats and the spectrogram anyway, so a miss runs (and caches) the whole core analysis.
            var sections = cache.GetOrCompute(path, AudioLoader.DefaultSampleRate, () => Core(path).Sections);
            return new SongStructure(sections);
        });

    [McpServerTool(Name = "get_energy_profile", ReadOnly = true, Idempotent = true)]
    [Description(
        "Get energy and frequency band analysis for a song. " +
        "Returns loudness curve and bass/mid/high energy over time. Supports MP3 and WAV files.")]
    public SpectrumAnalysis GetEnergyProfile(
        [Description("Path to the .mp3 or .wav file")] string mp3Path)
        => Run("Energy analysis", () =>
        {
            var path = ExpandPath(mp3Path);
            const int sr = AudioLoader.DefaultSampleRate;
            return cache.GetOrCompute(path, sr, () => SpectrumAnalyzer.Analyze(path, sr));
        });

    [McpServerTool(Name = "get_beat_map", ReadOnly = true, Idempotent = true)]
    [Description(
        "Get beat and downbeat timestamps for a song. " +
        "Returns tempo, beat, downbeat and onset times in seconds, beats per bar, and tempo over time. " +
        "Supports MP3 and WAV files.")]
    public BeatMap GetBeatMap(
        [Description("Path to the .mp3 or .wav file")] string mp3Path)
        => Run("Beat analysis", () =>
        {
            var path = ExpandPath(mp3Path);
            const int sr = AudioLoader.DefaultSampleRate;
            return cache.GetOrCompute(path, sr, () => BeatAnalyzer.Analyze(path, sr));
        });

    private CoreAnalysis Core(string path)
    {
        const int sr = AudioLoader.DefaultSampleRate;
        return cache.GetOrCompute(path, sr, () => SongAnalyzer.AnalyzeCore(AudioLoader.Load(path, sr)));
    }

    /// <summary>Runs an analysis, turning failures into messages the client sees, as upstream's error dicts do.</summary>
    private static T Run<T>(string what, Func<T> analysis)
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

    /// <summary>
    /// Equivalent of Python's <c>str(Path(path).expanduser())</c>, which upstream reports as <c>file_path</c>:
    /// a leading <c>~</c> becomes the home folder, then the path is normalised as <see cref="NormalizePath"/> does.
    /// </summary>
    internal static string ExpandPath(string path)
    {
        if (path == "~" || path.StartsWith("~/") || path.StartsWith(@"~\"))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            path = Path.Combine(home, path.Length > 2 ? path[2..] : string.Empty);
        }

        return NormalizePath(path, OperatingSystem.IsWindows());
    }

    /// <summary>
    /// pathlib's normalisation: on Windows <c>/</c> becomes <c>\</c>; repeated separators collapse; <c>.</c> segments
    /// and a trailing separator are dropped. Like pathlib, <c>..</c> is kept and relative paths stay relative.
    /// </summary>
    internal static string NormalizePath(string path, bool windows)
    {
        if (path.Length == 0)
        {
            return ".";
        }

        char sep = windows ? '\\' : '/';
        if (windows)
        {
            path = path.Replace('/', '\\');
        }

        string anchor;
        string rest;
        if (windows && path.StartsWith(@"\\") && !path.StartsWith(@"\\\"))
        {
            // UNC: \\server\share is the anchor, and pathlib writes it with a trailing separator.
            var unc = path[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (unc.Length >= 2)
            {
                anchor = $@"\\{unc[0]}\{unc[1]}\";
                return anchor + string.Join(sep, unc.Skip(2).Where(p => p != "."));
            }

            anchor = @"\";
            rest = path;
        }
        else if (windows && path.Length >= 2 && path[1] == ':')
        {
            rest = path[2..];
            anchor = path[..2] + (rest.StartsWith('\\') ? @"\" : "");
        }
        else if (!windows && path.StartsWith("//") && !path.StartsWith("///"))
        {
            anchor = "//"; // POSIX keeps exactly two leading slashes
            rest = path;
        }
        else
        {
            anchor = path[0] == sep ? sep.ToString() : "";
            rest = path;
        }

        var parts = rest.Split(sep, StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".");
        var result = anchor + string.Join(sep, parts);
        return result.Length == 0 ? "." : result;
    }
}
