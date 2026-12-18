// XLightsMcp.Soxr: a C# port of the SoX Resampler Library (libsoxr 0.1.3).
// SoX Resampler Library  Copyright (c) 2007-18 robs@users.sourceforge.net
// C# port                Copyright (c) 2026 Screaminlean
//
// This library is free software; you can redistribute it and/or modify it under the terms of the GNU
// Lesser General Public License as published by the Free Software Foundation; either version 2.1 of the
// License, or (at your option) any later version. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
// PARTICULAR PURPOSE. See COPYING.LGPL in this folder for the full licence.

using System.Numerics;
using System.Runtime.InteropServices;

namespace XLightsMcp.Soxr;

/// <summary>
/// Managed port of libsoxr's constant-rate resampler at the quality <c>librosa.load</c> uses by default
/// (<c>soxr_hq</c>: 20-bit precision, linear phase), so resampled audio matches upstream.
/// </summary>
/// <remarks>
/// Stage planning (<c>_soxr_init</c>), filter design (<c>lsx_design_lpf</c>) and the half-band and
/// polyphase kernels follow libsoxr 0.1.3 as bundled with python-soxr. soxr runs its main filter stages
/// as FFT convolutions in single precision; here they are direct FIR sums, which compute the same
/// convolution and differ only by float rounding (around 1e-7).
/// </remarks>
public static class SoxrResampler
{
    private const double Mult32 = 65536.0 * 65536.0;
    private const int Precision = 20; // SOXR_HQ
    private const int Mode = (Precision - 6) / 4; // ((int)ceil(bits1) - 6) / 4 in _soxr_init
    private const int CoefSizeKBytes = 400; // soxr_runtime_spec default
    private const float RolloffSmall = -.01f; // rolloffs[SOXR_ROLLOFF_SMALL]

    private static double LinearToDb(double x) => Math.Log10(x) * 20;

    /// <summary>Resamples like <c>soxr.resample(x, inRate, outRate, quality="soxr_hq")</c>.</summary>
    public static float[] Resample(float[] input, double inRate, double outRate)
    {
        double ioRatio = inRate / outRate;
        var signal = input;
        foreach (var stage in Plan(ioRatio))
        {
            signal = stage.Process(signal);
        }

        // soxr's flush stops after round(n / ratio) output samples.
        long count = (long)(input.Length / ioRatio + .5);
        var output = new float[count];
        Array.Copy(signal, output, Math.Min(count, signal.Length));
        return output;
    }

    private abstract class Stage
    {
        /// <summary>Filters the whole signal, treating samples before and after it as zero.</summary>
        public abstract float[] Process(float[] input);
    }

