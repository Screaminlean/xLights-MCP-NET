using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Lyrics;

/// <summary>A word with its timing in seconds, as in a segment's <c>words</c>.</summary>
internal sealed class WhisperWord(string word, double start, double end)
{
    public string Word { get; set; } = word;
    public double Start { get; set; } = start;
    public double End { get; set; } = end;
}

/// <summary>One segment of a transcription, as in <c>transcribe</c>'s <c>segments</c>.</summary>
internal sealed class WhisperSegment
{
    public required int Seek { get; init; }
    public required double Start { get; set; }
    public required double End { get; set; }
    public required string Text { get; set; }
    public required int[] Tokens { get; set; }
    public required double Temperature { get; init; }
    public required double AvgLogprob { get; init; }
    public required double CompressionRatio { get; init; }
    public required double NoSpeechProb { get; init; }
    public List<WhisperWord> Words { get; set; } = [];
}

/// <summary>
/// openai-whisper's word timestamps (<c>whisper/timing.py</c>, release 20250625): the text is aligned to the audio
/// through the cross-attention of the model's alignment heads and dynamic time warping, then the times are tidied
/// as <c>add_word_timestamps</c> does. openai-whisper is MIT-licensed, © 2022 OpenAI.
/// </summary>
/// <remarks>
/// openai-whisper also gives each word a probability, which only its hallucination check (off unless asked for,
/// and upstream does not ask) reads; it is left out here.
/// </remarks>
internal sealed class WhisperTiming(WhisperTokenizer tokenizer, (int Layer, int Head)[] alignmentHeads)
{
    /// <summary>Whisper base's alignment heads, from <c>_ALIGNMENT_HEADS["base"]</c>.</summary>
    public static readonly (int Layer, int Head)[] BaseHeads = [(3, 1), (4, 2), (4, 3), (4, 7), (5, 1), (5, 2), (5, 4), (5, 6)];

    public const string PrependPunctuations = "\"'“¿([{-";
    public const string AppendPunctuations = "\"'.。,，!！?？:：”)]}、";
    private const string SentenceEndMarks = ".。!！?？";
    private const string AsciiPunctuation = "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~";
    private const int MedianFilterWidth = 7;
    private const double TokensPerSecond = 50;

    private sealed class WordTiming(string word, List<int> tokens, double start, double end)
    {
        public string Word = word;
        public List<int> Tokens = tokens;
        public double Start = start;
        public double End = end;
    }

