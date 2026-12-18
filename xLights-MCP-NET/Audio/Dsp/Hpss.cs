namespace XLightsMcp.Audio.Dsp;

/// <summary>
/// Harmonic/percussive source separation by median filtering, matching
/// <c>librosa.decompose.hpss(S)</c> with its defaults (kernel 31, power 2, margin 1, <c>mask=False</c>).
/// Harmonic sounds are steady across time, so a median along time keeps them; percussive sounds
/// are spread across frequency, so a median along frequency keeps those.
/// </summary>
public static class Hpss
{
    public const int DefaultKernelSize = 31;

    public static (Spectrogram Harmonic, Spectrogram Percussive) Separate(
        Spectrogram magnitude, int kernelSize = DefaultKernelSize, double power = 2.0)
    {
        var (harmonic, percussive) = Separate(magnitude.Frames, kernelSize, power);
        return (
            new Spectrogram(harmonic, magnitude.FftSize, magnitude.HopLength, magnitude.SampleRate),
            new Spectrogram(percussive, magnitude.FftSize, magnitude.HopLength, magnitude.SampleRate));
    }

    /// <summary>Separates a frame-major magnitude matrix <c>s[t][k]</c>.</summary>
    public static (double[][] Harmonic, double[][] Percussive) Separate(double[][] s, int kernelSize = DefaultKernelSize, double power = 2.0)
    {
        if (kernelSize < 1 || kernelSize % 2 == 0)
        {
            throw new ArgumentException("Kernel size must be a positive odd number.", nameof(kernelSize));
        }

        if (power <= 0)
        {
            throw new ArgumentException("Power must be positive.", nameof(power));
        }

        int frames = s.Length;
        int bins = frames == 0 ? 0 : s[0].Length;
        var harm = new double[frames][];
        var perc = new double[frames][];
        for (int t = 0; t < frames; t++)
        {
            harm[t] = new double[bins];
        }

        // Percussive: median across frequency, within each frame.
        Parallel.For(0, frames, () => new MedianScratch(kernelSize, bins), (t, _, scratch) =>
        {
            perc[t] = new double[bins];
            scratch.Filter(s[t], perc[t]);
            return scratch;
        }, _ => { });

        // Harmonic: median across time, within each frequency bin.
        Parallel.For(0, bins, () => new MedianScratch(kernelSize, frames), (k, _, scratch) =>
        {
            for (int t = 0; t < frames; t++)
            {
                scratch.Series[t] = s[t][k];
            }

            scratch.Filter(scratch.Series, scratch.Output);
            for (int t = 0; t < frames; t++)
            {
                harm[t][k] = scratch.Output[t];
            }

            return scratch;
        }, _ => { });

        // Soft masks (margin 1, so split_zeros=True), applied in place over the median buffers.
        Parallel.For(0, frames, t =>
        {
            var h = harm[t];
            var p = perc[t];
            var x = s[t];
            for (int k = 0; k < bins; k++)
            {
                var (maskH, maskP) = SoftMasks(h[k], p[k], power);
                h[k] = x[k] * maskH;
                p[k] = x[k] * maskP;
            }
        });

        return (harm, perc);
    }

    /// <summary>
    /// <c>librosa.util.softmask(X, X_ref, power, split_zeros=True)</c> for both directions at once.
    /// Where both inputs are below float32's smallest normal number the energy splits 50/50.
    /// </summary>
    internal static (double Mask, double RefMask) SoftMasks(double x, double xRef, double power)
    {
        double z = Math.Max(x, xRef);
        if (z < Float32Tiny)
        {
            return (0.5, 0.5);
        }

        double a = Math.Pow(x / z, power);
        double b = Math.Pow(xRef / z, power);
        return (a / (a + b), b / (a + b));
    }

    /// <summary><c>np.finfo(np.float32).tiny</c>: librosa works in float32, so its thresholds do too.</summary>
    internal const double Float32Tiny = 1.1754943508222875e-38;

    /// <summary>
    /// <c>scipy.ndimage.median_filter(x, size, mode="reflect")</c> on one line: out-of-range
    /// indices mirror with the edge sample repeated (d c b a | a b c d | d c b a).
    /// A sorted copy of the window slides along, so each step is one removal and one insertion.
    /// </summary>
    private sealed class MedianScratch(int size, int length)
    {
        private readonly double[] _window = new double[size];

        public double[] Series { get; } = new double[length];
        public double[] Output { get; } = new double[length];

        public void Filter(double[] input, double[] output)
        {
            int n = input.Length;
            if (n == 0)
            {
                return;
            }

            int half = size / 2;
            for (int j = 0; j < size; j++)
            {
                _window[j] = input[Reflect(j - half, n)];
            }

            Array.Sort(_window);
            output[0] = _window[half];
            for (int i = 1; i < n; i++)
            {
                double leaving = input[Reflect(i - 1 - half, n)];
                double entering = input[Reflect(i + half, n)];
                Replace(leaving, entering);
                output[i] = _window[half];
            }
        }

        private void Replace(double leaving, double entering)
        {
            int at = Array.BinarySearch(_window, leaving);
            if (at < 0)
            {
                throw new InvalidOperationException("Median window lost track of a value (NaN in input?).");
            }

            // Shift the gap toward where the new value belongs, then drop it in.
            if (entering > leaving)
            {
                while (at + 1 < _window.Length && _window[at + 1] < entering)
                {
                    _window[at] = _window[at + 1];
                    at++;
                }
            }
            else
            {
                while (at > 0 && _window[at - 1] > entering)
                {
                    _window[at] = _window[at - 1];
                    at--;
                }
            }

            _window[at] = entering;
        }

        private static int Reflect(int i, int n)
        {
            int period = 2 * n;
            i %= period;
            if (i < 0)
            {
                i += period;
            }

            return i < n ? i : period - 1 - i;
        }
    }
}
