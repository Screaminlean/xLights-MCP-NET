using Microsoft.Extensions.Logging;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Lyrics;

/// <summary>A transcription: the whole text and its segments, as <c>transcribe</c> returns them.</summary>
internal sealed record WhisperTranscription(string Text, IReadOnlyList<WhisperSegment> Segments);

/// <summary>
/// openai-whisper's <c>transcribe</c> (<c>whisper/transcribe.py</c>, release 20250625) as upstream calls it:
/// <c>model.transcribe(path, word_timestamps=True, language="en")</c> on a CPU, so in float32, with every other
/// option at its default. openai-whisper is MIT-licensed, © 2022 OpenAI.
/// </summary>
/// <remarks>
/// The audio is cut into 30-second windows. Each is decoded at temperature 0, and again at 0.2, 0.4 … 1.0 while the
/// text repeats itself too much (compresses more than 2.4 times) or the model is unsure of it (average log
/// probability below −1), unless the window looks silent. The next window starts after the last timestamp or word
/// the model gave, and each window is prompted with the text since the last one decoded above temperature 0.5.
/// </remarks>
internal sealed class WhisperTranscriber(WhisperModel model, ILogger? logger = null)
{
    private static readonly double[] DefaultTemperatures = [0.0, 0.2, 0.4, 0.6, 0.8, 1.0];
    private const double CompressionRatioThreshold = 2.4;
    private const double LogprobThreshold = -1.0;
    private const double NoSpeechThreshold = 0.6;

    private const int FramesPerSecond = WhisperAudio.SampleRate / WhisperAudio.Hop;

    /// <summary>Seed of the generator that sampling above temperature 0 draws from.</summary>
    public int Seed { get; init; }

    /// <summary>The temperatures to try in turn; upstream uses openai-whisper's default.</summary>
    internal IReadOnlyList<double> Temperatures { get; init; } = DefaultTemperatures;

    /// <summary>The cross-attention heads that time the words; Whisper base's unless the model is another.</summary>
    internal (int Layer, int Head)[] AlignmentHeads { get; init; } = WhisperTiming.BaseHeads;

    /// <summary>Transcribes 16 kHz mono audio, as <see cref="WhisperAudio.LoadAudio"/> gives it.</summary>
    public WhisperTranscription Transcribe(float[] audio, CancellationToken cancellationToken = default)
    {
        var tokenizer = WhisperTokenizer.English;
        var decoding = new WhisperDecoding(model, tokenizer, new Random(Seed));
        var timing = new WhisperTiming(tokenizer, AlignmentHeads);

        var (mel, totalFrames) = WhisperAudio.LogMelSpectrogram(audio, padding: WhisperAudio.ChunkSamples);
        int contentFrames = totalFrames - WhisperModel.Frames;
        const int inputStride = WhisperModel.Frames / WhisperModel.AudioContext;
        const double timePrecision = inputStride * WhisperAudio.Hop / (double)WhisperAudio.SampleRate;

        var allTokens = new List<int>();
        var allSegments = new List<WhisperSegment>();
        int promptResetSince = 0;
        double lastSpeechTimestamp = 0.0;
        int seek = 0;

        while (seek < contentFrames)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Each window's encoder and decoder temporaries are large arrays the GC frees only in full collections,
            // which its heuristics run rarely: without this a song leaves several hundred megabytes waiting.
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
            double timeOffset = seek * WhisperAudio.Hop / (double)WhisperAudio.SampleRate;
            int segmentSize = Math.Min(WhisperModel.Frames, contentFrames - seek);
            double segmentDuration = segmentSize * WhisperAudio.Hop / (double)WhisperAudio.SampleRate;
            var window = WhisperAudio.MelWindow(mel, totalFrames, seek, segmentSize);
            var decoder = model.NewDecoder(model.Encode(window));

            var prompt = allTokens.GetRange(promptResetSince, allTokens.Count - promptResetSince);
            var result = DecodeWithFallback(decoding, decoder, prompt);
            var tokens = result.Tokens;
            logger?.LogDebug(
                "Lyrics window at {Seconds:0.00} s: temperature {Temperature}, {Text}", timeOffset, result.Temperature, result.Text);

            bool shouldSkip = result.NoSpeechProb > NoSpeechThreshold;
            if (result.AvgLogprob > LogprobThreshold)
            {
                shouldSkip = false;
            }

            if (shouldSkip)
            {
                seek += segmentSize;
                continue;
            }

            int previousSeek = seek;
            var currentSegments = new List<WhisperSegment>();
            WhisperSegment NewSegment(double start, double end, int[] segmentTokens) => new()
            {
                Seek = seek,
                Start = start,
                End = end,
                Text = tokenizer.Decode(segmentTokens.Where(t => t < tokenizer.Eot)),
                Tokens = segmentTokens,
                Temperature = result.Temperature,
                AvgLogprob = result.AvgLogprob,
                CompressionRatio = result.CompressionRatio,
                NoSpeechProb = result.NoSpeechProb,
            };

            int tsBegin = tokenizer.TimestampBegin;
            bool IsTimestamp(int i) => tokens[i] >= tsBegin;
            bool singleTimestampEnding = tokens.Length >= 2 && !IsTimestamp(tokens.Length - 2) && IsTimestamp(tokens.Length - 1);

            var consecutive = new List<int>();
            for (int i = 0; i + 1 < tokens.Length; i++)
            {
                if (IsTimestamp(i) && IsTimestamp(i + 1))
                {
                    consecutive.Add(i + 1);
                }
            }

            if (consecutive.Count > 0)
            {
                var slices = new List<int>(consecutive);
                if (singleTimestampEnding)
                {
                    slices.Add(tokens.Length);
                }

                int lastSlice = 0;
                foreach (var currentSlice in slices)
                {
                    var sliced = tokens[lastSlice..currentSlice];
                    int startPos = sliced[0] - tsBegin, endPos = sliced[^1] - tsBegin;
                    currentSegments.Add(NewSegment(timeOffset + startPos * timePrecision, timeOffset + endPos * timePrecision, sliced));
                    lastSlice = currentSlice;
                }

                if (singleTimestampEnding)
                {
                    seek += segmentSize;
                }
                else
                {
                    int lastTimestampPos = tokens[lastSlice - 1] - tsBegin;
                    seek += lastTimestampPos * inputStride;
                }
            }
            else
            {
                double duration = segmentDuration;
                int lastTimestamp = -1;
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (IsTimestamp(i))
                    {
                        lastTimestamp = tokens[i];
                    }
                }

                if (lastTimestamp >= 0 && lastTimestamp != tsBegin)
                {
                    duration = (lastTimestamp - tsBegin) * timePrecision;
                }

                currentSegments.Add(NewSegment(timeOffset, timeOffset + duration, tokens));
                seek += segmentSize;
            }

