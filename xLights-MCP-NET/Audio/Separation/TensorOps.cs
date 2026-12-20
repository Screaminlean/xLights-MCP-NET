using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace XLightsMcp.Audio.Separation;

/// <summary>A (channels, frequencies, time) float tensor, row-major, on the pinned heap so its address is stable.</summary>
internal sealed unsafe class Tensor3
{
    public Tensor3(int c, int f, int t, float[]? data = null)
    {
        C = c;
        F = f;
        T = t;
        D = data ?? GC.AllocateArray<float>(checked(c * f * t), pinned: true);
    }

    public int C { get; }
    public int F { get; }
    public int T { get; }

    /// <summary>The data, which must be a pinned array when supplied.</summary>
    public float[] D { get; }

    public float* P => (float*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(D));

    public long Plane => (long)F * T;
}

/// <summary>Implicit im2col for a 2-D convolution of a (Ci, F, T) input: B((ci, a, b), (fo, to)).</summary>
internal readonly unsafe struct Im2Col(float* x, int f, int t, int kf, int kt, int sf, int st, int pf, int pt, int df, int dt, int to)
    : IPackB
{
    public void Pack(int k0, int kc, int j0, int n, float* dst)
    {
        int* fb = stackalloc int[Gemm.NR];
        int* tb = stackalloc int[Gemm.NR];
        int cols = Math.Min(Gemm.NR, n - j0);
        for (int q = 0; q < cols; q++)
        {
            int j = j0 + q;
            fb[q] = j / to * sf - pf;
            tb[q] = j % to * st - pt;
        }

        int kk = kf * kt;
        for (int k = 0; k < kc; k++)
        {
            int index = k0 + k, c = index / kk, r = index % kk, a = r / kt, b = r % kt;
            float* plane = x + (long)c * f * t;
            float* d = dst + k * Gemm.NR;
            int q = 0;
            for (; q < cols; q++)
            {
                int fi = fb[q] + a * df, ti = tb[q] + b * dt;
                d[q] = (uint)fi < (uint)f && (uint)ti < (uint)t ? plane[(long)fi * t + ti] : 0f;
            }

            for (; q < Gemm.NR; q++)
            {
                d[q] = 0;
            }
        }
    }
}

/// <summary>The PyTorch operations htdemucs uses, in float32 like PyTorch (statistics accumulate in double).</summary>
/// <remarks>
/// Arrays here live on the pinned heap, so they never move, but the GC still frees one once nothing references it.
/// A raw pointer is not a reference, so each method keeps the arrays it reads or writes through pointers alive with
/// <see cref="GC.KeepAlive"/> until it has finished with them.
/// </remarks>
internal static unsafe class TensorOps
{
    public static float* Ptr(float[] a) => (float*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(a));

    public static float[] Pinned(long n) => GC.AllocateArray<float>(checked((int)n), pinned: true);

    /// <summary><c>conv2d</c>; w is (Co, Ci, kf, kt).</summary>
    public static Tensor3 Conv(Tensor3 x, float[] w, float[] bias, int co, int kf, int kt,
        int sf = 1, int st = 1, int pf = 0, int pt = 0, int df = 1, int dt = 1)
    {
        int fo = (x.F + 2 * pf - df * (kf - 1) - 1) / sf + 1;
        int to = (x.T + 2 * pt - dt * (kt - 1) - 1) / st + 1;
        var y = new Tensor3(co, fo, to);
        int n = fo * to, k = x.C * kf * kt;
        for (int c = 0; c < co; c++)
        {
            y.D.AsSpan(c * n, n).Fill(bias[c]);
        }

        if (kf == 1 && kt == 1 && sf == 1 && st == 1 && pf == 0 && pt == 0)
        {
            Gemm.Run(co, n, k, Ptr(w), k, 1, new DenseB(x.P, n, 1), y.P, n);
        }
        else
        {
            Gemm.Run(co, n, k, Ptr(w), k, 1, new Im2Col(x.P, x.F, x.T, kf, kt, sf, st, pf, pt, df, dt, to), y.P, n);
        }

        GC.KeepAlive(x);
        GC.KeepAlive(w);
        return y;
    }

