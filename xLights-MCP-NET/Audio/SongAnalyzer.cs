using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Dsp;
using XLightsMcp.Audio.Spectrum;
using XLightsMcp.Audio.Structure;

namespace XLightsMcp.Audio;

// JSON names match the upstream pydantic models so tool output stays compatible.

/// <summary>Paths to separated stems (upstream <c>StemPaths</c>).</summary>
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

/// <summary>Per-stem analysis (upstream <c>StemAnalysis</c>).</summary>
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
/// Port of upstream <c>analyzer.full_analysis</c>: one decode and one STFT feed beats, spectrum and sections, and
/// <see cref="AnalyzeStems"/> reads the separated stems.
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

    /// <summary>Wraps a core analysis and any stems with the file details, as upstream's <c>SongAnalysis</c>.</summary>
    public static SongAnalysis ToSongAnalysis(string audioPath, CoreAnalysis core, StemPaths? stems = null, StemAnalysis? stemAnalysis = null) => new()
    {
        FilePath = audioPath,
        FileName = Path.GetFileName(audioPath),
        DurationSeconds = core.Spectrum.DurationSeconds,
        Beats = core.Beats,
        Spectrum = core.Spectrum,
        Sections = core.Sections,
        Stems = stems ?? new StemPaths(),
        StemAnalysis = stemAnalysis ?? new StemAnalysis(),
    };

    /// <summary>
    /// Upstream <c>analyze_stems</c>: for each stem file (drums, bass, other, vocals) that exists, onset times and
    /// the RMS energy curve scaled to its maximum. A stem that cannot be read is logged and left out.
    /// </summary>
    public static StemAnalysis AnalyzeStems(StemPaths paths, int sampleRate = AudioLoader.DefaultSampleRate, ILogger? logger = null)
    {
        logger ??= NullLogger.Instance;
        const int hop = BeatAnalyzer.HopLength;
        var results = new Dictionary<string, StemOnsets>();
        foreach (var (name, path) in new[] { ("drums", paths.Drums), ("bass", paths.Bass), ("other", paths.Other), ("vocals", paths.Vocals) })
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                continue;
            }

            try
            {
                var audio = AudioLoader.Load(path, sampleRate);
                int sr = audio.SampleRate;

                // onset_strength(y, sr) and onset_detect(onset_envelope, sr, backtrack=False)
                var magnitude = Spectrogram.Compute(audio.Samples, sr, BeatAnalyzer.FrameLength, hop);
                var envelope = Onset.Strength(magnitude);
                var onsetTimes = Onset.Detect(envelope, sr, hop).Select(f => (double)f * hop / sr).ToArray();

                // librosa's RMS is float32; upstream scales it by (max + 1e-8) in float32 and takes numpy's mean.
                var rms = SpectralFeatures.Rms(audio.Samples, BeatAnalyzer.FrameLength, hop);
                var rms32 = Array.ConvertAll(rms, v => (float)v);
                float max = (float)((double)rms32.Max() + 1e-8);
                var normalized = new List<float>(rms32.Length);
                foreach (var v in rms32)
                {
                    normalized.Add(v / max);
                }

                double meanEnergy = StructureAnalyzer.Float32Mean(normalized);
                results[name] = new StemOnsets
                {
                    Name = name,
                    OnsetTimes = onsetTimes,
                    Energy = [.. normalized.Select(v => (double)v)],
                    EnergyTimes = [.. Enumerable.Range(0, rms32.Length).Select(f => (double)f * hop / sr)],
                    MeanEnergy = meanEnergy,
                };
                logger.LogInformation("  Stem '{Name}': {Count} onsets, mean energy {Mean:F2}", name, onsetTimes.Length, meanEnergy);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning("Failed to analyze stem '{Name}': {Error}", name, e.Message);
            }
        }

        if (results.Count > 0)
        {
            logger.LogInformation("Stem analysis complete: {Stems}", string.Join(", ", results.Keys));
            return new StemAnalysis { Available = true, Stems = results };
        }

        return new StemAnalysis();
    }
}
