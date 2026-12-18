using System.Text.Json;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Tests;

/// <summary>Beat tracking against librosa 1.0.0 output saved by tools/librosa_oracle.py.</summary>
public class BeatTrackerTests
{
    private const int Sr = 22050;
    private const int Hop = 512;

    private static readonly Lazy<JsonElement> Expected = new(() => JsonDocument.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "rhythm.librosa.json"))).RootElement);

    public static TheoryData<string> EnvelopeCases => ["tempo_change", "slow_short", "fast"];

    private static double[] Doubles(JsonElement e) => e.EnumerateArray().Select(v => v.GetDouble()).ToArray();
    private static int[] Ints(JsonElement e) => e.EnumerateArray().Select(v => v.GetInt32()).ToArray();

    /// <summary>Envelopes are stored as the shortest text for each float32; cast back to get librosa's exact input.</summary>
    internal static double[] Float32s(JsonElement e) => e.EnumerateArray().Select(v => (double)(float)v.GetDouble()).ToArray();

    private static void AssertBeatsMatch(JsonElement expected, double[] envelope)
    {
        var (tempo, frames) = BeatTracker.Track(envelope, Sr, Hop);
        Assert.Equal(expected.GetProperty("tempo").GetDouble(), tempo, 9);
        Assert.Equal(Ints(expected.GetProperty("beat_frames")), frames);

        int winLength = (int)(8.0 * Sr) / Hop;
        var tg = BeatTracker.MeanTempogram(envelope, winLength);
        var expectedTg = Doubles(expected.GetProperty("mean_tempogram"));
        Assert.Equal(expectedTg.Length, tg.Length);
        for (int i = 0; i < tg.Length; i++)
        {
            Assert.Equal(expectedTg[i], tg[i], 5);
        }

        var curve = TempoCurve.Measure(envelope, Sr, Hop, (double)envelope.Length * Hop / Sr);
        var expectedCurve = expected.GetProperty("tempo_curve").EnumerateArray().ToArray();
        Assert.Equal(expectedCurve.Length, curve.Length);
        for (int i = 0; i < curve.Length; i++)
        {
            Assert.Equal(expectedCurve[i].GetProperty("time").GetDouble(), curve[i].Time, 9);
            Assert.Equal(expectedCurve[i].GetProperty("tempo").GetDouble(), curve[i].Tempo, 9);
            Assert.Equal(expectedCurve[i].GetProperty("beat_count").GetInt32(), curve[i].BeatCount);
        }
    }

    [Theory]
    [MemberData(nameof(EnvelopeCases))]
    public void Synthetic_envelopes_match_librosa(string name)
    {
        var expected = Expected.Value.GetProperty("envelopes").GetProperty(name);
        AssertBeatsMatch(expected, Float32s(expected.GetProperty("envelope")));
    }

    [Fact]
    public void Test_clip_beats_match_librosa_end_to_end()
    {
        var audio = AudioLoader.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "rhythm.wav"));
        var features = RhythmFeatures.Prepare(Spectrogram.Compute(audio.Samples, audio.SampleRate, 2048, Hop));
        AssertBeatsMatch(Expected.Value.GetProperty("percussive_beats"), features.OnsetEnvelope);
    }

    [Fact]
    public void Tempo_change_is_reported_between_the_two_halves()
    {
        var expected = Expected.Value.GetProperty("envelopes").GetProperty("tempo_change");
        var envelope = Float32s(expected.GetProperty("envelope"));
        var changes = TempoCurve.Changes(TempoCurve.Measure(envelope, Sr, Hop, envelope.Length * (double)Hop / Sr));

        var change = Assert.Single(changes);
        Assert.InRange(change.FromTempo, 95, 105);
        Assert.InRange(change.ToTempo, 130, 140);
    }

    [Fact]
    public void Silent_envelope_has_no_tempo_or_beats()
    {
        var (tempo, frames) = BeatTracker.Track(new double[500], Sr, Hop);
        Assert.Equal(0.0, tempo);
        Assert.Empty(frames);

        var curve = TempoCurve.Measure(new double[500], Sr, Hop, 500.0 * Hop / Sr);
        Assert.All(curve, p => Assert.Equal((0.0, 0), (p.Tempo, p.BeatCount)));
    }

    [Fact]
    public void Clean_pulse_train_is_tracked_on_every_pulse()
    {
        // A pulse every 22 frames is 117.45 BPM, one of the tempos the tempogram can represent exactly.
        var envelope = new double[800];
        for (int f = 30; f < envelope.Length; f += 22)
        {
            envelope[f] = 1.0;
        }

        var (tempo, frames) = BeatTracker.Track(envelope, Sr, Hop);
        Assert.Equal(60.0 * Sr / (Hop * 22), tempo, 9);
        Assert.All(frames.Zip(frames.Skip(1)), pair => Assert.Equal(22, pair.Second - pair.First));
        Assert.All(frames, f => Assert.Equal(30 % 22, f % 22));
    }
}
