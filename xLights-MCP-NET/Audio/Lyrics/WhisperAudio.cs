using XLightsMcp.Audio.Dsp;
using XLightsMcp.Audio.Separation;
using static XLightsMcp.Audio.Separation.TensorOps;

namespace XLightsMcp.Audio.Lyrics;

/// <summary>openai-whisper's <c>whisper/audio.py</c>: its constants and <c>log_mel_spectrogram</c>, in float32 as torch computes it.</summary>
internal static unsafe class WhisperAudio
{
    public const int SampleRate = 16000;
    public const int FftSize = 400;
    public const int Hop = 160;
    public const int ChunkSeconds = 30;

    /// <summary>Samples in one 30-second window (<c>N_SAMPLES</c>).</summary>
    public const int ChunkSamples = ChunkSeconds * SampleRate;

    private const int Bins = FftSize / 2 + 1;
    private const int BlockFrames = 2048;

    // librosa.filters.mel(sr=16000, n_fft=400, n_mels=80) in float32: whisper's mel_filters.npz holds exactly this.
    private static readonly Lazy<float[]> Filters = new(() =>
    {
        var bank = MelFilterBank.Create(SampleRate, FftSize, WhisperModel.Mels);
        var f = GC.AllocateArray<float>(WhisperModel.Mels * Bins, pinned: true);
        for (int m = 0; m < WhisperModel.Mels; m++)
        {
            for (int k = 0; k < Bins; k++)
            {
                f[m * Bins + k] = (float)bank.Weight(m, k);
            }
        }

        return f;
    });

    // The real and imaginary parts of a 400-point DFT, interleaved: basis[n, 2k] = cos, basis[n, 2k + 1] = -sin.
    private static readonly Lazy<float[]> Basis = new(() =>
    {
        var b = GC.AllocateArray<float>(FftSize * 2 * Bins, pinned: true);
        for (int n = 0; n < FftSize; n++)
        {
            for (int k = 0; k < Bins; k++)
            {
                double angle = 2 * Math.PI * ((long)n * k % FftSize) / FftSize;
                b[n * 2 * Bins + 2 * k] = (float)Math.Cos(angle);
                b[n * 2 * Bins + 2 * k + 1] = (float)-Math.Sin(angle);
            }
        }

        return b;
    });

