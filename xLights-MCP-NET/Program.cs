using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XLightsMcp.Audio.Caching;
using XLightsMcp.Tools;

// namespace XLightsMcp;

var builder = Host.CreateApplicationBuilder(args);

// Configure all logs to go to stderr (stdout is used for the MCP protocol messages).
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

// Analysis results are cached on disk, keyed by the audio file's contents.
builder.Services.AddSingleton(sp => new AnalysisCache(
    AnalysisCache.DefaultDirectory(), sp.GetRequiredService<ILogger<AnalysisCache>>()));

// Add the MCP services: the transport to use (stdio) and the tools to register.
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<AudioTools>();

await builder.Build().RunAsync();
