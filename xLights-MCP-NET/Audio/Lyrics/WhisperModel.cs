using System.Numerics;
using XLightsMcp.Audio.Separation;
using static XLightsMcp.Audio.Separation.TensorOps;

namespace XLightsMcp.Audio.Lyrics;

/// <summary>The sizes of a Whisper model, as openai-whisper's <c>ModelDimensions</c>.</summary>
internal sealed record WhisperDims(int AudioState, int AudioHeads, int AudioLayers, int TextState, int TextHeads, int TextLayers)
{
    /// <summary>Whisper base, which upstream's lyrics use.</summary>
    public static readonly WhisperDims Base = new(512, 8, 6, 512, 8, 6);
}

/// <summary>
/// openai-whisper's model (<c>whisper/model.py</c>, release 20250625) in float32, as upstream runs it on a CPU.
/// openai-whisper is MIT-licensed, © 2022 OpenAI.
/// </summary>
/// <remarks>
/// The weights are read from a Hugging Face <c>WhisperForConditionalGeneration</c> safetensors file, which holds the
/// same values as OpenAI's own checkpoint under different names. Attention is scaled dot-product attention, as
/// <c>scaled_dot_product_attention</c> computes it when openai-whisper uses it (the default).
/// </remarks>
internal sealed class WhisperModel
{
    /// <summary>Mel bands of the input.</summary>
    public const int Mels = 80;

    /// <summary>Mel frames in one 30-second window.</summary>
    public const int Frames = 3000;

    /// <summary>Encoder positions: the window after the stride-2 convolution.</summary>
    public const int AudioContext = 1500;

    private readonly IReadOnlyDictionary<string, float[]> _w;
    private readonly float[] _zeroAudio, _zeroText, _zeroVocab;

    private WhisperModel(IReadOnlyDictionary<string, float[]> weights, WhisperDims dims, int vocab, int textContext)
    {
        _w = weights;
        Dims = dims;
        Vocab = vocab;
        TextContext = textContext;
        _zeroAudio = new float[dims.AudioState];
        _zeroText = new float[dims.TextState];
        _zeroVocab = new float[vocab];
    }

    public WhisperDims Dims { get; }

    /// <summary>Tokens the model knows (51865 for the multilingual models).</summary>
    public int Vocab { get; }

    /// <summary>Most tokens the decoder can hold (448).</summary>
    public int TextContext { get; }

    /// <summary>Loads a safetensors file, checking it has every tensor <paramref name="dims"/> calls for, in the right shape.</summary>
    public static WhisperModel Load(string path, WhisperDims dims)
    {
        var st = SafeTensors.Load(path);
        int[] Shape(string name) => st.Shapes.TryGetValue(name, out var s)
            ? s
            : throw new InvalidDataException($"The Whisper model has no tensor {name}.");
        void Expect(string name, params int[] shape)
        {
            if (!Shape(name).SequenceEqual(shape))
            {
                throw new InvalidDataException($"The Whisper model's {name} is [{string.Join(", ", Shape(name))}], not [{string.Join(", ", shape)}].");
            }
        }

        int a = dims.AudioState, t = dims.TextState;
        var embed = Shape("model.decoder.embed_tokens.weight");
        var positions = Shape("model.decoder.embed_positions.weight");
        int vocab = embed[0], context = positions[0];
        Expect("model.decoder.embed_tokens.weight", vocab, t);
        Expect("model.decoder.embed_positions.weight", context, t);
        Expect("model.encoder.conv1.weight", a, Mels, 3);
        Expect("model.encoder.conv2.weight", a, a, 3);
        Expect("model.encoder.embed_positions.weight", AudioContext, a);
        foreach (var (side, layers, state) in new[] { ("encoder", dims.AudioLayers, a), ("decoder", dims.TextLayers, t) })
        {
            for (int l = 0; l < layers; l++)
            {
                string p = $"model.{side}.layers.{l}.";
                foreach (var attn in side == "encoder" ? ["self_attn"] : new[] { "self_attn", "encoder_attn" })
                {
                    foreach (var proj in new[] { "q_proj", "k_proj", "v_proj", "out_proj" })
                    {
                        Expect(p + attn + "." + proj + ".weight", state, state);
                    }
                }

                Expect(p + "fc1.weight", 4 * state, state);
                Expect(p + "fc2.weight", state, 4 * state);
            }

            if (st.Shapes.ContainsKey($"model.{side}.layers.{layers}.fc1.weight"))
            {
                throw new InvalidDataException($"The Whisper model's {side} has more than {layers} layers.");
            }
        }

        return new WhisperModel(st.Tensors, dims, vocab, context);
    }

