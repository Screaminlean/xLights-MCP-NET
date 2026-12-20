using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using XLightsMcp.Audio.Caching;
using XLightsMcp.Config;
using XLightsMcp.Tools;

// namespace XLightsMcp;

var builder = Host.CreateApplicationBuilder(args);

// Configure all logs to go to stderr (stdout is used for the MCP protocol messages).
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

// Settings and show folders live in ~/.xlights-mcp-net/config.json (XLIGHTS_MCP_NET_CONFIG_DIR overrides the folder).
builder.Services.AddSingleton(sp => new ConfigStore(
    ConfigStore.DefaultDirectory(), logger: sp.GetRequiredService<ILogger<ConfigStore>>()));

// Analysis results are cached on disk, keyed by the audio file's contents.
builder.Services.AddSingleton(sp =>
{
    var logger = sp.GetRequiredService<ILogger<AnalysisCache>>();
    string? configured = null;
    try
    {
        configured = sp.GetRequiredService<ConfigStore>().Current.Audio.CacheDir;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
    {
        // A broken config.json shouldn't stop audio analysis; the default cache folder still works.
        logger.LogWarning(ex, "Cannot read config.json; using the default cache folder");
    }

    return new AnalysisCache(AnalysisCache.ResolveDirectory(configured), logger);
});

// The stem separation model is downloaded on first use to ~/.xlights-mcp-net/models/htdemucs.
builder.Services.AddSingleton(sp => new XLightsMcp.Audio.Separation.DemucsModelStore(
    XLightsMcp.Audio.Separation.DemucsModelStore.DefaultDirectory(),
    logger: sp.GetRequiredService<ILogger<XLightsMcp.Audio.Separation.DemucsModelStore>>()));

// The lyrics model (Whisper base) is downloaded on first use to ~/.xlights-mcp-net/models/whisper.
builder.Services.AddSingleton(sp => new XLightsMcp.Audio.Lyrics.WhisperModelStore(
    XLightsMcp.Audio.Lyrics.WhisperModelStore.DefaultDirectory(),
    logger: sp.GetRequiredService<ILogger<XLightsMcp.Audio.Lyrics.WhisperModelStore>>()));

// Add the MCP services: the transport to use (stdio) and the tools to register.
// The SDK would report the four-part assembly version (1.0.0.0); clients see <Var-Version> instead.
builder.Services
    .AddMcpServer(options => options.ServerInfo = new Implementation { Name = "xLights-MCP-NET", Version = ServerVersion.Value })
    .WithStdioServerTransport()
    .WithRequestFilters(filters => filters.AddCallToolFilter(ToolResults.Filter))
    .WithTools<ShowTools>(PythonOutput.SerializerOptions)
    .WithTools<SequenceTools>(PythonOutput.SerializerOptions)
    .WithTools<FppTools>(PythonOutput.SerializerOptions)
    .WithTools<AudioTools>(PythonOutput.SerializerOptions);

await builder.Build().RunAsync();
