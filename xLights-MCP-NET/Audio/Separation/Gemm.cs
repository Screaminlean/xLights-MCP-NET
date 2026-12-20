using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace XLightsMcp.Audio.Separation;

/// <summary>Supplies the B matrix of a <see cref="Gemm"/> 16 columns at a time, packed k-major (kc rows × 16).</summary>
internal unsafe interface IPackB
{
    /// <summary>Packs rows <paramref name="k0"/>..+kc of columns <paramref name="j0"/>..+16, zero past column n.</summary>
    void Pack(int k0, int kc, int j0, int n, float* dst);
}

/// <summary>A dense matrix: B(k, j) = p[k × rs + j × cs].</summary>
internal readonly unsafe struct DenseB(float* p, long rs, long cs) : IPackB
{
    public void Pack(int k0, int kc, int j0, int n, float* dst)
    {
        int cols = Math.Min(Gemm.NR, n - j0);
        if (cs == 1 && cols == Gemm.NR)
        {
            for (int k = 0; k < kc; k++)
            {
                Unsafe.CopyBlockUnaligned(dst + k * Gemm.NR, p + (k0 + k) * rs + j0, Gemm.NR * sizeof(float));
            }

            return;
        }

        for (int k = 0; k < kc; k++)
        {
            float* row = p + (k0 + k) * rs;
            float* d = dst + k * Gemm.NR;
            int j = 0;
            for (; j < cols; j++)
            {
                d[j] = row[(j0 + j) * cs];
            }

            for (; j < Gemm.NR; j++)
            {
                d[j] = 0;
            }
        }
    }
}

/// <summary>
/// Single-precision matrix multiply, C += A·B, blocked and packed in the usual way (6×16 register tiles), with an
/// AVX2/FMA kernel and a portable 128-bit fallback. Output tiles are computed in parallel. The accumulation order
/// differs from MKL's, so results agree with PyTorch's to float rounding, not bit for bit.
/// </summary>
internal static unsafe class Gemm
{
    public const int MR = 6, NR = 16;
    private const int KC = 256, MC = 96, NC = 256;

    [ThreadStatic] private static float[]? t_a;
    [ThreadStatic] private static float[]? t_b;

    private static readonly bool UseFma = Fma.IsSupported && Avx.IsSupported;

    /// <summary>C[m×n] += A[m×k]·B[k×n], where A(i, p) = a[i × aRs + p × aCs] and C has row stride ldc.</summary>
    public static void Run<TB>(int m, int n, int k, float* a, long aRs, long aCs, TB b, float* c, long ldc)
        where TB : struct, IPackB
    {
        if (m == 0 || n == 0 || k == 0)
        {
            return;
        }

        int mTiles = (m + MC - 1) / MC, nTiles = (n + NC - 1) / NC;
        nint ap = (nint)a, cp = (nint)c;
        Parallel.For(0, mTiles * nTiles, tile =>
        {
            int i0 = tile / nTiles * MC, j0 = tile % nTiles * NC;
            Tile((float*)ap, aRs, aCs, b, (float*)cp, ldc, n, k, i0, Math.Min(MC, m - i0), j0, Math.Min(NC, n - j0));
        });
    }

