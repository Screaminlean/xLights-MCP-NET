using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Beats;

/// <summary>
/// Port of upstream <c>beats.detect_beats</c> / <c>_analyze_beats</c> without the optional madmom model:
/// beats and tempo from the beat tracker, onsets, time signature and downbeats from accent patterns
/// (with chord changes breaking ties), and the windowed tempo curve.
/// </summary>
public static class BeatAnalyzer
{
    public const int HopLength = 512;
    public const int FrameLength = 2048;

    public static BeatMap Analyze(string audioPath, int sampleRate = AudioLoader.DefaultSampleRate)
        => Analyze(AudioLoader.Load(audioPath, sampleRate));

    /// <summary>Pass a precomputed magnitude spectrogram (2048 FFT, 512 hop) to share it with other analysis steps.</summary>
    public static BeatMap Analyze(AudioBuffer audio, Spectrogram? magnitude = null)
    {
        AudioLoader.Validate(audio);
        int sr = audio.SampleRate;
        magnitude ??= Spectrogram.Compute(audio.Samples, sr, FrameLength, HopLength);
        var rhythm = RhythmFeatures.Prepare(magnitude);
        var chroma = ChromaFilterBank.Create(sr, FrameLength);
        var harmonic = rhythm.Harmonic.Frames;
        return Analyze(rhythm.OnsetEnvelope, f => chroma.Frame(harmonic[f]), harmonic.Length, audio.DurationSeconds, sr, HopLength);
    }

    /// <summary>
    /// Upstream <c>_analyze_beats</c>. <paramref name="chromaAt"/> returns the normalized chroma of one frame;
    /// it is only called for beat frames, so the full chroma matrix is never built.
    /// </summary>
    internal static BeatMap Analyze(
        double[] onsetEnvelope, Func<int, double[]> chromaAt, int chromaFrames,
        double durationSeconds, int sampleRate, int hopLength, IReadOnlyList<string>? diagnostics = null)
    {
        double FrameTime(int f) => (double)f * hopLength / sampleRate;

        var (tempo, allFrames) = BeatTracker.Track(onsetEnvelope, sampleRate, hopLength);
        var frames = allFrames.Where(f => FrameTime(f) < durationSeconds).ToArray();
        var beatTimes = frames.Select(FrameTime).ToArray();
        var onsetTimes = Onset.Detect(onsetEnvelope, sampleRate, hopLength)
            .Select(FrameTime)
            .Where(t => t < durationSeconds)
            .ToArray();

        // Accent of each beat: the strongest onset within one frame either side.
        var strengths = frames.Select(f =>
        {
            double max = double.NegativeInfinity;
            for (int i = Math.Max(0, f - 1); i < Math.Min(onsetEnvelope.Length, f + 2); i++)
            {
                max = Math.Max(max, onsetEnvelope[i]);
            }

            return max;
        }).ToArray();

        var (meter, phase, confidence) = MeterAndPhase(strengths);
        if (confidence != 0 && frames.Length >= 2 * meter)
        {
            phase = PhaseWithHarmony(strengths, frames, meter, chromaAt, chromaFrames);
        }

        var downbeats = new List<double>();
        for (int i = phase; i < beatTimes.Length; i += meter)
        {
            downbeats.Add(beatTimes[i]);
        }

        var curve = TempoCurve.Measure(onsetEnvelope, sampleRate, hopLength, durationSeconds);
        return new BeatMap
        {
            Tempo = tempo,
            BeatTimes = beatTimes,
            DownbeatTimes = [.. downbeats],
            OnsetTimes = onsetTimes,
            BeatsPerBar = meter,
            MeterConfidence = confidence,
            DownbeatConfidence = confidence,
            RhythmMethod = "librosa",
            TempoCurve = curve,
            TempoChanges = TempoCurve.Changes(curve),
            Warnings = [.. diagnostics ?? []],
        };
    }

