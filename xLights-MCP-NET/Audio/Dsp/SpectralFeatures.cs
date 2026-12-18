namespace XLightsMcp.Audio.Dsp;

/// <summary>Ports of the librosa.feature functions the analysis uses, with librosa's defaults.</summary>
public static class SpectralFeatures
{
    /// <summary>
    /// <c>librosa.feature.rms(y=y, frame_length, hop_length)</c>: <c>center=True</c>, zero padding,
    /// root of the mean squared sample per frame.
    /// </summary>
    public static double[] Rms(float[] y, int frameLength, int hopLength)
    {
        int pad = frameLength / 2;
        int frameCount = 1 + y.Length / hopLength;
        var rms = new double[frameCount];
        for (int t = 0; t < frameCount; t++)
        {
            int start = t * hopLength - pad;
            int from = Math.Max(0, start), to = Math.Min(y.Length, start + frameLength);
            double sum = 0;
            for (int i = from; i < to; i++)
            {
                sum += (double)y[i] * y[i];
            }

            rms[t] = Math.Sqrt(sum / frameLength);
        }

        return rms;
    }

    /// <summary><c>librosa.feature.spectral_centroid(S=S, sr=sr)</c>.</summary>
    public static double[] Centroid(Spectrogram s)
    {
        var freqs = s.Frequencies();
        return Map(s, frame =>
        {
            double total = frame.Sum();
            if (total <= 0)
            {
                return 0;
            }

            double weighted = 0;
            for (int k = 0; k < frame.Length; k++)
            {
                weighted += freqs[k] * frame[k];
            }

            return weighted / total;
        });
    }

    /// <summary><c>librosa.feature.spectral_bandwidth(S=S, sr=sr)</c> (p=2, normalized).</summary>
    public static double[] Bandwidth(Spectrogram s, double[]? centroid = null)
    {
        var freqs = s.Frequencies();
        centroid ??= Centroid(s);
        var result = new double[s.FrameCount];
        for (int t = 0; t < s.FrameCount; t++)
        {
            var frame = s.Frames[t];
            double total = frame.Sum();
            double norm = total > 0 ? total : 1;
            double acc = 0;
            for (int k = 0; k < frame.Length; k++)
            {
                double deviation = freqs[k] - centroid[t];
                acc += frame[k] / norm * deviation * deviation;
            }

            result[t] = Math.Sqrt(acc);
        }

        return result;
    }

    /// <summary>
    /// <c>librosa.feature.spectral_rolloff(S=S, sr=sr, roll_percent=0.85)</c>: the lowest bin
    /// frequency at which the cumulative magnitude reaches 85% of the frame total.
    /// </summary>
    /// <remarks>
    /// Mirrors librosa's float32 arithmetic exactly, because frames that sit on the threshold flip
    /// a whole bin otherwise: librosa's magnitudes are float32, <c>np.cumsum</c> accumulates them
    /// sequentially in float32, the total is the last cumulative value, and the threshold
    /// <c>roll_percent * total</c> stays float32 (NumPy 2 casts the Python float to float32).
    /// </remarks>
    public static double[] Rolloff(Spectrogram s, double rollPercent = 0.85)
    {
        var freqs = s.Frequencies();
        float percent = (float)rollPercent;
        return Map(s, frame =>
        {
            var cumulative = new float[frame.Length];
            float running = 0f;
            for (int k = 0; k < frame.Length; k++)
            {
                running += (float)frame[k];
                cumulative[k] = running;
            }

            float threshold = percent * running;
            for (int k = 0; k < frame.Length; k++)
            {
                if (!(cumulative[k] < threshold))
                {
                    return freqs[k];
                }
            }

            return freqs[^1];
        });
    }

    /// <summary><c>librosa.feature.spectral_flatness(S=S)</c> (amin=1e-10, power=2).</summary>
    public static double[] Flatness(Spectrogram s, double amin = 1e-10)
    {
        return Map(s, frame =>
        {
            double logSum = 0, sum = 0;
            foreach (var magnitude in frame)
            {
                double power = Math.Max(amin, magnitude * magnitude);
                logSum += Math.Log(power);
                sum += power;
            }

            return Math.Exp(logSum / frame.Length) / (sum / frame.Length);
        });
    }

    /// <summary>Upstream <c>_normalized_flux</c>: mean positive magnitude change, scaled to 0-1.</summary>
    public static double[] NormalizedFlux(Spectrogram s)
    {
        var flux = new double[s.FrameCount];
        for (int t = 1; t < s.FrameCount; t++)
        {
            double acc = 0;
            var current = s.Frames[t];
            var previous = s.Frames[t - 1];
            for (int k = 0; k < current.Length; k++)
            {
                acc += Math.Max(current[k] - previous[k], 0);
            }

            flux[t] = acc / current.Length;
        }

        double max = Math.Max(flux.Length > 0 ? flux.Max() : 0, 1e-8);
        for (int t = 0; t < flux.Length; t++)
        {
            flux[t] /= max;
        }

        return flux;
    }

    private static double[] Map(Spectrogram s, Func<double[], double> perFrame)
    {
        var result = new double[s.FrameCount];
        for (int t = 0; t < s.FrameCount; t++)
        {
            result[t] = perFrame(s.Frames[t]);
        }

        return result;
    }
}
