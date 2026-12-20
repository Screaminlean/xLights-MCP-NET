using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using XLightsMcp.Audio.Separation;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Lyrics;

/// <summary>A transcribed word with its times in seconds (upstream <c>LyricWord</c>).</summary>
internal sealed record LyricWord(
    [property: JsonPropertyName("word")] string Word,
    [property: JsonPropertyName("start_time")] double StartTime,
    [property: JsonPropertyName("end_time")] double EndTime);

/// <summary>One mouth shape over a span of milliseconds (upstream <c>PhonemeEvent</c>).</summary>
/// <param name="Phoneme">An xLights phoneme code: AI, E, FV, L, MBP, O, U, WQ, etc or rest.</param>
/// <param name="Word">The word it starts, on a word's first phoneme.</param>
internal sealed record PhonemeEvent(
    [property: JsonPropertyName("phoneme")] string Phoneme,
    [property: JsonPropertyName("start_time_ms")] long StartTimeMs,
    [property: JsonPropertyName("end_time_ms")] long EndTimeMs,
    [property: JsonPropertyName("word")] string Word = "");

/// <summary>The words and mouth shapes of one source of vocals (upstream <c>LyricTrack</c>).</summary>
internal sealed class LyricTrack
{
    [JsonPropertyName("words")] public List<LyricWord> Words { get; init; } = [];
    [JsonPropertyName("phonemes")] public List<PhonemeEvent> Phonemes { get; init; } = [];
    [JsonPropertyName("track_name")] public string TrackName { get; set; } = "Lyric Track";

    /// <summary>"full_mix" or "vocals_stem".</summary>
    [JsonPropertyName("source")] public string Source { get; set; } = "full_mix";
    [JsonPropertyName("available")] public bool Available { get; init; }
}

/// <summary>
/// Port of upstream's <c>audio/lyrics.py</c>: Whisper base transcribes a song's words with their times, and each
/// word becomes a run of xLights mouth shapes for the Faces effect, guessed from its spelling.
/// </summary>
/// <remarks>
/// Upstream needs openai-whisper installed and returns no lyrics without it; here Whisper is built in, and its model is
/// downloaded on first use. Audio is read as MP3 or WAV, the formats the rest of the server reads.
/// </remarks>
internal static class LyricsExtractor
{
    /// <summary>Upstream <c>PHONEME_RULES</c>: letter pairs, then single letters, to xLights phoneme codes.</summary>
    private static readonly (string Pattern, string Code)[] PhonemeRules =
    [
        // Vowel digraphs
        ("oo", "U"), ("ou", "U"), ("ow", "O"), ("oi", "O"), ("oy", "O"), ("ea", "E"), ("ee", "E"), ("ei", "AI"),
        ("ey", "E"), ("ai", "AI"), ("ay", "AI"), ("ie", "E"), ("oa", "O"), ("au", "O"), ("aw", "O"),
        // Consonant digraphs
        ("th", "L"), ("sh", "FV"), ("ch", "E"), ("wh", "WQ"), ("ph", "FV"), ("qu", "WQ"), ("ng", "E"),
        // Single consonants
        ("b", "MBP"), ("c", "E"), ("d", "E"), ("f", "FV"), ("g", "E"), ("h", "E"), ("j", "E"), ("k", "E"), ("l", "L"),
        ("m", "MBP"), ("n", "E"), ("p", "MBP"), ("r", "O"), ("s", "E"), ("t", "E"), ("v", "FV"), ("w", "WQ"),
        ("x", "E"), ("y", "E"), ("z", "E"),
        // Single vowels (fallback)
        ("a", "AI"), ("e", "E"), ("i", "AI"), ("o", "O"), ("u", "U"),
    ];

