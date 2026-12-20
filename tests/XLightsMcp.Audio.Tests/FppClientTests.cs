using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using XLightsMcp.Config;
using XLightsMcp.Fpp;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// FppClient against a fake handler. Expected texts are what upstream's httpx client produces; the full comparison
/// against upstream with live fake servers was run separately.
/// </summary>
public sealed class FppClientTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.OriginalString}");
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static FppConfig Config(string host = "fpp.local", int port = 80) => new() { Host = host, Port = port, Timeout = 5 };

    [Theory]
    [InlineData("/api/playlist/Main Show/start/1", "/api/playlist/Main%20Show/start/1")]
    [InlineData("/api/playlist/a/../b/start/0", "/api/playlist/b/start/0")]
    [InlineData("/api/playlist/x?y z#f/start/0", "/api/playlist/x?y%20z")]
    [InlineData("/api/playlist/100%41%zz/start/0", "/api/playlist/100%41%zz/start/0")]
    [InlineData("/api/playlist/\u00e9t\u00e9/start/0", "/api/playlist/%C3%A9t%C3%A9/start/0")]
    [InlineData("/api/playlist/\"<>\\^`{|}/start/0", "/api/playlist/%22%3C%3E\\^%60%7B|%7D/start/0")]
    public void BuildsUrlsAsHttpx(string path, string expected)
    {
        var (uri, display) = new FppClient(Config("FPP.Local", 8080)).BuildUrl(path);
        Assert.Equal("http://fpp.local:8080" + expected, display);
        Assert.Equal(display, uri.OriginalString);
    }

    [Fact]
    public void DisplayUrlDropsDefaultPort() =>
        Assert.Equal("http://fpp.local/api/x", new FppClient(Config()).BuildUrl("/api/x").Display);

    [Fact]
    public void RejectsNonPrintableCharacters()
    {
        var ex = Assert.Throws<FormatException>(() => new FppClient(Config()).BuildUrl("/api/playlist/tab\there"));
        Assert.Equal("Invalid non-printable ASCII character in URL, '\\t' at position 36.", ex.Message);
    }

    [Fact]
    public async Task StatusWrapsReply()
    {
        var handler = new FakeHandler(_ => Reply(HttpStatusCode.OK, """{"fppd": "running"}"""));
        var result = await new FppClient(Config(), handler).StatusAsync();
        Assert.Equal("""{"connected":true,"host":"fpp.local","status":{"fppd":"running"}}""", result!.ToJsonString());
        Assert.Equal(["GET http://fpp.local:80/api/system/status"], handler.Requests);
    }

    [Fact]
    public async Task ErrorStatusIsReportedAsHttpxWordsIt()
    {
        var handler = new FakeHandler(_ => Reply(HttpStatusCode.NotFound, "nope"));
        var result = await new FppClient(Config(), handler).StopAsync();
        Assert.Equal(
            "Client error '404 Not Found' for url 'http://fpp.local/api/playlists/stop'\n" +
            "For more information check: https://developer.mozilla.org/en-US/docs/Web/HTTP/Status/404",
            result!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task RedirectIsNotFollowed()
    {
        var handler = new FakeHandler(_ =>
        {
            var response = Reply(HttpStatusCode.Found, "");
            response.Headers.Location = new Uri("/elsewhere", UriKind.Relative);
            return response;
        });
        var result = await new FppClient(Config(), handler).StopAsync();
        Assert.Equal(
            "Redirect response '302 Found' for url 'http://fpp.local/api/playlists/stop'\n" +
            "Redirect location: '/elsewhere'\n" +
            "For more information check: https://developer.mozilla.org/en-US/docs/Web/HTTP/Status/302",
            result!["error"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("Playlist started")]
    [InlineData("<html>")]
    public async Task AReplyThatIsNotJsonIsReportedAsText(string body)
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        var client = new FppClient(Config(), handler);
        var expected = new JsonObject { ["success"] = true, ["response"] = body }.ToJsonString();
        Assert.Equal(expected, (await client.StartPlaylistAsync("Xmas26", false))!.ToJsonString());
        Assert.Equal(expected, (await client.StopAsync())!.ToJsonString());
        Assert.Equal(new JsonObject { ["playlists"] = JsonNode.Parse(expected) }.ToJsonString(),
            (await client.PlaylistsAsync())!.ToJsonString());
        Assert.Equal(
            new JsonObject { ["connected"] = true, ["host"] = "fpp.local", ["status"] = JsonNode.Parse(expected) }.ToJsonString(),
            (await client.StatusAsync())!.ToJsonString());
    }

    [Theory]
    [InlineData("Xmas26", "/api/playlist/Xmas26/start/0")]
    [InlineData("Main Show", "/api/playlist/Main%20Show/start/0")]
    [InlineData("a/../b", "/api/playlist/a%2F..%2Fb/start/0")]
    [InlineData("x?y#z", "/api/playlist/x%3Fy%23z/start/0")]
    [InlineData("100%", "/api/playlist/100%25/start/0")]
    [InlineData("\u00e9t\u00e9~_-.", "/api/playlist/%C3%A9t%C3%A9~_-./start/0")]
    [InlineData(".", "/api/playlist/%2E/start/0")]
    [InlineData("..", "/api/playlist/%2E%2E/start/0")]
    [InlineData("...", "/api/playlist/.../start/0")]
    public async Task PlaylistNameStaysInOnePathSegment(string name, string expected)
    {
        var handler = new FakeHandler(_ => Reply(HttpStatusCode.OK, "{}"));
        await new FppClient(Config(), handler).StartPlaylistAsync(name, false);
        Assert.Equal([$"GET http://fpp.local:80{expected}"], handler.Requests);
    }

    [Fact]
    public async Task RefusedConnectionIsReportedAsUnreachable()
    {
        var handler = new FakeHandler(_ => throw new HttpRequestException(
            HttpRequestError.ConnectionError, "refused", new SocketException((int)SocketError.ConnectionRefused)));
        var result = await new FppClient(Config(), handler).StatusAsync();
        Assert.Equal("Cannot connect to FPP at fpp.local:80. Is it on the network?", result!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task SendsBasicAuthWhenUsernameIsSet()
    {
        string? auth = null;
        var handler = new FakeHandler(r =>
        {
            auth = r.Headers.Authorization?.ToString();
            return Reply(HttpStatusCode.OK, "[]");
        });
        var config = new FppConfig { Host = "fpp.local", Username = "admin", Password = "s\u00e9cret" };
        await new FppClient(config, handler).PlaylistsAsync();
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:s\u00e9cret")), auth);
    }

    [Fact]
    public async Task SendsNoAuthByDefault()
    {
        bool sawAuth = true;
        var handler = new FakeHandler(r =>
        {
            sawAuth = r.Headers.Authorization is not null;
            return Reply(HttpStatusCode.OK, "[]");
        });
        await new FppClient(Config(), handler).PlaylistsAsync();
        Assert.False(sawAuth);
    }

    [Fact]
    public void UnsetCredentialsAreWrittenAsNull()
    {
        var json = JsonSerializer.Serialize(new ServerConfig().Fpp, ConfigJsonContext.Default.FppConfig);
        Assert.Contains("\"username\": null", json);
        Assert.Contains("\"password\": null", json);
    }

    [Theory]
    [InlineData("""{"error": "x"}""", true)]
    [InlineData("""{"status": "error"}""", false)]
    [InlineData("""["a", "error"]""", true)]
    [InlineData("""[{"error": 1}]""", false)]
    [InlineData("\"an error occurred\"", true)]
    [InlineData("\"fine\"", false)]
    public void ContainsErrorFollowsPythonsIn(string json, bool expected) =>
        Assert.Equal(expected, FppClient.ContainsError(JsonNode.Parse(json)));

    [Theory]
    [InlineData("5", "int")]
    [InlineData("1.5", "float")]
    [InlineData("1e3", "float")]
    [InlineData("true", "bool")]
    [InlineData("null", "NoneType")]
    public void ContainsErrorOnScalarsFailsAsPythonDoes(string json, string type)
    {
        var ex = Assert.Throws<McpException>(() => FppClient.ContainsError(JsonNode.Parse(json)));
        Assert.Equal($"argument of type '{type}' is not iterable", ex.Message);
    }

    /// <summary>
    /// "localhost" resolves to ::1 first; with the server only on 127.0.0.1, connecting moves on to the next
    /// address, as Python's socket.create_connection does.
    /// </summary>
    [Fact]
    public async Task ConnectTriesEachResolvedAddress()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var serve = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var buffer = new byte[4096];
                var request = new StringBuilder();
                while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    int n = await stream.ReadAsync(buffer);
                    if (n == 0)
                    {
                        break;
                    }

                    request.Append(Encoding.ASCII.GetString(buffer, 0, n));
                }

                const string body = """[{"name": "Main"}]""";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
            });

            var config = new FppConfig { Host = "LOCALHOST", Port = port, Timeout = 5 };
            var result = await new FppClient(config).PlaylistsAsync();
            Assert.Equal("""{"playlists":[{"name":"Main"}]}""", result!.ToJsonString());
            await serve;
        }
        finally
        {
            listener.Stop();
        }
    }
}