    private float[] W(string name) => _w[name];

    private float[] Bias(string name, float[] zero) => _w.TryGetValue(name, out var b) ? b : zero;

    /// <summary>The encoder's output (1500, AudioState) for one window's log-mel spectrogram (80, 3000).</summary>
    public float[] Encode(float[] mel)
    {
        if (mel.Length != Mels * Frames)
        {
            throw new ArgumentException($"A window's mel spectrogram has {Mels} × {Frames} values.", nameof(mel));
        }

        int d = Dims.AudioState;
        var x = new Tensor3(Mels, 1, Frames);
        mel.CopyTo(x.D, 0);
        var c1 = Conv(x, W("model.encoder.conv1.weight"), W("model.encoder.conv1.bias"), d, 1, 3, pt: 1);
        Gelu(c1.D);
        var c2 = Conv(c1, W("model.encoder.conv2.weight"), W("model.encoder.conv2.bias"), d, 1, 3, st: 2, pt: 1);
        Gelu(c2.D);

        var pos = W("model.encoder.embed_positions.weight");
        var h = Pinned((long)AudioContext * d);
        for (int t = 0; t < AudioContext; t++)
        {
            for (int c = 0; c < d; c++)
            {
                h[t * d + c] = c2.D[c * AudioContext + t] + pos[t * d + c];
            }
        }

        for (int l = 0; l < Dims.AudioLayers; l++)
        {
            string p = $"model.encoder.layers.{l}.self_attn";
            var n = LayerNorm(h, AudioContext, d, W(p + "_layer_norm.weight"), W(p + "_layer_norm.bias"));
            var q = Linear(n, AudioContext, d, W(p + ".q_proj.weight"), W(p + ".q_proj.bias"), d);
            var k = Linear(n, AudioContext, d, W(p + ".k_proj.weight"), Bias(p + ".k_proj.bias", _zeroAudio), d);
            var v = Linear(n, AudioContext, d, W(p + ".v_proj.weight"), W(p + ".v_proj.bias"), d);
            var heads = AttentionHeads(q, AudioContext, k, v, AudioContext, d, Dims.AudioHeads);
            AddInPlace(h, Linear(heads, AudioContext, d, W(p + ".out_proj.weight"), W(p + ".out_proj.bias"), d));
            Mlp(h, AudioContext, d, $"model.encoder.layers.{l}.");
        }

        return LayerNorm(h, AudioContext, d, W("model.encoder.layer_norm.weight"), W("model.encoder.layer_norm.bias"));
    }

    private void Mlp(float[] h, int rows, int d, string p)
    {
        var n = LayerNorm(h, rows, d, W(p + "final_layer_norm.weight"), W(p + "final_layer_norm.bias"));
        var m = Linear(n, rows, d, W(p + "fc1.weight"), W(p + "fc1.bias"), 4 * d);
        Gelu(m);
        AddInPlace(h, Linear(m, rows, 4 * d, W(p + "fc2.weight"), W(p + "fc2.bias"), d));
    }

    /// <summary>A decoder over one window's encoder output, with an empty key/value cache.</summary>
    public Decoder NewDecoder(float[] audioFeatures) => new(this, audioFeatures);

    /// <summary>
    /// The text decoder for one window, as openai-whisper's <c>PyTorchInference</c> runs it: the cross-attention keys
    /// and values are computed once, and each call feeds the tokens after those already fed.
    /// </summary>
    internal sealed class Decoder
    {
        private readonly WhisperModel _m;
        private readonly float[][] _selfK, _selfV, _crossK, _crossV;
        private int _length;

