using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Beats;

/// <summary>
/// Port of <c>librosa.beat.beat_track(onset_envelope=..., sr, hop_length)</c> (librosa 1.0.0) with its
/// defaults: a global tempo estimate from the autocorrelation tempogram, then Ellis' dynamic-programming
/// beat tracker (tightness 100) with leading and trailing weak beats trimmed.
/// </summary>
public static class BeatTracker
{
    public const double DefaultStartBpm = 120.0;
    public const double DefaultTightness = 100.0;

    /// <summary>Returns the tempo in BPM (0 when the envelope is all zero) and the beat frame indices.</summary>
    public static (double Tempo, int[] Frames) Track(
        double[] onsetEnvelope, int sampleRate, int hopLength = 512,
        double startBpm = DefaultStartBpm, double tightness = DefaultTightness, bool trim = true)
    {
        if (!onsetEnvelope.Any(v => v != 0))
        {
            return (0.0, []);
        }

        double bpm = EstimateTempo(onsetEnvelope, sampleRate, hopLength, startBpm);
        return (bpm, TrackAtTempo(onsetEnvelope, bpm, (double)sampleRate / hopLength, tightness, trim));
    }

    /// <summary>
    /// <c>librosa.feature.tempo(onset_envelope, sr, hop_length)</c>: the lag with the strongest mean
    /// autocorrelation over 8-second windows, weighted by a log-normal prior around
    /// <paramref name="startBpm"/> (one octave standard deviation) and capped at 320 BPM.
    /// </summary>
    public static double EstimateTempo(
        double[] onsetEnvelope, int sampleRate, int hopLength = 512,
        double startBpm = DefaultStartBpm, double stdBpm = 1.0, double acSize = 8.0, double maxTempo = 320.0)
    {
        if (startBpm <= 0)
        {
            throw new ArgumentException("Start BPM must be positive.", nameof(startBpm));
        }

        // time_to_frames: int(seconds * sr) // hop
        int winLength = (int)(acSize * sampleRate) / hopLength;
        var tg = MeanTempogram(onsetEnvelope, winLength);

        int best = -1;
        double bestScore = double.NegativeInfinity;
        int maxIdx = -1;
        for (int lag = 1; lag < winLength; lag++)
        {
            double lagBpm = TempoOfLag(lag, sampleRate, hopLength);
            if (maxIdx < 0 && lagBpm < maxTempo)
            {
                maxIdx = lag; // np.argmax(bpms < max_tempo): first lag slower than the cap
            }
        }

        if (maxIdx < 0)
        {
            maxIdx = 0; // no lag below the cap: argmax of all-False is 0
        }

        for (int lag = 0; lag < winLength; lag++)
        {
            if (lag == 0 || lag < maxIdx)
            {
                continue; // lag 0 is infinite BPM; faster than the cap is excluded (-inf prior)
            }

            double lagBpm = TempoOfLag(lag, sampleRate, hopLength);
            double z = (Math.Log2(lagBpm) - Math.Log2(startBpm)) / stdBpm;
            double score = Math.Log(1 + 1e6 * tg[lag]) - 0.5 * z * z;
            if (score > bestScore)
            {
                (bestScore, best) = (score, lag);
            }
        }

        // If every score is -inf numpy's argmax picks index 0, whose tempo is infinite.
        return best < 0 ? double.PositiveInfinity : TempoOfLag(best, sampleRate, hopLength);
    }

    /// <summary><c>librosa.tempo_frequencies</c> for one lag.</summary>
    private static double TempoOfLag(int lag, int sampleRate, int hopLength) => 60.0 * sampleRate / (hopLength * (double)lag);

