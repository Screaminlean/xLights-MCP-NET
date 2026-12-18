namespace XLightsMcp.Audio.Dsp;

/// <summary>
/// <c>librosa.feature.mfcc(S=db, n_mfcc)</c>: an orthonormal type-II DCT across the mel bands of a
/// frame-major log-power mel spectrogram, keeping the first <c>n_mfcc</c> coefficients (no liftering).
/// </summary>
public static class Mfcc
{
    public static double[][] FromLogMel(double[][] db, int count = 20)
    {
        if (db.Length == 0)
        {
            return [];
        }

        int bands = db[0].Length;
        if (count < 1 || count > bands)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Coefficient count must be between 1 and the band count.");
        }

        // basis[k][n] = s_k * cos(pi * k * (2n + 1) / (2N)), s_0 = sqrt(1/N), s_k = sqrt(2/N).
        var basis = new double[count][];
        for (int k = 0; k < count; k++)
        {
            double scale = Math.Sqrt((k == 0 ? 1.0 : 2.0) / bands);
            basis[k] = new double[bands];
            for (int n = 0; n < bands; n++)
            {
                basis[k][n] = scale * Math.Cos(Math.PI * k * (2 * n + 1) / (2.0 * bands));
            }
        }

        var result = new double[db.Length][];
        Parallel.For(0, db.Length, t =>
        {
            var frame = db[t];
            var coefficients = new double[count];
            for (int k = 0; k < count; k++)
            {
                double acc = 0;
                var b = basis[k];
                for (int n = 0; n < bands; n++)
                {
                    acc += b[n] * frame[n];
                }

                coefficients[k] = acc;
            }

            result[t] = coefficients;
        });

        return result;
    }
}
