using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace XLightsMcp.Tools;

/// <summary>
/// Python's rules for reading numbers and comparing text, so values from xLights' files are read as upstream reads them.
/// </summary>
internal static partial class PythonText
{
    /// <summary>Python's <c>str.isspace()</c>: .NET's white space plus the separators U+001C to U+001F.</summary>
    public static bool IsSpace(char c) => char.IsWhiteSpace(c) || c is >= '\u001c' and <= '\u001f';

    /// <summary>Python's <c>str.strip()</c>.</summary>
    public static string Strip(string s)
    {
        int start = 0, end = s.Length;
        while (start < end && IsSpace(s[start]))
        {
            start++;
        }

        while (end > start && IsSpace(s[end - 1]))
        {
            end--;
        }

        return s[start..end];
    }

    /// <summary>
    /// Python's <c>int(s)</c>: surrounding white space, a sign, any Unicode decimal digits, and single underscores
    /// between digits are accepted. Values beyond a 64-bit integer are rejected.
    /// </summary>
    public static bool TryParseInt(string? s, out long value)
    {
        value = 0;
        if (s is null)
        {
            return false;
        }

        var ascii = ToAsciiDigits(Strip(s));
        if (ascii is null || !IntPattern().IsMatch(ascii))
        {
            return false;
        }

        return long.TryParse(ascii.Replace("_", ""), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// Python's <c>float(s)</c> for finite values: surrounding white space, Unicode digits, underscores between digits,
    /// <c>1.</c> and <c>.5</c> forms and exponents. <c>inf</c>, <c>nan</c> and overflowing values are rejected, since
    /// JSON can't carry them.
    /// </summary>
    public static bool TryParseFloat(string? s, out double value)
    {
        value = 0;
        if (s is null)
        {
            return false;
        }

        var ascii = ToAsciiDigits(Strip(s));
        if (ascii is null || !FloatPattern().IsMatch(ascii))
        {
            return false;
        }

        return double.TryParse(ascii.Replace("_", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    /// <summary>Replaces Unicode decimal digits with ASCII ones, as Python does before parsing a number.</summary>
    private static string? ToAsciiDigits(string s)
    {
        if (s.All(char.IsAscii))
        {
            return s;
        }

        var sb = new StringBuilder(s.Length);
        foreach (var rune in s.EnumerateRunes())
        {
            if (Rune.IsDigit(rune))
            {
                sb.Append((char)('0' + (int)Rune.GetNumericValue(rune)));
            }
            else if (rune.IsAscii)
            {
                sb.Append((char)rune.Value);
            }
            else
            {
                return null; // no other non-ASCII character can be part of a number
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Python's <c>f"{x:.{digits}f}"</c> for a finite x: the exact binary value rounded half to even, keeping the sign
    /// of a negative value that rounds to zero (<c>-0.0</c>).
    /// </summary>
    public static string FormatFixed(double x, int digits)
    {
        long bits = BitConverter.DoubleToInt64Bits(x);
        bool negative = bits < 0;
        int exponent = (int)((bits >> 52) & 0x7ff);
        long fraction = bits & 0xfffffffffffffL;
        System.Numerics.BigInteger mantissa = exponent == 0 ? fraction : fraction | (1L << 52);
        int shift = (exponent == 0 ? 1 : exponent) - 1075; // x = mantissa × 2^shift

        var scaled = mantissa * System.Numerics.BigInteger.Pow(10, digits);
        System.Numerics.BigInteger q;
        if (shift >= 0)
        {
            q = scaled << shift;
        }
        else
        {
            var den = System.Numerics.BigInteger.One << -shift;
            q = System.Numerics.BigInteger.DivRem(scaled, den, out var r);
            int c = (r * 2).CompareTo(den);
            if (c > 0 || (c == 0 && !q.IsEven))
            {
                q += 1;
            }
        }

        var text = q.ToString(CultureInfo.InvariantCulture).PadLeft(digits + 1, '0');
        if (digits > 0)
        {
            text = text[..^digits] + "." + text[^digits..];
        }

        return negative ? "-" + text : text;
    }

    /// <summary>
    /// Python's <c>repr</c> of a string: quoted with ' (or " when it contains ' but not "), with backslashes, the
    /// quote, and characters Python doesn't print (controls, separators, format characters...) escaped.
    /// </summary>
    public static string Repr(string s)
    {
        char quote = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
        var sb = new StringBuilder().Append(quote);
        foreach (var rune in s.EnumerateRunes())
        {
            int c = rune.Value;
            if (c == quote || c == '\\')
            {
                sb.Append('\\').Append((char)c);
            }
            else if (c is '\t' or '\n' or '\r')
            {
                sb.Append(c == '\t' ? "\\t" : c == '\n' ? "\\n" : "\\r");
            }
            else if (IsPrintable(rune))
            {
                sb.Append(rune.ToString());
            }
            else
            {
                sb.Append(c < 0x100 ? $"\\x{c:x2}" : c < 0x10000 ? $"\\u{c:x4}" : $"\\U{c:x8}");
            }
        }

        return sb.Append(quote).ToString();
    }

    /// <summary>Python's <c>str.isprintable()</c> for one character: everything but these categories, and space is printable.</summary>
    private static bool IsPrintable(Rune rune) => rune.Value == ' ' || Rune.GetUnicodeCategory(rune) is not (
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
        or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        or UnicodeCategory.SpaceSeparator);

    /// <summary>Python's string order: by Unicode code point (.NET's ordinal order is by UTF-16 unit).</summary>
    public static int CompareCodePoints(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return a is null ? (b is null ? 0 : -1) : 1;
        }

        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            char x = a[i], y = b[i];
            if (x != y)
            {
                return CodePointOrder(x) - CodePointOrder(y);
            }
        }

        return a.Length - b.Length;
    }

    /// <summary>Moves surrogates above U+E000–U+FFFF, so UTF-16 units compare in code point order.</summary>
    private static int CodePointOrder(char c) => c >= '\ud800' ? (c >= '\ue000' ? c - 0x800 : c + 0x2000) : c;

    public static readonly IComparer<string> CodePointComparer = Comparer<string>.Create(CompareCodePoints);

    [GeneratedRegex(@"^[+-]?[0-9](?:_?[0-9])*$")]
    private static partial Regex IntPattern();

    [GeneratedRegex(@"^[+-]?(?:[0-9](?:_?[0-9])*(?:\.(?:[0-9](?:_?[0-9])*)?)?|\.[0-9](?:_?[0-9])*)(?:[eE][+-]?[0-9](?:_?[0-9])*)?$")]
    private static partial Regex FloatPattern();
}