    /// <summary><c>add_word_timestamps</c>: gives each segment its words and may move its start and end to them.</summary>
    /// <param name="numFrames">The mel frames of the window that hold audio.</param>
    public void AddWordTimestamps(List<WhisperSegment> segments, WhisperModel.Decoder decoder, int numFrames, double lastSpeechTimestamp)
    {
        if (segments.Count == 0)
        {
            return;
        }

        var textTokensPerSegment = segments.Select(s => s.Tokens.Where(t => t < tokenizer.Eot).ToList()).ToList();
        var textTokens = textTokensPerSegment.SelectMany(t => t).ToList();
        var alignment = FindAlignment(decoder, textTokens, numFrames);

        var durations = alignment.Select(t => t.End - t.Start).Where(d => d != 0).ToArray();
        double medianDuration = durations.Length > 0 ? Median(durations) : 0.0;
        medianDuration = Math.Min(0.7, medianDuration);
        double maxDuration = medianDuration * 2;

        if (durations.Length > 0)
        {
            for (int i = 1; i < alignment.Count; i++)
            {
                if (alignment[i].End - alignment[i].Start > maxDuration)
                {
                    if (SentenceEndMarks.Contains(alignment[i].Word, StringComparison.Ordinal))
                    {
                        alignment[i].End = alignment[i].Start + maxDuration;
                    }
                    else if (SentenceEndMarks.Contains(alignment[i - 1].Word, StringComparison.Ordinal))
                    {
                        alignment[i].Start = alignment[i].End - maxDuration;
                    }
                }
            }
        }

        MergePunctuations(alignment);

        double timeOffset = segments[0].Seek * WhisperAudio.Hop / (double)WhisperAudio.SampleRate;
        int wordIndex = 0;

        for (int s = 0; s < segments.Count; s++)
        {
            var segment = segments[s];
            var segmentTokens = textTokensPerSegment[s];
            int savedTokens = 0;
            var words = new List<WhisperWord>();

            while (wordIndex < alignment.Count && savedTokens < segmentTokens.Count)
            {
                var timing = alignment[wordIndex];
                if (timing.Word.Length > 0)
                {
                    words.Add(new WhisperWord(timing.Word, PythonText.Round(timeOffset + timing.Start, 2), PythonText.Round(timeOffset + timing.End, 2)));
                }

                savedTokens += timing.Tokens.Count;
                wordIndex++;
            }

            if (words.Count > 0)
            {
                // Hallucinated segments can hold a long first or second word; trim them to near the median.
                if (words[0].End - lastSpeechTimestamp > medianDuration * 4 &&
                    (words[0].End - words[0].Start > maxDuration ||
                     (words.Count > 1 && words[1].End - words[0].Start > maxDuration * 2)))
                {
                    if (words.Count > 1 && words[1].End - words[1].Start > maxDuration)
                    {
                        double boundary = Math.Max(words[1].End / 2, words[1].End - maxDuration);
                        words[0].End = words[1].Start = boundary;
                    }

                    words[0].Start = PyMax0(words[0].End - maxDuration);
                }

                if (segment.Start < words[0].End && segment.Start - 0.5 > words[0].Start)
                {
                    words[0].Start = PyMax0(Math.Min(words[0].End - medianDuration, segment.Start));
                }
                else
                {
                    segment.Start = words[0].Start;
                }

                if (segment.End > words[^1].Start && segment.End + 0.5 < words[^1].End)
                {
                    words[^1].End = Math.Max(words[^1].Start + medianDuration, segment.End);
                }
                else
                {
                    segment.End = words[^1].End;
                }

                lastSpeechTimestamp = segment.End;
            }

            segment.Words = words;
        }
    }

    /// <summary>Python's <c>max(0, x)</c>.</summary>
    private static double PyMax0(double x) => 0 < x ? x : 0;

    private static double Median(double[] values)
    {
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        int n = sorted.Length;
        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
    }

    /// <summary><c>find_alignment</c>: each word of <paramref name="textTokens"/> with its start and end in the window.</summary>
    private List<WordTiming> FindAlignment(WhisperModel.Decoder decoder, List<int> textTokens, int numFrames)
    {
        if (textTokens.Count == 0)
        {
            return [];
        }

        var tk = tokenizer;
        var tokens = new List<int>(tk.SotSequence) { tk.NoTimestamps };
        tokens.AddRange(textTokens);
        tokens.Add(tk.Eot);
        int t = tokens.Count;

        int heads = alignmentHeads.Length;
        var scores = new float[heads][];
        for (int h = 0; h < heads; h++)
        {
            scores[h] = new float[t * WhisperModel.AudioContext];
        }

        decoder.Reset();
        decoder.Step(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tokens), alignmentHeads, scores, logits: false);

        int frames = numFrames / 2;
        var weights = new float[heads][];
        for (int h = 0; h < heads; h++)
        {
            var w = new float[t * frames];
            for (int i = 0; i < t; i++)
            {
                var row = scores[h].AsSpan(i * WhisperModel.AudioContext, frames);
                var o = w.AsSpan(i * frames, frames);
                float max = float.NegativeInfinity;
                foreach (var v in row)
                {
                    max = MathF.Max(max, v);
                }

                float sum = 0;
                for (int f = 0; f < frames; f++)
                {
                    o[f] = MathF.Exp(row[f] - max);
                    sum += o[f];
                }

                for (int f = 0; f < frames; f++)
                {
                    o[f] /= sum;
                }
            }

            // Standardise each frame over the tokens (std_mean over dim -2, unbiased=False).
            for (int f = 0; f < frames; f++)
            {
                double mean = 0;
                for (int i = 0; i < t; i++)
                {
                    mean += w[i * frames + f];
                }

                mean /= t;
                double variance = 0;
                for (int i = 0; i < t; i++)
                {
                    double d = w[i * frames + f] - mean;
                    variance += d * d;
                }

                float std = (float)Math.Sqrt(variance / t), m = (float)mean;
                for (int i = 0; i < t; i++)
                {
                    w[i * frames + f] = (w[i * frames + f] - m) / std;
                }
            }

            weights[h] = MedianFilter(w, t, frames, MedianFilterWidth);
        }