        public Decoder(WhisperModel model, float[] audioFeatures)
        {
            _m = model;
            int layers = model.Dims.TextLayers, d = model.Dims.TextState;
            if (audioFeatures.Length != AudioContext * model.Dims.AudioState || model.Dims.AudioState != d)
            {
                throw new ArgumentException("The audio features do not fit this model's decoder.", nameof(audioFeatures));
            }

            // Linear reads through pointers, so it needs an array the GC will not move.
            var features = Pinned(audioFeatures.Length);
            audioFeatures.CopyTo(features, 0);
            audioFeatures = features;

            _selfK = new float[layers][];
            _selfV = new float[layers][];
            _crossK = new float[layers][];
            _crossV = new float[layers][];
            for (int l = 0; l < layers; l++)
            {
                string p = $"model.decoder.layers.{l}.encoder_attn";
                _crossK[l] = Linear(audioFeatures, AudioContext, d, model.W(p + ".k_proj.weight"), model.Bias(p + ".k_proj.bias", model._zeroText), d);
                _crossV[l] = Linear(audioFeatures, AudioContext, d, model.W(p + ".v_proj.weight"), model.W(p + ".v_proj.bias"), d);
                _selfK[l] = Pinned((long)model.TextContext * d);
                _selfV[l] = Pinned((long)model.TextContext * d);
            }
        }

        /// <summary>Tokens fed so far.</summary>
        public int Length => _length;

        /// <summary>Empties the key/value cache, keeping the audio's cross-attention keys and values.</summary>
        public void Reset() => _length = 0;

        /// <summary>Feeds <paramref name="tokens"/> after those already fed and returns their logits (tokens × vocab).</summary>
        public float[] Step(ReadOnlySpan<int> tokens) => Step(tokens, null, null, logits: true)!;

        /// <summary>
        /// Feeds <paramref name="tokens"/> as <see cref="Step(ReadOnlySpan{int})"/> does. For each (layer, head) in
        /// <paramref name="heads"/>, the matching array of <paramref name="crossScores"/> (tokens × 1500) receives that
        /// head's cross-attention scores before the softmax, the <c>qk</c> openai-whisper's hooks collect for word
        /// timings. Without <paramref name="logits"/> the final projection onto the vocabulary is skipped.
        /// </summary>
        public float[]? Step(ReadOnlySpan<int> tokens, (int Layer, int Head)[]? heads, float[][]? crossScores, bool logits)
        {
            var m = _m;
            int s = tokens.Length, d = m.Dims.TextState, headCount = m.Dims.TextHeads;
            if (s == 0 || _length + s > m.TextContext)
            {
                throw new ArgumentException($"The decoder holds 1 to {m.TextContext} tokens.", nameof(tokens));
            }

            var emb = m.W("model.decoder.embed_tokens.weight");
            var pos = m.W("model.decoder.embed_positions.weight");
            var h = Pinned((long)s * d);
            for (int i = 0; i < s; i++)
            {
                if ((uint)tokens[i] >= (uint)m.Vocab)
                {
                    throw new ArgumentOutOfRangeException(nameof(tokens), $"Token {tokens[i]} is outside the vocabulary.");
                }

                for (int c = 0; c < d; c++)
                {
                    h[i * d + c] = emb[(long)tokens[i] * d + c] + pos[(_length + i) * d + c];
                }
            }

            for (int l = 0; l < m.Dims.TextLayers; l++)
            {
                string p = $"model.decoder.layers.{l}.";
                string a = p + "self_attn";
                var n = LayerNorm(h, s, d, m.W(a + "_layer_norm.weight"), m.W(a + "_layer_norm.bias"));
                var q = Linear(n, s, d, m.W(a + ".q_proj.weight"), m.W(a + ".q_proj.bias"), d);
                var k = Linear(n, s, d, m.W(a + ".k_proj.weight"), m.Bias(a + ".k_proj.bias", m._zeroText), d);
                var v = Linear(n, s, d, m.W(a + ".v_proj.weight"), m.W(a + ".v_proj.bias"), d);
                Array.Copy(k, 0, _selfK[l], (long)_length * d, (long)s * d);
                Array.Copy(v, 0, _selfV[l], (long)_length * d, (long)s * d);
                var att = Attend(q, s, _selfK[l], _selfV[l], _length + s, d, headCount, causalBase: _length);
                AddInPlace(h, Linear(att, s, d, m.W(a + ".out_proj.weight"), m.W(a + ".out_proj.bias"), d));

                a = p + "encoder_attn";
                n = LayerNorm(h, s, d, m.W(a + "_layer_norm.weight"), m.W(a + "_layer_norm.bias"));
                q = Linear(n, s, d, m.W(a + ".q_proj.weight"), m.W(a + ".q_proj.bias"), d);
                float[]?[]? capture = null;
                if (heads is not null && crossScores is not null)
                {
                    for (int i = 0; i < heads.Length; i++)
                    {
                        if (heads[i].Layer == l)
                        {
                            capture ??= new float[]?[headCount];
                            capture[heads[i].Head] = crossScores[i];
                        }
                    }
                }

                att = Attend(q, s, _crossK[l], _crossV[l], AudioContext, d, headCount, causalBase: -1, capture);
                AddInPlace(h, Linear(att, s, d, m.W(a + ".out_proj.weight"), m.W(a + ".out_proj.bias"), d));
                m.Mlp(h, s, d, p);
            }

            _length += s;
            if (!logits)
            {
                return null;
            }

            var o = LayerNorm(h, s, d, m.W("model.decoder.layer_norm.weight"), m.W("model.decoder.layer_norm.bias"));
            return Linear(o, s, d, emb, m._zeroVocab, m.Vocab);
        }