    /// <summary>
    /// Upstream <c>extract_lyrics</c>: transcribes <paramref name="audioPath"/> and turns its words into mouth shapes.
    /// Any failure, including the model not downloading, is logged and gives an unavailable track.
    /// </summary>
    public static LyricTrack ExtractLyrics(string audioPath, Func<WhisperModel> loadModel, ILogger? logger = null, CancellationToken cancellationToken = default)
    {
        logger ??= NullLogger.Instance;
        logger.LogInformation("Transcribing lyrics with Whisper ({Model}): {Path}", "base", audioPath);

        WhisperTranscription result;
        try
        {
            var model = loadModel();
            result = new WhisperTranscriber(model, logger).Transcribe(WhisperAudio.LoadAudio(audioPath), cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError("Whisper transcription failed: {Message}", e.Message);
            return new LyricTrack { Available = false };
        }

        var words = new List<LyricWord>();
        foreach (var segment in result.Segments)
        {
            foreach (var w in segment.Words)
            {
                var word = PythonText.Strip(w.Word);
                if (word.Length > 0 && w.End > w.Start)
                {
                    words.Add(new LyricWord(word, w.Start, w.End));
                }
            }
        }

        if (words.Count == 0)
        {
            logger.LogWarning("No words detected in transcription");
            return new LyricTrack { Available = false };
        }

        logger.LogInformation("Transcribed {Count} words", words.Count);
        var phonemes = WordsToPhonemes(words);
        logger.LogInformation("Generated {Count} phoneme events", phonemes.Count);
        return new LyricTrack { Words = words, Phonemes = phonemes, TrackName = "Lyric Track", Source = "full_mix", Available = true };
    }

    /// <summary>
    /// Upstream <c>extract_vocal_tracks</c>: "Vocals" from the separated vocals stem when separation works, then the
    /// full mix, named "Full Mix Vocals" beside a stem track or "Vocals" alone. Tracks without words are left out.
    /// </summary>
    public static List<LyricTrack> ExtractVocalTracks(
        string audioPath, Func<WhisperModel> loadModel, Func<HtDemucs> loadSeparator, ILogger? logger = null, CancellationToken cancellationToken = default)
    {
        logger ??= NullLogger.Instance;
        var tracks = new List<LyricTrack>();

        string? vocalsStem = null;
        try
        {
            var stems = StemSeparator.SeparateStems(audioPath, loadSeparator, logger: logger, cancellationToken: cancellationToken);
            if (stems.Available && !string.IsNullOrEmpty(stems.Vocals) && File.Exists(stems.Vocals))
            {
                vocalsStem = stems.Vocals;
                logger.LogInformation("Vocals stem available: {Path}", vocalsStem);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogInformation("Stem separation unavailable: {Message}", e.Message);
        }

        if (vocalsStem is not null)
        {
            var stemTrack = ExtractLyrics(vocalsStem, loadModel, logger, cancellationToken);
            if (stemTrack.Available)
            {
                stemTrack.TrackName = "Vocals";
                stemTrack.Source = "vocals_stem";
                tracks.Add(stemTrack);
                logger.LogInformation("Extracted 'Vocals' track from stem: {Count} words", stemTrack.Words.Count);
            }
        }

        var mixTrack = ExtractLyrics(audioPath, loadModel, logger, cancellationToken);
        if (mixTrack.Available)
        {
            mixTrack.TrackName = tracks.Count > 0 ? "Full Mix Vocals" : "Vocals";
            mixTrack.Source = "full_mix";
            tracks.Add(mixTrack);
            logger.LogInformation("Extracted '{Name}' track from mix: {Count} words", mixTrack.TrackName, mixTrack.Words.Count);
        }

        return tracks;
    }

    /// <summary>
    /// Upstream <c>_try_extract_vocal_tracks</c> in the engine: the vocal tracks that have mouth shapes. If extracting
    /// them fails, the full mix alone, as upstream's "Lyric Track"; if that fails too, none.
    /// </summary>
    public static List<LyricTrack> TryExtractVocalTracks(
        string audioPath, Func<WhisperModel> loadModel, Func<HtDemucs> loadSeparator, ILogger? logger = null, CancellationToken cancellationToken = default)
    {
        logger ??= NullLogger.Instance;
        try
        {
            return [.. ExtractVocalTracks(audioPath, loadModel, loadSeparator, logger, cancellationToken).Where(t => t.Available && t.Phonemes.Count > 0)];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("Vocal track extraction failed: {Message}", e.Message);
            try
            {
                var track = ExtractLyrics(audioPath, loadModel, logger, cancellationToken);
                return track.Available && track.Phonemes.Count > 0 ? [track] : [];
            }
            catch (Exception e2) when (e2 is not OperationCanceledException)
            {
                logger.LogWarning("Lyric extraction failed: {Message}", e2.Message);
                return [];
            }
        }
    }

    /// <summary>
    /// Upstream <c>_words_to_phonemes</c>: each word's span shared among its phonemes (at least 25 ms each, the last
    /// running to the word's end), and a "rest" in each gap of more than 50 ms between words.
    /// </summary>
    internal static List<PhonemeEvent> WordsToPhonemes(IReadOnlyList<LyricWord> words)
    {
        var phonemes = new List<PhonemeEvent>();
        for (int i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (i > 0)
            {
                double previousEnd = words[i - 1].EndTime;
                double gap = word.StartTime - previousEnd;
                if (gap > 0.05)
                {
                    phonemes.Add(new PhonemeEvent("rest", Ms(previousEnd), Ms(word.StartTime)));
                }
            }

            var wordPhonemes = WordToPhonemeSequence(word.Word);
            long wordDurationMs = Ms(word.EndTime - word.StartTime);
            long segmentDuration = Math.Max(25, FloorDiv(wordDurationMs, wordPhonemes.Count));

            long current = Ms(word.StartTime);
            for (int j = 0; j < wordPhonemes.Count; j++)
            {
                long end = j == wordPhonemes.Count - 1 ? Ms(word.EndTime) : current + segmentDuration;
                phonemes.Add(new PhonemeEvent(wordPhonemes[j], current, end, j == 0 ? word.Word : ""));
                current = end;
            }
        }

        return phonemes;
    }

    /// <summary>
    /// Upstream <c>_word_to_phoneme_sequence</c>: the word's letters a to z, read a pair at a time where a pair has a
    /// rule and a letter at a time otherwise, with repeats of the same code merged; "etc" when nothing matches.
    /// </summary>
    internal static List<string> WordToPhonemeSequence(string word)
    {
        var letters = new string([.. PythonText.Lower(word).Where(c => c is >= 'a' and <= 'z')]);
        if (letters.Length == 0)
        {
            return ["etc"];
        }

        var phonemes = new List<string>();
        int i = 0;
        while (i < letters.Length)
        {
            bool matched = false;
            if (i + 1 < letters.Length)
            {
                var digraph = letters.Substring(i, 2);
                foreach (var (pattern, code) in PhonemeRules)
                {
                    if (pattern == digraph)
                    {
                        phonemes.Add(code);
                        i += 2;
                        matched = true;
                        break;
                    }
                }
            }

            if (!matched)
            {
                var letter = letters.Substring(i, 1);
                foreach (var (pattern, code) in PhonemeRules)
                {
                    if (pattern == letter)
                    {
                        phonemes.Add(code);
                        break;
                    }
                }

                i++;
            }
        }

        var deduplicated = new List<string>();
        foreach (var p in phonemes)
        {
            if (deduplicated.Count == 0 || deduplicated[^1] != p)
            {
                deduplicated.Add(p);
            }
        }

        return deduplicated.Count > 0 ? deduplicated : ["etc"];
    }

    /// <summary>Python's <c>int(seconds * 1000)</c>, which drops the fraction.</summary>
    private static long Ms(double seconds) => (long)(seconds * 1000);

    private static long FloorDiv(long a, long b) => a / b - (a % b != 0 && (a < 0) != (b < 0) ? 1 : 0);
}