        // The heads' mean, for the rows from <|notimestamps|> to the last text token.
        int sot = tk.SotSequence.Length;
        int n = t - sot - 1;
        var cost = new double[n * frames];
        for (int i = 0; i < n; i++)
        {
            for (int f = 0; f < frames; f++)
            {
                float sum = 0;
                for (int h = 0; h < heads; h++)
                {
                    sum += weights[h][(sot + i) * frames + f];
                }

                cost[i * frames + f] = -(sum / heads);
            }
        }

        var (textIndices, timeIndices) = Dtw(cost, n, frames);

        textTokens.Add(tk.Eot);
        var (words, wordTokens) = SplitToWordTokens(textTokens);
        textTokens.RemoveAt(textTokens.Count - 1);
        if (wordTokens.Count <= 1)
        {
            return [];
        }

        var boundaries = new int[wordTokens.Count];
        for (int i = 1; i < boundaries.Length; i++)
        {
            boundaries[i] = boundaries[i - 1] + wordTokens[i - 1].Count;
        }

        var jumpTimes = new List<double>();
        for (int i = 0; i < textIndices.Length; i++)
        {
            if (i == 0 || textIndices[i] != textIndices[i - 1])
            {
                jumpTimes.Add(timeIndices[i] / TokensPerSecond);
            }
        }

        var result = new List<WordTiming>();
        for (int i = 0; i < wordTokens.Count - 1; i++)
        {
            result.Add(new WordTiming(words[i], wordTokens[i], jumpTimes[boundaries[i]], jumpTimes[boundaries[i + 1]]));
        }

