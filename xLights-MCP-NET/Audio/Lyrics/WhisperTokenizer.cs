using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace XLightsMcp.Audio.Lyrics;

/// <summary>
/// openai-whisper's multilingual tokenizer (<c>whisper/tokenizer.py</c>) for English transcription, as upstream's
/// <c>transcribe(language="en")</c> sets it up: tiktoken byte-pair encoding over the bundled
/// <c>multilingual.tiktoken</c>, then Whisper's special tokens. openai-whisper is MIT-licensed, © 2022 OpenAI.
/// </summary>
internal sealed partial class WhisperTokenizer
{
    // whisper.tokenizer.LANGUAGES, the first 99 (num_languages for the multilingual models below large-v3).
    private static readonly string[] Languages =
    [
        "en", "zh", "de", "es", "ru", "ko", "fr", "ja", "pt", "tr", "pl", "ca", "nl", "ar", "sv", "it", "id", "hi", "fi", "vi",
        "he", "uk", "el", "ms", "cs", "ro", "da", "hu", "ta", "no", "th", "ur", "hr", "bg", "lt", "la", "mi", "ml", "cy", "sk",
        "te", "fa", "lv", "bn", "sr", "az", "sl", "kn", "et", "mk", "br", "eu", "is", "hy", "ne", "mn", "bs", "kk", "sq", "sw",
        "gl", "mr", "pa", "si", "km", "sn", "yo", "so", "af", "oc", "ka", "be", "tg", "sd", "gu", "am", "yi", "lo", "uz", "fo",
        "ht", "ps", "tk", "nn", "mt", "sa", "lb", "my", "bo", "tl", "mg", "as", "tt", "haw", "ln", "ha", "ba", "jw", "su",
    ];

    private static readonly Lazy<WhisperTokenizer> Instance = new(Load);

    private readonly byte[][] _bytes;
    private readonly Dictionary<string, int> _ranks;
    private readonly string[] _specials;

    private WhisperTokenizer(byte[][] bytes, Dictionary<string, int> ranks)
    {
        _bytes = bytes;
        _ranks = ranks;
        int n = bytes.Length;
        var specials = new List<string> { "<|endoftext|>", "<|startoftranscript|>" };
        specials.AddRange(Languages.Select(l => $"<|{l}|>"));
        specials.AddRange(["<|translate|>", "<|transcribe|>", "<|startoflm|>", "<|startofprev|>", "<|nospeech|>", "<|notimestamps|>"]);
        specials.AddRange(Enumerable.Range(0, 1501).Select(i => string.Create(CultureInfo.InvariantCulture, $"<|{i * 0.02:0.00}|>")));
        _specials = [.. specials];

        Eot = n;
        Sot = n + 1;
        int afterLanguages = Sot + 1 + Languages.Length;
        Translate = afterLanguages;
        Transcribe = afterLanguages + 1;
        SotLm = afterLanguages + 2;
        SotPrev = afterLanguages + 3;
        NoSpeech = afterLanguages + 4;
        NoTimestamps = afterLanguages + 5;
        TimestampBegin = afterLanguages + 6;
        Count = n + _specials.Length;
        SotSequence = [Sot, Sot + 1 + Array.IndexOf(Languages, "en"), Transcribe];
        NonSpeechTokens = FindNonSpeechTokens();
    }

    /// <summary>The tokenizer for English transcription.</summary>
    public static WhisperTokenizer English => Instance.Value;

    /// <summary>All tokens, ordinary and special (51865).</summary>
    public int Count { get; }

    public int Eot { get; }

    public int Sot { get; }

    public int Translate { get; }

    public int Transcribe { get; }

    public int SotLm { get; }

    public int SotPrev { get; }

    public int NoSpeech { get; }

    public int NoTimestamps { get; }

    /// <summary><c>&lt;|0.00|&gt;</c>; timestamp i is this + i, at i × 0.02 s.</summary>
    public int TimestampBegin { get; }

    /// <summary><c>sot_sequence</c>: start of transcript, English, transcribe.</summary>
    public int[] SotSequence { get; }

    /// <summary><c>non_speech_tokens</c>: speaker tags, music symbols and the like, which decoding suppresses.</summary>
    public int[] NonSpeechTokens { get; }

    private static WhisperTokenizer Load()
    {
        using var stream = typeof(WhisperTokenizer).Assembly.GetManifestResourceStream("XLightsMcp.Audio.Lyrics.multilingual.tiktoken")
            ?? throw new InvalidOperationException("The Whisper vocabulary is missing from the assembly.");
        using var reader = new StreamReader(stream, Encoding.ASCII);
        var bytes = new List<byte[]>();
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split(' ');
            // Python's lenient b64decode reads token 50256's "=" as no bytes; .NET's decoder rejects it.
            var token = parts[0].TrimEnd('=').Length == 0 ? [] : Convert.FromBase64String(parts[0]);
            int rank = int.Parse(parts[1], CultureInfo.InvariantCulture);
            if (rank != bytes.Count)
            {
                throw new InvalidDataException("The Whisper vocabulary's ranks are not in order.");
            }

            bytes.Add(token);
            ranks[Key(token)] = rank;
        }