    /// <summary>Port of <c>_soxr_init</c>'s stage selection and design for soxr_hq.</summary>
    private static List<Stage> Plan(double ioRatio)
    {
        double rej = Precision * LinearToDb(2);
        double fp0 = 1 - .05 / To3dB(rej), fs0 = 1;
        double arbM = ioRatio, fp1 = fp0, fs1 = fs0;
        double att = (Precision + 1) * LinearToDb(2), attArb = att;
        int preL = 1, preM = 1, shr = 0, arbL = 1, postL = 1, postM = 1;
        bool upsample = false, rational = false;
        int n = 0, i;

        while (n++ == 0)
        {
            const int maxL = 2048;
            double d, epsilon = 0, frac;
            upsample = arbM < 1;
            for (i = (int)(.5 * arbM), shr = 0; (i >>= 1) != 0; arbM *= .5, ++shr)
            {
            }

            preM = upsample || (arbM > 1.5 && arbM < 2) ? 1 : 0;
            postM = 1 + (arbM > 1 && preM != 0 ? 1 : 0);
            arbM /= postM;
            preL = 1 + (preM == 0 && arbM < 2 ? 1 : 0) + (upsample ? 1 : 0);
            arbM *= preL;
            if ((frac = arbM - (int)arbM) != 0)
            {
                epsilon = Math.Abs(Math.Floor(frac * Mult32 + .5) / (frac * Mult32) - 1);
            }

            for (i = 1, rational = frac == 0; i <= maxL && !rational; ++i)
            {
                d = frac * i;
                int attempt = (int)(d + .5);
                if (rational = Math.Abs(attempt / d - 1) <= epsilon)
                {
                    if (attempt == i)
                    {
                        arbM = Math.Ceiling(arbM);
                        int x2 = arbM > 3 ? 1 : 0;
                        shr += x2;
                        arbM /= 1 + x2;
                    }
                    else
                    {
                        arbM = i * (int)arbM + attempt;
                        arbL = i;
                    }
                }
            }

            int l = preL * arbL, m = (int)(arbM * postM);
            if (((l | m) & 1) == 0)
            {
                l >>= 1;
                m >>= 1;
            }

            if (postL == 1 && (d = preL * arbL / arbM) > 4 && d != 5)
            {
                for (postL = 4, i = (int)(d / 16); (i >>= 1) != 0 && postL < 256; postL <<= 1)
                {
                }

                arbM = arbM * postL / arbL / preL;
                arbL = 1;
                n = 0;
            }
            else if (rational && (Math.Max(l, m) < 5 || l * m < 6))
            {
                preL = l;
                preM = m;
                arbM = arbL = postM = 1;
            }
        }

        bool havePre = preM * preL != 1, haveArb = arbM * arbL != 1, havePost = postM * postL != 1;
        int numStages = shr + (havePre ? 1 : 0) + (haveArb ? 1 : 0) + (havePost ? 1 : 0);
        double alpha = postM / (ioRatio * postL);
        if ((n = numStages) > 1)
        {
            if (haveArb)
            {
                att += LinearToDb(2);
                attArb = att;
                --n;
            }

            att += LinearToDb(n);
        }

        var stages = new List<Stage>();
        var halfBand = att > HalfBandStage.Coefs8Att ? HalfBandStage.Coefs9 : HalfBandStage.Coefs8;
        for (i = 0; i < shr; i++)
        {
            stages.Add(new HalfBandStage(halfBand));
        }

        if (havePre)
        {
            double fn1 = preM != 0 ? Math.Max(preL, preM) : arbM / arbL;
            stages.Add(new FirStage(fp1, fs1, fn1, att, preL, Math.Max(preM, 1)));
            fp1 /= fn1;
            fs1 /= fn1;
        }

        if (haveArb)
        {
            stages.Add(PolyphaseStage.Create(upsample, preM != 0, rational, arbL, arbM, fp1, fs1, attArb));
        }

        if (havePost)
        {
            stages.Add(new FirStage(
                fp0 / (upsample ? alpha : 1), upsample ? Math.Max(2 - fs0 / alpha, 1) : fs0,
                Math.Max(postL, postM), att, postL, postM));
        }

        return stages;
    }

    /// <summary>Decimation by 2 with soxr's fixed half-band filters (<c>half-fir.h</c>).</summary>
    private sealed class HalfBandStage(float[] coefs) : Stage
    {
        // soxr's SIMD float core omits the 7-coefficient filter, so the 8-coefficient one is the first choice.
        public const double Coefs8Att = 136.51f;

        public static readonly float[] Coefs8 =
        [
            3.1154652365332069e-01f, -8.7344917685739543e-02f, 3.6814458353637280e-02f,
            -1.5189204581464479e-02f, 5.4540855610738801e-03f, -1.5643862626630416e-03f,
            3.1816575906323303e-04f, -3.4799449225005688e-05f,
        ];

        public static readonly float[] Coefs9 =
        [
            3.1227034755311189e-01f, -8.9221517147969526e-02f, 3.9139704015071934e-02f,
            -1.7250558515852023e-02f, 6.8589440230476112e-03f, -2.3045049636430419e-03f,
            6.0963740543348963e-04f, -1.1323803957431231e-04f, 1.1197769991000046e-05f,
        ];

