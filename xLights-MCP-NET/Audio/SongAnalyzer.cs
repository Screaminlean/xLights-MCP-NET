using System.Text.Json.Serialization;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Dsp;
using XLightsMcp.Audio.Spectrum;
using XLightsMcp.Audio.Structure;

namespace XLightsMcp.Audio;

// JSON names match the upstream pydantic models so tool output stays compatible.

/// <summary>Paths to separated stems (upstream <c>StemPaths</c>). Stem separation is not ported, so this is always empty.</summary>
public sealed class StemPaths
{
    [JsonPropertyName("vocals")] public string Vocals { get; init; } = "";
    [JsonPropertyName("drums")] public string Drums { get; init; } = "";
    [JsonPropertyName("bass")] public string Bass { get; init; } = "";
    [JsonPropertyName("other")] public string Other { get; init; } = "";
    [JsonPropertyName("available")] public bool Available { get; init; }
}

/// <summary>Onsets and energy for one stem (upstream <c>StemOnsets</c>).</summary>
public sealed class StemOnsets
{
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("onset_times")] public double[] OnsetTimes { get; init; } = [];
    [JsonPropertyName("energy")] public double[] Energy { get; init; } = [];
    [JsonPropertyName("energy_times")] public double[] EnergyTimes { get; init; } = [];
    [JsonPropertyName("mean_energy")] public double MeanEnergy { get; init; }
}

/// <summary>Per-stem analysis (upstream <c>StemAnalysis</c>); unavailable until stem separation is ported.</summary>
public sealed class StemAnalysis
{
    [JsonPropertyName("available")] public bool Available { get; init; }
    [JsonPropertyName("stems")] public Dictionary<string, StemOnsets> Stems { get; init; } = [];
}

/// <summary>Complete analysis of a music file (upstream <c>SongAnalysis</c>).</summary>
public sealed class SongAnalysis
{
    [JsonPropertyName("file_path")] public required string FilePath { get; init; }
    [JsonPropertyName("file_name")] public required string FileName { get; init; }
    [JsonPropertyName("duration_seconds")] public double DurationSeconds { get; init; }
    [JsonPropertyName("beats")] public required BeatMap Beats { get; init; }
    [JsonPropertyName("spectrum")] public required SpectrumAnalysis Spectrum { get; init; }
    [JsonPropertyName("sections")] public required SongSection[] Sections { get; init; }
    [JsonPropertyName("stems")] public StemPaths Stems { get; init; } = new();
    [JsonPropertyName("stem_analysis")] public StemAnalysis StemAnalysis { get; init; } = new();
}

/// <summary>The cacheable part of a song analysis (upstream <c>CoreAnalysis</c>).</summary>
public sealed record CoreAnalysis(BeatMap Beats, SpectrumAnalysis Spectrum, SongSection[] Sections);

/// <summary>
/// Port of upstream <c>analyzer.full_analysis</c> without stem separation: one decode and one STFT feed
/// beats, spectrum and sections.
/// </summary>
public static class SongAnalyzer
{
    public static CoreAnalysis AnalyzeCore(AudioBuffer audio)
    {
        AudioLoader.Validate(audio);
        int sr = audio.SampleRate;
        var magnitude = Spectrogram.Compute(audio.Samples, sr, BeatAnalyzer.FrameLength, BeatAnalyzer.HopLength);
        var rms = SpectralFeatures.Rms(audio.Samples, BeatAnalyzer.FrameLength, BeatAnalyzer.HopLength);

        var rhythm = RhythmFeatures.Prepare(magnitude);
        var bank = ChromaFilterBank.Create(sr, BeatAnalyzer.FrameLength);
        var chroma = new double[rhythm.Harmonic.FrameCount][];
        Parallel.For(0, chroma.Length, t => chroma[t] = bank.Frame(rhythm.Harmonic.Frames[t]));

        var beats = BeatAnalyzer.Analyze(rhythm.OnsetEnvelope, f => chroma[f], chroma.Length, audio.DurationSeconds, sr, BeatAnalyzer.HopLength);
        var spectrum = SpectrumAnalyzer.Analyze(audio, useSimpleBands: true, magnitude, rms);
        var sections = StructureAnalyzer.Analyze(audio.Samples.Length, sr, beats, magnitude, rms, chroma);
        return new CoreAnalysis(beats, spectrum, sections);
    }

    /// <summary>Wraps a core analysis with the file details, as upstream's <c>SongAnalysis</c>.</summary>
    public static SongAnalysis ToSongAnalysis(string audioPath, CoreAnalysis core) => new()
    {
        FilePath = audioPath,
        FileName = Path.GetFileName(audioPath),
        DurationSeconds = core.Spectrum.DurationSeconds,
        Beats = core.Beats,
        Spectrum = core.Spectrum,
        Sections = core.Sections,
    };
}
