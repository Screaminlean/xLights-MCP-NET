using System.Numerics;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

/// <summary>Expected values come from CPython 3.13 run with PYTHONHASHSEED=0.</summary>
public sealed class PythonEmulationTests
{
    [Theory]
    [InlineData("", 0L)]
    [InlineData("a", 4644417185603328019L)]
    [InlineData("abc", -4594863902769663758L)]
    [InlineData("Stop The Cavalry", -3939448019643825139L)]
    [InlineData("Arch-1", 4600407833640496943L)]
    [InlineData("arches", 8261475827331652229L)]
    [InlineData("\u00dcn\u00efc\u00f8d\u00e9", -1210998401977412913L)]
    [InlineData("\u20acuro sign", -8776218950367324126L)]
    [InlineData("\U0001F600 emoji", 4221181318066111017L)]
    [InlineData("12345678", 3785724242978802311L)]
    [InlineData("exactly8", -7020876967557843569L)]
    public void StringHash(string s, long expected) => Assert.Equal(expected, PythonHash.Hash(s));

    [Theory]
    [InlineData("0", new[] { 0, 1, 0, 2, 4, 3, 0, 1 })]
    [InlineData("1", new[] { 0, 0, 1, 0, 3, 6, 0, 1 })]
    [InlineData("-5", new[] { 0, 1, 2, 0, 3, 6, 0, 2 })]
    [InlineData("9223372036854775808", new[] { 0, 0, 0, 0, 2, 6, 0, 2 })]
    [InlineData("1099511627783", new[] { 0, 1, 2, 1, 4, 3, 0, 1 })]
    [InlineData("8261475827331652229", new[] { 0, 0, 0, 1, 4, 1, 0, 0 })]
    public void RandomChoice(string seed, int[] expected)
    {
        var random = new PythonRandom(BigInteger.Parse(seed));
        int[] sizes = [1, 2, 3, 4, 5, 7, 1, 3];
        Assert.Equal(expected, sizes.Select(n => random.Choice(Enumerable.Range(0, n).ToList())));
    }

    [Theory]
    [InlineData(new[] { "arch", "tree" }, new[] { "arch", "tree" }, "arch")]
    [InlineData(new[] { "tree", "arch" }, new[] { "arch", "tree" }, "arch")]
    [InlineData(new[] { "custom", "single_line", "custom", "single_line" }, new[] { "single_line", "custom" }, "single_line")]
    [InlineData(
        new[] { "other", "window", "custom", "tree", "arch", "poly_line", "single_line" },
        new[] { "custom", "window", "other", "tree", "single_line", "poly_line", "arch" },
        "custom")]
    public void SetOrderAndMostCommon(string[] items, string[] order, string mostCommon)
    {
        Assert.Equal(order, PythonHash.SetOrder(items));
        Assert.Equal(mostCommon, PythonHash.MostCommon(items));
    }

    [Theory]
    [InlineData(0.25, 1, "0.2")]
    [InlineData(0.35, 1, "0.3")]
    [InlineData(2.5, 0, "2")]
    [InlineData(3.5, 0, "4")]
    [InlineData(95.703125, 0, "96")]
    [InlineData(-0.04, 1, "-0.0")]
    [InlineData(0.0, 3, "0.000")]
    [InlineData(-0.0, 1, "-0.0")]
    [InlineData(123.456, 3, "123.456")]
    [InlineData(1e20, 1, "100000000000000000000.0")]
    [InlineData(5e-324, 3, "0.000")]
    [InlineData(0.125, 2, "0.12")]
    [InlineData(266.1234, 1, "266.1")]
    [InlineData(0.05, 1, "0.1")]
    public void FixedFormat(double x, int digits, string expected) => Assert.Equal(expected, PythonText.FormatFixed(x, digits));

    [Theory]
    [InlineData(-7L, 3, 2)]
    [InlineData(7L, 3, 1)]
    [InlineData(long.MinValue, 7, 6)]
    public void FloorMod(long a, int n, int expected) => Assert.Equal(expected, PythonHash.FloorMod(a, n));

    [Theory]
    [InlineData("\t", "'\\t'")]
    [InlineData("a\nb", "'a\\nb'")]
    [InlineData("\u0000\u007f\u0080\u00a0\u00ad", "'\\x00\\x7f\\x80\\xa0\\xad'")]
    [InlineData("\u00e9\u20ac\U0001F600", "'\u00e9\u20ac\U0001F600'")]
    [InlineData("\u2028", "'\\u2028'")]
    [InlineData("it's", "\"it's\"")]
    [InlineData("say \"hi\" it's", "'say \"hi\" it\\'s'")]
    [InlineData("c:\\x", "'c:\\\\x'")]
    public void Repr(string s, string expected) => Assert.Equal(expected, PythonText.Repr(s));
}
