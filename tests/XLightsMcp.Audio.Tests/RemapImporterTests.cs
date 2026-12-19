using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using XLightsMcp.Remap;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// Upstream's tests/test_importer.py, and the importer replayed against upstream's own results for the cases in
/// Fixtures/remap/importer (made by tools/remap_oracle.py).
/// </summary>
public sealed class RemapImporterTests : IDisposable
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "remap");
    private static readonly string Upstream = Path.Combine(FixtureDir, "upstream");
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"xlights-mcp-remap-{Guid.NewGuid():N}");

    public RemapImporterTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static ImportedSequenceData Minimal() =>
        SequenceImporter.ParseXsq(Path.Combine(Upstream, "minimal_sequence.xsq")).Sequence;

    private static List<ImportedModelMeta> Metadata(string xml) =>
        SequenceImporter.ParseImportedMetadata(XDocument.Parse(xml).Root!);

    private string ShowDir()
    {
        var show = Path.Combine(_root, "show");
        Directory.CreateDirectory(show);
        return show;
    }

    private string Zip(string name, params (string Name, string Content)[] entries)
    {
        var path = Path.Combine(_root, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            using var stream = archive.CreateEntry(entryName).Open();
            stream.Write(Encoding.UTF8.GetBytes(content));
        }

        return path;
    }

    // --- parse_xsq ---

    [Fact]
    public void ModelNamesAndEffectCounts()
    {
        var seq = Minimal();
        Assert.Equal(["Mega Tree", "Arch Left", "Snowflake 1"], seq.ModelNames);
        Assert.Equal(new Dictionary<string, long> { ["Mega Tree"] = 3, ["Arch Left"] = 1, ["Snowflake 1"] = 2 }, seq.ModelEffectCounts);
    }

    [Fact]
    public void SongDetails()
    {
        var seq = Minimal();
        Assert.Contains("Lyrics", seq.TimingTrackNames);
        Assert.Equal("audio.mp3", seq.MediaFile);
        Assert.Equal("TestSong", seq.SongTitle);
        Assert.Equal("Test Artist", seq.Artist);
        Assert.Equal(60000, seq.DurationMs);
        Assert.Equal("minimal_sequence.xsq", seq.FileName);
    }

    [Fact]
    public void Counts()
    {
        var seq = Minimal();
        Assert.Equal(8, seq.TotalEffects); // 2 timing + 2 + 1 Mega Tree + 1 Arch + 2 Snowflake
        Assert.Equal(2, seq.PaletteCount);
        Assert.Equal(3, seq.EffectDbCount);
    }

    [Fact]
    public void ReturnsTheDocument() =>
        Assert.Equal("xsequence", SequenceImporter.ParseXsq(Path.Combine(Upstream, "minimal_sequence.xsq")).Document.Root!.Name.LocalName);

    [Fact]
    public void MissingFile() =>
        Assert.Throws<FileNotFoundException>(() => SequenceImporter.ParseXsq(Path.Combine(_root, "nonexistent.xsq")));

    [Fact]
    public void CorruptXml()
    {
        var path = Path.Combine(_root, "corrupt.xsq");
        File.WriteAllText(path, "this is not xml at all!");
        Assert.ThrowsAny<XmlException>(() => SequenceImporter.ParseXsq(path));
    }

    // --- _parse_imported_metadata ---

    [Fact]
    public void ModelMetadata()
    {
        var metas = SequenceImporter.ParseImportedMetadata(
            XDocument.Load(Path.Combine(Upstream, "minimal_rgbeffects.xml")).Root!);
        var megaTree = metas.Single(m => m.Name == "Mega Tree");
        Assert.Contains("Arch Left", metas.Select(m => m.Name));
        Assert.Equal(1000, megaTree.PixelCount);
        Assert.Equal("Tree Flat", megaTree.DisplayAs);
        Assert.Contains("Singing Snowflake", metas.Single(m => m.Name == "Snowflake 1").FaceDefinitions);
        var group = metas.Single(m => m.Name == "All Arches");
        Assert.True(group.IsGroup);
        Assert.Contains("Arch Left", group.GroupMembers);
    }

    [Fact]
    public void CustomModelGridPixelCount() =>
        Assert.Equal(100, Metadata("""
            <xlights><models><model name="Snowman" DisplayAs="Custom" PixelCount="99" CustomModelCompressed="1,0,0;100,1,2"/></models></xlights>
            """)[0].PixelCount);

    [Theory]
    [InlineData("")]
    [InlineData("<models/>")]
    [InlineData("""<models><model name="Arch"/></models>""")]
    public void TopLevelGroupsWithoutPopulatedModels(string models)
    {
        var metas = Metadata($"""
            <xlights>{models}<modelGroups><modelGroup name="All Arches" models=" Arch Left, , Arch Right, "/><modelGroup models="Ignored"/></modelGroups></xlights>
            """);
        var group = Assert.Single(metas, m => m.IsGroup);
        Assert.Equal("All Arches", group.Name);
        Assert.Equal(["Arch Left", "Arch Right"], group.GroupMembers);
        Assert.Equal(models.Contains("name=\"Arch\"") ? ["Arch"] : [], metas.Where(m => !m.IsGroup).Select(m => m.Name));
    }

    // --- import_package with a zip ---

    [Fact]
    public void ReadsTopLevelAndLegacyGroupsFromArchive()
    {
        var zip = Zip("package.zip",
            ("minimal_sequence.xsq", File.ReadAllText(Path.Combine(Upstream, "minimal_sequence.xsq"))),
            ("xlights_rgbeffects.xml", """
                <xlights><models><model name="Arch Left"/><modelGroup name="Legacy Arches" models="Arch Left"/></models><modelGroups><modelGroup name="All Arches" models="Arch Left, Arch Right"/></modelGroups></xlights>
                """));
        var meta = SequenceImporter.ImportPackage(zip, ShowDir()).Metadata!;
        Assert.Equal(
            [("Legacy Arches", "Arch Left"), ("All Arches", "Arch Left|Arch Right")],
            meta.Where(m => m.IsGroup).Select(m => (m.Name, string.Join('|', m.GroupMembers))));
        Assert.Equal(["Arch Left"], meta.Where(m => !m.IsGroup).Select(m => m.Name));
    }

    [Fact]
    public void ReadsArchiveMetadataWhenShowFileAlreadyExists()
    {
        var show = ShowDir();
        File.WriteAllText(Path.Combine(show, "xlights_rgbeffects.xml"), """<xlights><models><model name="Show Model"/></models></xlights>""");
        var zip = Zip("package.zip",
            ("minimal_sequence.xsq", File.ReadAllText(Path.Combine(Upstream, "minimal_sequence.xsq"))),
            ("nested/xlights_rgbeffects.xml", """<xlights><models><model name="Nested Metadata"/></models></xlights>"""),
            ("xlights_rgbeffects.xml", File.ReadAllText(Path.Combine(Upstream, "minimal_rgbeffects.xml"))));

        var package = SequenceImporter.ImportPackage(zip, show);

        var names = package.Metadata!.Select(m => m.Name).ToList();
        Assert.Contains("Mega Tree", names);
        Assert.DoesNotContain("Show Model", names);
        Assert.DoesNotContain("Nested Metadata", names);
        Assert.Contains(package.Assets, a => a.ArchivePath == "xlights_rgbeffects.xml" && a.Status == AssetStatus.AlreadyExists);
    }

    // --- the port's own checks ---

    /// <summary>
    /// Upstream writes <c>../Show2/x.xsq</c> into a sibling folder whose name starts with the show folder's; the port
    /// skips it.
    /// </summary>
    [Fact]
    public void EntriesInASiblingFolderWithTheSamePrefixAreSkipped()
    {
        var show = Path.Combine(_root, "Show");
        Directory.CreateDirectory(show);
        var zip = Zip("slip.zip", ("seq.xsq", "<xsequence/>"), ("../Show2/escaped.xsq", "<xsequence/>"));

        var assets = SequenceImporter.ExtractZip(zip, show);

        var escaped = assets.Single(a => a.ArchivePath == "../Show2/escaped.xsq");
        Assert.Equal(AssetStatus.Skipped, escaped.Status);
        Assert.Equal(Path.Combine(_root, "Show2", "escaped.xsq"), escaped.DestinationPath);
        Assert.False(Directory.Exists(Path.Combine(_root, "Show2")));
        Assert.Equal(AssetStatus.Extracted, assets.Single(a => a.ArchivePath == "seq.xsq").Status);
    }

    [Fact]
    public void ZipNamesFollowPythonsRules()
    {
        // Code page 437 without the UTF-8 flag, UTF-8 with it, and the last Unicode Path field whose CRC matches.
        var path = Path.Combine(_root, "names.zip");
        File.WriteAllBytes(path, RawZip.Build(
            (Encoding.Latin1.GetBytes("Caf\u0082\u00E9.png"), 0, []),
            ("Ünicode.mp3"u8.ToArray(), 0x800, []),
            ("raw.mp4"u8.ToArray(), 0, [.. RawZip.UnicodePath("raw.mp4"u8, "first.mp4"), .. RawZip.UnicodePath("raw.mp4"u8, "second.mp4")]),
            ("kept.mp4"u8.ToArray(), 0, RawZip.UnicodePath("other.mp4"u8, "ignored.mp4")),
            ("nul\0after.png"u8.ToArray(), 0, [])));

        var names = ZipNames.Read(path);

        Assert.Equal("Café\u0398.png", names[0]); // 0x82 is é and 0xE9 is Θ in code page 437
        Assert.Equal("Ünicode.mp3", names[1]);
        Assert.Equal("second.mp4", names[2]);
        Assert.Equal("kept.mp4", names[3]);
        Assert.Equal("nul", names[4]);
        Assert.Equal(5, names.Count);
    }

    [Fact]
    public void BackslashesAreFolderSeparatorsOnWindowsOnly()
    {
        var path = Path.Combine(_root, "back.zip");
        File.WriteAllBytes(path, RawZip.Build(("Audio\\song.mp3"u8.ToArray(), 0, [])));
        Assert.Equal(OperatingSystem.IsWindows() ? "Audio/song.mp3" : "Audio\\song.mp3", ZipNames.Read(path)[0]);
    }

    [Fact]
    public void DamagedEntryLeavesAnEmptyFileAndReportsTheCrc()
    {
        var path = Path.Combine(_root, "bad.zip");
        var zip = RawZip.Build(("bad.png"u8.ToArray(), 0, []));
        var at = zip.AsSpan().IndexOf("content"u8);
        zip[at] = (byte)'X';
        File.WriteAllBytes(path, zip);
        var show = ShowDir();

        var error = Assert.Throws<ZipNames.BadZipFileException>(() => SequenceImporter.ExtractZip(path, show));

        Assert.Equal("Bad CRC-32 for file 'bad.png'", error.Message);
        Assert.Equal(0, new FileInfo(Path.Combine(show, "bad.png")).Length);
    }

    [Fact]
    public void NotAZip()
    {
        var path = Path.Combine(_root, "text.zip");
        File.WriteAllText(path, "just text");
        Assert.Equal("File is not a zip file",
            Assert.Throws<ZipNames.BadZipFileException>(() => SequenceImporter.ExtractZip(path, ShowDir())).Message);
    }

    [Theory]
    [InlineData("__MACOSX/a/b.xsq", true)]
    [InlineData("a/._b.png", true)]
    [InlineData("._b.png", true)]
    [InlineData("a/.DS_Store", true)]
    [InlineData("a/__MACOSX/b.png", false)]
    [InlineData("a/b._png", false)]
    public void MacOsJunk(string name, bool junk) => Assert.Equal(junk, SequenceImporter.IsMacOsJunk(name));

    // --- upstream's results ---

    public static TheoryData<string> OracleCases()
    {
        var data = new TheoryData<string>();
        foreach (var item in Oracle())
        {
            data.Add(item!["name"]!.GetValue<string>());
        }

        return data;
    }

    private static JsonArray Oracle() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureDir, "importer", "importer.json")))!.AsArray();

    /// <summary>
    /// The import, its result or error, and the files it leaves, as upstream's importer gave them on Windows (where the
    /// reference was made: on Linux, backslashes and drive letters in entry names mean other things).
    /// </summary>
    [Theory]
    [MemberData(nameof(OracleCases))]
    public void MatchesUpstream(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var expected = Oracle().Single(c => c!["name"]!.GetValue<string>() == name)!;
        var root = Path.Combine(_root, name.Replace('.', '_'));
        var show = Path.Combine(root, "Show");
        foreach (var (relative, content) in expected["show"]!.AsObject())
        {
            var file = Path.Combine(show, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content!.GetValue<string>());
        }

        var source = Path.Combine(root, expected["input"]!.GetValue<string>());
        File.Copy(Path.Combine(FixtureDir, "importer", "inputs", expected["input"]!.GetValue<string>()), source);

        string showResolved = Path.GetFullPath(show), rootResolved = Path.GetFullPath(root);
        string Clean(string value) => value.Replace(showResolved, "<SHOW>").Replace(rootResolved, "<ROOT>")
            .Replace(showResolved[..2], "<DRIVE>");

        JsonNode? actual;
        try
        {
            var package = SequenceImporter.ImportPackage(source, show);
            actual = CleanStrings(new JsonObject
            {
                ["sequence"] = JsonSerializer.SerializeToNode(package.Sequence),
                ["metadata"] = package.Metadata is null ? null : JsonSerializer.SerializeToNode(package.Metadata),
                ["assets"] = JsonSerializer.SerializeToNode(package.Assets),
            }, Clean);
        }
        catch (Exception ex) when (expected["error"] is not null)
        {
            if (expected["error_type"]!.GetValue<string>() == "XMLSyntaxError")
            {
                Assert.IsAssignableFrom<XmlException>(ex); // lxml's wording isn't reproduced
            }
            else
            {
                Assert.Equal(expected["error"]!.GetValue<string>(), Clean(ex.Message));
            }

            actual = null;
        }

        if (expected["result"] is { } result)
        {
            Assert.True(JsonNode.DeepEquals(result, actual), $"expected {result.ToJsonString()}\nactual   {actual?.ToJsonString()}");
        }

        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => f != source)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), f => new FileInfo(f).Length);
        var expectedFiles = expected["files_after"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<long>());
        Assert.Equal(expectedFiles.OrderBy(p => p.Key, StringComparer.Ordinal), files.OrderBy(p => p.Key, StringComparer.Ordinal));
    }

    private static JsonNode? CleanStrings(JsonNode? node, Func<string, string> clean)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    obj[key] = CleanStrings(obj[key]?.DeepClone(), clean);
                }

                return obj;
            case JsonArray array:
                return new JsonArray([.. array.Select(item => CleanStrings(item?.DeepClone(), clean))]);
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                return JsonValue.Create(clean(value.GetValue<string>()));
            default:
                return node;
        }
    }

    /// <summary>Builds a zip of stored entries, with the name bytes, flags and extra field given, holding "content".</summary>
    private static class RawZip
    {
        public static byte[] UnicodePath(ReadOnlySpan<byte> rawName, string name)
        {
            var utf8 = Encoding.UTF8.GetBytes(name);
            var field = new MemoryStream();
            var writer = new BinaryWriter(field);
            writer.Write((ushort)0x7075);
            writer.Write((ushort)(5 + utf8.Length));
            writer.Write((byte)1);
            writer.Write(Crc32.Compute(rawName));
            writer.Write(utf8);
            return field.ToArray();
        }

        public static byte[] Build(params (byte[] Name, ushort Flags, byte[] Extra)[] entries)
        {
            var data = "content"u8.ToArray();
            uint crc = Crc32.Compute(data);
            var output = new MemoryStream();
            var w = new BinaryWriter(output);
            var offsets = new List<uint>();
            foreach (var (name, flags, extra) in entries)
            {
                offsets.Add((uint)output.Position);
                w.Write(0x04034b50u);
                w.Write((ushort)20);
                w.Write(flags);
                w.Write((ushort)0); // stored
                w.Write(0u); // time and date
                w.Write(crc);
                w.Write((uint)data.Length);
                w.Write((uint)data.Length);
                w.Write((ushort)name.Length);
                w.Write((ushort)extra.Length);
                w.Write(name);
                w.Write(extra);
                w.Write(data);
            }

            long cdStart = output.Position;
            for (int i = 0; i < entries.Length; i++)
            {
                var (name, flags, extra) = entries[i];
                w.Write(0x02014b50u);
                w.Write((ushort)20);
                w.Write((ushort)20);
                w.Write(flags);
                w.Write((ushort)0);
                w.Write(0u);
                w.Write(crc);
                w.Write((uint)data.Length);
                w.Write((uint)data.Length);
                w.Write((ushort)name.Length);
                w.Write((ushort)extra.Length);
                w.Write((ushort)0); // comment
                w.Write((ushort)0); // disk
                w.Write((ushort)0); // internal attributes
                w.Write(0u); // external attributes
                w.Write(offsets[i]);
                w.Write(name);
                w.Write(extra);
            }

            long cdSize = output.Position - cdStart;
            w.Write(0x06054b50u);
            w.Write((ushort)0);
            w.Write((ushort)0);
            w.Write((ushort)entries.Length);
            w.Write((ushort)entries.Length);
            w.Write((uint)cdSize);
            w.Write((uint)cdStart);
            w.Write((ushort)0);
            return output.ToArray();
        }
    }
}
