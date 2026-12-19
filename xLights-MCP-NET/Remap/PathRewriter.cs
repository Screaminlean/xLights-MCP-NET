using System.Xml.Linq;
using XLightsMcp.Tools;

namespace XLightsMcp.Remap;

/// <summary>
/// Port of upstream <c>remapper/path_rewriter.py</c>: points the media an imported sequence uses (FILEPICKERCTRL
/// effect settings and the song's media file) at files of the same name in the user's show folder.
/// </summary>
internal static class PathRewriter
{
    /// <summary>
    /// Upstream <c>rewrite_effect_paths</c>: rewrites the EffectDB's file settings and the <c>head</c>'s media file;
    /// returns warnings for media not in the show folder.
    /// </summary>
    public static List<string> RewriteEffectPaths(XElement root, string showFolder)
    {
        var warnings = new List<string>();

        if (root.Element("EffectDB") is { } effectDb)
        {
            foreach (var effect in Lxml.Children(effectDb))
            {
                var original = Lxml.Text(effect) ?? "";
                if (!original.Contains("FILEPICKERCTRL", StringComparison.Ordinal))
                {
                    continue;
                }

                var rewritten = RewriteSettingsString(original, showFolder, warnings);
                if (rewritten != original)
                {
                    Lxml.SetText(effect, rewritten);
                }
            }
        }

        if (root.Element("head") is { } head)
        {
            var mediaElement = head.Element("mediaFile");
            var mediaText = "";
            if (mediaElement is not null && Lxml.Text(mediaElement) is { Length: > 0 } elementText)
            {
                mediaText = PythonText.Strip(elementText);
            }
            else if (Lxml.Get(head, "mediaFile") is { Length: > 0 } attribute)
            {
                mediaText = PythonText.Strip(attribute);
            }

            if (mediaText.Length > 0 && BaseName(mediaText) is { Length: > 0 } baseName)
            {
                var newPath = PythonPath.Join(showFolder, baseName);
                // Upstream writes to the element whenever there is one, even when the name came from the attribute.
                if (mediaElement is not null)
                {
                    Lxml.SetText(mediaElement, newPath);
                }
                else
                {
                    head.SetAttributeValue("mediaFile", newPath);
                }

                if (!Exists(newPath))
                {
                    warnings.Add($"Media file not found in show folder: {baseName}");
                }
            }
        }

        return warnings;
    }

    /// <summary>
    /// Upstream <c>_rewrite_settings_string</c>: each <c>key=value</c> pair whose key has FILEPICKERCTRL gets the show
    /// folder plus the value's file name; other pairs are kept as they are.
    /// </summary>
    public static string RewriteSettingsString(string settings, string showFolder, List<string> warnings)
    {
        var parts = new List<string>();
        foreach (var part in settings.Split(','))
        {
            int eq = part.IndexOf('=');
            if (!part.Contains("FILEPICKERCTRL", StringComparison.Ordinal) || eq < 0)
            {
                parts.Add(part);
                continue;
            }

            var value = PythonText.Strip(part[(eq + 1)..]);
            var baseName = value.Length == 0 ? "" : BaseName(value);
            if (baseName.Length == 0)
            {
                parts.Add(part);
                continue;
            }

            var newPath = PythonPath.Join(showFolder, baseName);
            parts.Add($"{part[..eq]}={newPath}");
            if (!Exists(newPath))
            {
                warnings.Add($"Referenced media not found: {baseName}");
            }
        }

        return string.Join(',', parts);
    }

    /// <summary><c>PurePosixPath(value).name or Path(value).name</c>: only forward slashes separate, unless that leaves nothing.</summary>
    private static string BaseName(string value) =>
        PythonPath.PosixName(value) is { Length: > 0 } name ? name : PythonPath.Name(value);

    /// <summary><c>Path.exists()</c>: a file or folder is there (an invalid name is simply not there).</summary>
    internal static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}
