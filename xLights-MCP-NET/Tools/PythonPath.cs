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

    /// <summary>
    /// pathlib's <c>Path(left) / right</c>: a <paramref name="right"/> with a drive or a root replaces the left side,
    /// except that on Windows a rooted path without a drive keeps the left side's drive.
    /// </summary>
    public static string Join(string left, string right, bool windows)
    {
        var l = Normalize(left, windows);
        var r = Normalize(right, windows);
        char sep = windows ? '\\' : '/';
        if (windows)
        {
            var rightDrive = WindowsDrive(r);
            if (rightDrive.Length > 0)
            {
                var rest = r[rightDrive.Length..];
                var leftDrive = WindowsDrive(l);
                if (rest.StartsWith('\\') || !string.Equals(rightDrive, leftDrive, StringComparison.OrdinalIgnoreCase))
                {
                    return r;
                }

                // ntpath.join: a drive-relative path on the same drive continues the left one, in the right one's case.
                var continued = rightDrive + l[leftDrive.Length..];
                return rest.Length == 0 ? continued : continued.Length == rightDrive.Length || continued.EndsWith('\\') ? continued + rest : continued + '\\' + rest;
            }

            if (r.StartsWith('\\'))
            {
                var drive = l.StartsWith(@"\\") ? l[..Math.Max(0, l.IndexOf('\\', l.IndexOf('\\', 2) + 1))]
                    : l.Length >= 2 && l[1] == ':' ? l[..2] : "";
                return drive + r;
            }
        }
        else if (r.StartsWith('/'))
        {
            return r;
        }

        if (r == ".")
        {
            return l;
        }

        return l == "." ? r : l.EndsWith(sep) ? l + r : l + sep + r;
    }

    public static string Join(string left, string right) => Join(left, right, OperatingSystem.IsWindows());

    /// <summary>The drive of a normalized Windows path: <c>C:</c>, <c>\\server\share</c>, or empty.</summary>
    private static string WindowsDrive(string path)
    {
        if (path.Length >= 2 && path[1] == ':')
        {
            return path[..2];
        }

        if (path.StartsWith(@"\\"))
        {
            int share = path.IndexOf('\\', 2);
            int end = share < 0 ? -1 : path.IndexOf('\\', share + 1);
            return end < 0 ? path : path[..end];
        }

        return "";
    }

    /// <summary>pathlib's <c>.stem</c>: the final component without its last suffix (a leading dot isn't one).</summary>
    public static string Stem(string path)
    {
        var name = Path.GetFileName(path);
        int dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[..dot] : name;
    }

    /// <summary>
    /// <c>PurePosixPath(path).parts</c>: the root (<c>/</c>, or exactly <c>//</c>) if any, then the components without
    /// empty or <c>.</c> ones.
    /// </summary>
    public static List<string> PosixParts(string path)
    {
        var parts = new List<string>();
        if (path.StartsWith("//") && !path.StartsWith("///"))
        {
            parts.Add("//");
        }
        else if (path.StartsWith('/'))
        {
            parts.Add("/");
        }

        parts.AddRange(path.Split('/').Where(p => p.Length > 0 && p != "."));
        return parts;
    }

    /// <summary><c>PurePosixPath(path).name</c>: the last component, or empty when there is only a root or nothing.</summary>
    public static string PosixName(string path)
    {
        var parts = PosixParts(path);
        return parts.Count == 0 || parts[^1].StartsWith('/') ? "" : parts[^1];
    }

    /// <summary>
    /// <c>Path(path).name</c>: the last component, or empty when there is only an anchor (drive, root, UNC share) or
    /// nothing. On Windows both slashes separate components.
    /// </summary>
    public static string Name(string path, bool windows)
    {
        if (!windows)
        {
            return PosixName(path);
        }

        var normalized = Normalize(path, windows: true);
        if (normalized == ".")
        {
            return "";
        }

        string rest = normalized;
        if (normalized.StartsWith(@"\\"))
        {
            // \\server\share\ is the anchor.
            var parts = normalized[2..].Split('\\');
            rest = parts.Length > 2 ? string.Join('\\', parts.Skip(2)) : "";
        }
        else if (normalized.Length >= 2 && normalized[1] == ':')
        {
            rest = normalized[2..];
        }

        rest = rest.TrimStart('\\');
        return rest.Length == 0 ? "" : rest[(rest.LastIndexOf('\\') + 1)..];
    }

    public static string Name(string path) => Name(path, OperatingSystem.IsWindows());

    /// <summary>
    /// Python 3.13's <c>Path(folder).glob(pattern)</c> for a pattern without <c>**</c>: the paths of the entries
    /// that match, component by component. A component with <c>*</c>, <c>?</c> or <c>[</c> is matched against the
    /// folder's entries (hidden ones too; case-insensitively on Windows); any other component is taken as it is, and a
    /// final one must exist. Folders that can't be read give no matches. An absolute pattern raises, as pathlib does.
    /// </summary>
    public static List<string> Glob(string folder, string pattern, bool windows)
    {
        var normalized = Normalize(pattern, windows);
        bool anchored = windows
            ? normalized.StartsWith('\\') || (normalized.Length >= 2 && normalized[1] == ':')
            : normalized.StartsWith('/');
        if (anchored)
        {
            throw new NotSupportedException("Non-relative patterns are unsupported");
        }

        var parts = normalized == "." ? [] : normalized.Split(windows ? '\\' : '/');
        var paths = new List<string> { folder };
        for (int i = 0; i < parts.Length; i++)
        {
            bool last = i == parts.Length - 1;
            var part = parts[i];
            if (part.IndexOfAny(['*', '?', '[']) < 0)
            {
                paths = [.. paths.Select(p => Join(p, part, windows))];
                if (last)
                {
                    paths = [.. paths.Where(p => File.Exists(p) || Directory.Exists(p))];
                }

                continue;
            }

            var regex = new System.Text.RegularExpressions.Regex(GlobComponentRegex(part),
                System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant
                | (windows ? System.Text.RegularExpressions.RegexOptions.IgnoreCase : 0));
            var next = new List<string>();
            foreach (var parent in paths)
            {
                IEnumerable<FileSystemInfo> entries;
                try
                {
                    entries = new DirectoryInfo(parent).EnumerateFileSystemInfos().ToList();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    continue;
                }

                foreach (var entry in entries)
                {
                    if (regex.IsMatch(entry.Name) && (last || Directory.Exists(entry.FullName)))
                    {
                        next.Add(Join(parent, entry.Name, windows));
                    }
                }
            }

            paths = next;
        }

        return paths;
    }

    public static List<string> Glob(string folder, string pattern) => Glob(folder, pattern, OperatingSystem.IsWindows());

    /// <summary>One pattern component as a whole-name regex, by the rules of Python's <c>fnmatch</c>.</summary>
    private static string GlobComponentRegex(string pattern)
    {
        var sb = new System.Text.StringBuilder("^(?:");
        int i = 0, n = pattern.Length;
        while (i < n)
        {
            char c = pattern[i++];
            if (c == '*')
            {
                sb.Append(".*");
            }
            else if (c == '?')
            {
                sb.Append('.');
            }
            else if (c == '[')
            {
                int j = i;
                if (j < n && pattern[j] == '!')
                {
                    j++;
                }

                if (j < n && pattern[j] == ']')
                {
                    j++;
                }

                while (j < n && pattern[j] != ']')
                {
                    j++;
                }

                if (j >= n)
                {
                    sb.Append(@"\[");
                    continue;
                }

                var stuff = pattern[i..j].Replace("\\", "\\\\").Replace("[", "\\[");
                i = j + 1;
                if (stuff.Length == 0)
                {
                    sb.Append("(?!)");
                }
                else if (stuff == "!")
                {
                    sb.Append('.');
                }
                else
                {
                    stuff = stuff[0] == '!' ? "^" + stuff[1..] : stuff[0] == '^' ? "\\" + stuff : stuff;
                    sb.Append('[').Append(stuff).Append(']');
                }
            }
            else
            {
                sb.Append(System.Text.RegularExpressions.Regex.Escape(c.ToString()));
            }
        }

        return sb.Append(@")\z").ToString();
    }

    /// <summary>
    /// Python 3.13's <c>suffix</c> of a final component: from the last dot, unless the dot is the first or the last
    /// character.
    /// </summary>
    public static string Suffix(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[dot..] : "";
    }

    /// <summary>
    /// Like <c>Path(path).resolve()</c> for a path that may not exist yet: made absolute with <c>..</c> collapsed, and
    /// every existing component that is a symbolic link or junction replaced by its final target.
    /// </summary>
    public static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                if (info.Exists && info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                {
                    current = Path.GetFullPath(target.FullName);
                }
            }
            catch (IOException)
            {
                // An unreadable link keeps the unresolved path, as pathlib's non-strict resolve does.
            }
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    /// <summary>
    /// pathlib's sort order: compare the components one by one, by code point, lower-cased on Windows.
    /// </summary>
    public static int Compare(string a, string b, bool windows)
    {
        char sep = windows ? '\\' : '/';
        var x = (windows ? a.ToLowerInvariant() : a).Split(sep);
        var y = (windows ? b.ToLowerInvariant() : b).Split(sep);
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            int c = PythonText.CompareCodePoints(x[i], y[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return x.Length - y.Length;
    }

    public static readonly IComparer<string> Comparer =
        Comparer<string>.Create((a, b) => Compare(a, b, OperatingSystem.IsWindows()));
}