        /// <summary>
        /// Scaled dot-product attention of queries (sq, dim) over the first <paramref name="sk"/> keys and values;
        /// with <paramref name="causalBase"/> ≥ 0, query i sees keys 0 to causalBase + i, as <c>is_causal</c> does
        /// for a cached decoder. A head with an array in <paramref name="capture"/> copies its scores there, (sq × sk).
        /// </summary>
        private static float[] Attend(float[] q, int sq, float[] k, float[] v, int sk, int dim, int heads, int causalBase, float[]?[]? capture = null)
        {
            int hd = dim / heads;
            var o = Pinned((long)sq * dim);
            float scale = 1f / MathF.Sqrt(hd);
            Parallel.For(0, sq * heads, () => new float[sk], (job, _, scores) =>
            {
                int i = job / heads, head = job % heads, off = head * hd;
                int keys = causalBase >= 0 ? Math.Min(sk, causalBase + i + 1) : sk;
                var qi = q.AsSpan(i * dim + off, hd);
                float max = float.NegativeInfinity;
                for (int j = 0; j < keys; j++)
                {
                    float dot = Dot(qi, k.AsSpan(j * dim + off, hd)) * scale;
                    scores[j] = dot;
                    max = MathF.Max(max, dot);
                }

                if (capture?[head] is { } scoresOut)
                {
                    scores.AsSpan(0, keys).CopyTo(scoresOut.AsSpan(i * sk, keys));
                }

                float sum = 0;
                for (int j = 0; j < keys; j++)
                {
                    scores[j] = MathF.Exp(scores[j] - max);
                    sum += scores[j];
                }

                var oi = o.AsSpan(i * dim + off, hd);
                for (int j = 0; j < keys; j++)
                {
                    AddScaled(oi, v.AsSpan(j * dim + off, hd), scores[j] / sum);
                }

                return scores;
            }, _ => { });
            return o;
        }

        private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
        {
            var acc = Vector<float>.Zero;
            int i = 0;
            for (; i + Vector<float>.Count <= a.Length; i += Vector<float>.Count)
            {
                acc += new Vector<float>(a[i..]) * new Vector<float>(b[i..]);
            }

            float sum = Vector.Sum(acc);
            for (; i < a.Length; i++)
            {
                sum += a[i] * b[i];
            }

            return sum;
        }

        private static void AddScaled(Span<float> y, ReadOnlySpan<float> x, float a)
        {
            var va = new Vector<float>(a);
            int i = 0;
            for (; i + Vector<float>.Count <= y.Length; i += Vector<float>.Count)
            {
                (new Vector<float>(y[i..]) + va * new Vector<float>(x[i..])).CopyTo(y[i..]);
            }

            for (; i < y.Length; i++)
            {
                y[i] += a * x[i];
            }
        }
    }
}