    private static void Tile<TB>(float* a, long aRs, long aCs, TB b, float* c, long ldc, int n, int k,
        int i0, int mc, int j0, int nc) where TB : struct, IPackB
    {
        t_a ??= GC.AllocateUninitializedArray<float>(MC * KC, pinned: true);
        t_b ??= GC.AllocateUninitializedArray<float>(KC * NR, pinned: true);
        float* pa = (float*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(t_a));
        float* pb = (float*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(t_b));
        float* tmp = stackalloc float[MR * NR];
        for (int p0 = 0; p0 < k; p0 += KC)
        {
            int kc = Math.Min(KC, k - p0);
            for (int ir = 0; ir < mc; ir += MR)
            {
                float* d = pa + ir * kc;
                int rows = Math.Min(MR, mc - ir);
                for (int kk = 0; kk < kc; kk++)
                {
                    float* src = a + (i0 + ir) * aRs + (p0 + kk) * aCs;
                    int r = 0;
                    for (; r < rows; r++)
                    {
                        d[kk * MR + r] = src[r * aRs];
                    }

                    for (; r < MR; r++)
                    {
                        d[kk * MR + r] = 0;
                    }
                }
            }

            for (int jr = 0; jr < nc; jr += NR)
            {
                b.Pack(p0, kc, j0 + jr, n, pb);
                int cols = Math.Min(NR, nc - jr);
                for (int ir = 0; ir < mc; ir += MR)
                {
                    int rows = Math.Min(MR, mc - ir);
                    float* cc = c + (i0 + ir) * ldc + j0 + jr;
                    if (rows == MR && cols == NR)
                    {
                        Kernel(kc, pa + ir * kc, pb, cc, ldc);
                        continue;
                    }

                    for (int r = 0; r < MR; r++)
                    {
                        for (int q = 0; q < NR; q++)
                        {
                            tmp[r * NR + q] = r < rows && q < cols ? cc[r * ldc + q] : 0;
                        }
                    }

                    Kernel(kc, pa + ir * kc, pb, tmp, NR);
                    for (int r = 0; r < rows; r++)
                    {
                        for (int q = 0; q < cols; q++)
                        {
                            cc[r * ldc + q] = tmp[r * NR + q];
                        }
                    }
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Kernel(int kc, float* a, float* b, float* c, long ldc)
    {
        if (UseFma)
        {
            KernelFma(kc, a, b, c, ldc);
        }
        else
        {
            KernelPortable(kc, a, b, c, ldc);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void KernelFma(int kc, float* a, float* b, float* c, long ldc)
    {
        var c00 = Avx.LoadVector256(c); var c01 = Avx.LoadVector256(c + 8);
        var c10 = Avx.LoadVector256(c + ldc); var c11 = Avx.LoadVector256(c + ldc + 8);
        var c20 = Avx.LoadVector256(c + 2 * ldc); var c21 = Avx.LoadVector256(c + 2 * ldc + 8);
        var c30 = Avx.LoadVector256(c + 3 * ldc); var c31 = Avx.LoadVector256(c + 3 * ldc + 8);
        var c40 = Avx.LoadVector256(c + 4 * ldc); var c41 = Avx.LoadVector256(c + 4 * ldc + 8);
        var c50 = Avx.LoadVector256(c + 5 * ldc); var c51 = Avx.LoadVector256(c + 5 * ldc + 8);
        for (int p = 0; p < kc; p++)
        {
            var b0 = Avx.LoadVector256(b); var b1 = Avx.LoadVector256(b + 8);
            var a0 = Vector256.Create(a[0]); c00 = Fma.MultiplyAdd(a0, b0, c00); c01 = Fma.MultiplyAdd(a0, b1, c01);
            var a1 = Vector256.Create(a[1]); c10 = Fma.MultiplyAdd(a1, b0, c10); c11 = Fma.MultiplyAdd(a1, b1, c11);
            var a2 = Vector256.Create(a[2]); c20 = Fma.MultiplyAdd(a2, b0, c20); c21 = Fma.MultiplyAdd(a2, b1, c21);
            var a3 = Vector256.Create(a[3]); c30 = Fma.MultiplyAdd(a3, b0, c30); c31 = Fma.MultiplyAdd(a3, b1, c31);
            var a4 = Vector256.Create(a[4]); c40 = Fma.MultiplyAdd(a4, b0, c40); c41 = Fma.MultiplyAdd(a4, b1, c41);
            var a5 = Vector256.Create(a[5]); c50 = Fma.MultiplyAdd(a5, b0, c50); c51 = Fma.MultiplyAdd(a5, b1, c51);
            a += MR;
            b += NR;
        }

        Avx.Store(c, c00); Avx.Store(c + 8, c01);
        Avx.Store(c + ldc, c10); Avx.Store(c + ldc + 8, c11);
        Avx.Store(c + 2 * ldc, c20); Avx.Store(c + 2 * ldc + 8, c21);
        Avx.Store(c + 3 * ldc, c30); Avx.Store(c + 3 * ldc + 8, c31);
        Avx.Store(c + 4 * ldc, c40); Avx.Store(c + 4 * ldc + 8, c41);
        Avx.Store(c + 5 * ldc, c50); Avx.Store(c + 5 * ldc + 8, c51);
    }

    private static void KernelPortable(int kc, float* a, float* b, float* c, long ldc)
    {
        for (int r = 0; r < MR; r++)
        {
            float* cr = c + r * ldc;
            var s0 = Vector128.Load(cr); var s1 = Vector128.Load(cr + 4);
            var s2 = Vector128.Load(cr + 8); var s3 = Vector128.Load(cr + 12);
            float* ap = a + r, bp = b;
            for (int p = 0; p < kc; p++)
            {
                var av = Vector128.Create(*ap);
                s0 = Vector128.FusedMultiplyAdd(av, Vector128.Load(bp), s0);
                s1 = Vector128.FusedMultiplyAdd(av, Vector128.Load(bp + 4), s1);
                s2 = Vector128.FusedMultiplyAdd(av, Vector128.Load(bp + 8), s2);
                s3 = Vector128.FusedMultiplyAdd(av, Vector128.Load(bp + 12), s3);
                ap += MR;
                bp += NR;
            }

            s0.Store(cr); s1.Store(cr + 4); s2.Store(cr + 8); s3.Store(cr + 12);
        }
    }
}
