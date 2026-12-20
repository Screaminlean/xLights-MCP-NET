namespace XLightsMcp.Audio.Separation;

/// <summary>
/// Inference for Demucs's hybrid transformer model (<c>demucs/htdemucs.py</c>, MIT licence, Meta Platforms):
/// a frequency branch over the complex spectrogram and a time branch over the waveform, each a 4-layer
/// convolutional U-Net, joined at the bottom by a cross-attention transformer. Ported for one training-length
/// segment at a time, which is how <c>apply_model</c> calls it.
/// </summary>
internal sealed class HtDemucs
{
    private readonly IReadOnlyDictionary<string, float[]> _w;
    private readonly Action<string, Tensor3>? _probe;
    private readonly Spectrogram _spectrogram;

    public HtDemucs(HtDemucsConfig config, IReadOnlyDictionary<string, float[]> weights, Action<string, Tensor3>? probe = null)
    {
        Config = config;
        _w = weights;
        _probe = probe;
        _spectrogram = new Spectrogram(config.Nfft);
    }

    public HtDemucsConfig Config { get; }

    /// <summary>Loads a Demucs safetensors model (its class and arguments come from the file's metadata).</summary>
    public static HtDemucs Load(string path)
    {
        var file = SafeTensors.Load(path);
        if (!file.Metadata.TryGetValue("klass", out var klass) || !file.Metadata.TryGetValue("kwargs", out var kwargs))
        {
            throw new InvalidDataException($"Not a Demucs model file: {path}");
        }

        if (file.Metadata.ContainsKey("structure"))
        {
            throw new NotSupportedException("Quantized Demucs models are not supported.");
        }

        return new HtDemucs(HtDemucsConfig.Parse(klass, kwargs), file.Tensors);
    }