        return result;
    }

    /// <summary>
    /// <c>median_filter</c> along each row: reflect-padded by width / 2, the middle of each sorted window; rows no
    /// longer than width / 2 are returned unchanged.
    /// </summary>
    internal static float[] MedianFilter(float[] x, int rows, int cols, int width)
    {
        int pad = width / 2;
        if (cols <= pad)
        {
            return x;
        }

        var result = new float[x.Length];
        var padded = new float[cols + 2 * pad];
        var window = new float[width];
        for (int r = 0; r < rows; r++)
        {
            var row = x.AsSpan(r * cols, cols);
            for (int i = 0; i < padded.Length; i++)
            {
                int j = i - pad;
                if (j < 0)
                {
                    j = -j;
                }
                else if (j >= cols)
                {
                    j = 2 * (cols - 1) - j;
                }

                padded[i] = row[j];
            }

            for (int c = 0; c < cols; c++)
            {
                padded.AsSpan(c, width).CopyTo(window);
                Array.Sort(window);
                result[r * cols + c] = window[pad];
            }
        }

        return result;
    }

    /// <summary><c>dtw_cpu</c> and <c>backtrace</c>: the cheapest monotone path through the cost matrix (n × m).</summary>
    internal static (int[] TextIndices, int[] TimeIndices) Dtw(double[] x, int n, int m)
    {
        // As numba runs it: costs held as float32, each sum made in float64 first.
        var cost = new float[(n + 1) * (m + 1)];
        var trace = new sbyte[(n + 1) * (m + 1)];
        Array.Fill(cost, float.PositiveInfinity);
        Array.Fill(trace, (sbyte)-1);
        cost[0] = 0;
        int w = m + 1;
        for (int j = 1; j <= m; j++)
        {
            for (int i = 1; i <= n; i++)
            {
                float c0 = cost[(i - 1) * w + j - 1], c1 = cost[(i - 1) * w + j], c2 = cost[i * w + j - 1];
                float c;
                sbyte tr;
                if (c0 < c1 && c0 < c2)
                {
                    c = c0;
                    tr = 0;
                }
                else if (c1 < c0 && c1 < c2)
                {
                    c = c1;
                    tr = 1;
                }
                else
                {
                    c = c2;
                    tr = 2;
                }

                cost[i * w + j] = (float)(x[(i - 1) * m + j - 1] + c);
                trace[i * w + j] = tr;
            }
        }

        for (int j = 0; j <= m; j++)
        {
            trace[j] = 2;
        }

        for (int i = 0; i <= n; i++)
        {
            trace[i * w] = 1;
        }

        var path = new List<(int, int)>();
        {
            int i = n, j = m;
            while (i > 0 || j > 0)
            {
                path.Add((i - 1, j - 1));
                switch (trace[i * w + j])
                {
                    case 0:
                        i--;
                        j--;
                        break;
                    case 1:
                        i--;
                        break;
                    case 2:
                        j--;
                        break;
                    default:
                        throw new InvalidOperationException("Unexpected trace[i, j]");
                }
            }
        }

        path.Reverse();
        return ([.. path.Select(p => p.Item1)], [.. path.Select(p => p.Item2)]);
    }

    /// <summary><c>merge_punctuations</c>: joins leading punctuation to the next word and trailing punctuation to the last.</summary>
    private static void MergePunctuations(List<WordTiming> alignment)
    {
        int i = alignment.Count - 2, j = alignment.Count - 1;
        while (i >= 0)
        {
            var previous = alignment[i];
            var following = alignment[j];
            if (previous.Word.StartsWith(' ') && PrependPunctuations.Contains(PythonText.Strip(previous.Word), StringComparison.Ordinal))
            {
                following.Word = previous.Word + following.Word;
                following.Tokens = [.. previous.Tokens, .. following.Tokens];
                previous.Word = "";
                previous.Tokens = [];
            }
            else
            {
                j = i;
            }

            i--;
        }

        i = 0;
        j = 1;
        while (j < alignment.Count)
        {
            var previous = alignment[i];
            var following = alignment[j];
            if (!previous.Word.EndsWith(' ') && AppendPunctuations.Contains(following.Word, StringComparison.Ordinal))
            {
                previous.Word += following.Word;
                previous.Tokens = [.. previous.Tokens, .. following.Tokens];
                following.Word = "";
                following.Tokens = [];
            }
            else
            {
                i = j;
            }

            j++;
        }
    }

    /// <summary><c>split_tokens_on_spaces</c>, the word split for English.</summary>
    internal (List<string> Words, List<List<int>> WordTokens) SplitToWordTokens(List<int> tokens)
    {
        var (subwords, subwordTokens) = SplitTokensOnUnicode(tokens);
        var words = new List<string>();
        var wordTokens = new List<List<int>>();
        for (int i = 0; i < subwords.Count; i++)
        {
            var subword = subwords[i];
            bool special = subwordTokens[i][0] >= tokenizer.Eot;
            bool withSpace = subword.StartsWith(' ');
            bool punctuation = AsciiPunctuation.Contains(PythonText.Strip(subword), StringComparison.Ordinal);
            if (special || withSpace || punctuation || words.Count == 0)
            {
                words.Add(subword);
                wordTokens.Add(subwordTokens[i]);
            }
            else
            {
                words[^1] += subword;
                wordTokens[^1].AddRange(subwordTokens[i]);
            }
        }

        return (words, wordTokens);
    }

    /// <summary>
    /// <c>split_tokens_on_unicode</c>: tokens grouped so that each group decodes to whole characters. Indices count
    /// code points, as Python's do.
    /// </summary>
    private (List<string> Words, List<List<int>> WordTokens) SplitTokensOnUnicode(List<int> tokens)
    {
        const int replacement = 0xFFFD;
        var full = CodePoints(tokenizer.DecodeWithTimestamps(tokens));
        var words = new List<string>();
        var wordTokens = new List<List<int>>();
        var current = new List<int>();
        int offset = 0;
        foreach (var token in tokens)
        {
            current.Add(token);
            var decoded = tokenizer.DecodeWithTimestamps(current);
            var points = CodePoints(decoded);
            int at = Array.IndexOf(points, replacement);
            if (at < 0 || (offset + at < full.Length && full[offset + at] == replacement))
            {
                words.Add(decoded);
                wordTokens.Add(current);
                current = [];
                offset += points.Length;
            }
        }

        return (words, wordTokens);
    }

    private static int[] CodePoints(string s)
    {
        var r = new List<int>(s.Length);
        foreach (var rune in s.EnumerateRunes())
        {
            r.Add(rune.Value);
        }

        return [.. r];
    }
}
