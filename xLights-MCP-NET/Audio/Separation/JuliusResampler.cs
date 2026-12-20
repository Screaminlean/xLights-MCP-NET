using System.Numerics;

namespace XLightsMcp.Audio.Separation;

/// <summary>
/// julius 0.2.8's <c>resample_frac(x, old_sr, new_sr)</c> (zeros 24, rolloff 0.945), which Demucs's
/// <c>convert_audio</c> uses to bring a song to the model's sample rate. julius is MIT-licensed, © Alexandre Défossez.
/// </summary>
/// <remarks>
/// A windowed-sinc filter evaluated as a polyphase convolution: after dividing both rates by their GCD, output
/// sample <c>j * new + i</c> is kernel <c>i</c> applied at input position <c>j * old</c>. The input is padded by
/// repeating its edge samples, and the output is <c>floor(new * length / old)</c> samples long.
/// </remarks>
internal sealed class JuliusResampler
{
    private const int Zeros = 24;
    private const double Rolloff = 0.945;

    private readonly int _old;
    private readonly int _new;
    private readonly int _width;
    private readonly float[][] _kernels = [];

    public JuliusResampler(int oldRate, int newRate)
    {
        if (oldRate <= 0 || newRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(oldRate), "Sample rates must be positive.");
        }

        int gcd = (int)BigInteger.GreatestCommonDivisor(oldRate, newRate);
        _old = oldRate / gcd;
        _new = newRate / gcd;
        if (_old == _new)
        {
            return;
        }

        // The filters are built in float32, as torch builds them.
        double sr = Math.Min(_new, _old) * Rolloff;
        _width = (int)Math.Ceiling(Zeros * _old / sr);
        int taps = 2 * _width + _old;
        _kernels = new float[_new][];
        for (int i = 0; i < _new; i++)
        {
            var kernel = new float[taps];
            double sum = 0;
            for (int k = 0; k < taps; k++)
            {
                // t = (-i/new + idx/old) * sr, clamped to ±zeros, times pi
                float idx = -_width + k;
                float t = (float)((float)(-(double)i / _new + idx / _old) * sr);
                t = Math.Clamp(t, -Zeros, Zeros);
                t = (float)(t * Math.PI);
                float window = MathF.Cos(t / Zeros / 2);
                window *= window;
                float sinc = t == 0 ? 1f : MathF.Sin(t) / t;
                kernel[k] = sinc * window;
                sum += kernel[k];
            }

            for (int k = 0; k < taps; k++)
            {
                kernel[k] /= (float)sum;
            }

            _kernels[i] = kernel;
        }
    }

    /// <summary>Resamples one channel.</summary>
    public float[] Apply(float[] x)
    {
        if (_old == _new)
        {
            return x;
        }

        int length = x.Length;
        int outputLength = (int)((long)_new * length / _old);
        var y = new float[outputLength];
        if (length == 0 || outputLength == 0)
        {
            return y;
        }

        // F.pad(x, (width, width + old), mode='replicate')
        int padded = length + 2 * _width + _old;
        var p = new float[padded];
        Array.Fill(p, x[0], 0, _width);
        Array.Copy(x, 0, p, _width, length);
        Array.Fill(p, x[^1], _width + length, _width + _old);

        int taps = _kernels[0].Length;
        int frames = (outputLength + _new - 1) / _new;
        Parallel.For(0, (frames + 255) / 256, block =>
        {
            int jEnd = Math.Min(frames, (block + 1) * 256);
            for (int j = block * 256; j < jEnd; j++)
            {
                var window = p.AsSpan(j * _old, taps);
                int baseIndex = j * _new;
                int iEnd = Math.Min(_new, outputLength - baseIndex);
                for (int i = 0; i < iEnd; i++)
                {
                    y[baseIndex + i] = Dot(window, _kernels[i]);
                }
            }
        });

        return y;
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var acc = Vector<float>.Zero;
        int k = 0;
        for (; k <= a.Length - Vector<float>.Count; k += Vector<float>.Count)
        {
            acc += new Vector<float>(a[k..]) * new Vector<float>(b[k..]);
        }

        float sum = Vector.Sum(acc);
        for (; k < a.Length; k++)
        {
            sum += a[k] * b[k];
        }

        return sum;
    }
}
