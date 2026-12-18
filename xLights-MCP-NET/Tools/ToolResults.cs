using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace XLightsMcp.Tools;

/// <summary>
/// Makes tool results read exactly as the Python server's do. Results are re-rendered as its MCP framework (FastMCP)
/// renders them (see <see cref="PythonOutput"/>), and errors are worded <c>Error executing tool {name}: {message}</c>
/// in place of the C# SDK's <c>An error occurred invoking '{name}': {message}</c>.
/// </summary>
internal static class ToolResults
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, cancellationToken) =>
        {
            var name = context.Params?.Name ?? "";
            try
            {
                var result = await next(context, cancellationToken);
                if (result.Content is not [TextContentBlock text] || result.StructuredContent is not null)
                {
                    return result;
                }

                if (result.IsError == true)
                {
                    var sdkPrefix = $"An error occurred invoking '{name}': ";
                    return text.Text.StartsWith(sdkPrefix, StringComparison.Ordinal)
                        ? ErrorResult(name, text.Text[sdkPrefix.Length..])
                        : result;
                }

                // The tool's JSON, written with PythonOutput.SerializerOptions, read back and rendered as FastMCP would.
                return new CallToolResult { Content = PythonOutput.Content(PythonJson.Loads(text.Text)) };
            }
            catch (McpException ex) when (ex is not McpProtocolException)
            {
                return ErrorResult(name, ex.Message);
            }
        };

    public static string Format(string toolName, string message) =>
        $"Error executing tool {toolName}: {message}";

    private static CallToolResult ErrorResult(string name, string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = Format(name, message) }],
    };
}
