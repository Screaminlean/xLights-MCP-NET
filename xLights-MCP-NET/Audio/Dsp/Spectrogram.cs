namespace XLightsMcp.Audio.Dsp;

/// <summary>
/// Magnitude spectrogram matching <c>np.abs(librosa.stft(y, n_fft, hop_length))</c> with librosa's
/// defaults: periodic Hann window, <c>center=True</c> with zero padding, no normalization.
/// Stored frame-major: <c>Frames[t][k]</c> is the magnitude of bin k at frame t.
/// </summary>
public sealed class Spectrogram
{
    public Spectrogram(double[][] frames, int fftSize, int hopLength, int sampleRate)
    {
        Frames = frames;
        FftSize = fftSize;
        HopLength = hopLength;
        SampleRate = sampleRate;
    }

    public double[][] Frames { get; }
    public int FftSize { get; }
    public int HopLength { get; }
    public int SampleRate { get; }
    public int FrameCount => Frames.Length;
    public int BinCount => FftSize / 2 + 1;

    /// <summary><c>librosa.fft_frequencies(sr, n_fft)</c>.</summary>
    public double[] Frequencies()
    {
        var freqs = new double[BinCount];
        for (int k = 0; k < freqs.Length; k++)
        {
            freqs[k] = (double)k * SampleRate / FftSize;
        }

        return freqs;
    }

    /// <summary><c>librosa.times_like(S, sr, hop_length)</c>.</summary>
    public double[] FrameTimes() => Framing.FrameTimes(FrameCount, HopLength, SampleRate);

    public static Spectrogram Compute(float[] y, int sampleRate, int fftSize, int hopLength)
    {
        if (fftSize <= 0 || (fftSize & (fftSize - 1)) != 0)
        {
            throw new ArgumentException("FFT size must be a power of two.", nameof(fftSize));
        }

        var window = HannPeriodic(fftSize);
        int pad = fftSize / 2;
        int frameCount = 1 + y.Length / hopLength;
        int bins = fftSize / 2 + 1;
        var frames = new double[frameCount][];

        Parallel.For(
            0,
            frameCount,
            () => (Re: new double[fftSize], Im: new double[fftSize]),
            (t, _, scratch) =>
            {
                var (re, im) = scratch;
                int start = t * hopLength - pad;
                for (int n = 0; n < fftSize; n++)
                {
                    int i = start + n;
                    re[n] = i >= 0 && i < y.Length ? y[i] * window[n] : 0.0;
                    im[n] = 0.0;
                }

                Fft.Forward(re, im);
                var magnitude = new double[bins];
                for (int k = 0; k < bins; k++)
                {
                    magnitude[k] = Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
                }

                frames[t] = magnitude;
                return scratch;
            },
            _ => { });

        return new Spectrogram(frames, fftSize, hopLength, sampleRate);
    }

    /// <summary><c>scipy.signal.get_window("hann", n, fftbins=True)</c>.</summary>
    internal static double[] HannPeriodic(int n)
    {
        var w = new double[n];
        for (int i = 0; i < n; i++)
        {
            w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
        }

        return w;
    }
}
