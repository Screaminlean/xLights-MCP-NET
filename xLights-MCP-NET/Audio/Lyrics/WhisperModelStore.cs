using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace XLightsMcp.Audio.Lyrics;

/// <summary>
/// Downloads the Whisper base weights on first use and keeps them in <c>~/.xlights-mcp-net/models/whisper</c>.
/// </summary>
/// <remarks>
/// Upstream's lyrics call <c>whisper.load_model("base")</c>, which downloads OpenAI's <c>base.pt</c>: PyTorch's
/// pickle format, which this port does not read. The Hugging Face repository <c>openai/whisper-base</c> publishes
/// the same weights as safetensors; every tensor equals the one openai-whisper loads from <c>base.pt</c>. This port
/// downloads that file from a fixed revision and checks it (see <see cref="ModelDownloads"/>).
/// </remarks>
internal sealed class WhisperModelStore(string directory, HttpMessageHandler? handler = null, ILogger? logger = null)
{
    /// <summary>The Whisper base weights at revision e37978b9 of huggingface.co/openai/whisper-base.</summary>
    public static readonly ModelFile Base = new(
        "base.safetensors",
        new Uri("https://huggingface.co/openai/whisper-base/resolve/e37978b90ca9030d5170a5c07aadb050351a65bb/model.safetensors"),
        290_403_936,
        "07cadb9f25677c8d50df603e66a98fbd842cce45047139baeb16e6219a1e807b");

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary><c>&lt;config folder&gt;/models/whisper</c>, beside config.json.</summary>
    public static string DefaultDirectory() => Path.Combine(Config.ConfigStore.DefaultDirectory(), "models", "whisper");

    /// <summary>Loads Whisper base, downloading it first if it is not here yet.</summary>
    public WhisperModel LoadBase(CancellationToken cancellationToken = default)
    {
        var model = WhisperModel.Load(GetPath(Base, cancellationToken), WhisperDims.Base);

        // Loading reads each tensor's bytes into a temporary array, 290 MB in all, which would otherwise wait for
        // the GC's next full collection while the song is transcribed.
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
        return model;
    }

    /// <summary>The path of <paramref name="file"/>, checked, downloading it if it is missing or does not match.</summary>
    public string GetPath(ModelFile file, CancellationToken cancellationToken = default) =>
        ModelDownloads.GetPath(directory, file, "lyrics model", handler, _logger, cancellationToken);
}