            timing.AddWordTimestamps(currentSegments, decoder, segmentSize, lastSpeechTimestamp);

            if (!singleTimestampEnding)
            {
                var lastWordEnd = GetEnd(currentSegments);
                if (lastWordEnd is { } end && end > timeOffset)
                {
                    seek = (int)Math.Round(end * FramesPerSecond, MidpointRounding.ToEven);
                }
            }

            if (GetEnd(currentSegments) is { } speechEnd)
            {
                lastSpeechTimestamp = speechEnd;
            }

            foreach (var segment in currentSegments)
            {
                if (segment.Start == segment.End || PythonText.Strip(segment.Text).Length == 0)
                {
                    segment.Text = "";
                    segment.Tokens = [];
                    segment.Words = [];
                }
            }

            allSegments.AddRange(currentSegments);
            foreach (var segment in currentSegments)
            {
                allTokens.AddRange(segment.Tokens);
            }

            if (result.Temperature > 0.5)
            {
                promptResetSince = allTokens.Count;
            }

            if (seek <= previousSeek && seek < contentFrames)
            {
                // openai-whisper would decode this window again forever; stop instead.
                throw new InvalidOperationException("Lyrics transcription did not move forward.");
            }
        }

        return new WhisperTranscription(tokenizer.Decode(allTokens), allSegments);
    }

    private WhisperDecodingResult DecodeWithFallback(WhisperDecoding decoding, WhisperModel.Decoder decoder, List<int> prompt)
    {
        WhisperDecodingResult? result = null;
        foreach (var t in Temperatures)
        {
            result = decoding.Decode(decoder, prompt, t);

            bool needsFallback = result.CompressionRatio > CompressionRatioThreshold || result.AvgLogprob < LogprobThreshold;
            if (result.NoSpeechProb > NoSpeechThreshold && result.AvgLogprob < LogprobThreshold)
            {
                needsFallback = false; // silence
            }

            if (!needsFallback)
            {
                break;
            }
        }

        return result!;
    }

    /// <summary><c>get_end</c>: the end of the last word, else of the last segment.</summary>
    private static double? GetEnd(List<WhisperSegment> segments)
    {
        for (int s = segments.Count - 1; s >= 0; s--)
        {
            if (segments[s].Words.Count > 0)
            {
                return segments[s].Words[^1].End;
            }
        }

        return segments.Count > 0 ? segments[^1].End : null;
    }
}
