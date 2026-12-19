using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace XLightsMcp.Tools;

/// <summary>
/// Python's <c>json.loads</c> on bytes, as httpx's <c>Response.json()</c> calls it: the same encoding detection, the
/// same accepted documents (NaN and Infinity included, later duplicate keys winning) and the same error messages, so
/// a reply that isn't JSON is reported in the words the Python server would use.
/// </summary>
internal static class PythonJson
{
    /// <summary>A document Python would reject; the message is Python's.</summary>
    internal sealed class DecodeException(string message) : Exception(message);

    /// <summary>Decodes the bytes as <c>json.loads</c> does and parses them.</summary>
    public static JsonNode? Loads(byte[] bytes) => Loads(DecodeText(bytes));

    /// <summary>Parses a document given as code points (a Python str).</summary>
    public static JsonNode? Loads(int[] doc)
    {
        var parser = new Parser(doc);
        int idx = parser.SkipWhitespace(0);
        var (value, end) = parser.ScanValueOrFail(idx);
        end = parser.SkipWhitespace(end);
        if (end != doc.Length)
        {
            throw parser.Error("Extra data", end);
        }

        return value;
    }

    /// <summary>Parses a .NET string, read as code points.</summary>
    public static JsonNode? Loads(string s) => Loads(CodePoints(s));

