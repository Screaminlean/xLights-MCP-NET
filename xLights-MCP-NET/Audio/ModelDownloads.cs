using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace XLightsMcp.Audio;

/// <summary>A model file to download: where from, and the size and SHA-256 it must have.</summary>
internal sealed record ModelFile(string FileName, Uri Source, long Size, string Sha256);

/// <summary>
/// Downloads model files on first use and checks them, for the stem separation and lyrics model stores.
/// </summary>
/// <remarks>
/// Each file comes from a fixed revision of its repository, and its size and SHA-256 are checked, so a changed or
/// damaged download is never used. The file is written beside its final name and moved into place once checked.
/// A file already on disk is checked once per run and downloaded again if it does not match.
/// </remarks>
internal static class ModelDownloads
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly HashSet<string> Verified = [];

    /// <summary>The path of <paramref name="file"/> in <paramref name="directory"/>, checked, downloading it if it is missing or does not match.</summary>
    /// <param name="what">What the model is for, for the log, such as "stem separation model".</param>
    public static string GetPath(string directory, ModelFile file, string what, HttpMessageHandler? handler, ILogger logger,
        CancellationToken cancellationToken)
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

                logger.LogWarning("The saved {What} {Path} is damaged; downloading it again", what, path);
            }

            Download(directory, file, path, what, handler, logger, cancellationToken);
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

    private static void Download(string directory, ModelFile file, string path, string what, HttpMessageHandler? handler,
        ILogger logger, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        logger.LogInformation("Downloading the {What} ({Size} MB) from {Source}", what, file.Size / 1_000_000, file.Source);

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
            logger.LogInformation("Saved the {What} to {Path}", what, path);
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
