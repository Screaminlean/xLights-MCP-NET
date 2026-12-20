using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace XLightsMcp.Audio.Separation;

/// <summary>
/// Downloads the htdemucs weights on first use and keeps them in <c>~/.xlights-mcp-net/models/htdemucs</c>.
/// </summary>
/// <remarks>
/// Demucs 4.1 loads <c>htdemucs</c> from the Hugging Face repository <c>adefossez/HTDemucs</c>: its
/// <c>htdemucs.yaml</c> lists one model, <c>955717e8</c>, whose weights are <c>955717e8.safetensors</c>. This port
/// downloads that file from a fixed revision of the repository and checks it (see <see cref="ModelDownloads"/>).
/// </remarks>
internal sealed class DemucsModelStore(string directory, HttpMessageHandler? handler = null, ILogger? logger = null)
{
    /// <summary>The htdemucs weights at revision cbc8a9b1 of huggingface.co/adefossez/HTDemucs.</summary>
    public static readonly ModelFile HtDemucs = new(
        "955717e8.safetensors",
        new Uri("https://huggingface.co/adefossez/HTDemucs/resolve/cbc8a9b1a87023b7fd74e7b3412e6321c0eab003/955717e8.safetensors"),
        84_025_440,
        "d9fa14133cfcc034a6758923bb3a8ca9f8dfd0b582134643bbf83f72c17576dd");

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary><c>&lt;config folder&gt;/models/htdemucs</c>, beside config.json.</summary>
    public static string DefaultDirectory() => Path.Combine(Config.ConfigStore.DefaultDirectory(), "models", "htdemucs");

    /// <summary>Loads the htdemucs model, downloading it first if it is not here yet.</summary>
    public HtDemucs LoadHtDemucs(CancellationToken cancellationToken = default) =>
        Separation.HtDemucs.Load(GetPath(HtDemucs, cancellationToken));

    /// <summary>The path of <paramref name="file"/>, checked, downloading it if it is missing or does not match.</summary>
    public string GetPath(ModelFile file, CancellationToken cancellationToken = default) =>
        ModelDownloads.GetPath(directory, file, "stem separation model", handler, _logger, cancellationToken);
}
