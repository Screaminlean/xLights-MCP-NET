using System.Buffers.Binary;
using System.Text;
using XLightsMcp.Tools;

namespace XLightsMcp.Remap;

/// <summary>
/// Entry names as Python 3.13's <c>zipfile</c> reads them from the central directory. .NET's <c>ZipArchive</c> decodes
/// names differently (UTF-8 by default where Python uses code page 437, and it ignores Info-ZIP's Unicode Path extra
/// field), so names are read here and paired with <c>ZipArchive.Entries</c>, which list the same records in the same
/// order.
/// </summary>
internal static class ZipNames
{
    /// <summary>Raised for archives Python would reject, with <c>zipfile.BadZipFile</c>'s message.</summary>
    internal sealed class BadZipFileException(string message) : Exception(message);

    private const uint EndOfCentralDirectory = 0x06054b50;
    private const uint Zip64Locator = 0x07064b50;
    private const uint Zip64EndOfCentralDirectory = 0x06064b50;
    private const uint CentralHeader = 0x02014b50;

    /// <summary>The names of every central directory record, in order, after Python's decoding and clean-up.</summary>
    public static List<string> Read(string path)
    {
        using var file = File.OpenHandle(path);
        long length = RandomAccess.GetLength(file);

        // The end record is 22 bytes, followed by a comment of up to 65535 bytes.
        int tailLength = (int)Math.Min(length, 22 + 65535);
        var tail = new byte[tailLength];
        ReadExactly(file, tail, length - tailLength);
        int eocdInTail = FindEndRecord(tail) ?? throw new BadZipFileException("File is not a zip file");
        long eocd = length - tailLength + eocdInTail;

        long sizeCd = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdInTail + 12));
        long offsetCd = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdInTail + 16));
        long location = eocd;

        // A Zip64 end record sits before the locator that precedes the classic end record.
        if (eocd >= 20 + 56)
        {
            var records = new byte[76];
            ReadExactly(file, records, eocd - 76);
            if (BinaryPrimitives.ReadUInt32LittleEndian(records.AsSpan(56)) == Zip64Locator
                && BinaryPrimitives.ReadUInt32LittleEndian(records) == Zip64EndOfCentralDirectory)
            {
                sizeCd = (long)BinaryPrimitives.ReadUInt64LittleEndian(records.AsSpan(40));
                offsetCd = (long)BinaryPrimitives.ReadUInt64LittleEndian(records.AsSpan(48));
                location = eocd - 76;
            }
        }

        // Python reads the directory from just before the end records, which also allows data prepended to the zip.
        long start = location - sizeCd;
        if (start < 0 || offsetCd < 0 || sizeCd > int.MaxValue)
        {
            throw new BadZipFileException("Bad offset for central directory");
        }

        var directory = new byte[sizeCd];
        ReadExactly(file, directory, start);

        var names = new List<string>();
        int position = 0;
        while (position < directory.Length)
        {
            if (position + 46 > directory.Length
                || BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(position)) != CentralHeader)
            {
                throw new BadZipFileException("Bad magic number for central directory");
            }

            var header = directory.AsSpan(position, 46);
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header[30..]);
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
            if (position + 46 + nameLength + extraLength > directory.Length)
            {
                throw new BadZipFileException("Truncated central directory");
            }

            var raw = directory.AsSpan(position + 46, nameLength);
            var extra = directory.AsSpan(position + 46 + nameLength, extraLength);

            var name = Sanitize((flags & 0x800) != 0 ? Utf8(raw) : Cp437(raw));
            if (UnicodePathExtra(extra, Crc32.Compute(raw)) is { } unicodeName)
            {
                name = Sanitize(unicodeName);
            }

            names.Add(name);
            position += 46 + nameLength + extraLength + commentLength;
        }

        return names;
    }

    private static void ReadExactly(Microsoft.Win32.SafeHandles.SafeFileHandle file, byte[] buffer, long offset)
    {
        int done = 0;
        while (done < buffer.Length)
        {
            int n = RandomAccess.Read(file, buffer.AsSpan(done), offset + done);
            if (n == 0)
            {
                throw new BadZipFileException("Truncated file header");
            }

            done += n;
        }
    }

    /// <summary>
    /// <c>zipfile._sanitize_filename</c>: cut at the first NUL, and on Windows turn <c>\</c> into <c>/</c>.
    /// </summary>
    public static string Sanitize(string name)
    {
        int nul = name.IndexOf('\0');
        if (nul >= 0)
        {
            name = name[..nul];
        }

        return OperatingSystem.IsWindows() ? name.Replace('\\', '/') : name;
    }

    private static int? FindEndRecord(byte[] data)
    {
        for (int i = data.Length - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i)) == EndOfCentralDirectory)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>Info-ZIP's Unicode Path extra field (0x7075), used when it is version 1 and matches the raw name's CRC.</summary>
    private static string? UnicodePathExtra(ReadOnlySpan<byte> extra, uint nameCrc)
    {
        string? found = null;
        while (extra.Length >= 4)
        {
            ushort type = BinaryPrimitives.ReadUInt16LittleEndian(extra);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]);
            if (length + 4 > extra.Length)
            {
                throw new BadZipFileException($"Corrupt extra field {type:x4} (size={length})");
            }

            var field = extra.Slice(4, length);
            if (type == 0x7075)
            {
                if (field.Length < 5)
                {
                    throw new BadZipFileException("Corrupt unicode path extra field (0x7075)");
                }

                if (field[0] == 1 && BinaryPrimitives.ReadUInt32LittleEndian(field[1..]) == nameCrc)
                {
                    string unicodeName;
                    try
                    {
                        unicodeName = PythonJson.DecodeUtf8Strict(field[5..]);
                    }
                    catch (PythonJson.DecodeException)
                    {
                        throw new BadZipFileException("Corrupt unicode path extra field (0x7075): invalid utf-8 bytes");
                    }

                    if (unicodeName.Length > 0)
                    {
                        found = unicodeName; // Python keeps scanning, so a later field wins.
                    }
                }
            }

            extra = extra[(4 + length)..];
        }

        return found;
    }

    private static string Utf8(ReadOnlySpan<byte> raw) => PythonJson.DecodeUtf8Strict(raw);

    private static string Cp437(ReadOnlySpan<byte> raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var b in raw)
        {
            sb.Append(b < 0x80 ? (char)b : Cp437High[b - 0x80]);
        }

        return sb.ToString();
    }

    // Python's cp437 codec for bytes 0x80-0xFF.
    private const string Cp437High =
        "ÇüéâäàåçêëèïîìÄÅÉæÆôöòûùÿÖÜ¢£¥₧ƒáíóúñÑªº¿⌐¬½¼¡«»░▒▓│┤╡╢╖╕╣║╗╝╜╛┐└┴┬├─┼╞╟╚╔╩╦╠═╬╧╨╤╥╙╘╒╓╫╪┘┌█▄▌▐▀" +
        "αßΓπΣσµτΦΘΩδ∞φε∩≡±≥≤⌠⌡÷≈°∙·√ⁿ²■\u00a0";
}

/// <summary>The CRC-32 used by zip (and Python's <c>zlib.crc32</c>).</summary>
internal static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    public static uint Compute(ReadOnlySpan<byte> data) => Update(0, data);

    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        crc = ~crc;
        foreach (var b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }
}