        public override float[] Process(float[] input)
        {
            // Output i is centred on input 2i; the last non-zero output reaches back 2n - 1 samples.
            int n = coefs.Length, pad = 2 * n;
            var x = Padded(input, pad, 3 * pad);
            var output = new float[(input.Length + pad) / 2];
            Parallel.For(0, output.Length, i =>
            {
                int c = pad + 2 * i;
                float sum = x[c] * .5f;
                for (int j = 0; j < n; j++)
                {
                    sum += (x[c - (2 * j + 1)] + x[c + 2 * j + 1]) * coefs[j];
                }

                output[i] = sum;
            });
            return output;
        }
    }

    /// <summary>
    /// soxr's DFT stage (<c>dft_stage_init</c>/<c>dft_stage_fn</c>): upsample by L, linear-phase low-pass,
    /// decimate by M. Computed here as a polyphase FIR rather than by FFT.
    /// </summary>
    private sealed class FirStage : Stage
    {
        private readonly int _l, _m, _numTaps, _postPeak;
        private readonly float[][] _phases; // _phases[r][q] = L * h[r + q * L], reversed for a forward dot product

        public FirStage(double fp, double fs, double fn, double att, int l, int m)
        {
            int k = IsPowerOf2(l) && fn == l ? l << 1 : 4;
            int numTaps = 0;
            var h = DesignLowPass(fp, fs, fn, att, ref numTaps, -k, -1)!;
            _l = l;
            _m = m;
            _numTaps = numTaps;
            _postPeak = numTaps / 2;
            _phases = new float[l][];
            for (int r = 0; r < l; r++)
            {
                int count = (numTaps - r + l - 1) / l;
                _phases[r] = new float[count];
                for (int q = 0; q < count; q++)
                {
                    _phases[r][q] = (float)(h[r + q * l] * l);
                }
            }
        }

        public override float[] Process(float[] input)
        {
            // Upsampled stream u: z[j] sits at u[at0 + j * L], where z is `preload` zeros then the input.
            // Output t = sum over k of h[k] * u[t * M + k].
            // The last output that sees input starts its taps at the input's last upsampled position.
            int at0 = _postPeak % _l, preload = _postPeak / _l;
            long upLength = at0 + (long)(preload + input.Length) * _l;
            var output = new float[(int)(upLength / _m) + 1];
            int pad = _numTaps / _l + 2;
            var x = Padded(input, pad + preload, pad);

            Parallel.For(0, output.Length, t =>
            {
                long baseIndex = (long)t * _m - at0;
                int r = (int)(((-baseIndex) % _l + _l) % _l); // first tap whose u position holds a sample
                long j = (baseIndex + r) / _l; // z index for that tap
                output[t] = Dot(_phases[r], x, (int)(j + pad));
            });
            return output;
        }
    }

    /// <summary>soxr's polyphase "arb" stage (<c>poly-fir0.h</c>, and <c>poly-fir.h</c> for irrational ratios).</summary>
    private sealed class PolyphaseStage : Stage
    {
        // poly_firs entries used at mode 3 (soxr_hq): {interp[1].scalar, interp[2].scalar}.
        private static readonly float[] DownsampleScalars = [12.4f, 7.8f];
        private static readonly float[] DownsamplePreMScalars = [10.6f, 6.75f];
        private static readonly float[] UpsampleScalars = [11f, 7f];

        private int _numCoefs, _order, _phaseCount, _phaseBits, _l;
        private long _at0, _step;
        private float[] _coefs = [];

