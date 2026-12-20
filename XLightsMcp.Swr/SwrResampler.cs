// XLightsMcp.Swr: a C# port of parts of FFmpeg's libswresample (FFmpeg 9.0.2).
// libswresample  Copyright (c) 2004-2026 Michael Niedermayer and the FFmpeg developers
// C# port        Copyright (c) 2026 Screaminlean
//
// This library is free software; you can redistribute it and/or modify it under the terms of the GNU
// Lesser General Public License as published by the Free Software Foundation; either version 2.1 of the
// License, or (at your option) any later version. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
// PARTICULAR PURPOSE. See COPYING.Swr.LGPL beside this library for the full licence.

using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace XLightsMcp.Swr;

/// <summary>
/// FFmpeg's default sample-rate conversion of float audio (libswresample's own engine: a Kaiser-windowed sinc,
/// <c>filter_size</c> 32, <c>phase_shift</c> 10, cutoff 0.97, β 9, linear interpolation and exact rational ratios),
/// as the command line runs it on one channel when converting a whole file.
/// </summary>
/// <remarks>
/// <para>
/// The filter bank is built in double precision and stored in float, as for FFmpeg's internal float format. Each
/// output sample is computed as FFmpeg's x86-64 FMA3 assembly does (<c>ff_resample_common_float_fma3</c>): fused
/// multiply-adds in eight lanes, then the lanes added in a fixed order. That is the code FFmpeg runs on any x86-64
/// CPU from about 2013 on, and the reason the result matches it bit for bit rather than to rounding.
/// </para>
/// <para>
/// The start of the signal is mirrored around its first sample (<c>invert_initial_buffer</c>), and at the end FFmpeg
/// flushes by mirroring the samples still buffered (<c>resample_flush</c>), which decides how many samples come out.
/// </para>
/// </remarks>
public sealed class SwrResampler
{
    private const int FilterSize = 32;
    private const int PhaseShift = 10;
    private const double Cutoff = 0.97;
    private const double KaiserBeta = 9;
    private const int Lanes = 8;

    private readonly int _filterLength;
    private readonly int _filterAlloc;
    private readonly int _phaseCount;
    private readonly float[] _bank;
    private readonly int _srcIncr;
    private readonly int _dstIncrDiv;
    private readonly int _dstIncrMod;
    private readonly bool _same;

    /// <summary>A resampler from <paramref name="inRate"/> to <paramref name="outRate"/> Hz.</summary>
    public SwrResampler(int inRate, int outRate)
    {
        if (inRate <= 0 || outRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(inRate), "Sample rates must be positive.");
        }

        InRate = inRate;
        OutRate = outRate;
        _same = inRate == outRate;
        if (_same)
        {
            _bank = [];
            return;
        }

        // resample_init
        double factor = Math.Min(outRate * Cutoff / inRate, 1.0);
        int phaseCount = 1 << PhaseShift;
        int filterLength = Math.Max((int)Math.Ceiling(FilterSize / factor), 1);
        if (filterLength > 1)
        {
            filterLength = (filterLength + 1) & ~1;
        }

        var (exactNum, _) = Reduce(outRate, inRate);
        if (exactNum <= phaseCount)
        {
            phaseCount = (int)exactNum;
        }

        _filterLength = filterLength;
        _filterAlloc = (filterLength + 7) & ~7;
        _phaseCount = phaseCount;
        _bank = new float[_filterAlloc * (phaseCount + 1)];
        BuildFilter(_bank, factor, filterLength, _filterAlloc, phaseCount);
        Array.Copy(_bank, 0, _bank, _filterAlloc * phaseCount + 1, _filterAlloc - 1);
        _bank[_filterAlloc * phaseCount] = _bank[_filterAlloc - 1];

        var (src, dst) = Reduce(outRate, (long)inRate * phaseCount);
        while (dst < 1 << 20 && src < 1 << 20)
        {
            dst *= 2;
            src *= 2;
        }

