namespace XLightsMcp.Tools;

/// <summary>A file system error worded as Python's <c>OSError</c> prints it: <c>[Errno 2] No such file or directory: 'path'</c>.</summary>
internal sealed class PythonOsError(string message, Exception inner) : IOException(message, inner)
{
    /// <summary>
    /// Wraps an exception from opening <paramref name="path"/> with Python's wording for the common cases; anything
    /// else keeps .NET's message.
    /// </summary>
    public static Exception From(Exception ex, string path)
    {
        var errno = ex switch
        {
            FileNotFoundException or DirectoryNotFoundException => "[Errno 2] No such file or directory",
            UnauthorizedAccessException => "[Errno 13] Permission denied",
            PathTooLongException => "[Errno 2] No such file or directory",
            // ERROR_INVALID_NAME (123): a name Windows won't take, such as one with * or ?.
            IOException io when OperatingSystem.IsWindows() && (io.HResult & 0xFFFF) == 123 => "[Errno 22] Invalid argument",
            _ => null,
        };
        return errno is null ? ex : new PythonOsError($"{errno}: {PythonText.Repr(path)}", ex);
    }
}