    /// <summary>
    /// <c>librosa.feature.tempogram(onset_envelope, win_length)</c> averaged over time: each frame's
    /// Hann-windowed autocorrelation, scaled so its largest value is 1. The envelope is padded at each end
    /// by half a window with a linear ramp from zero, so windows stay centred on their frame.
    /// </summary>
    internal static double[] MeanTempogram(double[] onsetEnvelope, int winLength)
    {
        if (winLength < 1)
        {
            throw new ArgumentException("Window length must be positive.", nameof(winLength));
        }

        int n = onsetEnvelope.Length;
        int pad = winLength / 2;
        var padded = new double[n + 2 * pad];
        Array.Copy(onsetEnvelope, 0, padded, pad, n);
        double left = onsetEnvelope[0], right = onsetEnvelope[^1];
        for (int i = 0; i < pad; i++)
        {
            // np.pad(mode="linear_ramp", end_values=0): linspace(0, edge, pad, endpoint=False)
            padded[i] = i * (left / pad);
            padded[n + 2 * pad - 1 - i] = i * (right / pad);
        }

        var window = Spectrogram.HannPeriodic(winLength);
        int fftSize = 1;
        while (fftSize < 2 * winLength - 1)
        {
            fftSize <<= 1;
        }

        var rows = new double[n][];
        Parallel.For(0, n, () => (Re: new double[fftSize], Im: new double[fftSize]), (t, _, scratch) =>
        {
            var (re, im) = scratch;
            Array.Clear(re);
            Array.Clear(im);
            for (int i = 0; i < winLength; i++)
            {
                re[i] = padded[t + i] * window[i];
            }

            // Autocorrelation = inverse FFT of the power spectrum. The power spectrum is real and
            // symmetric, so a forward FFT divided by the length inverts it.
            Fft.Forward(re, im);
            for (int k = 0; k < fftSize; k++)
            {
                re[k] = re[k] * re[k] + im[k] * im[k];
                im[k] = 0;
            }

            Fft.Forward(re, im);
            var row = new double[winLength];
            double max = 0;
            for (int lag = 0; lag < winLength; lag++)
            {
                row[lag] = re[lag] / fftSize;
                max = Math.Max(max, Math.Abs(row[lag]));
            }

            // util.normalize(norm=inf): rows whose peak is below float64's tiny stay unscaled.
            if (max >= 2.2250738585072014e-308) // np.finfo(np.float64).tiny
            {
                for (int lag = 0; lag < winLength; lag++)
                {
                    row[lag] /= max;
                }
            }

            rows[t] = row;
            return scratch;
        }, _ => { });

        var mean = new double[winLength];
        foreach (var row in rows)
        {
            for (int lag = 0; lag < winLength; lag++)
            {
                mean[lag] += row[lag];
            }
        }

        for (int lag = 0; lag < winLength; lag++)
        {
            mean[lag] /= n;
        }

        return mean;
    }

    /// <summary>librosa's <c>__beat_tracker</c> for a fixed tempo.</summary>
    internal static int[] TrackAtTempo(double[] onsetEnvelope, double bpm, double frameRate, double tightness, bool trim)
    {
        if (bpm <= 0)
        {
            throw new ArgumentException("BPM must be positive.", nameof(bpm));
        }

        if (tightness <= 0)
        {
            throw new ArgumentException("Tightness must be positive.", nameof(tightness));
        }

        double framesPerBeat = Math.Round(frameRate * 60.0 / bpm, MidpointRounding.ToEven);
        var localScore = LocalScore(NormalizeOnsets(onsetEnvelope), framesPerBeat);
        var (backlink, cumScore) = DynamicProgram(localScore, framesPerBeat, tightness);

        var beats = new bool[onsetEnvelope.Length];
        for (int n = LastBeat(cumScore); n >= 0; n = backlink[n])
        {
            beats[n] = true;
        }

        TrimBeats(localScore, beats, trim);
        var frames = new List<int>();
        for (int i = 0; i < beats.Length; i++)
        {
            if (beats[i])
            {
                frames.Add(i);
            }
        }

        return [.. frames];
    }

    /// <summary>Divides by the sample standard deviation (ddof=1).</summary>
    internal static double[] NormalizeOnsets(double[] onsets)
    {
        int n = onsets.Length;
        double mean = onsets.Average();
        double ss = 0;
        foreach (var v in onsets)
        {
            ss += (v - mean) * (v - mean);
        }

        double norm = n > 1 ? Math.Sqrt(ss / (n - 1)) : double.NaN;
        return onsets.Select(v => v / (norm + Hpss.Float32Tiny)).ToArray();
    }

    /// <summary>
    /// <c>__beat_local_score</c>: the onsets smoothed by a Gaussian a little over one beat wide.
    /// This copies librosa's loop bounds exactly; they never include the envelope's first frame.
    /// </summary>
    internal static double[] LocalScore(double[] onsets, double framesPerBeat)
    {
        int fpb = (int)framesPerBeat;
        int windowLength = 2 * fpb + 1;
        var window = new double[windowLength];
        for (int j = 0; j < windowLength; j++)
        {
            double x = (j - fpb) * 32.0 / framesPerBeat;
            window[j] = Math.Exp(-0.5 * x * x);
        }

        int n = onsets.Length, half = windowLength / 2;
        var score = new double[n];
        for (int i = 0; i < n; i++)
        {
            double acc = 0;
            int kEnd = Math.Min(i + half, windowLength);
            for (int k = Math.Max(0, i + half - n + 1); k < kEnd; k++)
            {
                acc += window[k] * onsets[i + half - k];
            }

            score[i] = acc;
        }

        return score;
    }