        public static PolyphaseStage Create(
            bool upsample, bool preM, bool rational, int arbL, double arbM, double fp1, double fs1, double attArb)
        {
            var scalars = upsample ? UpsampleScalars : preM ? DownsamplePreMScalars : DownsampleScalars;
            double mult = upsample ? 1 : arbM / arbL;
            double fp = fp1, fs, fn;
            if (!upsample && preM)
            {
                fn = 2 * mult;
                fs = 3 + Math.Abs(fs1 - 1);
            }
            else
            {
                fn = 1;
                fs = 2 - (fp1 + (fs1 - fp1) * .7);
            }

            fp = fs - (fs - fp) / (1 - InverseFrequencyResponse(RolloffSmall, attArb));

            int i = (!rational ? 1 : 0) - 1, numCoefs, phases, phaseBits, order;
            double phase0;
            long coefsSize;
            do
            {
                ++i;
                if (i != 0)
                {
                    arbM /= arbL;
                    arbL = 1;
                    rational = false;
                }

                phaseBits = (int)Math.Ceiling((i == 0 ? 0 : scalars[i - 1]) - Math.Log(mult) / Math.Log(2.0));
                phases = !rational ? 1 << phaseBits : arbL;
                int phases0 = Math.Max(phases, 19), n0 = 0;
                DesignLowPass(fp, fs, -fn, attArb, ref n0, phases0, -1);
                numCoefs = n0 / phases0 + 1;
                numCoefs += numCoefs & (preM ? 0 : 1);
                if ((numCoefs & 1) != 0 && rational && (arbL & 1) != 0)
                {
                    phases <<= 1;
                    arbL <<= 1;
                    arbM *= 2;
                }

                phase0 = .5 * (numCoefs & 1);
                order = i;
                coefsSize = (long)((numCoefs + 3) & ~3) * phases * (order + 1) * sizeof(float);
            }
            while (i < 2 && coefsSize / 1000 > CoefSizeKBytes);

            int numTaps = numCoefs * phases - 1;
            var h = DesignLowPass(fp, fs, fn, attArb, ref numTaps, phases, -1)!;
            double at = arbL * phase0;
            return new PolyphaseStage
            {
                _numCoefs = numCoefs,
                _order = order,
                _phaseCount = phases,
                _phaseBits = phaseBits,
                _l = arbL,
                _coefs = PrepareCoefs(h, numCoefs, phases, order),
                // Rational (order 0) stages count in 1/L input samples; interpolated ones in 32.32 fixed point.
                _at0 = order == 0 ? (long)at : (long)(at * Mult32 + .5),
                _step = order == 0 ? (long)arbM : (long)(arbM * Mult32 + .5),
            };
        }

        /// <summary>Port of <c>prepare_poly_fir_coefs</c>: [phase][tap][interp term], taps reversed.</summary>
        private static float[] PrepareCoefs(double[] h, int numCoefs, int numPhases, int order)
        {
            var result = new float[numCoefs * numPhases * (order + 1)];
            double fm1 = h[0], f1 = 0, f2 = 0;
            for (int i = numCoefs - 1; i >= 0; --i)
            {
                for (int j = numPhases - 1; j >= 0; --j)
                {
                    double f0 = fm1, b = 0, c = 0, d = 0;
                    int pos = i * numPhases + j - 1;
                    fm1 = pos > 0 ? h[pos - 1] : 0;
                    switch (order)
                    {
                        case 1: b = f1 - f0; break;
                        case 2: b = f1 - (.5 * (f2 + f0) - f1) - f0; c = .5 * (f2 + f0) - f1; break;
                        case 3: c = .5 * (f1 + fm1) - f0; d = (1 / 6.0) * (f2 - f1 + fm1 - f0 - 4 * c); b = f1 - f0 - d - c; break;
                    }

                    int baseIndex = numCoefs * (order + 1) * j + (order + 1) * (numCoefs - 1 - i);
                    if (order > 2) result[baseIndex + order - 3] = (float)d;
                    if (order > 1) result[baseIndex + order - 2] = (float)c;
                    if (order > 0) result[baseIndex + order - 1] = (float)b;
                    result[baseIndex + order] = (float)f0;
                    f2 = f1;
                    f1 = f0;
                }
            }

            return result;
        }

