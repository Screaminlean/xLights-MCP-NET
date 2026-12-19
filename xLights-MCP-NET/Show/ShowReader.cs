using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using XLightsMcp.Tools;

namespace XLightsMcp.Show;

/// <summary>Reads an xLights show folder's configuration files, as upstream's <c>xlights/show.py</c> does.</summary>
internal static partial class ShowReader
{
    public const string NetworksFile = "xlights_networks.xml";
    public const string RgbEffectsFile = "xlights_rgbeffects.xml";

    /// <summary>Folders <see cref="FindSequences"/> never looks in.</summary>
    private static readonly HashSet<string> SkipDirectories = ["Backup", "RenderCache", "__MACOSX", ".git"];

    /// <summary>
    /// Parses an XML file the way Python's ElementTree does: an internal DTD is allowed, but nothing is fetched.
    /// Throws <see cref="XmlException"/> for malformed XML.
    /// </summary>
    public static XElement LoadXml(string path)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Parse,
            XmlResolver = null,
            MaxCharactersFromEntities = 10_000_000,
        };
        using var reader = XmlReader.Create(path, settings);
        return XDocument.Load(reader).Root!;
    }

    /// <summary>
    /// ElementTree's <c>element.text</c>: the text before the first child element, or null when there is none.
    /// Comments and processing instructions are skipped, as ElementTree drops them.
    /// </summary>
    public static string? Text(XElement element)
    {
        string? text = null;
        foreach (var node in element.Nodes())
        {
            if (node is XElement)
            {
                break;
            }

            if (node is XText t)
            {
                text += t.Value;
            }
        }

        return text;
    }

    /// <summary>An attribute's value, or <paramref name="fallback"/> when it is absent (ElementTree's <c>get</c>).</summary>
    public static string Get(XElement element, string name, string fallback = "") =>
        element.Attribute(name)?.Value ?? fallback;

    /// <summary>
    /// Upstream <c>load_show_config</c>: controllers, models and groups together. <paramref name="showPath"/> is
    /// the folder as configured (expanded and normalised), and the show's name is its last component.
    /// </summary>
    public static ShowConfig LoadShowConfig(string showPath)
    {
        var controllers = LoadControllers(showPath);
        var models = LoadModels(showPath);
        var groups = LoadModelGroups(showPath);
        return new ShowConfig(showPath, Path.GetFileName(showPath), controllers, models, groups, controllers.Sum(c => c.MaxChannels));
    }

    /// <summary>Upstream <c>load_show_controllers</c>: the controllers in xlights_networks.xml.</summary>
    public static List<Controller> LoadControllers(string showPath)
    {
        var file = PythonPath.Join(showPath, NetworksFile);
        if (!File.Exists(file) && !Directory.Exists(file))
        {
            return [];
        }

        var controllers = new List<Controller>();
        foreach (var c in LoadXml(file).Elements("Controller"))
        {
            long maxChannels = 0;
            foreach (var network in c.Elements("network"))
            {
                if (PythonText.TryParseInt(Get(network, "MaxChannels", "0"), out var channels))
                {
                    maxChannels += channels;
                }
            }

            controllers.Add(new Controller(
                Get(c, "Id"), Get(c, "Name"), Get(c, "Description"), Get(c, "Type"), Get(c, "Vendor"), Get(c, "Model"),
                Get(c, "IP"), Get(c, "Protocol"), maxChannels, Get(c, "ActiveState")));
        }

        return controllers;
    }

    /// <summary>Upstream <c>load_show_models</c>: the models in xlights_rgbeffects.xml.</summary>
    public static List<LightModel> LoadModels(string showPath)
    {
        var file = PythonPath.Join(showPath, RgbEffectsFile);
        if (!File.Exists(file) && !Directory.Exists(file))
        {
            return [];
        }

        var modelsElement = LoadXml(file).Element("models");
        if (modelsElement is null)
        {
            return [];
        }

        var models = new List<LightModel>();
        foreach (var m in modelsElement.Elements("model"))
        {
            var submodels = new List<SubModel>();
            var faces = new List<string>();
            foreach (var child in m.Elements())
            {
                if (child.Name == "faceInfo")
                {
                    var face = Get(child, "Name");
                    if (face.Length > 0)
                    {
                        faces.Add(face);
                    }

                    continue;
                }

                if (child.Name == "strandNames" || child.Name == "nodeNames")
                {
                    continue;
                }

                var childName = Get(child, "name");
                if (childName.Length > 0)
                {
                    submodels.Add(new SubModel(childName, Get(m, "name")));
                }
            }

            models.Add(new LightModel(
                Get(m, "name"), Get(m, "DisplayAs"), Get(m, "Controller"), ModelPixelCount(m),
                Get(m, "StringType", "RGB Nodes"), submodels, faces));
        }

        return models;
    }

    /// <summary>
    /// Upstream <c>load_model_groups</c>: groups from the <c>modelGroups</c> section, then any nested under <c>models</c>.
    /// </summary>
    public static List<ModelGroup> LoadModelGroups(string showPath)
    {
        var file = PythonPath.Join(showPath, RgbEffectsFile);
        if (!File.Exists(file) && !Directory.Exists(file))
        {
            return [];
        }

        var root = LoadXml(file);
        var groups = new List<ModelGroup>();
        foreach (var section in new[] { "modelGroups", "models" })
        {
            foreach (var g in root.Element(section)?.Elements("modelGroup") ?? [])
            {
                var members = Get(g, "models").Split(',').Select(PythonText.Strip).Where(n => n.Length > 0).ToList();
                groups.Add(new ModelGroup(Get(g, "name"), members, Get(g, "GridSize"), Get(g, "layout")));
            }
        }

        return groups;
    }

    /// <summary>
    /// Upstream <c>model_pixel_count</c>: a custom model's grid wins; then the xLights 2026 layouts
    /// (Arches: NumArches × NodesPerArch; Window Frame: TopNodes + BottomNodes + 2 × SideNodes), if positive;
    /// otherwise PixelCount, parm1 × parm2, NumStrings × NodesPerString, then PolyStrings × NodesPerString,
    /// skipping any that aren't numbers.
    /// </summary>
    public static long ModelPixelCount(XElement m)
    {
        var displayAs = Get(m, "DisplayAs");
        if (displayAs == "Custom")
        {
            long count = CustomModelGridPixelCount(m);
            if (count > 0)
            {
                return count;
            }
        }

        try
        {
            long layoutCount = displayAs switch
            {
                "Arches" => checked(IntOrZero(m, "NumArches") * IntOrZero(m, "NodesPerArch")),
                "Window Frame" => checked(IntOrZero(m, "TopNodes") + IntOrZero(m, "BottomNodes") + 2 * IntOrZero(m, "SideNodes")),
                _ => 0,
            };
            if (layoutCount > 0)
            {
                return layoutCount;
            }
        }
        catch (OverflowException)
        {
            // Python's integers don't overflow; a count this large isn't a real model, so fall through as below.
        }

        var pixelCount = Get(m, "PixelCount");
        if (pixelCount.Length > 0 && PythonText.TryParseInt(pixelCount, out var value))
        {
            return value;
        }

        foreach (var (a, b) in new[] { ("parm1", "parm2"), ("NumStrings", "NodesPerString"), ("PolyStrings", "NodesPerString") })
        {
            var x = Get(m, a);
            var y = Get(m, b);
            if (x.Length > 0 && y.Length > 0
                && PythonText.TryParseInt(x, out var first) && PythonText.TryParseInt(y, out var second))
            {
                try
                {
                    return checked(first * second);
                }
                catch (OverflowException)
                {
                    // Python's integers don't overflow; a product this large isn't a real model, so try the next pair.
                }
            }
        }

        return 0;
    }

    /// <summary>Upstream <c>_int</c>: <c>int(value or 0)</c>, with 0 for text that isn't an integer.</summary>
    private static long IntOrZero(XElement m, string attribute)
    {
        var text = Get(m, attribute);
        return text.Length > 0 && PythonText.TryParseInt(text, out var value) ? value : 0;
    }

    /// <summary>
    /// Upstream <c>_custom_model_grid_pixel_count</c>: the largest node number in CustomModelCompressed
    /// (<c>node,row,col[,layer]</c> records; malformed records and negative coordinates are skipped, and the last
    /// record for a cell wins). If that isn't positive, the largest number in CustomModel.
    /// </summary>
    private static long CustomModelGridPixelCount(XElement m)
    {
        long count = 0;
        var compressed = Get(m, "CustomModelCompressed");
        if (compressed.Length > 0)
        {
            var cells = new Dictionary<(long Row, long Col, long Layer), long>();
            foreach (var record in compressed.Split(';'))
            {
                var fields = record.Split(',');
                if (fields.Length is not (3 or 4))
                {
                    continue;
                }

                var numbers = new long[fields.Length];
                if (!fields.Select((f, i) => PythonText.TryParseInt(f, out numbers[i])).All(ok => ok))
                {
                    continue;
                }

                var cell = (numbers[1], numbers[2], fields.Length == 4 ? numbers[3] : 0);
                if (cell.Item1 >= 0 && cell.Item2 >= 0 && cell.Item3 >= 0)
                {
                    cells[cell] = numbers[0];
                }
            }

            count = cells.Count > 0 ? cells.Values.Max() : 0;
        }

        if (count <= 0)
        {
            foreach (var part in CustomModelSeparators().Split(Get(m, "CustomModel")))
            {
                if (PythonText.TryParseInt(part, out var node))
                {
                    count = Math.Max(count, node);
                }
            }
        }

        return count;
    }

    /// <summary>
    /// Upstream <c>_find_sequences</c>: every .xsq file in the show folder and its subfolders, skipping backups and
    /// render caches, in pathlib's sort order. Linked folders aren't followed.
    /// </summary>
    public static List<string> FindSequences(string showPath)
    {
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true };
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var sequences = new List<string>();
        var pending = new Stack<string>();
        pending.Push(showPath);
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue; // os.walk skips folders it can't list
            }

            foreach (var entry in entries)
            {
                var path = PythonPath.Join(folder, entry.Name);
                if (entry.Attributes.HasFlag(FileAttributes.Directory))
                {
                    if (!SkipDirectories.Contains(entry.Name) && entry.LinkTarget is null)
                    {
                        pending.Push(path);
                    }
                }
                else if (entry.Name.EndsWith(".xsq", comparison))
                {
                    sequences.Add(path);
                }
            }
        }

        sequences.Sort(PythonPath.Comparer);
        return sequences;
    }

    [GeneratedRegex("[,;|]")]
    private static partial Regex CustomModelSeparators();
}
