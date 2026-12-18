using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Tests;

public class OnsetTests
{
    private const int Sr = 22050;

    [Fact]
    public void Silence_falls_back_to_the_full_mix_and_finds_no_onsets()
    {
        var magnitude = Spectrogram.Compute(new float[Sr * 2], Sr, 2048, 512);
        var features = RhythmFeatures.Prepare(magnitude);

        Assert.False(features.FromPercussive);
        Assert.All(features.OnsetEnvelope, v => Assert.Equal(0.0, v));
        Assert.Empty(features.OnsetTimes(2.0));
    }

    [Fact]
    public void Onset_envelope_is_shifted_three_frames_for_lag_and_centering()
    {
        // A 10 dB step between frames 4 and 5 lands at frame 7: the difference starts at index 4,
        // shifted by lag 1 plus n_fft / (2 * hop) = 2.
        var db = Enumerable.Range(0, 12).Select(t => Enumerable.Repeat(t >= 5 ? 10.0 : 0.0, 4).ToArray()).ToArray();
        var envelope = Onset.Strength(db);

        Assert.Equal(12, envelope.Length);
        Assert.Equal(10.0, envelope[7]);
        Assert.Equal(1, envelope.Count(v => v != 0));
    }

    [Fact]
    public void Detect_returns_nothing_for_a_flat_envelope()
    {
        Assert.Empty(Onset.Detect(Enumerable.Repeat(3.0, 50).ToArray(), Sr));
    }

    [Fact]
    public void Hpss_parts_add_back_up_to_the_input()
    {
        var samples = TestSignals.Sine(440, Sr, 1.0).Zip(TestSignals.Noise(Sr), (a, b) => a + b * 0.2f).ToArray();
        var magnitude = Spectrogram.Compute(samples, Sr, 2048, 512);
        var (harmonic, percussive) = Hpss.Separate(magnitude);

        for (int t = 0; t < magnitude.FrameCount; t += 7)
        {
            for (int k = 0; k < magnitude.BinCount; k += 13)
            {
                Assert.Equal(magnitude.Frames[t][k], harmonic.Frames[t][k] + percussive.Frames[t][k], 9);
            }
        }
    }

    [Fact]
    public void Hpss_rejects_even_kernels()
    {
        Assert.Throws<ArgumentException>(() => Hpss.Separate([[1.0, 2.0]], kernelSize: 4));
    }
}