    /// <summary>
    /// Upstream <c>_meter_and_phase</c>: how well the beat accents repeat in bars of 2, 3 and 4.
    /// Anything short of clear evidence keeps 4/4; 2 and 4 can't be told apart, so that case reports
    /// zero confidence. Returns the bar length, the beat index of the first downbeat, and a 0-1 confidence.
    /// </summary>
    internal static (int Meter, int Phase, double Confidence) MeterAndPhase(double[] strengths)
    {
        if (strengths.Length < 12 || PopulationStd(strengths) < 1e-6)
        {
            return (4, 0, 0.0);
        }

        double mean = strengths.Average();
        var centered = strengths.Select(v => v - mean).ToArray();
        double variance = centered.Average(v => v * v);
        var scores = new Dictionary<int, double>();
        var phases = new Dictionary<int, int>();
        foreach (int meter in (int[])[2, 3, 4])
        {
            int bars = centered.Length / meter;
            var profile = new double[meter];
            for (int b = 0; b < bars; b++)
            {
                for (int j = 0; j < meter; j++)
                {
                    profile[j] += centered[b * meter + j];
                }
            }

            for (int j = 0; j < meter; j++)
            {
                profile[j] /= bars;
            }

            double error = 0;
            for (int b = 0; b < bars; b++)
            {
                for (int j = 0; j < meter; j++)
                {
                    double d = centered[b * meter + j] - profile[j];
                    error += d * d;
                }
            }

            error /= bars * meter;
            scores[meter] = Math.Max(0.0, 1.0 - error / variance);
            phases[meter] = ArgMax(profile);
        }

        int best = 2;
        foreach (int meter in (int[])[3, 4])
        {
            if (scores[meter] > scores[best])
            {
                best = meter;
            }
        }

        if (scores[best] < 0.5 || scores[best] - scores[4] < 0.1)
        {
            best = 4;
        }

        double confidence = scores[best] >= 0.5 ? scores[best] : 0.0;
        if (best == 4 && Math.Abs(scores[4] - scores[2]) < 0.1)
        {
            confidence = 0.0; // alternating accents can't separate two-beat from four-beat bars
        }

        return (best, confidence != 0 ? phases[best] : 0, confidence);
    }

    /// <summary>
    /// The downbeat position whose beats have the most accent plus chord change. Chord changes are scaled to
    /// a tenth of the accent range, so they only break ties.
    /// </summary>
    private static int PhaseWithHarmony(double[] strengths, int[] frames, int meter, Func<int, double[]> chromaAt, int chromaFrames)
    {
        var changes = new double[frames.Length];
        double[]? previous = null;
        for (int i = 0; i < frames.Length; i++)
        {
            var column = (double[])chromaAt(Math.Min(frames[i], chromaFrames - 1)).Clone();
            ChromaFilterBank.NormalizeMax(column, column.Max(Math.Abs));
            if (previous is not null)
            {
                double ss = 0;
                for (int c = 0; c < column.Length; c++)
                {
                    double d = column[c] - previous[c];
                    ss += d * d;
                }

                changes[i] = Math.Sqrt(ss);
            }

            previous = column;
        }

        double accentScale = Math.Max(strengths.Max(), 1e-8);
        double changeScale = Math.Max(changes.Max(), 1e-8);
        var evidence = strengths.Select((s, i) => s / accentScale + changes[i] / changeScale * 0.1).ToArray();

        int best = 0;
        double bestMean = double.NegativeInfinity;
        for (int p = 0; p < meter; p++)
        {
            double sum = 0;
            int count = 0;
            for (int i = p; i < evidence.Length; i += meter)
            {
                sum += evidence[i];
                count++;
            }

            if (sum / count > bestMean)
            {
                (bestMean, best) = (sum / count, p);
            }
        }

        return best;
    }

    private static double PopulationStd(double[] values)
    {
        double mean = values.Average();
        return Math.Sqrt(values.Average(v => (v - mean) * (v - mean)));
    }

    private static int ArgMax(double[] values)
    {
        int best = 0;
        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] > values[best])
            {
                best = i;
            }
        }

        return best;
    }
}