        public override float[] Process(float[] input)
        {
            int preload = (_numCoefs - 1) >> 1, n = _numCoefs;
            // Run until the filter has passed the end of the input, so the tail reaches any later stage.
            long available = preload + input.Length + n;
            var x = Padded(input, preload, 2 * n + 2);

            if (_order == 0)
            {
                var output = new float[(int)((available * _l - _at0 + _step - 1) / _step)];
                var phases = new float[_phaseCount][];
                for (int p = 0; p < _phaseCount; p++)
                {
                    phases[p] = _coefs.AsSpan(p * n, n).ToArray();
                }

                Parallel.For(0, output.Length, i =>
                {
                    long at = _at0 + i * _step;
                    output[i] = Dot(phases[at % _l], x, (int)(at / _l));
                });
                return output;
            }
            else
            {
                int stride = _order + 1;
                var output = new float[(int)(((available << 32) - _at0) / _step) + 1];
                Parallel.For(0, output.Length, i =>
                {
                    long at = _at0 + i * _step;
                    int start = (int)(at >> 32);
                    uint frac = (uint)at;
                    int phase = (int)(frac >> (32 - _phaseBits));
                    float xf = (float)((uint)(frac << _phaseBits) * (1 / Mult32));
                    int baseIndex = n * stride * phase;
                    float sum = 0;
                    for (int j = 0; j < n; j++)
                    {
                        int k = baseIndex + stride * j;
                        float a = _coefs[k + _order], b = _coefs[k + _order - 1];
                        float coef = _order switch
                        {
                            1 => b * xf + a,
                            2 => (_coefs[k] * xf + b) * xf + a,
                            _ => ((_coefs[k] * xf + _coefs[k + 1]) * xf + b) * xf + a,
                        };
                        sum += coef * x[start + j];
                    }

                    output[i] = sum;
                });
                return output;
            }
        }
    }

    // ---- Filter design: port of libsoxr filter.c ----

    /// <summary>Port of <c>lsx_design_lpf</c>. A negative <paramref name="fn"/> only sizes the filter.</summary>
    private static double[]? DesignLowPass(double fp, double fs, double fn, double att, ref int numTaps, int k, double beta)
    {
        int n = numTaps, phases = Math.Max(k, 1), modulo = Math.Max(-k, 1);
        double rho = phases == 1 ? .5 : att < 120 ? .63 : .75;
        fp /= Math.Abs(fn);
        fs /= Math.Abs(fn);
        double trBw = .5 * (fs - fp);
        trBw /= phases;
        fs /= phases;
        trBw = Math.Min(trBw, .5 * fs);
        double fc = fs - trBw;

        beta = beta < 0 ? KaiserBeta(att, trBw * .5 / fc) : beta;
        double a = att < 60
            ? (att - 7.95) / (2.285 * Math.PI * 2)
            : ((.0007528358 - 1.577737e-05 * beta) * beta + .6248022) * beta + .06186902;
        numTaps = numTaps == 0 ? (int)Math.Ceiling(a / trBw + 1) : numTaps;

        if (n == 0)
        {
            numTaps = phases > 1
                ? numTaps / phases * phases + phases - 1
                : (numTaps + modulo - 2) / modulo * modulo + 1;
        }

        return fn < 0 ? null : MakeLowPass(numTaps, fc, beta, rho, phases);
    }

    private static double[] MakeLowPass(int numTaps, double fc, double beta, double rho, double scale)
    {
        int m = numTaps - 1;
        var h = new double[numTaps];
        double mult = scale / BesselI0(beta), mult1 = 1 / (.5 * m + rho);
        for (int i = 0; i <= m / 2; ++i)
        {
            double z = i - .5 * m, x = z * Math.PI, y = z * mult1;
            h[i] = x != 0 ? Math.Sin(fc * x) / x : fc;
            h[i] *= BesselI0(beta * Math.Sqrt(1 - y * y)) * mult;
            h[m - i] = h[i];
        }

        return h;
    }

