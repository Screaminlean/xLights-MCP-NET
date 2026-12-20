using XLightsMcp.Config;

namespace XLightsMcp.Audio.Tests;

public sealed class ConfigStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"xlights-mcp-config-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void SavedConfigIsPrivateToTheUser()
    {
        Directory.CreateDirectory(_root);
        var folder = Path.Combine(_root, "config");
        var store = new ConfigStore(folder, detectionRoots: []);
        store.Update(c => c.Fpp.Password = "secret");

        Assert.Contains("\"password\": \"secret\"", File.ReadAllText(store.ConfigPath));
        Assert.Equal([store.ConfigPath], Directory.GetFiles(folder));
        if (OperatingSystem.IsWindows())
        {
            return; // upstream changes permissions only on POSIX systems
        }

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.ConfigPath));

        // An existing folder is made private too.
        File.SetUnixFileMode(folder, (UnixFileMode)0b111_101_101);
        store.Update(c => c.Fpp.Port = 8080);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
    }
}