        return new WhisperTokenizer([.. bytes], ranks);
    }

    // Byte strings as dictionary keys: each byte as one char.
    private static string Key(ReadOnlySpan<byte> b) => string.Create(b.Length, b.ToArray(), (s, a) =>
    {
        for (int i = 0; i < a.Length; i++)
        {
            s[i] = (char)a[i];
        }
    });

    // tiktoken's pattern for the gpt2 and multilingual encodings.
    [GeneratedRegex(@"'s|'t|'re|'ve|'m|'ll|'d| ?\p{L}+| ?\p{N}+| ?[^\s\p{L}\p{N}]+|\s+(?!\S)|\s+")]
    private static partial Regex Pattern();

    /// <summary><c>encoding.encode(text)</c>: ordinary tokens only (special-token text is encoded as plain text).</summary>
    /// <remarks>
    /// .NET's regex sees a character outside the Basic Multilingual Plane as two surrogates rather than a letter or
    /// number, so text with such characters may split differently from tiktoken's. Whisper only encodes fixed
    /// symbols here, none of them outside the BMP.
    /// </remarks>
    public int[] Encode(string text)
    {
        var result = new List<int>();
        foreach (Match match in Pattern().Matches(text))
        {
            var piece = Encoding.UTF8.GetBytes(match.Value);
            if (_ranks.TryGetValue(Key(piece), out int whole))
            {
                result.Add(whole);
                continue;
            }

            BytePairMerge(piece, result);
        }

        return [.. result];
    }

    // tiktoken's _byte_pair_merge: repeatedly join the adjacent pair whose bytes have the lowest rank (the leftmost
    // on a tie) until no pair is in the vocabulary, then look up each part.
    private void BytePairMerge(byte[] piece, List<int> result)
    {
        var bounds = Enumerable.Range(0, piece.Length + 1).ToList();
        int RankAt(int i) => i + 2 < bounds.Count && _ranks.TryGetValue(Key(piece.AsSpan(bounds[i], bounds[i + 2] - bounds[i])), out int r)
            ? r
            : int.MaxValue;
        while (bounds.Count > 2)
        {
            int best = -1, bestRank = int.MaxValue;
            for (int i = 0; i + 2 < bounds.Count; i++)
            {
                int r = RankAt(i);
                if (r < bestRank)
                {
                    best = i;
                    bestRank = r;
                }
            }

            if (best < 0)
            {
                break;
            }

            bounds.RemoveAt(best + 1);
        }

        for (int i = 0; i + 1 < bounds.Count; i++)
        {
            result.Add(_ranks[Key(piece.AsSpan(bounds[i], bounds[i + 1] - bounds[i]))]);
        }
    }

    /// <summary>The bytes of one token; a special token's bytes are its text.</summary>
    public byte[] TokenBytes(int token) => token < _bytes.Length
        ? _bytes[token]
        : token < Count ? Encoding.UTF8.GetBytes(_specials[token - _bytes.Length]) : throw new ArgumentOutOfRangeException(nameof(token));

    /// <summary><c>decode</c>: the text of the tokens below <see cref="TimestampBegin"/>, invalid UTF-8 replaced by U+FFFD.</summary>
    public string Decode(IEnumerable<int> tokens) => DecodeWithTimestamps(tokens.Where(t => t < TimestampBegin));

    /// <summary><c>decode_with_timestamps</c>: the text of all the tokens, timestamps written as <c>&lt;|1.08|&gt;</c>.</summary>
    public string DecodeWithTimestamps(IEnumerable<int> tokens)
    {
        var bytes = new List<byte>();
        foreach (var t in tokens)
        {
            bytes.AddRange(TokenBytes(t));
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }

    private int[] FindNonSpeechTokens()
    {
        var symbols = "\"#()*+/:;<=>@[\\]^_`{|}~「」『』".Select(c => c.ToString()).ToList();
        symbols.AddRange("<< >> <<< >>> -- --- -( -[ (' (\" (( )) ((( ))) [[ ]] {{ }} ♪♪ ♪♪♪".Split(' '));
        string[] miscellaneous = ["♩", "♪", "♫", "♬", "♭", "♮", "♯"];
        var result = new SortedSet<int> { Encode(" -")[0], Encode(" '")[0] };
        foreach (var symbol in symbols.Concat(miscellaneous))
        {
            foreach (var tokens in new[] { Encode(symbol), Encode(" " + symbol) })
            {
                if (tokens.Length == 1 || miscellaneous.Contains(symbol))
                {
                    result.Add(tokens[0]);
                }
            }
        }

        return [.. result];
    }
}
