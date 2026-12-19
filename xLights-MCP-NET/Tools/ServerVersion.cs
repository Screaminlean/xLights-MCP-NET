using System.Reflection;

namespace XLightsMcp.Tools;

/// <summary>The server's version as set by <c>&lt;Var-Version&gt;</c> in the project file, for example <c>1.0.0</c>.</summary>
internal static class ServerVersion
{
    public static string Value { get; } = FromInformationalVersion(
        typeof(ServerVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>
    /// The SDK appends the commit to the informational version (<c>1.0.0+9b668ad…</c>); that suffix is dropped.
    /// </summary>
    internal static string FromInformationalVersion(string? informational)
    {
        var version = informational?.Split('+')[0].Trim();
        return string.IsNullOrEmpty(version) ? "0.0.0" : version;
    }
}
