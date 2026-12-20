using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace XLightsMcp.Audio.Separation;

/// <summary>A model file to download: where from, and the size and SHA-256 it must have.</summary>
internal sealed record ModelFile(string FileName, Uri Source, long Size, string Sha256);

/// <summary>
/// Downloads the htdemucs weights on first use and keeps them in <c>~/.xlights-mcp-net/models/htdemucs</c>.
/// </summary>
/// <remarks>
/// Demucs 4.1 loads <c>htdemucs</c> from the Hugging Face repository <c>adefossez/HTDemucs</c>: its
/// <c>htdemucs.yaml</c> lists one model, <c>955717e8</c>, whose weights are <c>955717e8.safetensors</c>. This port
/// downloads that file from a fixed revision of the repository and checks its size and SHA-256, so a changed or
/// damaged download is never used. The file is written beside its final name and moved into place once checked.
/// </remarks>
internal sealed class DemucsModelStore(string directory, HttpMessageHandler? handler = null, ILogger? logger = null)
{
    /// <summary>The htdemucs weights at revision cbc8a9b1 of huggingface.co/adefossez/HTDemucs.</summary>
    public static readonly ModelFile HtDemucs = new(
        "955717e8.safetensors",
        new Uri("https://huggingface.co/adefossez/HTDemucs/resolve/cbc8a9b1a87023b7fd74e7b3412e6321c0eab003/955717e8.safetensors"),
        84_025_440,
        "d9fa14133cfcc034a6758923bb3a8ca9f8dfd0b582134643bbf83f72c17576dd");

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly HashSet<string> Verified = [];

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary><c>&lt;config folder&gt;/models/htdemucs</c>, beside config.json.</summary>
    public static string DefaultDirectory() => Path.Combine(Config.ConfigStore.DefaultDirectory(), "models", "htdemucs");

    /// <summary>Loads the htdemucs model, downloading it first if it is not here yet.</summary>
    public HtDemucs LoadHtDemucs(CancellationToken cancellationToken = default) =>
        Separation.HtDemucs.Load(GetPath(HtDemucs, cancellationToken));

    /// <summary>The path of <paramref name="file"/>, checked, downloading it if it is missing or does not match.</summary>
    public string GetPath(ModelFile file, CancellationToken cancellationToken = default)
    {
        string path = Path.Combine(directory, file.FileName);
        Gate.Wait(cancellationToken);
        try
        {
            if (Verified.Contains(path) && File.Exists(path))
            {
                return path;
            }

            if (File.Exists(path))
            {
                if (Matches(path, file))
                {
                    Verified.Add(path);
                    return path;
                }

                _logger.LogWarning("The saved model {Path} is damaged; downloading it again", path);
            }

            Download(file, path, cancellationToken);
            Verified.Add(path);
            return path;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static bool Matches(string path, ModelFile file)
    {
        if (new FileInfo(path).Length != file.Size)
        {
            return false;
        }

        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream)) == file.Sha256;
    }

    private void Download(ModelFile file, string path, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        _logger.LogInformation("Downloading the stem separation model ({Size} MB) from {Source}", file.Size / 1_000_000, file.Source);

        string partial = path + $".{Guid.NewGuid():N}.part";
        try
        {
            using var client = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: handler is null)
            {
                Timeout = TimeSpan.FromMinutes(30),
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"xLights-MCP-NET/{Tools.ServerVersion.Value}");
            using var response = client.Send(new HttpRequestMessage(HttpMethod.Get, file.Source), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            using (var input = response.Content.ReadAsStream(cancellationToken))
            using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[1 << 16];
                long total = 0;
                int read;
                while ((read = input.Read(buffer)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    total += read;
                    if (total > file.Size)
                    {
                        throw new InvalidDataException($"The downloaded model is larger than the expected {file.Size} bytes.");
                    }

                    hash.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                }

                if (total != file.Size)
                {
                    throw new InvalidDataException($"The downloaded model is {total} bytes, not the expected {file.Size}.");
                }

                if (Convert.ToHexStringLower(hash.GetHashAndReset()) != file.Sha256)
                {
                    throw new InvalidDataException("The downloaded model's SHA-256 does not match the expected one.");
                }
            }

            File.Move(partial, path, overwrite: true);
            _logger.LogInformation("Saved the stem separation model to {Path}", path);
        }
        finally
        {
            if (File.Exists(partial))
            {
                File.Delete(partial);
            }
        }
    }
}
