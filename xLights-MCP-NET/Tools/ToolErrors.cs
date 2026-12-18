using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace XLightsMcp.Tools;

/// <summary>
/// Words tool errors the way the Python server's MCP framework does:
/// <c>Error executing tool {name}: {message}</c>, in place of the C# SDK's
/// <c>An error occurred invoking '{name}': {message}</c>.
/// </summary>
internal static class ToolErrors
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, cancellationToken) =>
        {
            var name = context.Params?.Name ?? "";
            CallToolResult result;
            try
            {
                result = await next(context, cancellationToken);
            }
            catch (McpException ex) when (ex is not McpProtocolException)
            {
                return ErrorResult(name, ex.Message);
            }

            if (result.IsError == true && result.Content is [TextContentBlock text])
            {
                var sdkPrefix = $"An error occurred invoking '{name}': ";
                if (text.Text.StartsWith(sdkPrefix, StringComparison.Ordinal))
                    return ErrorResult(name, text.Text[sdkPrefix.Length..]);
            }

            return result;
        };

    public static string Format(string toolName, string message) =>
        $"Error executing tool {toolName}: {message}";

    private static CallToolResult ErrorResult(string name, string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = Format(name, message) }],
    };
}
