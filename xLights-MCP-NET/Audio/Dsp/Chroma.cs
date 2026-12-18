namespace XLightsMcp.Audio.Dsp;

/// <summary>
/// Chroma (pitch-class) features matching <c>librosa.feature.chroma_stft(S=power, tuning=0.0)</c>
/// with librosa's defaults: 12 classes starting at C, Gaussian bumps per FFT bin weighted toward the
/// octave around C5, each frame scaled so its strongest class is 1.
/// </summary>
public sealed class ChromaFilterBank
{
    public const int ClassCount = 12;

    private readonly double[][] _weights;

    private ChromaFilterBank(double[][] weights) => _weights = weights;

    public int BinCount => _weights[0].Length;

    public double Weight(int chroma, int bin) => _weights[chroma][bin];

    /// <summary><c>librosa.filters.chroma(sr, n_fft, tuning=0)</c>, weights rounded to float32 as librosa stores them.</summary>
    public static ChromaFilterBank Create(int sampleRate, int fftSize, double tuning = 0.0)
    {
        const int n = ClassCount;
        const double ctrOct = 5.0, octWidth = 2.0;
        double a440 = 440.0 * Math.Pow(2.0, tuning / n);

        // FFT bin positions in chroma steps; bin 0 is placed 1.5 octaves below bin 1.
        var frqBins = new double[fftSize];
        for (int k = 1; k < fftSize; k++)
        {
            double hz = (double)k * sampleRate / fftSize;
            frqBins[k] = n * Math.Log2(hz / (a440 / 16));
        }

        frqBins[0] = frqBins[1] - 1.5 * n;
        var binWidth = new double[fftSize];
        for (int k = 0; k < fftSize - 1; k++)
        {
            binWidth[k] = Math.Max(frqBins[k + 1] - frqBins[k], 1.0);
        }

        binWidth[fftSize - 1] = 1;

        double half = Math.Round(n / 2.0, MidpointRounding.ToEven);
        var wts = new double[n][];
        for (int c = 0; c < n; c++)
        {
            wts[c] = new double[fftSize];
        }

        for (int k = 0; k < fftSize; k++)
        {
            double norm = 0;
            for (int c = 0; c < n; c++)
            {
                double d = PyMod(frqBins[k] - c + half + 10 * n, n) - half;
                double x = 2 * d / binWidth[k];
                wts[c][k] = Math.Exp(-0.5 * x * x);
                norm += wts[c][k] * wts[c][k];
            }

            // util.normalize(norm=2, axis=0); columns below float64's tiny stay as they are.
            norm = Math.Sqrt(norm);
            double scale = norm < 2.2250738585072014e-308 ? 1.0 : norm;
            double z = (frqBins[k] / n - ctrOct) / octWidth;
            double octave = Math.Exp(-0.5 * z * z);
            for (int c = 0; c < n; c++)
            {
                wts[c][k] = wts[c][k] / scale * octave;
            }
        }

        // np.roll(wts, -3) so row 0 is C rather than A, then keep the non-aliased bins as float32.
        int bins = 1 + fftSize / 2;
        var rolled = new double[n][];
        for (int c = 0; c < n; c++)
        {
            var source = wts[(c + 3) % n];
            rolled[c] = new double[bins];
            for (int k = 0; k < bins; k++)
            {
                rolled[c][k] = (float)source[k];
            }
        }

        return new ChromaFilterBank(rolled);
    }

    /// <summary>Chroma for one frame of a magnitude spectrogram (squared to power), scaled to a peak of 1.</summary>
    public double[] Frame(double[] magnitude)
    {
        var chroma = new double[ClassCount];
        double max = 0;
        for (int c = 0; c < ClassCount; c++)
        {
            var w = _weights[c];
            double acc = 0;
            for (int k = 0; k < w.Length; k++)
            {
                acc += w[k] * magnitude[k] * magnitude[k];
            }

            chroma[c] = acc;
            max = Math.Max(max, Math.Abs(acc));
        }

        return NormalizeMax(chroma, max);
    }

    /// <summary><c>util.normalize(norm=inf)</c>: frames whose peak is below float32's tiny are left as they are.</summary>
    internal static double[] NormalizeMax(double[] values, double max)
    {
        if (max >= Hpss.Float32Tiny)
        {
            for (int i = 0; i < values.Length; i++)
            {
                values[i] /= max;
            }
        }

        return values;
    }

    /// <summary>Python's <c>%</c>/<c>np.remainder</c>: the result takes the divisor's sign.</summary>
    private static double PyMod(double a, double b)
    {
        double r = a % b;
        return r != 0 && (r < 0) != (b < 0) ? r + b : r;
    }
}
