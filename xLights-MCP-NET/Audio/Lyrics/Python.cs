using System.Numerics;

namespace XLightsMcp.Audio.Lyrics;

/// <summary>Python built-ins openai-whisper relies on, where .NET's nearest equivalent can give another answer.</summary>
internal static class Python
{
    /// <summary>The characters <c>str.isspace</c> accepts, which <c>str.strip()</c> removes.</summary>
    private static readonly char[] Whitespace =
    [
        '\t', '\n', '\v', '\f', '\r', '\x1c', '\x1d', '\x1e', '\x1f', ' ', '\x85', '\xa0', '\u1680',
        '\u2000', '\u2001', '\u2002', '\u2003', '\u2004', '\u2005', '\u2006', '\u2007', '\u2008', '\u2009', '\u200a',
        '\u2028', '\u2029', '\u202f', '\u205f', '\u3000',
    ];

    /// <summary><c>str.strip()</c>.</summary>
    public static string Strip(string s) => s.Trim(Whitespace);

    /// <summary>
    /// <c>round(x, 2)</c>: the double nearest to x rounded to two decimals, ties to even, judged on x's exact value
    /// as Python does, not on x × 100 rounded to a double.
    /// </summary>
    public static double Round2(double x)
    {
        if (!double.IsFinite(x) || x == 0)
        {
            return x;
        }

        long bits = BitConverter.DoubleToInt64Bits(x);
        bool negative = bits < 0;
        int exponent = (int)((bits >> 52) & 0x7FF);
        long mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent == 0)
        {
            exponent = 1;
        }
        else
        {
            mantissa |= 1L << 52;
        }

        // |x| = mantissa × 2^shift exactly.
        int shift = exponent - 1075;
        BigInteger scaled = new BigInteger(mantissa) * 100;
        BigInteger n;
        if (shift >= 0)
        {
            n = scaled << shift;
        }
        else
        {
            var divisor = BigInteger.One << -shift;
            n = BigInteger.DivRem(scaled, divisor, out var remainder);
            var twice = remainder * 2;
            if (twice > divisor || (twice == divisor && !n.IsEven))
            {
                n += 1;
            }
        }

        double r = (double)n / 100;
        return negative ? -r : r;
    }
}
