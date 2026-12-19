using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using XLightsMcp.Show;
using XLightsMcp.Tools;

namespace XLightsMcp.Remap;

/// <summary>What <see cref="SequenceImporter.ImportPackage"/> returns (upstream's 4-tuple).</summary>
internal sealed record ImportedPackage(
    ImportedSequenceData Sequence,
    XDocument Document,
    List<ImportedModelMeta>? Metadata,
    List<ExtractedAsset> Assets);

/// <summary>
/// Port of upstream <c>remapper/importer.py</c>: reads a <c>.xsq</c>, or extracts a <c>.zip</c> package into the show
/// folder, keeping the sequence's XML for the generator.
/// </summary>
/// <remarks>
/// One deliberate difference: upstream checks that an extracted file stays inside the show folder by comparing the
/// start of the path as text, so an entry such as <c>../Show2/x.xsq</c> next to a show folder named <c>Show</c> is
/// written outside it. Here the whole folder must match, and the entry is skipped.
/// </remarks>
internal static class SequenceImporter
{
    private static readonly string[] MacOsPrefixes = ["__MACOSX/", "._"];
    private static readonly HashSet<string> SkipNames = [".DS_Store"];
    private static readonly HashSet<string> AllowedExtensions = [".xsq", ".xml", ".mp3", ".mp4", ".png", ".fs", ".obj"];
    private const int MaxZipEntries = 1000;
    private const long MaxTotalSize = 2L * 1024 * 1024 * 1024;
    private const long MaxSingleFile = 500L * 1024 * 1024;

    /// <summary>
    /// Upstream <c>parse_xsq</c>: the sequence's song details, the models that have effects (with their effect counts)
    /// and the timing tracks, plus the parsed document.
    /// </summary>
    public static (ImportedSequenceData Sequence, XDocument Document) ParseXsq(string xsqPath)
    {
        if (!File.Exists(xsqPath) && !Directory.Exists(xsqPath))
        {
            throw new FileNotFoundException($"File not found: {xsqPath}");
        }

        XDocument document;
        using (var stream = File.OpenRead(xsqPath))
        {
            document = LoadXml(stream);
        }

        var root = document.Root!;
        var head = root.Element("head");
        string songTitle = "", artist = "", mediaFile = "";
        long durationMs = 0;
        if (head is not null)
        {
            songTitle = PythonText.Strip(FindText(head, "song") ?? "");
            artist = PythonText.Strip(FindText(head, "artist") ?? "");
            var media = FindText(head, "mediaFile");
            mediaFile = PythonText.Strip(string.IsNullOrEmpty(media) ? ShowReader.Get(head, "mediaFile") : media);
            var duration = PythonText.Strip(FindText(head, "sequenceDuration") ?? "");
            if (duration.Length > 0 && PythonText.TryParseFloat(duration, out var seconds))
            {
                double ms = seconds * 1000;
                if (double.IsInfinity(ms))
                {
                    // int() of an infinite float raises OverflowError, which upstream doesn't catch.
                    throw new OverflowException("cannot convert float infinity to integer");
                }

                // int() of NaN raises ValueError, which upstream catches: the duration stays 0.
                if (!double.IsNaN(ms))
                {
                    durationMs = ms >= long.MaxValue ? long.MaxValue : ms <= long.MinValue ? long.MinValue : (long)ms;
                }
            }
        }

        var modelNames = new List<string>();
        var effectCounts = new Dictionary<string, long>();
        var timingTracks = new List<string>();
        foreach (var element in root.DescendantsAndSelf("Element"))
        {
            var type = ShowReader.Get(element, "type");
            var name = ShowReader.Get(element, "name");
            if (name.Length == 0)
            {
                continue;
            }

            if (type == "model")
            {
                if (!modelNames.Contains(name))
                {
                    modelNames.Add(name);
                }

                effectCounts[name] = effectCounts.GetValueOrDefault(name) + element.Descendants("Effect").Count();
            }
            else if (type == "timing" && !timingTracks.Contains(name))
            {
                timingTracks.Add(name);
            }
        }

        long totalEffects = root.DescendantsAndSelf("EffectLayer").Sum(layer => (long)layer.Elements("Effect").Count());
        var palettes = root.Element("ColorPalettes");
        var effectDb = root.Element("EffectDB");

        var sequence = new ImportedSequenceData
        {
            FileName = Path.GetFileName(xsqPath),
            SongTitle = songTitle,
            Artist = artist,
            MediaFile = mediaFile,
            DurationMs = durationMs,
            ModelNames = modelNames,
            ModelEffectCounts = effectCounts,
            TimingTrackNames = timingTracks,
            TotalEffects = totalEffects,
            PaletteCount = palettes is null ? 0 : LxmlChildCount(palettes),
            EffectDbCount = effectDb is null ? 0 : LxmlChildCount(effectDb),
        };
        return (sequence, document);
    }

