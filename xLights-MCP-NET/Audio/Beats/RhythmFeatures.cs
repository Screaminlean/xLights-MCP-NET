using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Beats;

/// <summary>
/// The onset envelope that drives beat tracking, plus the harmonic part of the spectrogram
/// (which chroma will use). Mirrors upstream <c>beats._prepare_rhythm</c> without chroma.
/// </summary>
/// <param name="OnsetEnvelope">Onset strength per STFT frame.</param>
/// <param name="Harmonic">Harmonic magnitude spectrogram from HPSS.</param>
/// <param name="FromPercussive">False when the percussive part had no onsets and the full mix was used.</param>
public sealed record RhythmFeatures(double[] OnsetEnvelope, Spectrogram Harmonic, bool FromPercussive)
{
    /// <summary>
    /// Separates drums from the rest and measures onsets on the percussive part, as upstream does.
    /// If that part shows no rise anywhere, onsets come from the full mix instead.
    /// </summary>
    public static RhythmFeatures Prepare(Spectrogram magnitude)
    {
        var (harmonic, percussive) = Hpss.Separate(magnitude);
        var melBank = MelFilterBank.Create(magnitude.SampleRate, magnitude.FftSize);
        var onset = Onset.Strength(percussive, melBank);
        if (onset.Any(v => v > 0))
        {
            return new RhythmFeatures(onset, harmonic, FromPercussive: true);
        }

        return new RhythmFeatures(Onset.Strength(magnitude, melBank), harmonic, FromPercussive: false);
    }

    /// <summary>Onset times in seconds, as upstream's <c>onset_times</c> (onsets at or past the end are dropped).</summary>
    public double[] OnsetTimes(double durationSeconds)
    {
        int hop = Harmonic.HopLength, sr = Harmonic.SampleRate;
        return Onset.Detect(OnsetEnvelope, sr, hop)
            .Select(f => (double)f * hop / sr)
            .Where(t => t < durationSeconds)
            .ToArray();
    }
}