    /// <summary>
    /// <c>__beat_track_dp</c>: for each frame, the best previous beat between half a beat and two beats
    /// back, penalized by how far the gap is from one beat on a log scale.
    /// </summary>
    internal static (int[] Backlink, double[] CumScore) DynamicProgram(double[] localScore, double framesPerBeat, double tightness)
    {
        int n = localScore.Length;
        var backlink = new int[n];
        var cumScore = new double[n];
        double threshold = 0.01 * localScore.Max();
        bool firstBeat = true;
        double logFpb = Math.Log(framesPerBeat);
        int from = (int)Math.Round(framesPerBeat / 2, MidpointRounding.ToEven);
        int to = (int)(-2 * framesPerBeat - 1); // range stop offset: loc > i - 2 * fpb - 1

        for (int i = 0; i < n; i++)
        {
            double best = double.NegativeInfinity;
            int location = -1;
            for (int loc = i - from; loc > i + to; loc--)
            {
                if (loc < 0)
                {
                    break;
                }

                double d = Math.Log(i - loc) - logFpb;
                double score = cumScore[loc] - tightness * d * d;
                if (score > best)
                {
                    (best, location) = (score, loc);
                }
            }

            cumScore[i] = location >= 0 ? localScore[i] + best : localScore[i];
            if (firstBeat && localScore[i] < threshold)
            {
                backlink[i] = -1;
            }
            else
            {
                backlink[i] = location;
                firstBeat = false;
            }
        }

        return (backlink, cumScore);
    }

    /// <summary>
    /// <c>__last_beat</c>: the last local maximum of the cumulative score that reaches half the median
    /// of all local maxima. librosa's local-maximum stencil never marks the first frame.
    /// </summary>
    internal static int LastBeat(double[] cumScore)
    {
        int n = cumScore.Length;
        var isMax = new bool[n];
        for (int i = 1; i < n - 1; i++)
        {
            isMax[i] = cumScore[i] > cumScore[i - 1] && cumScore[i] >= cumScore[i + 1];
        }

        if (n > 1)
        {
            isMax[n - 1] = cumScore[n - 1] > cumScore[n - 2];
        }

        var maxima = new List<double>();
        for (int i = 0; i < n; i++)
        {
            if (isMax[i])
            {
                maxima.Add(cumScore[i]);
            }
        }

        if (maxima.Count == 0)
        {
            return n - 1;
        }

        maxima.Sort();
        int mid = maxima.Count / 2;
        double median = maxima.Count % 2 == 1 ? maxima[mid] : (maxima[mid - 1] + maxima[mid]) / 2;
        double threshold = 0.5 * median;
        for (int i = n - 1; i >= 0; i--)
        {
            if (isMax[i] && cumScore[i] >= threshold)
            {
                return i;
            }
        }

        return n - 1;
    }

    /// <summary>
    /// <c>__trim_beats</c>: clears beats at the start and end where the local score is at most half the
    /// RMS of the beat scores smoothed by a 5-point Hann window (B + 2 values, as librosa slices them).
    /// </summary>
    internal static void TrimBeats(double[] localScore, bool[] beats, bool trim)
    {
        double threshold = 0.0;
        if (trim)
        {
            var beatScores = new List<double>();
            for (int i = 0; i < beats.Length; i++)
            {
                if (beats[i])
                {
                    beatScores.Add(localScore[i]);
                }
            }

            double[] w = [0.0, 0.5, 1.0, 0.5, 0.0]; // np.hanning(5)
            int b = beatScores.Count;
            var full = new double[b + w.Length - 1];
            for (int i = 0; i < b; i++)
            {
                for (int j = 0; j < w.Length; j++)
                {
                    full[i + j] += beatScores[i] * w[j];
                }
            }

            int start = w.Length / 2, end = Math.Min(full.Length, localScore.Length + w.Length / 2);
            double sumSq = 0;
            for (int i = start; i < end; i++)
            {
                sumSq += full[i] * full[i];
            }

            threshold = end > start ? 0.5 * Math.Sqrt(sumSq / (end - start)) : 0.0;
        }

        for (int n = 0; n < localScore.Length && localScore[n] <= threshold; n++)
        {
            beats[n] = false;
        }

        for (int n = localScore.Length - 1; n >= 0 && localScore[n] <= threshold; n--)
        {
            beats[n] = false;
        }
    }
}