    /// <summary>Upstream <c>_is_macos_junk</c>.</summary>
    public static bool IsMacOsJunk(string name)
    {
        var baseName = PythonPath.PosixName(name);
        if (SkipNames.Contains(baseName))
        {
            return true;
        }

        return MacOsPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)
            || baseName.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>
    /// Upstream <c>_extract_zip</c>: extracts the package into <paramref name="targetDir"/>, skipping macOS junk,
    /// files with other extensions, files over 500 MB and paths outside the folder, and never overwriting a file.
    /// Archives with more than 1000 entries or over 2 GB in all are refused.
    /// </summary>
    public static List<ExtractedAsset> ExtractZip(string zipPath, string targetDir)
    {
        var assets = new List<ExtractedAsset>();
        var targetResolved = PythonPath.RealPath(targetDir);

        using var archive = OpenZip(zipPath, out var names);
        var entries = archive.Entries;

        if (entries.Count > MaxZipEntries)
        {
            throw new InvalidOperationException($"Zip archive contains {entries.Count} entries (max {MaxZipEntries})");
        }

        long totalSize = entries.Sum(e => e.Length);
        if (totalSize > MaxTotalSize)
        {
            throw new InvalidOperationException($"Zip archive total size {totalSize} exceeds limit ({MaxTotalSize} bytes)");
        }

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var name = names[i];
            if (name.EndsWith('/'))
            {
                continue; // a directory
            }

            if (IsMacOsJunk(name))
            {
                assets.Add(new ExtractedAsset(name, "", AssetStatus.Skipped, "", entry.Length));
                continue;
            }

            var ext = PythonText.Lower(PythonPath.Suffix(PythonPath.PosixName(name)));
            if (!AllowedExtensions.Contains(ext))
            {
                assets.Add(new ExtractedAsset(name, "", AssetStatus.Skipped, ext, entry.Length));
                continue;
            }

            if (entry.Length > MaxSingleFile)
            {
                assets.Add(new ExtractedAsset(name, "", AssetStatus.Skipped, ext, entry.Length));
                continue;
            }

            var dest = PythonPath.RealPath(PythonPath.Join(targetDir, name));
            if (!IsInside(dest, targetResolved))
            {
                assets.Add(new ExtractedAsset(name, dest, AssetStatus.Skipped, ext, entry.Length));
                continue;
            }

            if (File.Exists(dest) || Directory.Exists(dest))
            {
                assets.Add(new ExtractedAsset(name, dest, AssetStatus.AlreadyExists, ext, entry.Length));
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
            {
                // Python opens the destination before reading, so a damaged entry leaves an empty file behind.
                var content = ReadEntry(entry, name);
                output.Write(content);
            }

            assets.Add(new ExtractedAsset(name, dest, AssetStatus.Extracted, ext, entry.Length));
        }

        return assets;
    }

    /// <summary>
    /// Upstream <c>_parse_imported_metadata_root</c>: the models (with pixel counts and faces) and groups in an
    /// imported <c>xlights_rgbeffects.xml</c>.
    /// </summary>
    public static List<ImportedModelMeta> ParseImportedMetadata(XElement root)
    {
        var result = new List<ImportedModelMeta>();
        var elements = root.Elements("models").Elements()
            .Concat(root.Elements("modelGroups").Elements("modelGroup"));
        foreach (var element in elements)
        {
            var name = ShowReader.Get(element, "name");
            if (element.Name == "model")
            {
                if (name.Length == 0)
                {
                    continue;
                }

                var faces = element.Elements("faceInfo").Select(f => ShowReader.Get(f, "Name")).Where(f => f.Length > 0).ToList();
                result.Add(new ImportedModelMeta
                {
                    Name = name,
                    DisplayAs = ShowReader.Get(element, "DisplayAs"),
                    PixelCount = ShowReader.ModelPixelCount(element),
                    FaceDefinitions = faces,
                });
            }
            else if (element.Name == "modelGroup")
            {
                if (name.Length == 0)
                {
                    continue;
                }

                var members = ShowReader.Get(element, "models").Split(',')
                    .Select(PythonText.Strip).Where(m => m.Length > 0).ToList();
                result.Add(new ImportedModelMeta { Name = name, IsGroup = true, GroupMembers = members });
            }
        }

        return result;
    }

