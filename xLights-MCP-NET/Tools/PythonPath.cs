namespace XLightsMcp.Tools;

/// <summary>
/// Path handling that matches upstream's Python <c>pathlib</c>, so tools accept and report paths the same way.
/// </summary>
internal static class PythonPath
{
    /// <summary>
    /// Equivalent of Python's <c>str(Path(path).expanduser())</c>, which upstream reports as <c>file_path</c>:
    /// a leading <c>~</c> becomes the home folder, then the path is normalised as <see cref="Normalize"/> does.
    /// </summary>
    public static string Expand(string path)
    {
        if (path == "~" || path.StartsWith("~/") || path.StartsWith(@"~\"))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            path = Path.Combine(home, path.Length > 2 ? path[2..] : string.Empty);
        }

        return Normalize(path, OperatingSystem.IsWindows());
    }

    /// <summary>
    /// pathlib's normalisation: on Windows <c>/</c> becomes <c>\</c>; repeated separators collapse; <c>.</c> segments
    /// and a trailing separator are dropped. Like pathlib, <c>..</c> is kept and relative paths stay relative.
    /// </summary>
    public static string Normalize(string path, bool windows)
    {
        if (path.Length == 0)
        {
            return ".";
        }

        char sep = windows ? '\\' : '/';
        if (windows)
        {
            path = path.Replace('/', '\\');
        }

        string anchor;
        string rest;
        if (windows && path.StartsWith(@"\\") && !path.StartsWith(@"\\\"))
        {
            // UNC: \\server\share is the anchor, and pathlib writes it with a trailing separator.
            var unc = path[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (unc.Length >= 2)
            {
                anchor = $@"\\{unc[0]}\{unc[1]}\";
                return anchor + string.Join(sep, unc.Skip(2).Where(p => p != "."));
            }

            anchor = @"\";
            rest = path;
        }
        else if (windows && path.Length >= 2 && path[1] == ':')
        {
            rest = path[2..];
            anchor = path[..2] + (rest.StartsWith('\\') ? @"\" : "");
        }
        else if (!windows && path.StartsWith("//") && !path.StartsWith("///"))
        {
            anchor = "//"; // POSIX keeps exactly two leading slashes
            rest = path;
        }
        else
        {
            anchor = path[0] == sep ? sep.ToString() : "";
            rest = path;
        }

        var parts = rest.Split(sep, StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".");
        var result = anchor + string.Join(sep, parts);
        return result.Length == 0 ? "." : result;
    }

    /// <summary>
    /// Like <c>Path(path).expanduser().resolve()</c>: expanded, made absolute against the current directory, with
    /// <c>..</c> collapsed. A symbolic link or junction at the final component is followed to its target.
    /// </summary>
    public static string Resolve(string path)
    {
        var full = Path.GetFullPath(Expand(path));
        try
        {
            var info = new DirectoryInfo(full);
            if (info.Exists && info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                full = target.FullName;
            }
        }
        catch (IOException)
        {
            // An unreadable link keeps the unresolved path, as pathlib's non-strict resolve does.
        }

        return Path.TrimEndingDirectorySeparator(full); // keeps a bare root such as C:\
    }
}
