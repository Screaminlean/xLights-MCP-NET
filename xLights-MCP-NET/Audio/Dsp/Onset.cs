namespace XLightsMcp.Audio.Dsp;

/// <summary>Ports of <c>librosa.onset</c> and <c>librosa.util.peak_pick</c> with librosa's defaults.</summary>
public static class Onset
{
    /// <summary>
    /// <c>librosa.onset.onset_strength(S=db, lag=1, max_size=1, center=True)</c> for a frame-major
    /// log-power mel spectrogram <c>db[t][m]</c>: the mean rise in dB across bands from one frame to
    /// the next, shifted right by <c>lag + n_fft / (2 * hop)</c> frames to undo framing delay.
    /// </summary>
    public static double[] Strength(double[][] db, int fftSize = 2048, int hopLength = 512, int lag = 1)
    {
        if (lag < 1)
        {
            throw new ArgumentException("Lag must be a positive integer.", nameof(lag));
        }

        int frames = db.Length;
        var envelope = new double[frames];
        int shift = lag + fftSize / (2 * hopLength);
        for (int j = 0; j + lag < frames; j++)
        {
            int t = j + shift;
            if (t >= frames)
            {
                break;
            }

            var current = db[j + lag];
            var previous = db[j];
            double acc = 0;
            for (int m = 0; m < current.Length; m++)
            {
                acc += Math.Max(0.0, current[m] - previous[m]);
            }

            envelope[t] = acc / current.Length;
        }

        return envelope;
    }

    /// <summary>
    /// <c>librosa.onset.onset_strength(y=y, sr=sr, hop_length=hop)</c> from a magnitude spectrogram
    /// that used the same FFT size and hop: mel power spectrum (fmax sr/2), dB, then strength.
    /// </summary>
    public static double[] Strength(Spectrogram magnitude, MelFilterBank? melBank = null)
    {
        melBank ??= MelFilterBank.Create(magnitude.SampleRate, magnitude.FftSize);
        var power = new double[magnitude.FrameCount][];
        for (int t = 0; t < power.Length; t++)
        {
            var frame = magnitude.Frames[t];
            var p = new double[frame.Length];
            for (int k = 0; k < p.Length; k++)
            {
                p[k] = frame[k] * frame[k];
            }

            power[t] = p;
        }

        var db = MelFilterBank.PowerToDb(melBank.Apply(power));
        return Strength(db, magnitude.FftSize, magnitude.HopLength);
    }

    /// <summary>
    /// <c>librosa.onset.onset_detect(onset_envelope=env, sr, hop_length, backtrack=False)</c>:
    /// scales the envelope to 0-1, then peak-picks with librosa's tuned windows
    /// (30 ms back for the local maximum, 100 ms either side for the average, 30 ms minimum gap).
    /// </summary>
    public static int[] Detect(double[] envelope, int sampleRate, int hopLength = 512, double delta = 0.07)
    {
        if (envelope.Length == 0)
        {
            return [];
        }

        double min = envelope.Min();
        var x = new double[envelope.Length];
        for (int i = 0; i < x.Length; i++)
        {
            x[i] = envelope[i] - min;
        }

        double scale = x.Max() + Hpss.Float32Tiny;
        bool any = false;
        for (int i = 0; i < x.Length; i++)
        {
            x[i] /= scale;
            any |= x[i] != 0;
            if (!double.IsFinite(x[i]))
            {
                return [];
            }
        }

        if (!any)
        {
            return [];
        }

        // librosa writes these as e.g. 0.03 * sr // hop_length (floor division of floats).
        int preMax = (int)Math.Floor(0.03 * sampleRate / hopLength);
        int postMax = 1; // 0.00 * sr // hop_length + 1
        int preAvg = (int)Math.Floor(0.10 * sampleRate / hopLength);
        int postAvg = (int)Math.Floor(0.10 * sampleRate / hopLength) + 1;
        int wait = (int)Math.Floor(0.03 * sampleRate / hopLength);
        return PeakPick(x, preMax, postMax, preAvg, postAvg, delta, wait);
    }

    /// <summary>
    /// <c>librosa.util.peak_pick(x, ..., method="greedy")</c>. A frame is a peak when it equals the
    /// maximum of <c>x[n - preMax : n + postMax]</c> and is at least <paramref name="delta"/> above the
    /// mean of <c>x[n - preAvg : n + postAvg]</c>. After a peak the next <paramref name="wait"/> frames are skipped.
    /// </summary>
    public static int[] PeakPick(double[] x, int preMax, int postMax, int preAvg, int postAvg, double delta, int wait)
    {
        if (preMax < 0 || preAvg < 0 || delta < 0 || wait < 0)
        {
            throw new ArgumentException("pre_max, pre_avg, delta and wait must be non-negative.");
        }

        if (postMax <= 0 || postAvg <= 0)
        {
            throw new ArgumentException("post_max and post_avg must be positive.");
        }

        int length = x.Length;
        var peaks = new List<int>();
        if (length == 0)
        {
            return [];
        }

        // The first frame is special-cased: it only looks forward.
        bool first = x[0] >= Max(x, 0, Math.Min(postMax, length))
            && x[0] >= Mean(x, 0, Math.Min(postAvg, length)) + delta;
        int n = 1;
        if (first)
        {
            peaks.Add(0);
            n = wait + 1;
        }

        while (n < length)
        {
            double maxN = Max(x, Math.Max(0, n - preMax), Math.Min(n + postMax, length));
            if (x[n] != maxN)
            {
                n++;
                continue;
            }

            double avgN = Mean(x, Math.Max(0, n - preAvg), Math.Min(n + postAvg, length));
            if (x[n] < avgN + delta)
            {
                n++;
                continue;
            }

            peaks.Add(n);
            n += wait + 1;
        }

        return [.. peaks];
    }

    private static double Max(double[] x, int from, int to)
    {
        double max = double.NegativeInfinity;
        for (int i = from; i < to; i++)
        {
            max = Math.Max(max, x[i]);
        }

        return max;
    }

    private static double Mean(double[] x, int from, int to)
    {
        double sum = 0;
        for (int i = from; i < to; i++)
        {
            sum += x[i];
        }

        return sum / (to - from);
    }
}
