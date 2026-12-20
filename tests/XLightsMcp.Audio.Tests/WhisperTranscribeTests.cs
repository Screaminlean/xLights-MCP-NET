using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using XLightsMcp.Audio.Lyrics;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// The port of openai-whisper 20250625's transcribe loop and word timings: Fixtures/whisper/transcribe.json and
/// tiny51k.safetensors come from tools/whisper_transcribe_oracle.py.
/// </summary>
public sealed class WhisperTranscribeTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "whisper");
    private static readonly JsonNode Cases = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "transcribe.json")))!;

    private static int[] Ints(JsonNode? node) => [.. node!.AsArray().Select(n => (int)n!)];

    private static double[] Doubles(JsonNode? node) => [.. node!.AsArray().Select(n => (double)n!)];

    [Fact]
    public void CompressedSizesMatchPythonsZlib()
    {
        foreach (var c in Cases["zlib"]!.AsArray())
        {
            var text = (string)c!["text"]!;
            Assert.True((int)c["length"]! == ZlibDeflate.CompressedLength(Encoding.UTF8.GetBytes(text)), text);
        }
    }

    [Fact]
    public void CompressedSizesMatchPythonsZlibPastTheWindow()
    {
        // As whisper_transcribe_oracle.py makes them: noise, which zlib stores, and text that slides the 32 KB window.
        var noise = new byte[70000];
        long x = 12345;
        for (int i = 0; i < noise.Length; i++)
        {
            x = (x * 1103515245 + 12345) % (1L << 31);
            noise[i] = (byte)((x >> 16) & 0xFF);
        }

        string[] words = ("the monster mash it was a graveyard smash i was working in the lab late one night when my eyes " +
                          "beheld an eerie sight oh la yeah").Split(' ');
        var text = string.Join(" ", Enumerable.Range(0, 30000).Select(i => words[(int)(((long)i * i * 7 + i * 3) % words.Length)]));

        var large = Cases["zlib_large"]!;
        Assert.Equal((int)large["lcg_70000"]!, ZlibDeflate.CompressedLength(noise));
        Assert.Equal((int)large["words_30000"]!, ZlibDeflate.CompressedLength(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void CompressionRatioIsBytesOverCompressedBytes()
    {
        var text = string.Concat(Enumerable.Repeat("la ", 40));
        Assert.Equal(120.0 / ZlibDeflate.CompressedLength(Encoding.UTF8.GetBytes(text)), ZlibDeflate.CompressionRatio(text));
    }

    [Fact]
    public void RoundsToTwoDecimalsAsPython()
    {
        foreach (var c in Cases["round"]!.AsArray())
        {
            double x = double.Parse((string)c![0]!, CultureInfo.InvariantCulture);
            double expected = double.Parse((string)c[1]!, CultureInfo.InvariantCulture);
            Assert.True(expected == PythonText.Round(x, 2), $"round({x:R}, 2) is {expected:R}, not {PythonText.Round(x, 2):R}");
        }
    }

    [Fact]
    public void StripsWhatPythonStrips()
    {
        Assert.Equal("a b", PythonText.Strip("\x1c\u3000 a b\t\n\x85"));
        Assert.Equal("\u200bx", PythonText.Strip("\u200bx "));
    }

    [Fact]
    public void MedianFilterMatchesWhisper()
    {
        foreach (var c in Cases["median_filter"]!.AsArray())
        {
            var shape = Ints(c!["shape"]);
            var x = Doubles(c["x"]).Select(v => (float)v).ToArray();
            var expected = Doubles(c["y"]).Select(v => (float)v).ToArray();
            Assert.Equal(expected, WhisperTiming.MedianFilter(x, shape[0] * shape[1], shape[2], 7));
        }
    }

    [Fact]
    public void DtwMatchesWhisper()
    {
        foreach (var c in Cases["dtw"]!.AsArray())
        {
            var (text, time) = WhisperTiming.Dtw(Doubles(c!["x"]), (int)c["n"]!, (int)c["m"]!);
            Assert.Equal(Ints(c["text"]), text);
            Assert.Equal(Ints(c["time"]), time);
        }
    }

    [Fact]
    public void SplitsTokensIntoWordsAsWhisper()
    {
        var timing = new WhisperTiming(WhisperTokenizer.English, WhisperTiming.BaseHeads);
        foreach (var c in Cases["split"]!.AsArray())
        {
            var (words, wordTokens) = timing.SplitToWordTokens([.. Ints(c!["tokens"])]);
            Assert.Equal(c["words"]!.AsArray().Select(w => (string)w!), words);
            Assert.Equal(c["word_tokens"]!.AsArray().Select(Ints), wordTokens.Select(t => t.ToArray()));
        }
    }

    [Fact]
    public void TranscribesAsWhisper()
    {
        var model = WhisperModel.Load(Path.Combine(Fixtures, "tiny51k.safetensors"), new WhisperDims(16, 2, 2, 16, 2, 2));
        var expected = Cases["transcribe"]!;

        var clipBytes = File.ReadAllBytes(Path.Combine(Fixtures, "audio.f32"));
        var clip = new float[clipBytes.Length / 4];
        Buffer.BlockCopy(clipBytes, 0, clip, 0, clipBytes.Length);
        var audio = Doubles(expected["gains"]).SelectMany(g => clip.Select(s => s * (float)g)).ToArray();

        var heads = expected["alignment_heads"]!.AsArray().Select(h => ((int)h![0]!, (int)h[1]!)).ToArray();
        var transcriber = new WhisperTranscriber(model) { Temperatures = [0.0], AlignmentHeads = heads };
        var result = transcriber.Transcribe(audio);

        var segments = expected["segments"]!.AsArray();
        Assert.Equal(segments.Count, result.Segments.Count);
        for (int i = 0; i < segments.Count; i++)
        {
            var e = segments[i]!;
            var a = result.Segments[i];
            Assert.Equal((int)e["seek"]!, a.Seek);
            Assert.Equal((double)e["start"]!, a.Start);
            Assert.Equal((double)e["end"]!, a.End);
            Assert.Equal((string)e["text"]!, a.Text);
            Assert.Equal(Ints(e["tokens"]), a.Tokens);
            Assert.Equal((double)e["temperature"]!, a.Temperature);
            Assert.Equal((double)e["compression_ratio"]!, a.CompressionRatio);
            Assert.Equal((double)e["avg_logprob"]!, a.AvgLogprob, 1e-4);
            Assert.Equal((double)e["no_speech_prob"]!, a.NoSpeechProb, 1e-5);

            var words = e["words"]!.AsArray();
            Assert.Equal(words.Count, a.Words.Count);
            for (int w = 0; w < words.Count; w++)
            {
                Assert.Equal((string)words[w]![0]!, a.Words[w].Word);
                Assert.Equal((double)words[w]![1]!, a.Words[w].Start);
                Assert.Equal((double)words[w]![2]!, a.Words[w].End);
            }
        }

        Assert.Equal((string)expected["text"]!, result.Text);
    }
}
