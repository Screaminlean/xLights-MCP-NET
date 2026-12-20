using System.Text.Json.Nodes;
using XLightsMcp.Swr;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// XLightsMcp.Swr against FFmpeg: Fixtures/swr comes from tools/swr_oracle.py, which converts 16-bit WAVs with the
/// command openai-whisper runs (<c>-ac 1 -ar 16000 -f s16le</c>).
/// </summary>
public sealed class SwrTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "swr");
    private static readonly JsonNode Cases = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "cases.json")))!;

    public static TheoryData<string> Names() => [.. Cases["cases"]!.AsArray().Select(c => (string)c!["name"]!)];

    private static float[][] Planar(string name)
    {
        var (interleaved, channels, _) = WavReader.Read(Path.Combine(Fixtures, name + ".wav"));
        var planar = new float[channels][];
        for (int c = 0; c < channels; c++)
        {
            planar[c] = new float[interleaved.Length / channels];
            for (int i = 0; i < planar[c].Length; i++)
            {
                planar[c][i] = interleaved[i * channels + c];
            }
        }

        return planar;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void MatchesFfmpegSampleForSample(string name)
    {
        var c = Cases["cases"]!.AsArray().First(x => (string)x!["name"]! == name)!;
        var bytes = File.ReadAllBytes(Path.Combine(Fixtures, name + ".s16"));
        var expected = new short[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, expected, 0, bytes.Length);

        var actual = FfmpegAudio.ToMono16(Planar(name), (int)c["rate"]!, 16000);

        int differ = expected.Zip(actual).Count(p => p.First != p.Second);
        int first = Enumerable.Range(0, Math.Min(expected.Length, actual.Length)).FirstOrDefault(i => actual[i] != expected[i], -1);
        Assert.True(expected.Length == actual.Length && differ == 0,
            $"{actual.Length} samples vs FFmpeg's {expected.Length}; {differ} differ, the first at {first}");
    }

    [Fact]
    public void ChoosesFfmpegsFilter()
    {
        // 48 kHz to 16 kHz: factor 0.97/3, so ceil(32 / factor) = 99 taps, rounded up to 100; an exact 3:1 ratio.
        var r = new SwrResampler(48000, 16000);
        Assert.Equal(100, r.FilterLength);
        Assert.Equal(1, r.PhaseCount);

        // 44.1 kHz: 160/441 in lowest terms, so 160 phases.
        Assert.Equal(160, new SwrResampler(44100, 16000).PhaseCount);

        // 44056 Hz: 2000/5507 needs more than 1024 phases, so FFmpeg keeps 1024 and interpolates.
        Assert.Equal(1024, new SwrResampler(44056, 16000).PhaseCount);
    }

    [Fact]
    public void BesselMatchesAKnownValue()
    {
        // I0(9) = 1093.588354511374...
        Assert.Equal(1093.588354511374, SwrResampler.BesselI0(9), 9);
        Assert.Equal(1.0, SwrResampler.BesselI0(0));
    }

    [Fact]
    public void RoundsAndClipsAsFfmpeg()
    {
        // Ties go to the even integer, as lrintf does; out-of-range values clip.
        float lsb = 1f / 32768;
        Assert.Equal([0, 2, 2, -2, 1, 32767, -32768], FfmpegAudio.ToInt16([0.5f * lsb, 1.5f * lsb, 2.5f * lsb, -2.5f * lsb, lsb, 1.5f, -2f]));
    }

    [Fact]
    public void RefusesMoreThanTwoChannels()
    {
        Assert.Throws<NotSupportedException>(() => FfmpegAudio.ToMono16([new float[1000], new float[1000], new float[1000]], 48000, 16000));
    }
}
