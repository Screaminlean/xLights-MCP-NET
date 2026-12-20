using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Separation;

/// <summary>
/// <c>torch.stft</c> and <c>torch.istft</c> as Demucs calls them: periodic Hann window, <c>normalized=True</c>,
/// <c>center=True</c> with reflect padding, hop n_fft/4.
/// </summary>
internal sealed class Spectrogram
{
    private readonly int _nfft, _hop;
    private readonly double[] _window;

    public Spectrogram(int nfft)
    {
        _nfft = nfft;
        _hop = nfft / 4;
        // torch.hann_window(n) in float32: 0.5 - 0.5 cos(2πk/n).
        _window = Enumerable.Range(0, nfft).Select(k => (double)(0.5f - 0.5f * MathF.Cos(2f * MathF.PI * k / nfft))).ToArray();
    }

    /// <summary>The one-sided STFT of x: (frames, n_fft/2 + 1) complex, as separate real and imaginary parts.</summary>
    public (double[,] Re, double[,] Im) Forward(ReadOnlySpan<float> x)
    {
        int pad = _nfft / 2, len = x.Length + 2 * pad;
        var padded = new double[len];
        for (int i = 0; i < len; i++)
        {
            padded[i] = x[Reflect(i - pad, x.Length)];
        }

        int frames = 1 + (len - _nfft) / _hop, bins = _nfft / 2 + 1;
        var re = new double[frames, bins];
        var im = new double[frames, bins];
        double norm = 1.0 / Math.Sqrt(_nfft);
        Parallel.For(0, frames, m =>
        {
            var r = new double[_nfft];
            var q = new double[_nfft];
            for (int n = 0; n < _nfft; n++)
            {
                r[n] = padded[m * _hop + n] * _window[n];
            }

            Fft.Forward(r, q);
            for (int k = 0; k < bins; k++)
            {
                re[m, k] = r[k] * norm;
                im[m, k] = q[k] * norm;
            }
        });
        return (re, im);
    }

    /// <summary>The inverse of <see cref="Forward"/>, trimmed to <paramref name="length"/> samples.</summary>
    public double[] Inverse(double[,] re, double[,] im, int length)
    {
        int frames = re.GetLength(0), bins = re.GetLength(1);
        int total = _nfft + _hop * (frames - 1);
        var ola = new double[total];
        var envelope = new double[total];
        double norm = Math.Sqrt(_nfft);
        var outFrames = new double[frames][];
        Parallel.For(0, frames, m =>
        {
            // Inverse FFT as the conjugate of the forward FFT of the conjugate; c2r ignores the imaginary parts of
            // the DC and Nyquist bins.
            var r = new double[_nfft];
            var q = new double[_nfft];
            for (int k = 0; k < bins; k++)
            {
                r[k] = re[m, k] * norm;
                q[k] = -im[m, k] * norm;
            }

            q[0] = 0;
            q[_nfft / 2] = 0;
            for (int k = 1; k < _nfft / 2; k++)
            {
                r[_nfft - k] = r[k];
                q[_nfft - k] = -q[k];
            }

            Fft.Forward(r, q);
            var o = new double[_nfft];
            for (int n = 0; n < _nfft; n++)
            {
                o[n] = r[n] / _nfft * _window[n];
            }

            outFrames[m] = o;
        });
        for (int m = 0; m < frames; m++)
        {
            for (int n = 0; n < _nfft; n++)
            {
                ola[m * _hop + n] += outFrames[m][n];
                envelope[m * _hop + n] += _window[n] * _window[n];
            }
        }

        var y = new double[length];
        for (int i = 0; i < length; i++)
        {
            y[i] = ola[_nfft / 2 + i] / envelope[_nfft / 2 + i];
        }

        return y;
    }

    /// <summary>The index <c>F.pad(mode="reflect")</c> reads for position i of a signal of length n.</summary>
    public static int Reflect(int i, int n)
    {
        if (i < 0)
        {
            return -i;
        }

        return i >= n ? 2 * (n - 1) - i : i;
    }
}
