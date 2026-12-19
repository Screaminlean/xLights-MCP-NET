using System.Reflection;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

public sealed class ServerVersionTests
{
    [Theory]
    [InlineData("1.0.0+9b668ad18768d7ec9335c52f731edf505fad7896", "1.0.0")]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("", "0.0.0")]
    [InlineData(null, "0.0.0")]
    public void DropsTheCommitSuffix(string? informational, string expected) =>
        Assert.Equal(expected, ServerVersion.FromInformationalVersion(informational));

    [Fact]
    public void IsTheProjectVersionInThreeParts()
    {
        var assemblyVersion = typeof(ServerVersion).Assembly.GetName().Version!;
        Assert.Equal($"{assemblyVersion.Major}.{assemblyVersion.Minor}.{assemblyVersion.Build}", ServerVersion.Value);
    }
}