    private static readonly double[][] KaiserBetaCoefs =
    [
        [-6.784957e-10, 1.02856e-05, 0.1087556, -0.8988365 + .001],
        [-6.897885e-10, 1.027433e-05, 0.10876, -0.8994658 + .002],
        [-1.000683e-09, 1.030092e-05, 0.1087677, -0.9007898 + .003],
        [-3.654474e-10, 1.040631e-05, 0.1087085, -0.8977766 + .006],
        [8.106988e-09, 6.983091e-06, 0.1091387, -0.9172048 + .015],
        [9.519571e-09, 7.272678e-06, 0.1090068, -0.9140768 + .025],
        [-5.626821e-09, 1.342186e-05, 0.1083999, -0.9065452 + .05],
        [-9.965946e-08, 5.073548e-05, 0.1040967, -0.7672778 + .085],
        [1.604808e-07, -5.856462e-05, 0.1185998, -1.34824 + .1],
        [-1.511964e-07, 6.363034e-05, 0.1064627, -0.9876665 + .18],
    ];

    private static double KaiserBeta(double att, double trBw)
    {
        if (att >= 60)
        {
            double realm = Math.Log(trBw / .0005) / Math.Log(2.0);
            var c0 = KaiserBetaCoefs[Math.Clamp((int)realm, 0, KaiserBetaCoefs.Length - 1)];
            var c1 = KaiserBetaCoefs[Math.Clamp(1 + (int)realm, 0, KaiserBetaCoefs.Length - 1)];
            double b0 = ((c0[0] * att + c0[1]) * att + c0[2]) * att + c0[3];
            double b1 = ((c1[0] * att + c1[1]) * att + c1[2]) * att + c1[3];
            return b0 + (b1 - b0) * (realm - (int)realm);
        }

        if (att > 50) return .1102 * (att - 8.7);
        if (att > 20.96) return .58417 * Math.Pow(att - 20.96, .4) + .07886 * (att - 20.96);
        return 0;
    }

    private static double SinePhi(double x) => ((2.0517e-07 * x - 1.1303e-04) * x + .023154) * x + .55924;

    private static double SinePow(double x) => Math.Log(.5) / Math.Log(Math.Sin(x * .5));

    /// <summary>Port of <c>lsx_inv_f_resp</c>.</summary>
    private static double InverseFrequencyResponse(double drop, double a)
    {
        double x = SinePhi(a);
        drop = Math.Exp(drop * (Math.Log(10) * 0.05));
        double s = drop > .5 ? 1 - drop : drop;
        x = Math.Asin(Math.Pow(s, 1 / SinePow(x))) / x;
        return drop > .5 ? x : 1 - x;
    }

    private static double To3dB(double a) => 1 - InverseFrequencyResponse(-3.0, a);

    /// <summary>Modified Bessel function I0 by its power series (soxr uses Ooura's dbesi0; both are exact to double precision).</summary>
    private static double BesselI0(double x)
    {
        double sum = 1, term = 1, q = x * x / 4;
        for (int k = 1; k < 500; k++)
        {
            term *= q / ((double)k * k);
            sum += term;
            if (term < sum * 1e-17)
            {
                break;
            }
        }

        return sum;
    }

    private static bool IsPowerOf2(int x) => x > 0 && (x & (x - 1)) == 0;

    private static float[] Padded(float[] input, int before, int after)
    {
        var x = new float[before + input.Length + after];
        input.CopyTo(x, before);
        return x;
    }

    private static float Dot(float[] coefs, float[] x, int offset)
    {
        var a = coefs.AsSpan();
        var b = x.AsSpan(offset, a.Length);
        int i = 0;
        float sum = 0;
        if (Vector.IsHardwareAccelerated && a.Length >= Vector<float>.Count)
        {
            var va = MemoryMarshal.Cast<float, Vector<float>>(a);
            var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
            var acc = Vector<float>.Zero;
            for (int v = 0; v < va.Length; v++)
            {
                acc += va[v] * vb[v];
            }

            sum = Vector.Sum(acc);
            i = va.Length * Vector<float>.Count;
        }

        for (; i < a.Length; i++)
        {
            sum += a[i] * b[i];
        }

        return sum;
    }
}