    /// <summary>
    /// Upstream <c>import_package</c>: a <c>.xsq</c> is read where it is; a <c>.zip</c> is extracted into the show
    /// folder, must hold exactly one sequence, and supplies model metadata from its own
    /// <c>xlights_rgbeffects.xml</c> (the shallowest one) when it has one.
    /// </summary>
    public static ImportedPackage ImportPackage(string importPath, string showFolder)
    {
        if (!File.Exists(importPath) && !Directory.Exists(importPath))
        {
            throw new FileNotFoundException($"File not found: {importPath}");
        }

        var ext = PythonText.Lower(PythonPath.Suffix(Path.GetFileName(importPath)));
        if (ext == ".xsq")
        {
            var (sequence, document) = ParseXsq(importPath);
            return new ImportedPackage(sequence, document, null, []);
        }

        if (ext != ".zip")
        {
            throw new InvalidOperationException($"Unsupported file type: {ext}");
        }

        var assets = ExtractZip(importPath, showFolder);
        bool Usable(ExtractedAsset a) => a.Status is AssetStatus.Extracted or AssetStatus.AlreadyExists;

        var sequences = assets.Where(a => a.FileType == ".xsq" && Usable(a)).ToList();
        if (sequences.Count == 0)
        {
            throw new InvalidOperationException("No .xsq sequence file found in the zip archive.");
        }

        if (sequences.Count > 1)
        {
            var list = string.Join(", ", sequences.Select(a => PythonText.Repr(PythonPath.PosixName(a.ArchivePath))));
            throw new InvalidOperationException(
                $"Multiple .xsq files found in zip: [{list}]. Please extract the desired .xsq and provide it directly.");
        }

        var (seq, doc) = ParseXsq(sequences[0].DestinationPath);

        List<ImportedModelMeta>? metadata = null;
        var metadataAsset = assets
            .Where(a => PythonPath.PosixName(a.ArchivePath) == "xlights_rgbeffects.xml" && Usable(a))
            .OrderBy(a => PythonPath.PosixParts(a.ArchivePath).Count)
            .ThenBy(a => a.ArchivePath, PythonText.CodePointComparer)
            .FirstOrDefault();
        if (metadataAsset is not null)
        {
            // Read from the zip, not the show folder, where the user's own file of that name may be.
            using var archive = OpenZip(importPath, out var names);
            int index = names.IndexOf(metadataAsset.ArchivePath);
            var content = ReadEntry(archive.Entries[index], names[index]);
            metadata = ParseImportedMetadata(LoadXml(new MemoryStream(content)).Root!);
        }

        return new ImportedPackage(seq, doc, metadata, assets);
    }

    /// <summary>
    /// lxml's <c>element.text</c>: the text (CDATA included) before the first child node of any kind, or null when there
    /// is none.
    /// </summary>
    public static string? LxmlText(XElement element)
    {
        string? text = null;
        foreach (var node in element.Nodes())
        {
            if (node is not XText t)
            {
                break;
            }

            text += t.Value;
        }

        return text;
    }

    /// <summary>lxml's <c>findtext</c>: the first child's text, "" when it has none, null when there is no such child.</summary>
    private static string? FindText(XElement parent, string name) =>
        parent.Element(name) is { } child ? LxmlText(child) ?? "" : null;

    /// <summary>lxml's <c>len(element)</c>, which counts comments and processing instructions as well as elements.</summary>
    private static long LxmlChildCount(XElement element) =>
        element.Nodes().LongCount(n => n is XElement or XComment or XProcessingInstruction);

    /// <summary>
    /// Parses as lxml's parser does: whitespace kept, an internal DTD allowed, nothing fetched from the network or disk.
    /// Upstream reads a package's <c>xlights_rgbeffects.xml</c> without expanding DTD entities; xLights writes none, so
    /// both are parsed the same way here.
    /// </summary>
    private static XDocument LoadXml(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Parse,
            XmlResolver = null,
            MaxCharactersFromEntities = 10_000_000,
        };
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static bool IsInside(string path, string folder)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(path, folder, comparison))
        {
            return true;
        }

        var prefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, comparison);
    }

    /// <summary>Opens the archive with Python's names for its entries, refusing what Python's zipfile would refuse.</summary>
    private static ZipArchive OpenZip(string zipPath, out List<string> names)
    {
        names = ZipNames.Read(zipPath);
        ZipArchive archive;
        try
        {
            archive = ZipFile.OpenRead(zipPath);
        }
        catch (InvalidDataException)
        {
            throw new ZipNames.BadZipFileException("File is not a zip file");
        }

        if (archive.Entries.Count != names.Count)
        {
            archive.Dispose();
            throw new ZipNames.BadZipFileException("Bad central directory");
        }

        return archive;
    }

    /// <summary>
    /// An entry's content, as Python's <c>ZipExtFile.read()</c> gives it: never more than the recorded size, and
    /// checked against the recorded CRC-32.
    /// </summary>
    private static byte[] ReadEntry(ZipArchiveEntry entry, string name)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long left = entry.Length;
        using (var input = entry.Open())
        {
            while (left > 0)
            {
                int n;
                try
                {
                    n = input.Read(chunk, 0, (int)Math.Min(chunk.Length, left));
                }
                catch (InvalidDataException ex)
                {
                    // .NET checks the CRC itself as the last bytes are read: give Python's message for that. Damaged
                    // compressed data keeps .NET's message (Python reports zlib's, which isn't reproduced).
                    throw new ZipNames.BadZipFileException(ex.Message.Contains("CRC", StringComparison.Ordinal)
                        ? $"Bad CRC-32 for file {PythonText.Repr(name)}"
                        : ex.Message);
                }

                if (n == 0)
                {
                    break;
                }

                buffer.Write(chunk, 0, n);
                left -= n;
            }
        }

        var content = buffer.ToArray();
        if (Crc32.Compute(content) != entry.Crc32)
        {
            throw new ZipNames.BadZipFileException($"Bad CRC-32 for file {PythonText.Repr(name)}");
        }

        return content;
    }
}
