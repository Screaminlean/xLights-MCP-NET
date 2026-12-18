namespace XLightsMcp.Audio.Beats;

/// <summary>Port of upstream <c>beats._tempo_windows</c> and its tempo-change detection.</summary>
public static class TempoCurve
{
    public const double WindowSeconds = 10.0;

    /// <summary>Runs the beat tracker on 10-second windows that overlap by half, plus one ending at the last frame.</summary>
    public static TempoPoint[] Measure(double[] onsetEnvelope, int sampleRate, int hopLength, double durationSeconds)
    {
        int window = Math.Max(1, (int)Math.Round(WindowSeconds * sampleRate / hopLength, MidpointRounding.ToEven));
        int last = Math.Max(0, onsetEnvelope.Length - window);
        var starts = new SortedSet<int> { last };
        for (int s = 0; s <= last; s += Math.Max(1, window / 2))
        {
            starts.Add(s);
        }

        var points = new List<TempoPoint>();
        foreach (int start in starts)
        {
            var envelope = onsetEnvelope[start..Math.Min(onsetEnvelope.Length, start + window)];
            double tempo = 0;
            int beatCount = 0;
            if (envelope.Any(v => v > 0))
            {
                var (bpm, frames) = BeatTracker.Track(envelope, sampleRate, hopLength);
                beatCount = frames.Length;
                tempo = beatCount >= 2 ? bpm : 0;
            }

            points.Add(new TempoPoint(Math.Min((double)start * hopLength / sampleRate, durationSeconds), tempo, beatCount));
        }

        return [.. points];
    }

    /// <summary>Neighbouring windows whose tempos (both non-zero) differ by more than 10%.</summary>
    public static TempoChange[] Changes(IReadOnlyList<TempoPoint> curve)
    {
        var changes = new List<TempoChange>();
        for (int i = 1; i < curve.Count; i++)
        {
            var (a, b) = (curve[i - 1], curve[i]);
            if (a.Tempo > 0 && b.Tempo > 0 && Math.Abs(b.Tempo / a.Tempo - 1) > 0.1)
            {
                changes.Add(new TempoChange(b.Time, a.Tempo, b.Tempo));
            }
        }

        return [.. changes];
    }
}
