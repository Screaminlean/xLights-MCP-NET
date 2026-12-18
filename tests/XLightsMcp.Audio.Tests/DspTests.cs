using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Tests;

public class DspTests
{
    [Fact]
    public void Fft_matches_a_direct_dft()
    {
        var random = new Random(1);
        int n = 64;
        var re = Enumerable.Range(0, n).Select(_ => random.NextDouble() - 0.5).ToArray();
        var im = Enumerable.Range(0, n).Select(_ => random.NextDouble() - 0.5).ToArray();
        var (inRe, inIm) = ((double[])re.Clone(), (double[])im.Clone());

        Fft.Forward(re, im);

        for (int k = 0; k < n; k++)
        {
            double sumRe = 0, sumIm = 0;
            for (int t = 0; t < n; t++)
            {
                double angle = -2 * Math.PI * k * t / n;
                sumRe += inRe[t] * Math.Cos(angle) - inIm[t] * Math.Sin(angle);
                sumIm += inRe[t] * Math.Sin(angle) + inIm[t] * Math.Cos(angle);
            }

            Assert.Equal(sumRe, re[k], 9);
            Assert.Equal(sumIm, im[k], 9);
        }
    }

    [Theory]
    [InlineData(22050, 44)] // 1 + 22050 / 512 = 44, like librosa
    [InlineData(512, 2)]
    [InlineData(511, 1)]
    public void Frame_count_matches_librosa_centering(int length, int expectedFrames)
    {
        var y = new float[length];
        Assert.Equal(expectedFrames, Spectrogram.Compute(y, 22050, 2048, 512).FrameCount);
        Assert.Equal(expectedFrames, SpectralFeatures.Rms(y, 2048, 512).Length);
    }

    [Fact]
    public void Bin_centred_tone_peaks_at_its_bin_with_hann_gain()
    {
        const int sr = 22050, n = 2048, bin = 93;
        double frequency = (double)bin * sr / n;
        var y = TestSignals.Sine(frequency, sr, 1.0, amplitude: 1.0);

        var s = Spectrogram.Compute(y, sr, n, 512);
        var frame = s.Frames[s.FrameCount / 2];
        int peak = Array.IndexOf(frame, frame.Max());

        Assert.Equal(bin, peak);
        // Periodic Hann has coherent gain 0.5, so a unit sine peaks at N/4.
        Assert.Equal(n / 4.0, frame[bin], 0);
    }

    [Fact]
    public void Rms_of_a_constant_signal_and_its_padded_edges()
    {
        var y = Enumerable.Repeat(0.5f, 22050).ToArray();
        var rms = SpectralFeatures.Rms(y, 2048, 512);

        Assert.Equal(0.5, rms[10], 6);
        // The first frame is centred on sample 0, so half of it is zero padding.
        Assert.Equal(0.5 * Math.Sqrt(0.5), rms[0], 6);
    }

    [Fact]
    public void Tone_features_land_on_the_tone()
    {
        const int sr = 22050;
        var s = Spectrogram.Compute(TestSignals.Sine(2000, sr, 1.0), sr, 2048, 512);
        int mid = s.FrameCount / 2;

        Assert.InRange(SpectralFeatures.Centroid(s)[mid], 1950, 2050);
        Assert.InRange(SpectralFeatures.Rolloff(s)[mid], 1980, 2030);
        Assert.InRange(SpectralFeatures.Bandwidth(s)[mid], 0, 200);
        Assert.InRange(SpectralFeatures.Flatness(s)[mid], 0, 0.01);
    }

    [Fact]
    public void White_noise_is_flat_and_centred_mid_spectrum()
    {
        const int sr = 22050;
        var s = Spectrogram.Compute(TestSignals.Noise(sr), sr, 2048, 512);
        int mid = s.FrameCount / 2;

        Assert.InRange(SpectralFeatures.Flatness(s)[mid], 0.3, 1.0);
        Assert.InRange(SpectralFeatures.Centroid(s)[mid], sr / 4.0 * 0.9, sr / 4.0 * 1.1);
    }

    [Fact]
    public void Silent_frames_give_zero_features_not_nan()
    {
        var s = Spectrogram.Compute(new float[4096], 22050, 2048, 512);

        Assert.All(SpectralFeatures.Centroid(s), v => Assert.Equal(0, v));
        Assert.All(SpectralFeatures.Bandwidth(s), v => Assert.Equal(0, v));
        Assert.All(SpectralFeatures.Rolloff(s), v => Assert.Equal(0, v));
        Assert.All(SpectralFeatures.Flatness(s), v => Assert.Equal(1, v, 9));
        Assert.All(SpectralFeatures.NormalizedFlux(s), v => Assert.Equal(0, v));
    }
}
