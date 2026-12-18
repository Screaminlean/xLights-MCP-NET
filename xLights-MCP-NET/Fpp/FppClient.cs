using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using XLightsMcp.Config;
using XLightsMcp.Tools;

namespace XLightsMcp.Fpp;

/// <summary>
/// Falcon Pi Player REST client, a port of upstream's <c>fpp/client.py</c> and <c>fpp/upload.py</c>, which use httpx.
/// Requests, results and error messages follow httpx: the same URL encoding, no redirects followed, and timeouts that
/// apply to each step (connecting, sending, waiting, reading) rather than to the whole request.
/// </summary>
internal sealed partial class FppClient(FppConfig config, HttpMessageHandler? handler = null)
{
    /// <summary>Uploads use a fixed 60-second timeout, as upstream's do.</summary>
    private const double UploadTimeout = 60.0;

    private static readonly HttpClient SharedClient = CreateClient(null);
    private readonly HttpClient _client = handler is null ? SharedClient : CreateClient(handler);

    private static HttpClient CreateClient(HttpMessageHandler? handler) => new(handler ?? new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = ConnectAsync,
    })
    {
        Timeout = Timeout.InfiniteTimeSpan, // each request carries its own step timeout
    };

    private string HostPort => $"{config.Host}:{config.Port}";

    /// <summary>Upstream <c>get_fpp_status</c>.</summary>
    public async Task<JsonNode?> StatusAsync()
    {
        var status = await GetAsync("/system/status");
        if (ContainsError(status))
        {
            return status;
        }

        return new JsonObject { ["connected"] = true, ["host"] = config.Host, ["status"] = status };
    }

    /// <summary>Upstream <c>list_playlists</c>.</summary>
    public async Task<JsonNode?> PlaylistsAsync()
    {
        var result = await GetAsync("/playlists");
        return ContainsError(result) ? result : new JsonObject { ["playlists"] = result };
    }

    /// <summary>Upstream <c>start_playlist</c>.</summary>
    /// <remarks>
    /// Unlike upstream, a successful reply that isn't JSON counts as success (see <see cref="GetAsync"/>): FPP 10
    /// answers this request without JSON, so upstream reports an error for a playlist that did start.
    /// </remarks>
    public Task<JsonNode?> StartPlaylistAsync(string name, bool repeat) =>
        GetAsync($"/playlist/{name}/start/{(repeat ? "1" : "0")}", acceptText: true);

    /// <summary>Upstream <c>stop_playback</c>.</summary>
    /// <remarks>Like <see cref="StartPlaylistAsync"/>, a successful reply that isn't JSON counts as success.</remarks>
    public Task<JsonNode?> StopAsync() => GetAsync("/playlists/stop", acceptText: true);

    /// <summary>
    /// Upstream <c>_get</c>: the response's JSON, or <c>{"error": ...}</c> when FPP can't be reached or answers with
    /// an error status or something that isn't JSON.
    /// </summary>
    /// <param name="acceptText">
    /// Report a 2xx reply that isn't JSON as <c>{"success": true, "response": text}</c> rather than as an error.
    /// </param>
    private async Task<JsonNode?> GetAsync(string path, bool acceptText = false)
    {
        try
        {
            var body = await SendAsync(HttpMethod.Get, $"/api{path}", null, config.Timeout);
            if (acceptText)
            {
                try
                {
                    return PythonJson.Loads(body);
                }
                catch (PythonJson.DecodeException)
                {
                    return new JsonObject { ["success"] = true, ["response"] = Encoding.UTF8.GetString(body) };
                }
            }

            return ParseJson(body);
        }
        catch (FppException ex) when (ex.Kind == FailureKind.Connect)
        {
            return Error($"Cannot connect to FPP at {HostPort}. Is it on the network?");
        }
        catch (FppException ex) when (ex.Kind == FailureKind.Timeout)
        {
            return Error($"Timeout connecting to FPP at {HostPort}");
        }
        catch (FppException ex)
        {
            return Error(ex.Message);
        }
    }

    /// <summary>
    /// Upstream <c>upload_sequence</c>: posts the .fseq file, then the audio file when one is given and exists.
    /// A failed audio upload is reported beside the successful sequence upload.
    /// </summary>
    public async Task<JsonObject> UploadAsync(string fseqPath, string? audioPath)
    {
        bool windows = OperatingSystem.IsWindows();
        var fseq = PythonPath.Normalize(fseqPath, windows); // upstream doesn't expand ~ here
        if (!File.Exists(fseq) && !Directory.Exists(fseq))
        {
            return Error($"File not found: {fseq}");
        }

        var result = new JsonObject { ["success"] = true };
        var fseqName = Path.GetFileName(fseq);
        try
        {
            await PostFileAsync($"/api/sequence/{fseqName}", fseq);
            result["fseq"] = new JsonObject { ["uploaded"] = true, ["name"] = fseqName };
        }
        catch (FppException ex) when (ex.Kind == FailureKind.Connect)
        {
            return Error($"Cannot connect to FPP at {HostPort}");
        }
        catch (FppException ex)
        {
            return Error($"Failed to upload {fseqName}: {ex.Message}");
        }

        if (!string.IsNullOrEmpty(audioPath))
        {
            var audio = PythonPath.Normalize(audioPath, windows);
            if (File.Exists(audio) || Directory.Exists(audio))
            {
                var audioName = Path.GetFileName(audio);
                try
                {
                    await PostFileAsync($"/api/file/music/{audioName}", audio);
                    result["audio"] = new JsonObject { ["uploaded"] = true, ["name"] = audioName };
                }
                catch (FppException ex)
                {
                    result["audio"] = Error($"Failed to upload audio: {ex.Message}");
                }
            }
        }

        return result;
    }

    private async Task PostFileAsync(string path, string file)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FppException(FailureKind.Other, ex.Message, ex);
        }

        await using (stream)
        {
            await SendAsync(HttpMethod.Post, path, stream, UploadTimeout);
        }
    }

    /// <summary>
    /// Sends one request and returns the body of a 2xx response. The timeout restarts whenever data moves, as
    /// httpx's connect, write and read timeouts do.
    /// </summary>
    private async Task<byte[]> SendAsync(HttpMethod method, string path, Stream? content, double timeoutSeconds)
    {
        Uri uri;
        string displayUrl;
        try
        {
            (uri, displayUrl) = BuildUrl(path);
        }
        catch (FormatException ex)
        {
            throw new FppException(FailureKind.Other, ex.Message, ex);
        }

        var timeout = TimeSpan.FromSeconds(timeoutSeconds);
        using var guard = new CancellationTokenSource(timeout);
        void Progress() => guard.CancelAfter(timeout);

        try
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Options.Set(StepTimeoutKey, new StepTimeout(guard, timeout));
            if (!string.IsNullOrEmpty(config.Username))
            {
                var credentials = Encoding.UTF8.GetBytes($"{config.Username}:{config.Password}");
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(credentials));
            }

            if (content is not null)
            {
                request.Content = new StreamContent(new ProgressStream(content, Progress));
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                request.Content.Headers.ContentLength = content.Length;
            }

            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, guard.Token);
            Progress();
            using var body = new MemoryStream();
            await using (var responseStream = await response.Content.ReadAsStreamAsync(guard.Token))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await responseStream.ReadAsync(buffer, guard.Token)) > 0)
                {
                    body.Write(buffer, 0, read);
                    Progress();
                }
            }

            int status = (int)response.StatusCode;
            if (status is < 200 or > 299)
            {
                throw new FppException(FailureKind.Other, StatusMessage(response, displayUrl));
            }

            return body.ToArray();
        }
        catch (OperationCanceledException ex) when (guard.IsCancellationRequested)
        {
            throw new FppException(FailureKind.Timeout, "timed out", ex);
        }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.TimedOut })
        {
            throw new FppException(FailureKind.Timeout, "timed out", ex);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
            && ex.InnerException is SocketException)
        {
            throw new FppException(FailureKind.Connect, SocketMessage((SocketException)ex.InnerException!), ex);
        }
        catch (HttpRequestException ex)
        {
            throw new FppException(FailureKind.Other, ex.InnerException is SocketException s ? SocketMessage(s) : ex.Message, ex);
        }
        catch (IOException ex)
        {
            throw new FppException(FailureKind.Other, ex.Message, ex);
        }
    }

    private static readonly HttpRequestOptionsKey<StepTimeout> StepTimeoutKey = new("XLightsMcp.Fpp.StepTimeout");

    /// <summary>A request's step timeout: its guard, which connecting pauses, and how long each step may take.</summary>
    private sealed record StepTimeout(CancellationTokenSource Guard, TimeSpan Timeout);

    /// <summary>
    /// Python's <c>socket.create_connection</c>, which httpx uses: tries each address the host resolves to, in order,
    /// each with the full timeout, and fails with the first address's error when none connects. So <c>localhost</c>
    /// still reaches a server listening only on 127.0.0.1 after <c>::1</c> fails.
    /// </summary>
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        context.InitialRequestMessage.Options.TryGetValue(StepTimeoutKey, out var step);
        var timeout = step?.Timeout ?? Timeout.InfiniteTimeSpan;
        step?.Guard.CancelAfter(Timeout.InfiniteTimeSpan); // the guard resumes once connected
        try
        {
            var host = context.DnsEndPoint.Host;
            var addresses = IPAddress.TryParse(host, out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(host, cancellationToken);
            if (addresses.Length == 0)
            {
                throw new SocketException((int)SocketError.HostNotFound);
            }

            Exception? first = null;
            foreach (var address in addresses)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attempt.CancelAfter(timeout);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), attempt.Token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    socket.Dispose();
                    first ??= new SocketException((int)SocketError.TimedOut);
                }
                catch (SocketException ex)
                {
                    socket.Dispose();
                    first ??= ex;
                }
            }

            throw first!;
        }
        finally
        {
            step?.Guard.CancelAfter(timeout);
        }
    }

    /// <summary>
    /// The URL httpx would request for <c>f"http://{host}:{port}{path}"</c>: <c>..</c> segments resolved, characters
    /// outside its safe sets percent-encoded (existing escapes and a bare % kept), anything after <c>?</c> sent as the
    /// query and after <c>#</c> dropped. Also returns the URL as httpx prints it in error messages.
    /// </summary>
    internal (Uri Uri, string Display) BuildUrl(string path)
    {
        var full = $"http://{config.Host}:{config.Port}{path}";
        int bad = full.AsSpan().IndexOfAnyInRange('\0', '\u001f') is var control and >= 0 ? control : full.IndexOf('\u007f');
        if (bad >= 0)
        {
            throw new FormatException(
                $"Invalid non-printable ASCII character in URL, {PythonText.Repr(full[bad].ToString())} at position {bad}.");
        }

        var match = UrlParts().Match(path);
        var rawPath = Quote(NormalizePath(match.Groups["path"].Value), PathSafe);
        var query = match.Groups["query"].Success ? "?" + Quote(match.Groups["query"].Value, QuerySafe) : "";
        var host = config.Host.ToLowerInvariant();
        var authority = config.Port == 80 ? host : $"{host}:{config.Port}";
        var display = $"http://{authority}{rawPath}{query}";
        var uri = new Uri($"http://{host}:{config.Port}{rawPath}{query}",
            new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
        return (uri, display);
    }

    private const string Unreserved = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~";
    private const string PathSafe = "!$%&'()*+,-./0123456789:;=@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_abcdefghijklmnopqrstuvwxyz|~";
    private const string QuerySafe = "!$%&'()*+,-./0123456789:;=?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~";

    /// <summary>httpx's <c>quote</c>: percent-encodes each character outside the safe set as UTF-8.</summary>
    private static string Quote(string s, string safe)
    {
        var sb = new StringBuilder();
        Span<byte> bytes = stackalloc byte[4];
        foreach (var rune in s.EnumerateRunes())
        {
            if (rune.IsAscii && (Unreserved.Contains((char)rune.Value) || safe.Contains((char)rune.Value)))
            {
                sb.Append((char)rune.Value);
                continue;
            }

            int n = rune.EncodeToUtf8(bytes);
            foreach (var b in bytes[..n])
            {
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }

    /// <summary>httpx's <c>normalize_path</c>: drops <c>.</c> segments and resolves <c>..</c> ones.</summary>
    private static string NormalizePath(string path)
    {
        var parts = path.Split('/');
        if (!parts.Contains(".") && !parts.Contains(".."))
        {
            return path;
        }

        var output = new List<string>();
        foreach (var part in parts)
        {
            if (part == "..")
            {
                if (output.Count > 0 && !(output.Count == 1 && output[0] == ""))
                {
                    output.RemoveAt(output.Count - 1);
                }
            }
            else if (part != ".")
            {
                output.Add(part);
            }
        }

        return string.Join("/", output);
    }

    /// <summary>httpx's <c>raise_for_status</c> message.</summary>
    private static string StatusMessage(HttpResponseMessage response, string url)
    {
        int code = (int)response.StatusCode;
        var type = (code / 100) switch
        {
            1 => "Informational response",
            3 => "Redirect response",
            4 => "Client error",
            5 => "Server error",
            _ => "Invalid status code",
        };
        var reason = response.ReasonPhrase ?? "";
        var location = response.Headers.Location is { } l && code is >= 300 and < 400
            ? $"Redirect location: '{l.OriginalString}'\n"
            : "";
        return $"{type} '{code} {reason}' for url '{url}'\n{location}" +
            $"For more information check: https://developer.mozilla.org/en-US/docs/Web/HTTP/Status/{code}";
    }

    /// <summary>How Python prints the socket error httpx reports: <c>[WinError 10061] ...</c> or <c>[Errno 111] ...</c>.</summary>
    private static string SocketMessage(SocketException ex)
    {
        if (ex.SocketErrorCode == SocketError.HostNotFound || ex.SocketErrorCode == SocketError.NoData)
        {
            return OperatingSystem.IsWindows() ? "[Errno 11001] getaddrinfo failed" : "[Errno -2] Name or service not known";
        }

        var message = ex.Message.TrimEnd('.', ' ', '\r', '\n');
        return OperatingSystem.IsWindows() ? $"[WinError {ex.NativeErrorCode}] {message}" : $"[Errno {ex.NativeErrorCode}] {message}";
    }

    /// <summary><c>resp.json()</c>: Python's json.loads, with its error messages.</summary>
    internal static JsonNode? ParseJson(byte[] body)
    {
        try
        {
            return PythonJson.Loads(body);
        }
        catch (PythonJson.DecodeException ex)
        {
            throw new FppException(FailureKind.Other, ex.Message, ex);
        }
    }

    /// <summary>
    /// Python's <c>"error" in result</c> on parsed JSON: a key of an object, an element of a list, a substring of a
    /// string. For numbers, booleans and null, Python raises TypeError, which fails the tool call.
    /// </summary>
    internal static bool ContainsError(JsonNode? node) => node switch
    {
        JsonObject o => o.ContainsKey("error"),
        JsonArray a => a.Any(e => e is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>() == "error"),
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>().Contains("error", StringComparison.Ordinal),
        _ => throw new McpException($"argument of type '{PythonTypeName(node)}' is not iterable"),
    };

    private static string PythonTypeName(JsonNode? node) => node?.GetValueKind() switch
    {
        null or JsonValueKind.Null => "NoneType",
        JsonValueKind.True or JsonValueKind.False => "bool",
        _ when node!.GetValue<object>() is double => "float", // NaN or an overflowed float
        _ => node.ToJsonString().IndexOfAny(['.', 'e', 'E']) >= 0 ? "float" : "int",
    };

    private static JsonObject Error(string message) => new() { ["error"] = message };

    [GeneratedRegex("^(?<path>[^?#]*)(?:\\?(?<query>[^#]*))?(?:#.*)?$", RegexOptions.Singleline)]
    private static partial Regex UrlParts();

    private enum FailureKind { Connect, Timeout, Other }

    private sealed class FppException(FailureKind kind, string message, Exception? inner = null) : Exception(message, inner)
    {
        public FailureKind Kind { get; } = kind;
    }

    /// <summary>Reports each read, so an upload's timeout restarts while data is still being sent.</summary>
    private sealed class ProgressStream(Stream inner, Action progress) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = inner.Read(buffer, offset, count);
            progress();
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = await inner.ReadAsync(buffer, cancellationToken);
            progress();
            return n;
        }
    }
}