    /// <summary><c>conv_transpose2d</c> without padding; w is (Ci, Co, kf, kt).</summary>
    public static Tensor3 ConvTranspose(Tensor3 x, float[] w, float[] bias, int co, int kf, int kt, int sf, int st)
    {
        int fo = (x.F - 1) * sf + kf, to = (x.T - 1) * st + kt;
        int m = co * kf * kt, n = x.F * x.T;
        var cols = Pinned((long)m * n);
        Gemm.Run(m, n, x.C, Ptr(w), 1, m, new DenseB(x.P, n, 1), Ptr(cols), n);
        var y = new Tensor3(co, fo, to);
        nint cp = (nint)Ptr(cols), yp = (nint)y.P;
        int xf = x.F, xt = x.T;
        Parallel.For(0, co, c =>
        {
            float* yc = (float*)yp + (long)c * fo * to;
            new Span<float>(yc, fo * to).Fill(bias[c]);
            for (int a = 0; a < kf; a++)
            {
                for (int b = 0; b < kt; b++)
                {
                    float* src = (float*)cp + (long)((c * kf + a) * kt + b) * n;
                    for (int f = 0; f < xf; f++)
                    {
                        float* dst = yc + (long)(f * sf + a) * to + b;
                        float* s = src + (long)f * xt;
                        for (int t = 0; t < xt; t++)
                        {
                            dst[t * st] += s[t];
                        }
                    }
                }
            }
        });
        GC.KeepAlive(x);
        GC.KeepAlive(w);
        GC.KeepAlive(cols);
        return y;
    }

    /// <summary>erf to within 1.5e-7 (Abramowitz and Stegun 7.1.26), below float32's resolution near 1.</summary>
    private static Vector256<float> Erf(Vector256<float> x)
    {
        var ax = Vector256.Abs(x);
        var t = Vector256<float>.One / (Vector256<float>.One + Vector256.Create(0.3275911f) * ax);
        var y = Vector256.Create(1.061405429f);
        y = y * t + Vector256.Create(-1.453152027f);
        y = y * t + Vector256.Create(1.421413741f);
        y = y * t + Vector256.Create(-0.284496736f);
        y = y * t + Vector256.Create(0.254829592f);
        y = Vector256<float>.One - y * t * Vector256.Exp(-(ax * ax));
        return Vector256.ConditionalSelect(Vector256.LessThan(x, Vector256<float>.Zero), -y, y);
    }

    /// <summary>Exact (erf) GELU, in place.</summary>
    public static void Gelu(float[] a)
    {
        nint pp = (nint)Ptr(a);
        long len = a.LongLength, blocks = (len + 4095) / 4096;
        Parallel.For(0L, blocks, blk =>
        {
            float* q = (float*)pp;
            long i = blk * 4096, end = Math.Min(len, i + 4096);
            var half = Vector256.Create(0.5f);
            var inv = Vector256.Create(0.70710678118654752f);
            for (; i + 8 <= end; i += 8)
            {
                var v = Vector256.Load(q + i);
                (half * v * (Vector256<float>.One + Erf(v * inv))).Store(q + i);
            }

            for (; i < end; i++)
            {
                var v = Vector256.Create(q[i]);
                q[i] = (half * v * (Vector256<float>.One + Erf(v * inv)))[0];
            }
        });
        GC.KeepAlive(a);
    }

    /// <summary>GLU over the channel axis: first half × sigmoid(second half).</summary>
    public static Tensor3 Glu(Tensor3 x)
    {
        int h = x.C / 2;
        long plane = x.Plane;
        var y = new Tensor3(h, x.F, x.T);
        nint xp = (nint)x.P, yp = (nint)y.P;
        Parallel.For(0, h, c =>
        {
            float* a = (float*)xp + c * plane, g = (float*)xp + (c + h) * plane, o = (float*)yp + c * plane;
            long i = 0;
            for (; i + 8 <= plane; i += 8)
            {
                var gv = Vector256.Load(g + i);
                (Vector256.Load(a + i) / (Vector256<float>.One + Vector256.Exp(-gv))).Store(o + i);
            }

            for (; i < plane; i++)
            {
                o[i] = a[i] / (1f + MathF.Exp(-g[i]));
            }
        });
        GC.KeepAlive(x);
        return y;
    }

