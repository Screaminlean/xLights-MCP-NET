using System.Text.Json.Serialization;

namespace XLightsMcp.Audio.Spectrum;

// JSON names match the upstream pydantic models so tool output stays compatible.

/// <summary>Energy levels for a frequency band over time.</summary>
public sealed class BandEnergy
{
    [JsonPropertyName("name")] public required string Name { get; init; }

    /// <summary>Hz range as [low, high).</summary>
    [JsonPropertyName("freq_range")] public required int[] FreqRange { get; init; }

    /// <summary>Normalized 0-1 energy, one value per analysis frame.</summary>
    [JsonPropertyName("energy")] public double[] Energy { get; init; } = [];

    [JsonPropertyName("frame_times")] public double[] FrameTimes { get; init; } = [];

    /// <summary>Seconds where energy peaks.</summary>
    [JsonPropertyName("peak_times")] public double[] PeakTimes { get; init; } = [];
}

/// <summary>Frequency spectrum and energy analysis results.</summary>
public sealed class SpectrumAnalysis
{
    [JsonPropertyName("duration_seconds")] public double DurationSeconds { get; init; }

    /// <summary>Overall loudness curve, normalized 0-1.</summary>
    [JsonPropertyName("rms_energy")] public double[] RmsEnergy { get; init; } = [];

    [JsonPropertyName("rms_times")] public double[] RmsTimes { get; init; } = [];
    [JsonPropertyName("bands")] public BandEnergy[] Bands { get; init; } = [];
    [JsonPropertyName("peak_loudness_time")] public double PeakLoudnessTime { get; init; }
    [JsonPropertyName("average_loudness")] public double AverageLoudness { get; init; }

    /// <summary>Ratio of max to mean energy.</summary>
    [JsonPropertyName("dynamic_range")] public double DynamicRange { get; init; }

    /// <summary>Normalized positive spectral flux.</summary>
    [JsonPropertyName("spectral_flux")] public double[] SpectralFlux { get; init; } = [];

    [JsonPropertyName("spectral_centroid")] public double[] SpectralCentroid { get; init; } = [];
    [JsonPropertyName("spectral_bandwidth")] public double[] SpectralBandwidth { get; init; } = [];

    /// <summary>Hz below which 85% of the magnitude lies.</summary>
    [JsonPropertyName("spectral_rolloff")] public double[] SpectralRolloff { get; init; } = [];

    [JsonPropertyName("spectral_flatness")] public double[] SpectralFlatness { get; init; } = [];

    /// <summary>Loudness smoothed over 0.25 seconds.</summary>
    [JsonPropertyName("energy_short")] public double[] EnergyShort { get; init; } = [];

    /// <summary>Loudness smoothed over 2 seconds.</summary>
    [JsonPropertyName("energy_medium")] public double[] EnergyMedium { get; init; } = [];

    /// <summary>Loudness smoothed over 8 seconds.</summary>
    [JsonPropertyName("energy_long")] public double[] EnergyLong { get; init; } = [];
}