    /// <summary>
    /// Frees the large temporaries the last layer made. Every operation allocates its output as a new pinned array,
    /// and the GC collects those only in full collections, which its own heuristics run rarely, so without this
    /// a forward pass leaves around a gigabyte of finished temporaries waiting. The arrays hold no references, so a
    /// full collection here costs little.
    /// </summary>
    private static void ReleaseTemporaries() => GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);

    private float[] W(string name) =>
        _w.TryGetValue(name, out var v) ? v : throw new InvalidDataException($"The model has no weight '{name}'.");

    private static (double Mean, double Std) MeanStd(ReadOnlySpan<float> a)
    {
        double s = 0;
        foreach (var v in a)
        {
            s += v;
        }

        double m = s / a.Length, s2 = 0;
        foreach (var v in a)
        {
            double d = v - m;
            s2 += d * d;
        }

        return (m, Math.Sqrt(s2 / (a.Length - 1))); // torch.std is unbiased
    }

    private void DConv(Tensor3 x, string prefix)
    {
        int hidden = x.C / Config.DconvComp;
        for (int d = 0; d < Config.DconvDepth; d++)
        {
            int dilation = 1 << d;
            string l = $"{prefix}.dconv.layers.{d}";
            var h = TensorOps.Conv(x, W($"{l}.0.weight"), W($"{l}.0.bias"), hidden, 1, 3, pt: dilation, dt: dilation);
            TensorOps.GroupNormPerFrequency(h, W($"{l}.1.weight"), W($"{l}.1.bias"));
            TensorOps.Gelu(h.D);
            var h2 = TensorOps.Conv(h, W($"{l}.3.weight"), W($"{l}.3.bias"), 2 * x.C, 1, 1);
            TensorOps.GroupNormPerFrequency(h2, W($"{l}.4.weight"), W($"{l}.4.bias"));
            TensorOps.AddScaledPerChannel(x, TensorOps.Glu(h2), W($"{l}.6.scale"));
        }
    }

    private Tensor3 Rewrite(Tensor3 x, string prefix, int context, bool freq)
    {
        int k = 1 + 2 * context;
        return TensorOps.Glu(freq
            ? TensorOps.Conv(x, W($"{prefix}.rewrite.weight"), W($"{prefix}.rewrite.bias"), 2 * x.C, k, k, pf: context, pt: context)
            : TensorOps.Conv(x, W($"{prefix}.rewrite.weight"), W($"{prefix}.rewrite.bias"), 2 * x.C, 1, k, pt: context));
    }

    /// <summary>HEncLayer (no norm, no inject): conv, GELU, DConv, 1×1 rewrite, GLU.</summary>
    private Tensor3 Encode(Tensor3 x, string prefix, int co, bool freq)
    {
        int k = Config.KernelSize, s = Config.Stride, pad = k / 4;
        if (!freq && x.T % s != 0)
        {
            var padded = new Tensor3(x.C, 1, x.T + s - x.T % s);
            for (int c = 0; c < x.C; c++)
            {
                Array.Copy(x.D, (long)c * x.T, padded.D, (long)c * padded.T, x.T);
            }

            x = padded;
        }

        var y = freq
            ? TensorOps.Conv(x, W($"{prefix}.conv.weight"), W($"{prefix}.conv.bias"), co, k, 1, sf: s, pf: pad)
            : TensorOps.Conv(x, W($"{prefix}.conv.weight"), W($"{prefix}.conv.bias"), co, 1, k, st: s, pt: pad);
        TensorOps.Gelu(y.D);
        DConv(y, prefix);
        var z = TensorOps.Conv(y, W($"{prefix}.rewrite.weight"), W($"{prefix}.rewrite.bias"), 2 * co,
            freq ? 1 + 2 * Config.ContextEnc : 1, 1 + 2 * Config.ContextEnc, pf: freq ? Config.ContextEnc : 0, pt: Config.ContextEnc);
        return TensorOps.Glu(z);
    }

    /// <summary>HDecLayer: add skip, rewrite + GLU, DConv, transposed conv, crop, GELU unless last.</summary>
    private Tensor3 Decode(Tensor3 x, Tensor3 skip, string prefix, int co, bool freq, bool last, int length)
    {
        int k = Config.KernelSize, s = Config.Stride, pad = k / 4;
        TensorOps.AddInPlace(x.D, skip.D);
        var y = Rewrite(x, prefix, Config.Context, freq);
        DConv(y, prefix);
        Tensor3 result;
        if (freq)
        {
            var z = TensorOps.ConvTranspose(y, W($"{prefix}.conv_tr.weight"), W($"{prefix}.conv_tr.bias"), co, k, 1, s, 1);
            result = new Tensor3(co, z.F - 2 * pad, z.T);
            for (int c = 0; c < co; c++)
            {
                Array.Copy(z.D, ((long)c * z.F + pad) * z.T, result.D, c * result.Plane, result.Plane);
            }
        }
        else
        {
            var z = TensorOps.ConvTranspose(y, W($"{prefix}.conv_tr.weight"), W($"{prefix}.conv_tr.bias"), co, 1, k, 1, s);
            result = new Tensor3(co, 1, length);
            for (int c = 0; c < co; c++)
            {
                Array.Copy(z.D, (long)c * z.T + pad, result.D, (long)c * length, length);
            }
        }

        if (!last)
        {
            TensorOps.Gelu(result.D);
        }

        return result;
    }

    /// <summary><c>rearrange(x, "b c fr t1 -> b (t1 fr) c")</c>.</summary>
    private static float[] ToTokens(Tensor3 x)
    {
        var y = TensorOps.Pinned((long)x.C * x.Plane);
        for (int c = 0; c < x.C; c++)
        {
            for (int f = 0; f < x.F; f++)
            {
                for (int t = 0; t < x.T; t++)
                {
                    y[((long)t * x.F + f) * x.C + c] = x.D[((long)c * x.F + f) * x.T + t];
                }
            }
        }

        return y;
    }

    private static Tensor3 FromTokens(float[] y, int channels, int freqs, int times)
    {
        var x = new Tensor3(channels, freqs, times);
        for (int c = 0; c < channels; c++)
        {
            for (int f = 0; f < freqs; f++)
            {
                for (int t = 0; t < times; t++)
                {
                    x.D[((long)c * freqs + f) * times + t] = y[((long)t * freqs + f) * channels + c];
                }
            }
        }

        return x;
    }

    private void AddResidual(float[] x, float[] add, string gammaName, int rows, int dim)
    {
        float[]? gamma = Config.TLayerScale ? W(gammaName) : null;
        for (int r = 0; r < rows; r++)
        {
            long o = (long)r * dim;
            for (int i = 0; i < dim; i++)
            {
                x[o + i] += (gamma?[i] ?? 1f) * add[o + i];
            }
        }
    }

    private float[] FeedForward(float[] h, int rows, int dim, string prefix)
    {
        int hidden = (int)(dim * Config.THiddenScale);
        var a = TensorOps.Linear(h, rows, dim, W($"{prefix}.linear1.weight"), W($"{prefix}.linear1.bias"), hidden);
        TensorOps.Gelu(a);
        return TensorOps.Linear(a, rows, hidden, W($"{prefix}.linear2.weight"), W($"{prefix}.linear2.bias"), dim);
    }

    /// <summary>MyTransformerEncoderLayer with norm_first, layer scale and a GroupNorm(1) output norm.</summary>
    private void SelfLayer(float[] x, int rows, int dim, string p)
    {
        var h = TensorOps.LayerNorm(x, rows, dim, W($"{p}.norm1.weight"), W($"{p}.norm1.bias"));
        var a = TensorOps.Attention(h, rows, h, rows, dim, Config.THeads, W($"{p}.self_attn.in_proj_weight"),
            W($"{p}.self_attn.in_proj_bias"), W($"{p}.self_attn.out_proj.weight"), W($"{p}.self_attn.out_proj.bias"));
        AddResidual(x, a, $"{p}.gamma_1.scale", rows, dim);
        h = TensorOps.LayerNorm(x, rows, dim, W($"{p}.norm2.weight"), W($"{p}.norm2.bias"));
        AddResidual(x, FeedForward(h, rows, dim, p), $"{p}.gamma_2.scale", rows, dim);
        TensorOps.GroupNormAll(x, rows, dim, W($"{p}.norm_out.weight"), W($"{p}.norm_out.bias"));
    }

    /// <summary>CrossTransformerEncoderLayer (norm_first): q attends to kv; returns the new q.</summary>
    private float[] CrossLayer(float[] q, int rows, float[] kv, int kvRows, int dim, string p)
    {
        var a = TensorOps.Attention(
            TensorOps.LayerNorm(q, rows, dim, W($"{p}.norm1.weight"), W($"{p}.norm1.bias")), rows,
            TensorOps.LayerNorm(kv, kvRows, dim, W($"{p}.norm2.weight"), W($"{p}.norm2.bias")), kvRows, dim, Config.THeads,
            W($"{p}.cross_attn.in_proj_weight"), W($"{p}.cross_attn.in_proj_bias"),
            W($"{p}.cross_attn.out_proj.weight"), W($"{p}.cross_attn.out_proj.bias"));
        var x = TensorOps.Pinned(q.LongLength);
        q.CopyTo(x, 0);
        AddResidual(x, a, $"{p}.gamma_1.scale", rows, dim);
        var h = TensorOps.LayerNorm(x, rows, dim, W($"{p}.norm3.weight"), W($"{p}.norm3.bias"));
        AddResidual(x, FeedForward(h, rows, dim, p), $"{p}.gamma_2.scale", rows, dim);
        TensorOps.GroupNormAll(x, rows, dim, W($"{p}.norm_out.weight"), W($"{p}.norm_out.bias"));
        return x;
    }

    /// <summary>CrossTransformerEncoder: sinusoidal position embeddings, then alternating self and cross layers.</summary>
    private (Tensor3 X, Tensor3 Xt) Transformer(Tensor3 x, Tensor3 xt)
    {
        int dim = x.C, freqs = x.F, t1 = x.T, t2 = xt.T, rows = freqs * t1;
        float weight = (float)Config.TWeightPosEmbed, maxPeriod = (float)Config.TMaxPeriod;

        // create_2d_sin_embedding(dim, freqs, t1): width (time) in the first half of the channels, height in the second.
        var tokens = TensorOps.LayerNorm(ToTokens(x), rows, dim,
            W("crosstransformer.norm_in.weight"), W("crosstransformer.norm_in.bias"));
        int half = dim / 2;
        var div = new float[half / 2];
        float step = (float)-(Math.Log(Config.TMaxPeriod) / half);
        for (int i = 0; i < div.Length; i++)
        {
            div[i] = MathF.Exp(2 * i * step);
        }

        for (int t = 0; t < t1; t++)
        {
            for (int f = 0; f < freqs; f++)
            {
                long o = ((long)t * freqs + f) * dim;
                for (int i = 0; i < div.Length; i++)
                {
                    tokens[o + 2 * i] += weight * MathF.Sin(t * div[i]);
                    tokens[o + 2 * i + 1] += weight * MathF.Cos(t * div[i]);
                    tokens[o + half + 2 * i] += weight * MathF.Sin(f * div[i]);
                    tokens[o + half + 2 * i + 1] += weight * MathF.Cos(f * div[i]);
                }
            }
        }

        // create_sin_embedding(t2, dim): cos in the first half of the channels, sin in the second.
        var tokensT = TensorOps.LayerNorm(ToTokens(xt), t2, dim,
            W("crosstransformer.norm_in_t.weight"), W("crosstransformer.norm_in_t.bias"));
        for (int t = 0; t < t2; t++)
        {
            for (int i = 0; i < half; i++)
            {
                float phase = t / MathF.Pow(maxPeriod, (float)i / (half - 1));
                tokensT[(long)t * dim + i] += weight * MathF.Cos(phase);
                tokensT[(long)t * dim + half + i] += weight * MathF.Sin(phase);
            }
        }

        for (int idx = 0; idx < Config.TLayers; idx++)
        {
            if (idx % 2 == 0)
            {
                SelfLayer(tokens, rows, dim, $"crosstransformer.layers.{idx}");
                SelfLayer(tokensT, t2, dim, $"crosstransformer.layers_t.{idx}");
            }
            else
            {
                var next = CrossLayer(tokens, rows, tokensT, t2, dim, $"crosstransformer.layers.{idx}");
                tokensT = CrossLayer(tokensT, t2, tokens, rows, dim, $"crosstransformer.layers_t.{idx}");
                tokens = next;
            }

            ReleaseTemporaries();
        }

        return (FromTokens(tokens, dim, freqs, t1), FromTokens(tokensT, dim, 1, t2));
    }

    private Tensor3 Conv1x1Flat(Tensor3 x, string name, int co)
    {
        var y = TensorOps.Conv(new Tensor3(x.C, 1, x.F * x.T, x.D), W($"{name}.weight"), W($"{name}.bias"), co, 1, 1);
        return new Tensor3(co, x.F, x.T, y.D);
    }

    /// <summary>
    /// One forward pass on <paramref name="mix"/> (audio channels × samples, at most one training segment, already
    /// normalized as <c>apply_model</c> passes it). Returns sources × audio channels arrays of the input's length.
    /// </summary>
    public float[][] Forward(float[][] mix)
    {
        int inputLength = mix[0].Length, length = Config.SegmentLength;
        if (inputLength > length)
        {
            throw new ArgumentException($"Given length {inputLength} is longer than training length {length}");
        }

        int ac = Config.AudioChannels, sources = Config.Sources.Length;
        int hl = Config.HopLength, le = (length + hl - 1) / hl, pad = hl / 2 * 3, bins = Config.Nfft / 2;
        var input = new float[ac][];
        for (int c = 0; c < ac; c++)
        {
            input[c] = new float[length]; // zero-padded to the training length, as forward() does
            mix[c].AsSpan().CopyTo(input[c]);
        }

        // _spec: reflect-pad so the frames line up with the hop, STFT, drop the Nyquist bin and the edge frames.
        var mag = new Tensor3(2 * ac, bins, le);
        var specProbe = _probe is null ? null : new Tensor3(ac, bins, le * 2);
        int paddedLength = pad + le * hl + pad;
        for (int ch = 0; ch < ac; ch++)
        {
            var padded = new float[paddedLength];
            for (int i = 0; i < paddedLength; i++)
            {
                padded[i] = input[ch][Spectrogram.Reflect(i - pad, length)];
            }

            var (re, im) = _spectrogram.Forward(padded);
            for (int f = 0; f < bins; f++)
            {
                for (int t = 0; t < le; t++)
                {
                    float r = (float)re[t + 2, f], q = (float)im[t + 2, f];
                    mag.D[((long)(2 * ch) * bins + f) * le + t] = r;
                    mag.D[((long)(2 * ch + 1) * bins + f) * le + t] = q;
                    if (specProbe is not null)
                    {
                        specProbe.D[(((long)ch * bins + f) * le + t) * 2] = r;
                        specProbe.D[(((long)ch * bins + f) * le + t) * 2 + 1] = q;
                    }
                }
            }
        }

        if (specProbe is not null)
        {
            _probe!("spec", specProbe);
        }

        var (mean, std) = MeanStd(mag.D);
        var x = new Tensor3(mag.C, mag.F, mag.T);
        for (long i = 0; i < x.D.LongLength; i++)
        {
            x.D[i] = (float)((mag.D[i] - mean) / (1e-5 + std));
        }

        var all = input.SelectMany(a => a).ToArray();
        var (meanT, stdT) = MeanStd(all);
        var xt = new Tensor3(ac, 1, length);
        for (long i = 0; i < xt.D.LongLength; i++)
        {
            xt.D[i] = (float)((all[i] - meanT) / (1e-5 + stdT));
        }

        var channels = Config.LayerChannels;
        var saved = new List<Tensor3>();
        var savedT = new List<Tensor3>();
        var lengthsT = new List<int>();
        for (int i = 0; i < Config.Depth; i++)
        {
            lengthsT.Add(xt.T);
            xt = Encode(xt, $"tencoder.{i}", channels[i], freq: false);
            _probe?.Invoke($"tencoder{i}", xt);
            savedT.Add(xt);
            x = Encode(x, $"encoder.{i}", channels[i], freq: true);
            _probe?.Invoke($"encoder{i}", x);
            if (i == 0)
            {
                // ScaledEmbedding over frequencies: weight × emb_scale, added × freq_emb.
                var emb = W("freq_emb.embedding.weight");
                float scale = (float)Config.EmbScale, amount = (float)Config.FreqEmb;
                for (int c = 0; c < x.C; c++)
                {
                    for (int f = 0; f < x.F; f++)
                    {
                        float e = amount * (emb[f * x.C + c] * scale);
                        long o = ((long)c * x.F + f) * x.T;
                        for (int t = 0; t < x.T; t++)
                        {
                            x.D[o + t] += e;
                        }
                    }
                }
            }

            saved.Add(x);
            ReleaseTemporaries();
        }

        int bottom = channels[^1];
        if (Config.BottomChannels > 0)
        {
            x = Conv1x1Flat(x, "channel_upsampler", Config.BottomChannels);
            xt = Conv1x1Flat(xt, "channel_upsampler_t", Config.BottomChannels);
        }

        _probe?.Invoke("ct_in_x", x);
        _probe?.Invoke("ct_in_xt", xt);
        (x, xt) = Transformer(x, xt);
        _probe?.Invoke("ct_x", x);
        _probe?.Invoke("ct_xt", xt);
        if (Config.BottomChannels > 0)
        {
            x = Conv1x1Flat(x, "channel_downsampler", bottom);
            xt = Conv1x1Flat(xt, "channel_downsampler_t", bottom);
        }

        for (int i = 0; i < Config.Depth; i++)
        {
            int encoderIndex = Config.Depth - 1 - i;
            bool last = encoderIndex == 0;
            int co = last ? sources * ac * 2 : channels[encoderIndex - 1];
            int coT = last ? sources * ac : channels[encoderIndex - 1];
            x = Decode(x, saved[^1], $"decoder.{i}", co, freq: true, last, 0);
            saved.RemoveAt(saved.Count - 1);
            _probe?.Invoke($"decoder{i}", x);
            xt = Decode(xt, savedT[^1], $"tdecoder.{i}", coT, freq: false, last, lengthsT[^1]);
            savedT.RemoveAt(savedT.Count - 1);
            lengthsT.RemoveAt(lengthsT.Count - 1);
            _probe?.Invoke($"tdecoder{i}", xt);
            ReleaseTemporaries();
        }

        // _mask (complex as channels) and _ispec, then add the time branch.
        int frames = le + 4, outLength = hl * le + 2 * pad;
        var result = new float[sources * ac][];
        Parallel.For(0, sources * ac, sc =>
        {
            int s = sc / ac, c = sc % ac;
            var re = new double[frames, bins + 1];
            var im = new double[frames, bins + 1];
            long reBase = (long)(s * 2 * ac + 2 * c) * bins * le, imBase = reBase + (long)bins * le;
            for (int f = 0; f < bins; f++)
            {
                for (int t = 0; t < le; t++)
                {
                    re[t + 2, f] = x.D[reBase + (long)f * le + t] * (float)std + (float)mean;
                    im[t + 2, f] = x.D[imBase + (long)f * le + t] * (float)std + (float)mean;
                }
            }

            var y = _spectrogram.Inverse(re, im, outLength);
            var o = new float[inputLength];
            long timeBase = (long)(s * ac + c) * length;
            for (int n = 0; n < inputLength; n++)
            {
                o[n] = (float)(xt.D[timeBase + n] * (float)stdT + (float)meanT + y[pad + n]);
            }

            result[sc] = o;
        });
        return result;
    }
}
