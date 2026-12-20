using System.Text.Json.Nodes;
using XLightsMcp.Audio.Lyrics;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// The Whisper port against openai-whisper 20250625: Fixtures/whisper comes from tools/whisper_oracle.py, which runs
/// a small randomly initialised Whisper saved under Hugging Face's names, and the real multilingual tokenizer.
/// </summary>
public sealed class WhisperTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "whisper");
    private static readonly JsonNode Cases = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "cases.json")))!;

    private static readonly WhisperDims TinyDims = new(64, 4, 2, 64, 4, 2);
    private static readonly Lazy<WhisperModel> Tiny = new(() => WhisperModel.Load(Path.Combine(Fixtures, "tiny.safetensors"), TinyDims));
    private static readonly Lazy<float[]> Features = new(() => Tiny.Value.Encode(FirstWindow()));

    private static float[] Read(string name)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Fixtures, name));
        var f = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, f, 0, bytes.Length);
        return f;
    }

    private static int[] Ints(JsonNode? node) => [.. node!.AsArray().Select(n => (int)n!)];

    private static double Snr(float[] expected, float[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        double signal = 0, error = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            double d = expected[i] - actual[i];
            signal += (double)expected[i] * expected[i];
            error += d * d;
        }

        return 10 * Math.Log10(signal / Math.Max(error, 1e-300));
    }

    private static float[] FirstWindow()
    {
        var (mel, frames) = WhisperAudio.LogMelSpectrogram(Read("audio.f32"), WhisperAudio.ChunkSamples);
        return WhisperAudio.MelWindow(mel, frames, 0);
    }

    [Fact]
    public void MelFiltersMatchWhispersOwn()
    {
        var expected = Read("mel_filters80.f32");
        var actual = WhisperAudio.MelFilters;
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.True(Math.Abs(expected[i] - actual[i]) <= 1e-6f * Math.Max(1f, Math.Abs(expected[i])), $"filter value {i}: {actual[i]} vs {expected[i]}");
        }
    }

    [Fact]
    public void LogMelSpectrogramMatchesTorch()
    {
        var (mel, frames) = WhisperAudio.LogMelSpectrogram(Read("audio.f32"), 16000);
        Assert.Equal((int)Cases["mel_frames"]!, frames);
        var expected = Read("mel.f32");
        Assert.True(Snr(expected, mel) > 100, $"SNR {Snr(expected, mel):F1} dB");
        Assert.True(expected.Zip(mel).Max(p => Math.Abs(p.First - p.Second)) < 1e-4);
    }

    [Fact]
    public void MelWindowPadsWithZeros()
    {
        var mel = Enumerable.Range(0, WhisperModel.Mels * 5).Select(i => (float)i + 1).ToArray();
        var window = WhisperAudio.MelWindow(mel, 5, 2);
        Assert.Equal(WhisperModel.Mels * WhisperModel.Frames, window.Length);
        Assert.Equal([3f, 4f, 5f, 0f], window[..4]);
        Assert.Equal([8f, 9f, 10f, 0f], window[WhisperModel.Frames..(WhisperModel.Frames + 4)]);
    }

    [Fact]
    public void EncoderMatchesPyTorch()
    {
        var expected = Read("encoder.f32");
        Assert.True(Snr(expected, Features.Value) > 90, $"SNR {Snr(expected, Features.Value):F1} dB");
    }

    [Fact]
    public void DecoderMatchesPyTorchAllAtOnce()
    {
        var tokens = Ints(Cases["decoder_tokens"]);
        var logits = Tiny.Value.NewDecoder(Features.Value).Step(tokens);
        var expected = Read("logits.f32");
        Assert.True(Snr(expected, logits) > 90, $"SNR {Snr(expected, logits):F1} dB");
    }

    [Fact]
    public void DecoderGivesTheSameLogitsTokenByTokenWithItsCache()
    {
        var tokens = Ints(Cases["decoder_tokens"]);
        var decoder = Tiny.Value.NewDecoder(Features.Value);
        int vocab = Tiny.Value.Vocab;
        var stepwise = new List<float>(decoder.Step(tokens.AsSpan(0, 3)));
        for (int i = 3; i < tokens.Length; i++)
        {
            stepwise.AddRange(decoder.Step(tokens.AsSpan(i, 1)));
        }

        Assert.Equal(tokens.Length, decoder.Length);
        Assert.Equal(tokens.Length * vocab, stepwise.Count);
        var expected = Read("logits.f32");
        Assert.True(Snr(expected, [.. stepwise]) > 90, $"SNR {Snr(expected, [.. stepwise]):F1} dB");
    }

    [Fact]
    public void DecoderRefusesMoreTokensThanItsContext()
    {
        var decoder = Tiny.Value.NewDecoder(Features.Value);
        decoder.Step(new int[Tiny.Value.TextContext]);
        Assert.Throws<ArgumentException>(() => decoder.Step([1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Tiny.Value.NewDecoder(Features.Value).Step([Tiny.Value.Vocab]));
    }

    [Fact]
    public void LoadRejectsAModelOfOtherSizes()
    {
        var ex = Assert.Throws<InvalidDataException>(() => WhisperModel.Load(Path.Combine(Fixtures, "tiny.safetensors"), WhisperDims.Base));
        Assert.Contains("embed_tokens", ex.Message);
        ex = Assert.Throws<InvalidDataException>(() =>
            WhisperModel.Load(Path.Combine(Fixtures, "tiny.safetensors"), TinyDims with { TextLayers = 1 }));
        Assert.Contains("more than 1 layers", ex.Message);
    }

    [Fact]
    public void TokenizerHasWhispersSpecialTokens()
    {
        var c = Cases["tokenizer"]!;
        var tok = WhisperTokenizer.English;
        Assert.Equal((int)c["count"]!, tok.Count);
        Assert.Equal((int)c["eot"]!, tok.Eot);
        Assert.Equal((int)c["sot"]!, tok.Sot);
        Assert.Equal((int)c["translate"]!, tok.Translate);
        Assert.Equal((int)c["transcribe"]!, tok.Transcribe);
        Assert.Equal((int)c["sot_lm"]!, tok.SotLm);
        Assert.Equal((int)c["sot_prev"]!, tok.SotPrev);
        Assert.Equal((int)c["no_speech"]!, tok.NoSpeech);
        Assert.Equal((int)c["no_timestamps"]!, tok.NoTimestamps);
        Assert.Equal((int)c["timestamp_begin"]!, tok.TimestampBegin);
        Assert.Equal(Ints(c["sot_sequence"]), tok.SotSequence);
        Assert.Equal(Ints(c["non_speech_tokens"]), tok.NonSpeechTokens);
        Assert.Equal((string)c["last_timestamp"]!, tok.DecodeWithTimestamps([tok.Count - 1]));
    }

    [Fact]
    public void TokenizerEncodesAsTiktoken()
    {
        foreach (var c in Cases["tokenizer"]!["encode"]!.AsArray())
        {
            Assert.Equal(Ints(c!["tokens"]), WhisperTokenizer.English.Encode((string)c["text"]!));
        }
    }

    [Fact]
    public void TokenizerDecodesAsTiktoken()
    {
        var tok = WhisperTokenizer.English;
        foreach (var c in Cases["tokenizer"]!["decode"]!.AsArray())
        {
            var tokens = Ints(c!["tokens"]);
            Assert.Equal((string)c["text"]!, tok.Decode(tokens));
            if (c["with_timestamps"] is { } withTimestamps)
            {
                Assert.Equal((string)withTimestamps!, tok.DecodeWithTimestamps(tokens));
            }
        }
    }

    [Fact]
    public void TokenizerRoundTripsText()
    {
        var tok = WhisperTokenizer.English;
        foreach (var c in Cases["tokenizer"]!["encode"]!.AsArray())
        {
            string text = (string)c!["text"]!;
            Assert.Equal(text, tok.Decode(tok.Encode(text)));
        }
    }

    [Fact]
    public void PinsTheWhisperBaseWeights()
    {
        var file = WhisperModelStore.Base;
        Assert.Equal("https", file.Source.Scheme);
        Assert.Equal("huggingface.co", file.Source.Host);
        Assert.Contains("/openai/whisper-base/resolve/e37978b90ca9030d5170a5c07aadb050351a65bb/", file.Source.AbsolutePath);
        Assert.Equal(290_403_936, file.Size);
        Assert.Matches("^[0-9a-f]{64}$", file.Sha256);
        Assert.EndsWith(Path.Combine("models", "whisper"), WhisperModelStore.DefaultDirectory());
    }
}