        _srcIncr = checked((int)src);
        _dstIncrDiv = checked((int)(dst / src));
        _dstIncrMod = checked((int)(dst % src));
    }

    public int InRate { get; }

    public int OutRate { get; }

    /// <summary>Taps per output sample (100 for 48 kHz to 16 kHz, for example).</summary>
    public int FilterLength => _filterLength;

    /// <summary>Phases in the filter bank: the reduced output rate when it is at most 1024, else 1024.</summary>
    public int PhaseCount => _phaseCount;

    /// <summary>Resamples a whole signal, as <c>swr_convert</c> over the file followed by a flush.</summary>
    public float[] Process(ReadOnlySpan<float> input)
    {
        if (_same)
        {
            return input.ToArray();
        }

        int fl = _filterLength;
        if (input.Length < fl + 1)
        {
            throw new ArgumentException($"The resampler needs at least {fl + 1} input samples.", nameof(input));
        }

        // The buffer: the mirrored start, the signal, room for the flush's mirror, and zeros the eight-lane loads may
        // read past the end (their filter taps are zero).
        int padded = (fl + Lanes - 1) / Lanes * Lanes;
        var buffer = new float[fl + input.Length + fl + padded];
        input.CopyTo(buffer.AsSpan(fl));
        for (int n = 1; n <= fl; n++)
        {
            buffer[fl - n] = buffer[fl + n];
        }

        int length = fl + input.Length;
        int position = fl;
        long index = -(long)_phaseCount * ((fl - 1) / 2);
        while (index < 0)
        {
            position--;
            index += _phaseCount;
        }

        int frac = 0;
        var output = new List<float>(checked((int)((long)input.Length * OutRate / InRate) + 4));
        Run(buffer, length, ref position, ref index, ref frac, output);

        // resample_flush: mirror the samples still buffered, including the last one.
        int count = length - position;
        int reflection = (Math.Min(count, fl) + 1) / 2;
        for (int j = 0; j < reflection; j++)
        {
            buffer[length + j] = buffer[length - j - 1];
        }

        length += reflection;
        Run(buffer, length, ref position, ref index, ref frac, output);
        return [.. output];
    }

    // multiple_resample over buffer[position..length): every output whose filter fits.
    private void Run(float[] buffer, int length, ref int position, ref long index, ref int frac, List<float> output)
    {
        long endIndex = (1L + (length - position) - _filterLength) * _phaseCount;
        long deltaFrac = (endIndex - index) * _srcIncr - frac;
        long n = Math.Max((deltaFrac + (_srcIncr * (long)_dstIncrDiv + _dstIncrMod) - 1) / (_srcIncr * (long)_dstIncrDiv + _dstIncrMod), 0);
        bool linear = frac != 0 || _dstIncrMod != 0;
        int sampleIndex = position;
        int phase = (int)index;
        while (phase >= _phaseCount)
        {
            sampleIndex++;
            phase -= _phaseCount;
        }

        for (long i = 0; i < n; i++)
        {
            output.Add(linear ? Linear(buffer, sampleIndex, phase, frac) : Common(buffer, sampleIndex, phase));
            frac += _dstIncrMod;
            phase += _dstIncrDiv;
            if (frac >= _srcIncr)
            {
                frac -= _srcIncr;
                phase++;
            }

            while (phase >= _phaseCount)
            {
                sampleIndex++;
                phase -= _phaseCount;
            }
        }

        position = sampleIndex;
        index = phase;
    }

    // ff_resample_common_float_fma3: y = Σ src·filter in eight fused-multiply-add lanes, then the lanes summed.
    private float Common(float[] src, int start, int phase)
    {
        var acc = Accumulate(src, start, phase * _filterAlloc);
        return Fold(acc.GetLower() + acc.GetUpper());
    }

    // ff_resample_linear_float_fma3: two adjacent phases, folded to four lanes, blended by frac / src_incr.
    private float Linear(float[] src, int start, int phase, int frac)
    {
        var a = Accumulate(src, start, phase * _filterAlloc);
        var b = Accumulate(src, start, (phase + 1) * _filterAlloc);
        var x0 = a.GetLower() + a.GetUpper();
        var x2 = b.GetLower() + b.GetUpper();
        float inv = 1.0f / _srcIncr;
        var m = Vector128.Create(frac * inv);
        return Fold(FusedMultiplyAdd(x2 - x0, m, x0));
    }

    private Vector256<float> Accumulate(float[] src, int start, int filter)
    {
        var acc = Vector256<float>.Zero;
        for (int k = 0; k < _filterLength; k += Lanes)
        {
            var s = Vector256.Create(src.AsSpan(start + k, Lanes));
            var f = Vector256.Create(_bank.AsSpan(filter + k, Lanes));
            acc = Fma.IsSupported ? Fma.MultiplyAdd(s, f, acc) : FusedMultiplyAdd(s, f, acc);
        }

        return acc;
    }

    // movhlps, addps, shufps q0001, addps: (x0 + x2) + (x1 + x3).
    private static float Fold(Vector128<float> x) => (x[0] + x[2]) + (x[1] + x[3]);

    private static Vector256<float> FusedMultiplyAdd(Vector256<float> a, Vector256<float> b, Vector256<float> c)
    {
        Span<float> r = stackalloc float[Lanes];
        for (int i = 0; i < Lanes; i++)
        {
            r[i] = MathF.FusedMultiplyAdd(a[i], b[i], c[i]);
        }

        return Vector256.Create<float>(r);
    }

    private static Vector128<float> FusedMultiplyAdd(Vector128<float> a, Vector128<float> b, Vector128<float> c) =>
        Fma.IsSupported
            ? Fma.MultiplyAdd(a, b, c)
            : Vector128.Create(MathF.FusedMultiplyAdd(a[0], b[0], c[0]), MathF.FusedMultiplyAdd(a[1], b[1], c[1]),
                MathF.FusedMultiplyAdd(a[2], b[2], c[2]), MathF.FusedMultiplyAdd(a[3], b[3], c[3]));

    // build_filter for AV_SAMPLE_FMT_FLTP with SWR_FILTER_TYPE_KAISER and scale 1.
    private static void BuildFilter(float[] filter, double factor, int tapCount, int alloc, int phaseCount)
    {
        int phNb = phaseCount % 2 != 0 ? phaseCount : phaseCount / 2 + 1;
        var tab = new double[tapCount + 1];
        var sinLut = new double[phNb];
        int center = (tapCount - 1) / 2;
        double norm = 0;
        if (factor > 1.0)
        {
            factor = 1.0;
        }

        if (factor == 1.0)
        {
            for (int ph = 0; ph < phNb; ph++)
            {
                sinLut[ph] = Math.Sin(Math.PI * ph / phaseCount) * ((center & 1) != 0 ? 1 : -1);
            }
        }

        for (int ph = 0; ph < phNb; ph++)
        {
            double s = sinLut[ph];
            for (int i = 0; i < tapCount; i++)
            {
                double x = Math.PI * ((double)(i - center) - (double)ph / phaseCount) * factor;
                double y;
                if (x == 0)
                {
                    y = 1.0;
                }
                else if (factor == 1.0)
                {
                    y = s / x;
                }
                else
                {
                    y = Math.Sin(x) / x;
                }

                double w = 2.0 * x / (factor * tapCount * Math.PI);
                y *= BesselI0(KaiserBeta * Math.Sqrt(Math.Max(1 - w * w, 0)));
                tab[i] = y;
                s = -s;
                if (ph == 0)
                {
                    norm += y;
                }
            }

            for (int i = 0; i < tapCount; i++)
            {
                filter[ph * alloc + i] = (float)(tab[i] * 1 / norm);
            }

            if (phaseCount % 2 != 0)
            {
                continue;
            }

            for (int i = 0; i < tapCount; i++)
            {
                filter[(phaseCount - ph) * alloc + tapCount - 1 - i] = filter[ph * alloc + i];
            }
        }
    }

    // av_reduce for values that fit: the fraction in lowest terms.
    private static (long Num, long Den) Reduce(long num, long den)
    {
        long a = num, b = den;
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return (num / a, den / a);
    }

    private static readonly double[] P1 =
    [
        -2.2335582639474375249e+15, -5.5050369673018427753e+14, -3.2940087627407749166e+13, -8.4925101247114157499e+11,
        -1.1912746104985237192e+10, -1.0313066708737980747e+08, -5.9545626019847898221e+05, -2.4125195876041896775e+03,
        -7.0935347449210549190e+00, -1.5453977791786851041e-02, -2.5172644670688975051e-05, -3.0517226450451067446e-08,
        -2.6843448573468483278e-11, -1.5982226675653184646e-14, -5.2487866627945699800e-18,
    ];

    private static readonly double[] Q1 =
    [
        -2.2335582639474375245e+15, 7.8858692566751002988e+12, -1.2207067397808979846e+10, 1.0377081058062166144e+07,
        -4.8527560179962773045e+03, 1.0,
    ];

    private static readonly double[] P2 =
    [
        -2.2210262233306573296e-04, 1.3067392038106924055e-02, -4.4700805721174453923e-01, 5.5674518371240761397e+00,
        -2.3517945679239481621e+01, 3.1611322818701131207e+01, -9.6090021968656180000e+00,
    ];

    private static readonly double[] Q2 =
    [
        -5.5194330231005480228e-04, 3.2547697594819615062e-02, -1.1151759188741312645e+00, 1.3982595353892851542e+01,
        -6.0228002066743340583e+01, 8.5539563258012929600e+01, -3.1446690275135491500e+01, 1.0,
    ];

    // av_bessel_i0: Blair and Edwards' rational approximations (Chalk River report AECL-4928).
    internal static double BesselI0(double x)
    {
        if (x == 0)
        {
            return 1.0;
        }

        x = Math.Abs(x);
        if (x <= 15)
        {
            double y = x * x;
            return EvalPoly(P1, y) / EvalPoly(Q1, y);
        }

        double z = 1 / x - 1.0 / 15;
        double r = EvalPoly(P2, z) / EvalPoly(Q2, z);
        return Math.Exp(x) / Math.Sqrt(x) * r;
    }

    private static double EvalPoly(double[] coeff, double x)
    {
        double sum = coeff[^1];
        for (int i = coeff.Length - 2; i >= 0; i--)
        {
            sum *= x;
            sum += coeff[i];
        }

        return sum;
    }
}
