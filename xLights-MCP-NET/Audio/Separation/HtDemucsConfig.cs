using System.Text.Json;

namespace XLightsMcp.Audio.Separation;

/// <summary>
/// The constructor arguments of Demucs's <c>HTDemucs</c> model, as stored in its safetensors metadata. Only the
/// inference path of the released hybrid transformer models is ported; <see cref="Parse"/> rejects any setting that
/// would take another path.
/// </summary>
internal sealed record HtDemucsConfig
{
    public required string[] Sources { get; init; }
    public int AudioChannels { get; init; }
    public int SampleRate { get; init; }

    /// <summary>The training segment, in samples: every forward pass runs on exactly this many.</summary>
    public int SegmentLength { get; init; }

    /// <summary><c>segment</c> as a fraction of seconds, for the splitting in <c>apply_model</c>.</summary>
    public double SegmentSeconds { get; init; }

    public int Channels { get; init; }
    public double Growth { get; init; }
    public int Nfft { get; init; }
    public int Depth { get; init; }
    public int KernelSize { get; init; }
    public int Stride { get; init; }
    public int Context { get; init; }
    public int ContextEnc { get; init; }
    public double FreqEmb { get; init; }
    public double EmbScale { get; init; }
    public int DconvDepth { get; init; }
    public int DconvComp { get; init; }
    public int BottomChannels { get; init; }
    public int TLayers { get; init; }
    public double THiddenScale { get; init; }
    public int THeads { get; init; }
    public double TMaxPeriod { get; init; }
    public double TWeightPosEmbed { get; init; }
    public bool TLayerScale { get; init; }

    public int HopLength => Nfft / 4;

    /// <summary>Encoder output channels per layer (<c>channels × growth^i</c>, truncated as Python's int()).</summary>
    public int[] LayerChannels
    {
        get
        {
            var result = new int[Depth];
            int c = Channels;
            for (int i = 0; i < Depth; i++)
            {
                result[i] = c;
                c = (int)(Growth * c);
            }

            return result;
        }
    }

    public int TransformerChannels => BottomChannels > 0 ? BottomChannels : LayerChannels[^1];

    /// <summary>Parses the metadata's <c>kwargs</c> JSON (fractions as <c>{"_type": "fraction", ...}</c>).</summary>
    public static HtDemucsConfig Parse(string klass, string kwargsJson)
    {
        if (klass != "demucs.htdemucs.HTDemucs")
        {
            throw new NotSupportedException($"Unsupported Demucs model class '{klass}'; only HTDemucs models are supported.");
        }

        using var doc = JsonDocument.Parse(kwargsJson);
        var k = doc.RootElement;
        JsonElement? Get(string name) => k.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;
        double Num(string name, double fallback) => Get(name) is { } v ? v.GetDouble() : fallback;
        int Int(string name, int fallback) => Get(name) is { } v ? v.GetInt32() : fallback;
        bool Bool(string name, bool fallback) => Get(name) is { } v ? v.ValueKind == JsonValueKind.True : fallback;
        double Fraction(string name, double fallback)
        {
            if (Get(name) is not { } v)
            {
                return fallback;
            }

            return v.ValueKind == JsonValueKind.Object
                ? v.GetProperty("numerator").GetDouble() / v.GetProperty("denominator").GetDouble()
                : v.GetDouble();
        }

        void Require(bool ok, string setting)
        {
            if (!ok)
            {
                throw new NotSupportedException($"Unsupported HTDemucs setting: {setting}.");
            }
        }

        var sources = Get("sources") is { } s ? s.EnumerateArray().Select(e => e.GetString()!).ToArray() : [];
        int sampleRate = Int("samplerate", 44100);
        double segment = Fraction("segment", 10);
        int numerator = Get("segment") is { ValueKind: JsonValueKind.Object } f ? f.GetProperty("numerator").GetInt32() : 0;
        int denominator = Get("segment") is { ValueKind: JsonValueKind.Object } g ? g.GetProperty("denominator").GetInt32() : 0;

        var config = new HtDemucsConfig
        {
            Sources = sources,
            AudioChannels = Int("audio_channels", 2),
            SampleRate = sampleRate,
            // int(Fraction * samplerate) is exact for a fraction; otherwise Python's float product.
            SegmentLength = denominator > 0 ? (int)((long)numerator * sampleRate / denominator) : (int)(segment * sampleRate),
            SegmentSeconds = segment,
            Channels = Int("channels", 48),
            Growth = Num("growth", 2),
            Nfft = Int("nfft", 4096),
            Depth = Int("depth", 4),
            KernelSize = Int("kernel_size", 8),
            Stride = Int("stride", 4),
            Context = Int("context", 1),
            ContextEnc = Int("context_enc", 0),
            FreqEmb = Num("freq_emb", 0.2),
            EmbScale = Num("emb_scale", 10),
            DconvDepth = Int("dconv_depth", 2),
            DconvComp = Int("dconv_comp", 8),
            BottomChannels = Int("bottom_channels", 0),
            TLayers = Int("t_layers", 5),
            THiddenScale = Num("t_hidden_scale", 4),
            THeads = Int("t_heads", 8),
            TMaxPeriod = Num("t_max_period", 10000),
            TWeightPosEmbed = Num("t_weight_pos_embed", 1),
            TLayerScale = Bool("t_layer_scale", true),
        };

        Require(sources.Length > 0, "sources");
        Require(config.AudioChannels == 2, "audio_channels");
        Require(Get("channels_time") is null, "channels_time");
        Require(Bool("cac", true), "cac");
        Require(Int("wiener_iters", 0) == 0 && Int("end_iters", 0) == 0, "wiener_iters");
        Require(Bool("rewrite", true), "rewrite");
        Require(Get("multi_freqs") is not { } mf || mf.GetArrayLength() == 0, "multi_freqs");
        Require(Int("norm_starts", 4) >= config.Depth, "norm_starts");
        Require(Int("dconv_mode", 1) == 3, "dconv_mode");
        Require(config.Nfft > 0 && (config.Nfft & (config.Nfft - 1)) == 0, "nfft");
        Require(config.Stride > 0 && config.KernelSize == 2 * config.Stride, "kernel_size/stride");
        Require(config.TLayers > 0, "t_layers");
        Require((Get("t_emb")?.GetString() ?? "sin") == "sin", "t_emb");
        Require(Bool("t_norm_in", true) && !Bool("t_norm_in_group", false) && !Bool("t_group_norm", false), "t_norm_in");
        Require(Bool("t_norm_first", true) && Bool("t_norm_out", true), "t_norm_first/t_norm_out");
        Require(Bool("use_train_segment", true), "use_train_segment");
        Require(Bool("t_gelu", true), "t_gelu");
        Require(!Bool("t_sparse_self_attn", false) && !Bool("t_sparse_cross_attn", false), "t_sparse_attn");
        Require(!Bool("t_cross_first", false), "t_cross_first");
        Require(Int("t_sin_random_shift", 0) == 0, "t_sin_random_shift");
        Require(config.TransformerChannels % config.THeads == 0, "t_heads");
        Require(config.FreqEmb > 0, "freq_emb");

        // Every frequency layer must keep more frequencies than its kernel (no "empty" merge layer).
        int freqs = config.Nfft / 2;
        for (int i = 0; i < config.Depth; i++)
        {
            Require(freqs > config.KernelSize, "depth (the frequency branch would merge into the time branch)");
            freqs /= config.Stride;
        }

        return config;
    }
}