    /// <summary>GroupNorm(1, C) applied to each frequency row separately, over (C, T); per-channel affine.</summary>
    public static void GroupNormPerFrequency(Tensor3 x, float[] w, float[] b)
    {
        nint xp = (nint)x.P;
        int channels = x.C, freqs = x.F, times = x.T;
        Parallel.For(0, freqs, f =>
        {
            float* p = (float*)xp;
            double s = 0, s2 = 0;
            for (int c = 0; c < channels; c++)
            {
                float* r = p + ((long)c * freqs + f) * times;
                for (int t = 0; t < times; t++)
                {
                    s += r[t];
                }
            }

            double count = (double)channels * times, mean = s / count;
            for (int c = 0; c < channels; c++)
            {
                float* r = p + ((long)c * freqs + f) * times;
                for (int t = 0; t < times; t++)
                {
                    double d = r[t] - mean;
                    s2 += d * d;
                }
            }

            float m = (float)mean, inv = (float)(1.0 / Math.Sqrt(s2 / count + 1e-5));
            for (int c = 0; c < channels; c++)
            {
                float* r = p + ((long)c * freqs + f) * times;
                float scale = inv * w[c], shift = b[c];
                for (int t = 0; t < times; t++)
                {
                    r[t] = (r[t] - m) * scale + shift;
                }
            }
        });
        GC.KeepAlive(x);
    }

    public static void AddInPlace(float[] a, float[] b)
    {
        nint ap = (nint)Ptr(a), bp = (nint)Ptr(b);
        long n = a.LongLength;
        Parallel.For(0L, (n + 65535) / 65536, blk =>
        {
            long i = blk * 65536, end = Math.Min(n, i + 65536);
            float* x = (float*)ap, y = (float*)bp;
            for (; i + 8 <= end; i += 8)
            {
                (Vector256.Load(x + i) + Vector256.Load(y + i)).Store(x + i);
            }

            for (; i < end; i++)
            {
                x[i] += y[i];
            }
        });
        GC.KeepAlive(a);
        GC.KeepAlive(b);
    }

    /// <summary>x[c, …] += scale[c] × y[c, …].</summary>
    public static void AddScaledPerChannel(Tensor3 x, Tensor3 y, float[] scale)
    {
        long plane = x.Plane;
        nint xp = (nint)x.P, yp = (nint)y.P;
        Parallel.For(0, x.C, c =>
        {
            float* xs = (float*)xp + c * plane, ys = (float*)yp + c * plane;
            float s = scale[c];
            for (long i = 0; i < plane; i++)
            {
                xs[i] += s * ys[i];
            }
        });
        GC.KeepAlive(x);
        GC.KeepAlive(y);
    }

    /// <summary>LayerNorm over the last dimension of a (rows, dim) matrix, into a new array.</summary>
    public static float[] LayerNorm(float[] x, int rows, int dim, float[] w, float[] b)
    {
        var y = Pinned((long)rows * dim);
        nint xp = (nint)Ptr(x), yp = (nint)Ptr(y);
        Parallel.For(0, rows, r =>
        {
            float* p = (float*)xp + (long)r * dim, o = (float*)yp + (long)r * dim;
            double s = 0, s2 = 0;
            for (int i = 0; i < dim; i++)
            {
                s += p[i];
            }

            double mean = s / dim;
            for (int i = 0; i < dim; i++)
            {
                double d = p[i] - mean;
                s2 += d * d;
            }

            float m = (float)mean, inv = (float)(1.0 / Math.Sqrt(s2 / dim + 1e-5));
            for (int i = 0; i < dim; i++)
            {
                o[i] = (p[i] - m) * inv * w[i] + b[i];
            }
        });
        GC.KeepAlive(x);
        return y;
    }

