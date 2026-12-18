using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

/// <summary>Expected values are what Python's pathlib returns for <c>str(PureWindowsPath(p))</c> / <c>str(PurePosixPath(p))</c>.</summary>
public class PathTests
{
    [Theory]
    [InlineData("C:/Music//song.mp3", @"C:\Music\song.mp3")]
    [InlineData(@"C:\Music\.\a\..\song.mp3", @"C:\Music\a\..\song.mp3")]
    [InlineData("music/./song.mp3", @"music\song.mp3")]
    [InlineData("C:song.mp3", "C:song.mp3")]
    [InlineData(@"\\server\share//x/song.mp3", @"\\server\share\x\song.mp3")]
    [InlineData("/Music/song.mp3", @"\Music\song.mp3")]
    [InlineData(@"C:\Music\", @"C:\Music")]
    [InlineData("", ".")]
    public void Windows_paths_normalise_like_pathlib(string input, string expected)
    {
        Assert.Equal(expected, AudioTools.NormalizePath(input, windows: true));
    }

    [Theory]
    [InlineData("/home//u/./song.mp3", "/home/u/song.mp3")]
    [InlineData("//x/y", "//x/y")]
    [InlineData("///x", "/x")]
    [InlineData("a/b/", "a/b")]
    public void Posix_paths_normalise_like_pathlib(string input, string expected)
    {
        Assert.Equal(expected, AudioTools.NormalizePath(input, windows: false));
    }

    [Fact]
    public void Tilde_expands_to_the_home_folder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var expected = AudioTools.NormalizePath(Path.Combine(home, "Music", "song.mp3"), OperatingSystem.IsWindows());

        Assert.Equal(expected, AudioTools.ExpandPath("~/Music/song.mp3"));
        Assert.Equal(AudioTools.NormalizePath(home, OperatingSystem.IsWindows()), AudioTools.ExpandPath("~"));
    }
}
