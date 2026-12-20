using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Lyrics;

/// <summary>What decoding one 30-second window gave, as openai-whisper's <c>DecodingResult</c>.</summary>
/// <param name="Tokens">The sampled tokens, timestamps included, without the closing end-of-text.</param>
/// <param name="Text">Their text, stripped.</param>
internal sealed record WhisperDecodingResult(
    int[] Tokens, string Text, double AvgLogprob, double NoSpeechProb, double Temperature, double CompressionRatio);

/// <summary>
/// openai-whisper's <c>DecodingTask</c> (<c>whisper/decoding.py</c>, release 20250625) with the options
/// <c>transcribe(language="en")</c> passes it: English transcription with timestamps, no beam search and one sample,
/// the default token suppression and a 1-second limit on the first timestamp. openai-whisper is MIT-licensed,
/// © 2022 OpenAI.
/// </summary>
/// <remarks>
/// At temperature 0 the most likely token is taken, as upstream does. Above 0 a token is drawn at random, and upstream
/// draws from PyTorch's unseeded generator, so its text there differs from run to run; this port draws from
/// <paramref name="random"/>, which the caller seeds, so the same audio always gives the same text.
/// </remarks>
internal sealed class WhisperDecoding(WhisperModel model, WhisperTokenizer tokenizer, Random random)
{
    /// <summary><c>max_initial_timestamp</c> of 1 second, in 0.02-second timestamp steps.</summary>
    private const int MaxInitialTimestampIndex = 50;

    private readonly int[] _suppress = SuppressTokens(tokenizer);
    private readonly int _blank = tokenizer.Encode(" ")[0];

    /// <summary>Decodes one window's encoded audio after <paramref name="prompt"/>, the earlier text to condition on.</summary>
    public WhisperDecodingResult Decode(WhisperModel.Decoder decoder, IReadOnlyList<int> prompt, double temperature)
    {
        var tk = tokenizer;
        var tokens = new List<int>();
        int nCtx = model.TextContext;
        if (prompt.Count > 0)
        {
            tokens.Add(tk.SotPrev);
            int keep = Math.Min(prompt.Count, nCtx / 2 - 1);
            for (int i = prompt.Count - keep; i < prompt.Count; i++)
            {
                tokens.Add(prompt[i]);
            }
        }

        tokens.AddRange(tk.SotSequence);
        int sampleBegin = tokens.Count;
        int sotIndex = tokens.IndexOf(tk.Sot);
        int sampleLen = nCtx / 2;

        decoder.Reset();
        double sumLogprobs = 0;
        double noSpeechProb = double.NaN;
        int vocab = model.Vocab;
        var last = new float[vocab];

        for (int i = 0; i < sampleLen; i++)
        {
            float[] logits;
            if (i == 0)
            {
                logits = decoder.Step(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tokens));
                noSpeechProb = Softmax(logits.AsSpan(sotIndex * vocab, vocab))[tk.NoSpeech];
                Array.Copy(logits, (long)(tokens.Count - 1) * vocab, last, 0, vocab);
            }
            else
            {
                logits = decoder.Step([tokens[^1]]);
                Array.Copy(logits, last, vocab);
            }

            ApplyFilters(last, tokens, sampleBegin);

            var logprobs = LogSoftmax(last);
            int next = temperature == 0 ? ArgMax(last) : Sample(last, temperature);
            sumLogprobs += logprobs[next];
            tokens.Add(next);

            if (next == tk.Eot || tokens.Count > nCtx)
            {
                break;
            }
        }

        // finalize: an end-of-text after the samples, then the samples up to the first end-of-text.
        var sampled = new List<int>();
        for (int i = sampleBegin; i < tokens.Count && tokens[i] != tk.Eot; i++)
        {
            sampled.Add(tokens[i]);
        }