    // torch.hann_window(400): periodic.
    private static readonly float[] Window = Enumerable.Range(0, FftSize)
        .Select(n => (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * n / FftSize))).ToArray();

    /// <summary>
    /// <c>load_audio(file)</c>: the file as mono 16-bit samples at 16 kHz, as FFmpeg converts it for Whisper
    /// (<c>ffmpeg -i file -ac 1 -ar 16000 -f s16le -</c>), scaled to float by 1/32768.
    /// </summary>
    /// <remarks>
    /// MP3 frames are decoded with the encoder delay and padding trimmed, as FFmpeg does from the LAME tag; WAV
    /// samples are read as they are. The downmix, resampler and rounding come from <see cref="Swr.FfmpegAudio"/>,
    /// a port of FFmpeg's libswresample in the separate LGPL library XLightsMcp.Swr.
    /// </remarks>
    public static float[] LoadAudio(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"File not found: {path}", path);
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        var (interleaved, channels, rate) = extension switch
        {
            ".mp3" => Mp3Decoder.Decode(path, trimGapless: true),
            ".wav" => WavReader.Read(path),
            _ => throw new NotSupportedException($"Unsupported audio format '{extension}'. Supported formats: MP3 and WAV."),
        };

        if (channels <= 0 || rate <= 0)
        {
            throw new InvalidDataException($"Invalid audio header: {channels} channels at {rate} Hz.");
        }

        var planar = new float[channels][];
        int length = interleaved.Length / channels;
        for (int c = 0; c < channels; c++)
        {
            planar[c] = new float[length];
            for (int i = 0; i < length; i++)
            {
                planar[c][i] = interleaved[i * channels + c];
            }
        }

        var pcm = Swr.FfmpegAudio.ToMono16(planar, rate, SampleRate);
        var audio = new float[pcm.Length];
        for (int i = 0; i < pcm.Length; i++)
        {
            audio[i] = pcm[i] / 32768f;
        }

        return audio;
    }

    /// <summary>The mel filter bank, (80, 201) row-major.</summary>
    internal static float[] MelFilters => Filters.Value;

    /// <summary>
    /// <c>log_mel_spectrogram(audio, 80, padding)</c>: the audio with <paramref name="padding"/> zeros after it, a
    /// centred, reflect-padded STFT (400-point Hann window, hop 160) without its last frame, the power through the
    /// mel filters, then log10 clamped at 1e-10, floored at 8 below the maximum, and scaled as (x + 4) / 4.
    /// </summary>
    /// <returns>The spectrogram, (80, frames) row-major, and its frame count, (samples + padding) / 160.</returns>
    public static (float[] Mel, int Frames) LogMelSpectrogram(ReadOnlySpan<float> audio, int padding = 0)
    {
        int n = audio.Length + padding;
        if (n <= FftSize / 2)
        {
            throw new ArgumentException("The audio is too short for Whisper's spectrogram.", nameof(audio));
        }

        // torch.stft(center=True) reflect-pads n_fft/2 samples on each side.
        var x = new float[n + FftSize];
        audio.CopyTo(x.AsSpan(FftSize / 2));
        for (int i = 1; i <= FftSize / 2; i++)
        {
            x[FftSize / 2 - i] = x[FftSize / 2 + i];
            x[FftSize / 2 + n - 1 + i] = x[FftSize / 2 + n - 1 - i];
        }

        int frames = n / Hop;
        var melT = new float[(long)frames * WhisperModel.Mels];
        var basis = Basis.Value;
        var filters = Filters.Value;
        var windowed = Pinned((long)BlockFrames * FftSize);
        var spectrum = Pinned((long)BlockFrames * 2 * Bins);
        var power = Pinned((long)BlockFrames * Bins);
        var block = Pinned((long)BlockFrames * WhisperModel.Mels);
        for (int f0 = 0; f0 < frames; f0 += BlockFrames)
        {
            int count = Math.Min(BlockFrames, frames - f0);
            for (int f = 0; f < count; f++)
            {
                int start = (f0 + f) * Hop;
                for (int i = 0; i < FftSize; i++)
                {
                    windowed[f * FftSize + i] = x[start + i] * Window[i];
                }
            }

            Array.Clear(spectrum);
            Gemm.Run(count, 2 * Bins, FftSize, Ptr(windowed), FftSize, 1, new DenseB(Ptr(basis), 2 * Bins, 1), Ptr(spectrum), 2 * Bins);
            for (long i = 0; i < (long)count * Bins; i++)
            {
                float re = spectrum[2 * i], im = spectrum[2 * i + 1];
                power[i] = re * re + im * im;
            }

            Array.Clear(block);
            Gemm.Run(count, WhisperModel.Mels, Bins, Ptr(power), Bins, 1, new DenseB(Ptr(filters), 1, Bins), Ptr(block), WhisperModel.Mels);
            Array.Copy(block, 0, melT, (long)f0 * WhisperModel.Mels, (long)count * WhisperModel.Mels);
        }

        GC.KeepAlive(windowed);
        GC.KeepAlive(spectrum);
        GC.KeepAlive(power);
        GC.KeepAlive(block);
        GC.KeepAlive(basis);
        GC.KeepAlive(filters);

        var mel = new float[(long)WhisperModel.Mels * frames];
        float max = float.NegativeInfinity;
        for (long f = 0; f < frames; f++)
        {
            for (int m = 0; m < WhisperModel.Mels; m++)
            {
                float v = MathF.Log10(MathF.Max(melT[f * WhisperModel.Mels + m], 1e-10f));
                mel[m * (long)frames + f] = v;
                max = MathF.Max(max, v);
            }
        }

        float floor = max - 8f;
        for (long i = 0; i < mel.LongLength; i++)
        {
            mel[i] = (MathF.Max(mel[i], floor) + 4f) / 4f;
        }

        return (mel, frames);
    }

    /// <summary>
    /// <c>pad_or_trim(mel[:, start:start + 3000], 3000)</c>: one window of a spectrogram, zero-filled past its end.
    /// </summary>
    public static float[] MelWindow(float[] mel, int frames, int start) => MelWindow(mel, frames, start, frames - start);

    /// <summary>
    /// <c>pad_or_trim(mel[:, start:start + count], 3000)</c>: <paramref name="count"/> frames of a spectrogram from
    /// <paramref name="start"/>, zero-filled to a whole window.
    /// </summary>
    public static float[] MelWindow(float[] mel, int frames, int start, int count)
    {
        var w = new float[WhisperModel.Mels * WhisperModel.Frames];
        count = Math.Clamp(Math.Min(count, frames - start), 0, WhisperModel.Frames);
        for (int m = 0; m < WhisperModel.Mels; m++)
        {
            Array.Copy(mel, (long)m * frames + start, w, m * WhisperModel.Frames, count);
        }

        return w;
    }
}