    /// <summary>GroupNorm(1) over a whole (rows, dim) matrix with per-column affine, in place (Demucs's MyGroupNorm).</summary>
    public static void GroupNormAll(float[] x, int rows, int dim, float[] w, float[] b)
    {
        double s = 0, s2 = 0;
        long n = (long)rows * dim;
        for (long i = 0; i < n; i++)
        {
            s += x[i];
        }

        double mean = s / n;
        for (long i = 0; i < n; i++)
        {
            double d = x[i] - mean;
            s2 += d * d;
        }

        float m = (float)mean, inv = (float)(1.0 / Math.Sqrt(s2 / n + 1e-5));
        nint xp = (nint)Ptr(x);
        Parallel.For(0, rows, r =>
        {
            float* p = (float*)xp + (long)r * dim;
            for (int i = 0; i < dim; i++)
            {
                p[i] = (p[i] - m) * inv * w[i] + b[i];
            }
        });
        GC.KeepAlive(x);
    }

    /// <summary>y = x·Wᵀ + b for x (rows, din) and rows <paramref name="wRow"/>.. of W (·, din).</summary>
    public static float[] Linear(float[] x, int rows, int din, float[] w, float[] b, int dout, int wRow = 0)
    {
        var y = Pinned((long)rows * dout);
        for (int r = 0; r < rows; r++)
        {
            Array.Copy(b, wRow, y, (long)r * dout, dout);
        }

        Gemm.Run(rows, dout, din, Ptr(x), din, 1, new DenseB(Ptr(w) + (long)wRow * din, 1, din), Ptr(y), dout);
        GC.KeepAlive(x);
        GC.KeepAlive(w);
        return y;
    }

    /// <summary><c>nn.MultiheadAttention</c> (batch first, no mask, eval) for q (sq, dim) attending to kv (sk, dim).</summary>
    public static float[] Attention(float[] q, int sq, float[] kv, int sk, int dim, int heads,
        float[] inW, float[] inB, float[] outW, float[] outB)
    {
        var queries = Linear(q, sq, dim, inW, inB, dim, 0);
        var keys = Linear(kv, sk, dim, inW, inB, dim, dim);
        var values = Linear(kv, sk, dim, inW, inB, dim, 2 * dim);
        return Linear(AttentionHeads(queries, sq, keys, values, sk, dim, heads), sq, dim, outW, outB, dim);
    }

    /// <summary>
    /// Scaled dot-product attention of projected queries (sq, dim) over keys and values (sk, dim), head by head,
    /// without a mask; the heads' outputs are concatenated into (sq, dim).
    /// </summary>
    public static float[] AttentionHeads(float[] queries, int sq, float[] keys, float[] values, int sk, int dim, int heads)
    {
        int hd = dim / heads;
        float scale = 1f / MathF.Sqrt(hd);
        var output = Pinned((long)sq * dim);
        var scores = Pinned((long)sq * sk);
        for (int h = 0; h < heads; h++)
        {
            Array.Clear(scores);
            Gemm.Run(sq, sk, hd, Ptr(queries) + h * hd, dim, 1, new DenseB(Ptr(keys) + h * hd, 1, dim), Ptr(scores), sk);
            Softmax(scores, sq, sk, scale);
            Gemm.Run(sq, hd, sk, Ptr(scores), sk, 1, new DenseB(Ptr(values) + h * hd, dim, 1), Ptr(output) + h * hd, dim);
        }

        GC.KeepAlive(queries);
        GC.KeepAlive(keys);
        GC.KeepAlive(values);
        GC.KeepAlive(scores);
        return output;
    }

    private static void Softmax(float[] p, int rows, int cols, float scale)
    {
        nint pp = (nint)Ptr(p);
        Parallel.For(0, rows, r =>
        {
            float* x = (float*)pp + (long)r * cols;
            float max = float.NegativeInfinity;
            for (int i = 0; i < cols; i++)
            {
                max = MathF.Max(max, x[i]);
            }

            var vs = Vector256.Create(scale);
            var vm = Vector256.Create(max * scale);
            var acc = Vector256<float>.Zero;
            int j = 0;
            for (; j + 8 <= cols; j += 8)
            {
                var e = Vector256.Exp(Vector256.Load(x + j) * vs - vm);
                e.Store(x + j);
                acc += e;
            }

            float sum = Vector256.Sum(acc);
            for (; j < cols; j++)
            {
                x[j] = MathF.Exp(x[j] * scale - max * scale);
                sum += x[j];
            }

            float inv = 1f / sum;
            for (int i = 0; i < cols; i++)
            {
                x[i] *= inv;
            }
        });
        GC.KeepAlive(p);
    }
}
