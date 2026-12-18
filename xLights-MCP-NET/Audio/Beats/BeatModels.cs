using System.Text.Json.Serialization;

namespace XLightsMcp.Audio.Beats;

// JSON names match the upstream pydantic models so tool output stays compatible.

/// <summary>Tempo measured on one window of the song.</summary>
/// <param name="Time">Window start in seconds.</param>
/// <param name="Tempo">BPM, or 0 when the window has fewer than two beats.</param>
/// <param name="BeatCount">Beats the tracker found in the window.</param>
public sealed record TempoPoint(
    [property: JsonPropertyName("time")] double Time,
    [property: JsonPropertyName("tempo")] double Tempo,
    [property: JsonPropertyName("beat_count")] int BeatCount);

/// <summary>A jump of more than 10% between neighbouring tempo windows.</summary>
public sealed record TempoChange(
    [property: JsonPropertyName("time")] double Time,
    [property: JsonPropertyName("from_tempo")] double FromTempo,
    [property: JsonPropertyName("to_tempo")] double ToTempo);

/// <summary>Beat analysis results for a song (upstream <c>BeatMap</c>).</summary>
public sealed class BeatMap
{
    /// <summary>Global tempo in BPM.</summary>
    [JsonPropertyName("tempo")] public double Tempo { get; init; }

    /// <summary>Beat times in seconds.</summary>
    [JsonPropertyName("beat_times")] public double[] BeatTimes { get; init; } = [];

    /// <summary>Bar start times in seconds.</summary>
    [JsonPropertyName("downbeat_times")] public double[] DownbeatTimes { get; init; } = [];

    /// <summary>Note onset times in seconds.</summary>
    [JsonPropertyName("onset_times")] public double[] OnsetTimes { get; init; } = [];

    [JsonPropertyName("beats_per_bar")] public int BeatsPerBar { get; init; } = 4;

    /// <summary>0-1; 0 means the meter was not clear and 4/4 was assumed.</summary>
    [JsonPropertyName("meter_confidence")] public double MeterConfidence { get; init; }

    [JsonPropertyName("downbeat_confidence")] public double DownbeatConfidence { get; init; }

    [JsonPropertyName("rhythm_method")] public string RhythmMethod { get; init; } = "librosa";

    [JsonPropertyName("tempo_curve")] public TempoPoint[] TempoCurve { get; init; } = [];

    [JsonPropertyName("tempo_changes")] public TempoChange[] TempoChanges { get; init; } = [];

    [JsonPropertyName("warnings")] public string[] Warnings { get; init; } = [];
}
