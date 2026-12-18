namespace XLightsMcp.Audio.Dsp;

/// <summary>
/// Slaney-style mel filter bank, matching <c>librosa.filters.mel(sr, n_fft)</c> with its defaults
/// (128 bands, fmin 0, fmax sr/2, <c>htk=False</c>, <c>norm="slaney"</c>).
/// Each band keeps only its non-zero span of FFT bins, so applying it is cheap.
/// </summary>
public sealed class MelFilterBank
{
    private readonly int[] _start;
    private readonly double[][] _weights;

    private MelFilterBank(int[] start, double[][] weights, int binCount)
    {
        _start = start;
        _weights = weights;
        BinCount = binCount;
    }

    public int BandCount => _weights.Length;
    public int BinCount { get; }

    /// <summary>The weight of FFT bin <paramref name="bin"/> in band <paramref name="band"/>.</summary>
    public double Weight(int band, int bin)
    {
        int offset = bin - _start[band];
        return offset >= 0 && offset < _weights[band].Length ? _weights[band][offset] : 0.0;
    }

    public static MelFilterBank Create(int sampleRate, int fftSize, int bandCount = 128, double fMin = 0.0, double? fMax = null)
    {
        double top = fMax ?? sampleRate / 2.0;
        int bins = 1 + fftSize / 2;
        var fftFreqs = new double[bins];
        for (int k = 0; k < bins; k++)
        {
            fftFreqs[k] = (double)k * sampleRate / fftSize;
        }

        var melF = MelFrequencies(bandCount + 2, fMin, top);
        var start = new int[bandCount];
        var weights = new double[bandCount][];
        var row = new double[bins];
        for (int i = 0; i < bandCount; i++)
        {
            double lowerWidth = melF[i + 1] - melF[i];
            double upperWidth = melF[i + 2] - melF[i + 1];
            double enorm = 2.0 / (melF[i + 2] - melF[i]);
            int first = -1, last = -1;
            for (int k = 0; k < bins; k++)
            {
                // librosa: lower = -(mel_f[i] - f) / fdiff[i], upper = (mel_f[i+2] - f) / fdiff[i+1].
                double lower = (fftFreqs[k] - melF[i]) / lowerWidth;
                double upper = (melF[i + 2] - fftFreqs[k]) / upperWidth;
                row[k] = Math.Max(0.0, Math.Min(lower, upper)) * enorm;
                if (row[k] > 0)
                {
                    if (first < 0)
                    {
                        first = k;
                    }

                    last = k;
                }
            }

            start[i] = Math.Max(first, 0);
            weights[i] = first < 0 ? [] : row[first..(last + 1)];
        }

        return new MelFilterBank(start, weights, bins);
    }

    /// <summary>
    /// <c>librosa.feature.melspectrogram(S=power)</c>: projects each frame of a power spectrogram
    /// (frame-major, <c>power[t][k]</c>) onto the mel bands.
    /// </summary>
    public double[][] Apply(double[][] power)
    {
        var result = new double[power.Length][];
        Parallel.For(0, power.Length, t =>
        {
            var frame = power[t];
            var mel = new double[BandCount];
            for (int m = 0; m < mel.Length; m++)
            {
                var w = _weights[m];
                int s = _start[m];
                double acc = 0;
                for (int j = 0; j < w.Length; j++)
                {
                    acc += w[j] * frame[s + j];
                }

                mel[m] = acc;
            }

            result[t] = mel;
        });

        return result;
    }

    /// <summary><c>librosa.hz_to_mel(f, htk=False)</c> (Slaney scale).</summary>
    public static double HzToMel(double hz)
    {
        const double fSp = 200.0 / 3;
        const double minLogHz = 1000.0;
        const double minLogMel = minLogHz / fSp;
        double logStep = Math.Log(6.4) / 27.0;
        return hz >= minLogHz ? minLogMel + Math.Log(hz / minLogHz) / logStep : hz / fSp;
    }

    /// <summary><c>librosa.mel_to_hz(m, htk=False)</c> (Slaney scale).</summary>
    public static double MelToHz(double mel)
    {
        const double fSp = 200.0 / 3;
        const double minLogHz = 1000.0;
        const double minLogMel = minLogHz / fSp;
        double logStep = Math.Log(6.4) / 27.0;
        return mel >= minLogMel ? minLogHz * Math.Exp(logStep * (mel - minLogMel)) : fSp * mel;
    }

    /// <summary><c>librosa.mel_frequencies(n, fmin, fmax, htk=False)</c>.</summary>
    public static double[] MelFrequencies(int count, double fMin, double fMax)
    {
        double minMel = HzToMel(fMin), maxMel = HzToMel(fMax);
        var result = new double[count];
        for (int i = 0; i < count; i++)
        {
            // np.linspace: start + i * step, with the last point exactly at the end.
            double mel = count == 1 ? minMel : i == count - 1 ? maxMel : minMel + i * ((maxMel - minMel) / (count - 1));
            result[i] = MelToHz(mel);
        }

        return result;
    }

    /// <summary>
    /// <c>librosa.power_to_db(S)</c> with its defaults (ref 1.0, amin 1e-10, top_db 80), in place.
    /// The 80 dB floor is relative to the loudest value in the whole matrix.
    /// </summary>
    public static double[][] PowerToDb(double[][] power, double amin = 1e-10, double? topDb = 80.0)
    {
        double max = double.NegativeInfinity;
        foreach (var frame in power)
        {
            for (int i = 0; i < frame.Length; i++)
            {
                frame[i] = 10.0 * Math.Log10(Math.Max(amin, frame[i]));
                max = Math.Max(max, frame[i]);
            }
        }

        if (topDb is double floorDb)
        {
            double floor = max - floorDb;
            foreach (var frame in power)
            {
                for (int i = 0; i < frame.Length; i++)
                {
                    frame[i] = Math.Max(frame[i], floor);
                }
            }
        }

        return power;
    }
}