    private static int[] CodePoints(string s)
    {
        var points = new List<int>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                points.Add(char.ConvertToUtf32(s[i], s[i + 1]));
                i++;
            }
            else
            {
                points.Add(s[i]);
            }
        }

        return [.. points];
    }

    private sealed class Parser(int[] s)
    {
        private static readonly string[] Constants = ["NaN", "Infinity", "-Infinity"];

        private static bool IsWhitespace(int c) => c is ' ' or '\t' or '\n' or '\r';

        public int SkipWhitespace(int i)
        {
            while (i < s.Length && IsWhitespace(s[i]))
            {
                i++;
            }

            return i;
        }

        /// <summary>Python's message format: <c>{msg}: line {L} column {C} (char {pos})</c>.</summary>
        public DecodeException Error(string message, int pos)
        {
            int line = 1, lastNewline = -1;
            for (int i = 0; i < pos && i < s.Length; i++)
            {
                if (s[i] == '\n')
                {
                    line++;
                    lastNewline = i;
                }
            }

            return new DecodeException($"{message}: line {line} column {pos - lastNewline} (char {pos})");
        }

        public (JsonNode? Value, int End) ScanValueOrFail(int idx) =>
            TryScan(idx, out var value, out int end) ? (value, end) : throw Error("Expecting value", idx);

        private bool Matches(int idx, string word)
        {
            if (idx + word.Length > s.Length)
            {
                return false;
            }

            for (int i = 0; i < word.Length; i++)
            {
                if (s[idx + i] != word[i])
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>The scanner's <c>scan_once</c>: false where Python raises StopIteration (no value starts here).</summary>
        private bool TryScan(int idx, out JsonNode? value, out int end)
        {
            value = null;
            end = idx;
            if (idx >= s.Length)
            {
                return false;
            }

            switch (s[idx])
            {
                case '"':
                    (var text, end) = ScanString(idx + 1);
                    value = JsonValue.Create(text);
                    return true;
                case '{':
                    (value, end) = ParseObject(idx + 1);
                    return true;
                case '[':
                    (value, end) = ParseArray(idx + 1);
                    return true;
                case 'n' when Matches(idx, "null"):
                    end = idx + 4;
                    return true;
                case 't' when Matches(idx, "true"):
                    value = JsonValue.Create(true);
                    end = idx + 4;
                    return true;
                case 'f' when Matches(idx, "false"):
                    value = JsonValue.Create(false);
                    end = idx + 5;
                    return true;
            }

            if (TryNumber(idx, out value, out end))
            {
                return true;
            }

            foreach (var constant in Constants)
            {
                if (Matches(idx, constant))
                {
                    // float('nan') and float('inf'), as Python reads them.
                    value = JsonValue.Create(constant switch
                    {
                        "NaN" => double.NaN,
                        "Infinity" => double.PositiveInfinity,
                        _ => double.NegativeInfinity,
                    });
                    end = idx + constant.Length;
                    return true;
                }
            }

            return false;
        }

        /// <summary><c>-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][-+]?[0-9]+)?</c></summary>
        private bool TryNumber(int idx, out JsonNode? value, out int end)
        {
            value = null;
            int i = idx;
            if (i < s.Length && s[i] == '-')
            {
                i++;
            }

            if (i < s.Length && s[i] is >= '1' and <= '9')
            {
                i++;
                while (i < s.Length && IsDigit(s[i]))
                {
                    i++;
                }
            }
            else if (i < s.Length && s[i] == '0')
            {
                i++;
            }
            else
            {
                end = idx;
                return false;
            }

            if (i + 1 < s.Length && s[i] == '.' && IsDigit(s[i + 1]))
            {
                i += 2;
                while (i < s.Length && IsDigit(s[i]))
                {
                    i++;
                }
            }

            if (i < s.Length && s[i] is 'e' or 'E')
            {
                int j = i + 1;
                if (j < s.Length && s[j] is '+' or '-')
                {
                    j++;
                }

                if (j < s.Length && IsDigit(s[j]))
                {
                    while (j < s.Length && IsDigit(s[j]))
                    {
                        j++;
                    }

                    i = j;
                }
            }

            var raw = new StringBuilder(i - idx);
            for (int k = idx; k < i; k++)
            {
                raw.Append((char)s[k]);
            }

            var text = raw.ToString();
            value = JsonNode.Parse(text);
            if (text.AsSpan().IndexOfAny('.', 'e', 'E') >= 0
                && double.IsInfinity(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture)))
            {
                value = JsonValue.Create(text[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity); // overflows to inf
            }

            end = i;
            return true;
        }

        private static bool IsDigit(int c) => c is >= '0' and <= '9';

        /// <summary>
        /// <c>scanstring</c> (strict): <paramref name="end"/> is just past the opening quote. Returns the text and the
        /// index just past the closing quote.
        /// </summary>
        private (string Text, int End) ScanString(int end)
        {
            int begin = end - 1;
            var sb = new StringBuilder();
            while (true)
            {
                if (end >= s.Length)
                {
                    throw Error("Unterminated string starting at", begin);
                }

                int c = s[end];
                if (c == '"')
                {
                    return (sb.ToString(), end + 1);
                }

                if (c < 0x20)
                {
                    throw Error("Invalid control character at", end);
                }

                if (c != '\\')
                {
                    AppendCodePoint(sb, c);
                    end++;
                    continue;
                }

                end++;
                if (end >= s.Length)
                {
                    throw Error("Unterminated string starting at", begin);
                }

                int esc = s[end];
                if (esc != 'u')
                {
                    char ch = esc switch
                    {
                        '"' => '"',
                        '\\' => '\\',
                        '/' => '/',
                        'b' => '\b',
                        'f' => '\f',
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        _ => throw Error("Invalid \\escape", end - 1),
                    };
                    sb.Append(ch);
                    end++;
                    continue;
                }

                int uni = DecodeHex4(end + 1, end);
                end += 5;
                if (uni is >= 0xD800 and <= 0xDBFF && end + 1 < s.Length && s[end] == '\\' && s[end + 1] == 'u')
                {
                    int uni2 = DecodeHex4(end + 2, end + 1);
                    if (uni2 is >= 0xDC00 and <= 0xDFFF)
                    {
                        uni = 0x10000 + (((uni - 0xD800) << 10) | (uni2 - 0xDC00));
                        end += 6;
                    }
                }

                AppendCodePoint(sb, uni);
            }
        }

        private int DecodeHex4(int start, int errorPos)
        {
            if (start + 4 > s.Length)
            {
                throw Error("Invalid \\uXXXX escape", errorPos);
            }

            int value = 0;
            for (int i = start; i < start + 4; i++)
            {
                int d = s[i] switch
                {
                    >= '0' and <= '9' => s[i] - '0',
                    >= 'a' and <= 'f' => s[i] - 'a' + 10,
                    >= 'A' and <= 'F' => s[i] - 'A' + 10,
                    _ => -1,
                };
                if (d < 0)
                {
                    throw Error("Invalid \\uXXXX escape", errorPos);
                }

                value = (value << 4) | d;
            }

            return value;
        }

        private static void AppendCodePoint(StringBuilder sb, int c)
        {
            if (c > 0xFFFF)
            {
                sb.Append(char.ConvertFromUtf32(c));
            }
            else
            {
                sb.Append((char)c); // lone surrogates kept, as Python keeps them
            }
        }

        private int At(int i) => i < s.Length ? s[i] : -1;

        private (JsonNode Value, int End) ParseObject(int end)
        {
            var obj = new JsonObject();
            end = SkipWhitespace(end);
            if (At(end) == '}')
            {
                return (obj, end + 1);
            }

            if (At(end) != '"')
            {
                throw Error("Expecting property name enclosed in double quotes", end);
            }

            end++;
            while (true)
            {
                (var key, end) = ScanString(end);
                end = SkipWhitespace(end);
                if (At(end) != ':')
                {
                    throw Error("Expecting ':' delimiter", end);
                }

                end = SkipWhitespace(end + 1);
                (var value, end) = ScanValueOrFail(end);
                obj[key] = value; // a repeated key keeps its first place and takes the last value, as a dict does
                end = SkipWhitespace(end);
                int next = At(end);
                end++;
                if (next == '}')
                {
                    return (obj, end);
                }

                if (next != ',')
                {
                    throw Error("Expecting ',' delimiter", end - 1);
                }

                int comma = end - 1;
                end = SkipWhitespace(end);
                next = At(end);
                end++;
                if (next != '"')
                {
                    throw next == '}'
                        ? Error("Illegal trailing comma before end of object", comma)
                        : Error("Expecting property name enclosed in double quotes", end - 1);
                }
            }
        }

        private (JsonNode Value, int End) ParseArray(int end)
        {
            var array = new JsonArray();
            end = SkipWhitespace(end);
            if (At(end) == ']')
            {
                return (array, end + 1);
            }

            while (true)
            {
                (var value, end) = ScanValueOrFail(end);
                array.Add(value);
                end = SkipWhitespace(end);
                int next = At(end);
                end++;
                if (next == ']')
                {
                    return (array, end);
                }

                if (next != ',')
                {
                    throw Error("Expecting ',' delimiter", end - 1);
                }

                int comma = end - 1;
                end = SkipWhitespace(end);
                if (At(end) == ']')
                {
                    throw Error("Illegal trailing comma before end of array", comma);
                }
            }
        }
    }

    /// <summary>
    /// <c>bytes.decode(json.detect_encoding(b), 'surrogatepass')</c>, as code points. Undecodable bytes fail with
    /// Python's UnicodeDecodeError message.
    /// </summary>
    internal static int[] DecodeText(byte[] b)
    {
        ReadOnlySpan<byte> span = b;
        if (span.StartsWith((byte[])[0x00, 0x00, 0xFE, 0xFF]) || span.StartsWith((byte[])[0xFF, 0xFE, 0x00, 0x00]))
        {
            return DecodeWide(b, "utf-32", bigEndian: span[0] == 0, width: 4, skip: 4);
        }

        if (span.StartsWith((byte[])[0xFE, 0xFF]) || span.StartsWith((byte[])[0xFF, 0xFE]))
        {
            return DecodeWide(b, "utf-16", bigEndian: span[0] == 0xFE, width: 2, skip: 2);
        }

        if (span.StartsWith((byte[])[0xEF, 0xBB, 0xBF]))
        {
            return DecodeUtf8(span[3..]);
        }

        if (b.Length >= 4)
        {
            if (b[0] == 0)
            {
                return b[1] != 0
                    ? DecodeWide(b, "utf-16-be", bigEndian: true, width: 2, skip: 0)
                    : DecodeWide(b, "utf-32-be", bigEndian: true, width: 4, skip: 0);
            }

            if (b[1] == 0)
            {
                return b[2] != 0 || b[3] != 0
                    ? DecodeWide(b, "utf-16-le", bigEndian: false, width: 2, skip: 0)
                    : DecodeWide(b, "utf-32-le", bigEndian: false, width: 4, skip: 0);
            }
        }
        else if (b.Length == 2)
        {
            if (b[0] == 0)
            {
                return DecodeWide(b, "utf-16-be", bigEndian: true, width: 2, skip: 0);
            }

            if (b[1] == 0)
            {
                return DecodeWide(b, "utf-16-le", bigEndian: false, width: 2, skip: 0);
            }
        }

        return DecodeUtf8(span);
    }

    private static bool IsContinuation(byte c) => (c & 0xC0) == 0x80;

    /// <summary>
    /// <c>bytes.decode('utf-8')</c> with the default (strict) error handler, which also rejects encoded surrogates.
    /// Throws <see cref="DecodeException"/> with Python's message.
    /// </summary>
    public static string DecodeUtf8Strict(ReadOnlySpan<byte> s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (int c in DecodeUtf8(s, surrogatePass: false))
        {
            sb.Append(char.ConvertFromUtf32(c));
        }

        return sb.ToString();
    }

    /// <summary>CPython's UTF-8 decoder, by default with the surrogatepass error handler.</summary>
    private static int[] DecodeUtf8(ReadOnlySpan<byte> s, bool surrogatePass = true)
    {
        var points = new List<int>(s.Length);
        int i = 0;
        while (i < s.Length)
        {
            byte c = s[i];
            if (c < 0x80)
            {
                points.Add(c);
                i++;
                continue;
            }

            int left = s.Length - i;
            string reason;
            int length;
            if (c < 0xC2)
            {
                (reason, length) = ("invalid start byte", 1);
            }
            else if (c < 0xE0)
            {
                if (left < 2)
                {
                    (reason, length) = ("unexpected end of data", left);
                }
                else if (!IsContinuation(s[i + 1]))
                {
                    (reason, length) = ("invalid continuation byte", 1);
                }
                else
                {
                    points.Add(((c & 0x1F) << 6) | (s[i + 1] & 0x3F));
                    i += 2;
                    continue;
                }
            }
            else if (c < 0xF0)
            {
                bool BadSecond(byte c2) => !IsContinuation(c2) || (c2 < 0xA0 ? c == 0xE0 : c == 0xED);
                if (left < 3)
                {
                    (reason, length) = left >= 2 && BadSecond(s[i + 1])
                        ? ("invalid continuation byte", 1)
                        : ("unexpected end of data", left);
                }
                else if (BadSecond(s[i + 1]))
                {
                    (reason, length) = ("invalid continuation byte", 1);
                }
                else if (!IsContinuation(s[i + 2]))
                {
                    (reason, length) = ("invalid continuation byte", 2);
                }
                else
                {
                    points.Add(((c & 0x0F) << 12) | ((s[i + 1] & 0x3F) << 6) | (s[i + 2] & 0x3F));
                    i += 3;
                    continue;
                }
            }
            else if (c < 0xF5)
            {
                bool BadSecond(byte c2) => !IsContinuation(c2) || (c2 < 0x90 ? c == 0xF0 : c == 0xF4);
                if (left < 4)
                {
                    if (left >= 2 && BadSecond(s[i + 1]))
                    {
                        (reason, length) = ("invalid continuation byte", 1);
                    }
                    else if (left >= 3 && !IsContinuation(s[i + 2]))
                    {
                        (reason, length) = ("invalid continuation byte", 2);
                    }
                    else
                    {
                        (reason, length) = ("unexpected end of data", left);
                    }
                }
                else if (BadSecond(s[i + 1]))
                {
                    (reason, length) = ("invalid continuation byte", 1);
                }
                else if (!IsContinuation(s[i + 2]))
                {
                    (reason, length) = ("invalid continuation byte", 2);
                }
                else if (!IsContinuation(s[i + 3]))
                {
                    (reason, length) = ("invalid continuation byte", 3);
                }
                else
                {
                    points.Add(((c & 0x07) << 18) | ((s[i + 1] & 0x3F) << 12) | ((s[i + 2] & 0x3F) << 6) | (s[i + 3] & 0x3F));
                    i += 4;
                    continue;
                }
            }
            else
            {
                (reason, length) = ("invalid start byte", 1);
            }

            // surrogatepass: an encoded surrogate (ED A0..BF 80..BF) decodes to the surrogate itself.
            if (surrogatePass && left >= 3 && (c & 0xF0) == 0xE0 && IsContinuation(s[i + 1]) && IsContinuation(s[i + 2]))
            {
                int cp = ((c & 0x0F) << 12) | ((s[i + 1] & 0x3F) << 6) | (s[i + 2] & 0x3F);
                if (cp is >= 0xD800 and <= 0xDFFF)
                {
                    points.Add(cp);
                    i += 3;
                    continue;
                }
            }

            throw new DecodeException(UnicodeError("utf-8", s, i, length, reason));
        }

        return [.. points];
    }

    private static string UnicodeError(string encoding, ReadOnlySpan<byte> s, int start, int length, string reason) =>
        length == 1
            ? $"'{encoding}' codec can't decode byte 0x{s[start]:x2} in position {start}: {reason}"
            : $"'{encoding}' codec can't decode bytes in position {start}-{start + length - 1}: {reason}";

    /// <summary>UTF-16 and UTF-32 (with surrogatepass). Rare from a web server, so errors are reported more simply.</summary>
    private static int[] DecodeWide(byte[] b, string encoding, bool bigEndian, int width, int skip)
    {
        var points = new List<int>();
        int i = skip;
        int Unit(int at) => width == 2
            ? (bigEndian ? (b[at] << 8) | b[at + 1] : b[at] | (b[at + 1] << 8))
            : (bigEndian ? (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3]
                         : b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24));
        while (i + width <= b.Length)
        {
            int u = Unit(i);
            if (width == 2 && u is >= 0xD800 and <= 0xDBFF && i + 4 <= b.Length && Unit(i + 2) is >= 0xDC00 and <= 0xDFFF)
            {
                points.Add(char.ConvertToUtf32((char)u, (char)Unit(i + 2)));
                i += 4;
                continue;
            }

            if (width == 4 && (uint)u > 0x10FFFF)
            {
                throw new DecodeException(UnicodeError(encoding, b, i, 4, "code point not in range(0x110000)"));
            }

            points.Add(u);
            i += width;
        }

        if (i < b.Length)
        {
            throw new DecodeException(UnicodeError(encoding, b, i, b.Length - i, "truncated data"));
        }

        return [.. points];
    }
}