        var text = PythonText.Strip(tk.Decode(sampled));
        return new WhisperDecodingResult(
            [.. sampled], text, sumLogprobs / (sampled.Count + 1), noSpeechProb, temperature, ZlibDeflate.CompressionRatio(text));
    }

    /// <summary>SuppressBlank, SuppressTokens and ApplyTimestampRules, in that order.</summary>
    private void ApplyFilters(float[] logits, List<int> tokens, int sampleBegin)
    {
        var tk = tokenizer;
        float ninf = float.NegativeInfinity;
        int tsBegin = tk.TimestampBegin;

        // SuppressBlank
        if (tokens.Count == sampleBegin)
        {
            logits[_blank] = ninf;
            logits[tk.Eot] = ninf;
        }

        // SuppressTokens
        foreach (var t in _suppress)
        {
            logits[t] = ninf;
        }

        // ApplyTimestampRules
        logits[tk.NoTimestamps] = ninf;

        int sampled = tokens.Count - sampleBegin;
        bool lastWasTimestamp = sampled >= 1 && tokens[^1] >= tsBegin;
        bool penultimateWasTimestamp = sampled < 2 || tokens[^2] >= tsBegin;
        if (lastWasTimestamp)
        {
            if (penultimateWasTimestamp)
            {
                logits.AsSpan(tsBegin).Fill(ninf);
            }
            else
            {
                logits.AsSpan(0, tk.Eot).Fill(ninf);
            }
        }

        int lastTimestamp = -1;
        for (int i = sampleBegin; i < tokens.Count; i++)
        {
            if (tokens[i] >= tsBegin)
            {
                lastTimestamp = tokens[i];
            }
        }

        if (lastTimestamp >= 0)
        {
            int timestampLast = lastWasTimestamp && !penultimateWasTimestamp ? lastTimestamp : lastTimestamp + 1;
            if (timestampLast > tsBegin)
            {
                logits.AsSpan(tsBegin, timestampLast - tsBegin).Fill(ninf);
            }
        }

        if (tokens.Count == sampleBegin)
        {
            logits.AsSpan(0, tsBegin).Fill(ninf);
            int lastAllowed = tsBegin + MaxInitialTimestampIndex;
            if (lastAllowed + 1 < logits.Length)
            {
                logits.AsSpan(lastAllowed + 1).Fill(ninf);
            }
        }

        // If the timestamps together are likelier than any one text token, a timestamp must come next.
        var logprobs = LogSoftmax(logits);
        double max = double.NegativeInfinity;
        for (int i = tsBegin; i < logprobs.Length; i++)
        {
            max = Math.Max(max, logprobs[i]);
        }

        double timestampLogprob = double.NegativeInfinity;
        if (!double.IsNegativeInfinity(max))
        {
            double sum = 0;
            for (int i = tsBegin; i < logprobs.Length; i++)
            {
                sum += Math.Exp(logprobs[i] - max);
            }

            timestampLogprob = max + Math.Log(sum);
        }

        double maxText = double.NegativeInfinity;
        for (int i = 0; i < tsBegin; i++)
        {
            maxText = Math.Max(maxText, logprobs[i]);
        }

        if (timestampLogprob > maxText)
        {
            logits.AsSpan(0, tsBegin).Fill(ninf);
        }
    }

    /// <summary><c>_get_suppress_tokens</c> for the default <c>suppress_tokens="-1"</c>.</summary>
    private static int[] SuppressTokens(WhisperTokenizer tk)
    {
        var set = new SortedSet<int>(tk.NonSpeechTokens) { tk.Transcribe, tk.Translate, tk.Sot, tk.SotPrev, tk.SotLm, tk.NoSpeech };
        return [.. set];
    }

    private static int ArgMax(float[] x)
    {
        int best = 0;
        for (int i = 1; i < x.Length; i++)
        {
            if (x[i] > x[best])
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary><c>Categorical(logits=logits / temperature).sample()</c>, drawn from the seeded generator.</summary>
    private int Sample(float[] logits, double temperature)
    {
        var p = new double[logits.Length];
        double max = double.NegativeInfinity;
        for (int i = 0; i < p.Length; i++)
        {
            p[i] = logits[i] / temperature;
            max = Math.Max(max, p[i]);
        }

        double sum = 0;
        for (int i = 0; i < p.Length; i++)
        {
            p[i] = Math.Exp(p[i] - max);
            sum += p[i];
        }

        double u = random.NextDouble() * sum;
        int lastNonZero = 0;
        for (int i = 0; i < p.Length; i++)
        {
            if (p[i] > 0)
            {
                lastNonZero = i;
                u -= p[i];
                if (u < 0)
                {
                    return i;
                }
            }
        }

        return lastNonZero;
    }

    private static double[] LogSoftmax(ReadOnlySpan<float> x)
    {
        double max = double.NegativeInfinity;
        foreach (var v in x)
        {
            max = Math.Max(max, v);
        }

        double sum = 0;
        foreach (var v in x)
        {
            sum += Math.Exp(v - max);
        }

        double lse = max + Math.Log(sum);
        var r = new double[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            r[i] = x[i] - lse;
        }

        return r;
    }

    private static double[] Softmax(ReadOnlySpan<float> x)
    {
        var r = LogSoftmax(x);
        for (int i = 0; i < r.Length; i++)
        {
            r[i] = Math.Exp(r[i]);
        }

        return r;
    }
}
