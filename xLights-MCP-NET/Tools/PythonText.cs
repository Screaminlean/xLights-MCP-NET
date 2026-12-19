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
    /// Python's <c>round(x, digits)</c> for a finite x: the exact binary value rounded half to even, then the nearest
    /// double to that decimal.
    /// </summary>
    public static double Round(double x, int digits) =>
        double.Parse(FormatFixed(x, digits), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>Python's <c>f"{x:.{digits}%}"</c>: x × 100 (as a double), formatted with <see cref="FormatFixed"/>.</summary>
    public static string FormatPercent(double x, int digits)
    {
        double scaled = x * 100;
        return (double.IsNaN(scaled) ? "nan" : double.IsInfinity(scaled) ? (scaled > 0 ? "inf" : "-inf")
            : FormatFixed(scaled, digits)) + "%";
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

    /// <summary>
    /// Python's <c>repr</c> of a float: the shortest digits that read back exactly, in positional notation from 1e-4
    /// up to 1e16 (always with a fractional part) and otherwise as <c>d.ddde±XX</c>.
    /// </summary>
    public static string ReprFloat(double x)
    {
        if (double.IsNaN(x))
        {
            return "nan";
        }

        if (double.IsInfinity(x))
        {
            return x > 0 ? "inf" : "-inf";
        }

        var sign = x < 0 || (x == 0 && double.IsNegative(x)) ? "-" : "";
        if (x == 0)
        {
            return sign + "0.0";
        }

        // "R" gives the shortest round-trip digits, as mantissa[E exponent].
        var shortest = Math.Abs(x).ToString("R", CultureInfo.InvariantCulture);
        int ePos = shortest.IndexOf('E');
        var mantissa = ePos >= 0 ? shortest[..ePos] : shortest;
        int exponent = ePos >= 0 ? int.Parse(shortest[(ePos + 1)..], CultureInfo.InvariantCulture) : 0;
        int point = mantissa.IndexOf('.');
        var digits = mantissa.Replace(".", "");
        int decpt = (point >= 0 ? point : mantissa.Length) + exponent; // x = 0.DIGITS × 10^decpt
        int lead = digits.Length - digits.TrimStart('0').Length;
        digits = digits.Trim('0');
        decpt -= lead;

        if (decpt > -4 && decpt <= 16)
        {
            if (decpt <= 0)
            {
                return sign + "0." + new string('0', -decpt) + digits;
            }

            return decpt >= digits.Length
                ? sign + digits + new string('0', decpt - digits.Length) + ".0"
                : sign + digits[..decpt] + "." + digits[decpt..];
        }

        int e = decpt - 1;
        var body = digits.Length == 1 ? digits : digits[0] + "." + digits[1..];
        return $"{sign}{body}e{(e < 0 ? "-" : "+")}{Math.Abs(e):00}";
    }

    /// <summary>
    /// Python's <c>str.lower()</c>. Where .NET's invariant lower-casing differs: U+0130 (İ) becomes two characters, and
    /// a capital sigma at the end of a word becomes the final sigma (ς), by Python's <c>handle_capital_sigma</c>.
    /// </summary>
    public static string Lower(string s)
    {
        if (!s.Contains('\u0130') && !s.Contains('\u03A3'))
        {
            return s.ToLowerInvariant();
        }

        var runes = s.EnumerateRunes().ToArray();
        var result = new StringBuilder(s.Length + 4);
        for (int i = 0; i < runes.Length; i++)
        {
            var rune = runes[i];
            if (rune.Value == 0x130)
            {
                result.Append("i\u0307");
            }
            else if (rune.Value == 0x3A3)
            {
                result.Append(IsFinalSigma(runes, i) ? '\u03C2' : '\u03C3');
            }
            else
            {
                result.Append(Rune.ToLowerInvariant(rune).ToString());
            }
        }

        return result.ToString();
    }

    // Final when a cased letter comes before it and none after it, skipping case-ignorable characters both ways.
    private static bool IsFinalSigma(Rune[] runes, int index)
    {
        int j = index - 1;
        while (j >= 0 && IsCaseIgnorable(runes[j]))
        {
            j--;
        }

        if (j < 0 || !IsCased(runes[j]))
        {
            return false;
        }

        j = index + 1;
        while (j < runes.Length && IsCaseIgnorable(runes[j]))
        {
            j++;
        }

        return j == runes.Length || !IsCased(runes[j]);
    }

    private static bool IsCased(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter;

    // Unicode's Case_Ignorable: these categories plus the word-break MidLetter, MidNumLet and Single_Quote characters.
    private static bool IsCaseIgnorable(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark
            or UnicodeCategory.Format or UnicodeCategory.ModifierLetter or UnicodeCategory.ModifierSymbol
        || rune.Value is 0x27 or 0x2E or 0x3A or 0xB7 or 0x387 or 0x55F or 0x5F4 or 0x2018 or 0x2019 or 0x2024
            or 0x2027 or 0xFE13 or 0xFE52 or 0xFE55 or 0xFF07 or 0xFF0E or 0xFF1A;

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
