using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

/// <summary>Expected texts are pydantic_core 2.50's to_json and FastMCP 1.30's _convert_to_content output.</summary>
public sealed class PythonOutputTests
{
    [Theory]
    [InlineData(0.0, "0.0")]
    [InlineData(-0.0, "-0.0")]
    [InlineData(1.0, "1.0")]
    [InlineData(1.5, "1.5")]
    [InlineData(100000.0, "100000.0")]
    [InlineData(1e15, "1000000000000000.0")]
    [InlineData(1e16, "1e+16")]
    [InlineData(1.2345e16, "1.2345e+16")]
    [InlineData(1e22, "1e+22")]
    [InlineData(0.001, "0.001")]
    [InlineData(0.0001, "0.0001")]
    [InlineData(0.00001, "0.00001")]
    [InlineData(1.5e-7, "1.5e-7")]
    [InlineData(1e-6, "1e-6")]
    [InlineData(5e-5, "0.00005")]
    [InlineData(9.999e-5, "0.00009999")]
    [InlineData(0.000123, "0.000123")]
    [InlineData(123456789.123, "123456789.123")]
    [InlineData(1.0 / 3, "0.3333333333333333")]
    [InlineData(5e-324, "5e-324")]
    [InlineData(double.MaxValue, "1.7976931348623157e+308")]
    [InlineData(12345678901234567.0, "1.2345678901234568e+16")]
    [InlineData(-2.5, "-2.5")]
    [InlineData(double.NaN, "NaN")]
    [InlineData(double.PositiveInfinity, "Infinity")]
    [InlineData(double.NegativeInfinity, "-Infinity")]
    public void FormatsFloatsAsPydantic(double value, string expected) =>
        Assert.Equal(expected, PythonOutput.FormatFloat(value));

    [Fact]
    public void IndentsAsPydantic()
    {
        var value = PythonJson.Loads("""{"a": [], "b": {}, "c": [1, [2, {}]], "d": null, "e": true, "g": 1000000000000000000000000000000}""");
        Assert.Equal(
            "{\n  \"a\": [],\n  \"b\": {},\n  \"c\": [\n    1,\n    [\n      2,\n      {}\n    ]\n  ],\n" +
            "  \"d\": null,\n  \"e\": true,\n  \"g\": 1000000000000000000000000000000\n}",
            PythonOutput.ToJson(value));
    }

    [Fact]
    public void EscapesOnlyWhatPydanticEscapes()
    {
        var s = string.Concat(Enumerable.Range(0, 0x80).Select(i => (char)i)) + "\u00e9\u2028\u2029\U0001F600\ufeff";
        Assert.Equal(
            "\"\\u0000\\u0001\\u0002\\u0003\\u0004\\u0005\\u0006\\u0007\\b\\t\\n\\u000b\\f\\r\\u000e\\u000f" +
            "\\u0010\\u0011\\u0012\\u0013\\u0014\\u0015\\u0016\\u0017\\u0018\\u0019\\u001a\\u001b\\u001c\\u001d\\u001e\\u001f" +
            " !\\\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\\\]^_`abcdefghijklmnopqrstuvwxyz{|}~\u007f" +
            "\u00e9\u2028\u2029\U0001F600\ufeff\"",
            PythonOutput.ToJson(JsonValue.Create(s)));
    }

    [Fact]
    public void LoneSurrogateFailsAsPydanticDoes()
    {
        var ex = Assert.Throws<McpException>(() => PythonOutput.ToJson(JsonValue.Create("ab\ud800")));
        Assert.Equal(
            "Error serializing to JSON: UnicodeEncodeError: 'utf-8' codec can't encode character '\\ud800' in position 2: " +
            "surrogates not allowed",
            ex.Message);
    }

    [Fact]
    public void ListsBecomeOneBlockPerItem()
    {
        var blocks = PythonOutput.Content(PythonJson.Loads("""[1, "a", {"x": 1}, null, [2, ["b"]]]"""));
        Assert.Equal(["1", "a", "{\n  \"x\": 1\n}", "2", "b"], blocks.Select(b => ((TextContentBlock)b).Text));
    }

    [Fact]
    public void StringsAreSentAsTheyAreAndNullAsNothing()
    {
        Assert.Equal("just text", ((TextContentBlock)PythonOutput.Content(JsonValue.Create("just text")).Single()).Text);
        Assert.Empty(PythonOutput.Content(null));
    }

    /// <summary>Doubles keep their .0 through the tools' serializer options, in records and in JSON nodes alike.</summary>
    [Fact]
    public void SerializerKeepsFloatsFloats()
    {
        var node = new JsonObject { ["count"] = 3, ["tempo"] = 120.0, ["values"] = new JsonArray(1.0, 2, double.NaN) };
        var json = JsonSerializer.Serialize(node, PythonOutput.SerializerOptions);
        Assert.Equal("""{"count":3,"tempo":120.0,"values":[1.0,2,NaN]}""", json);
        Assert.Equal("{\n  \"count\": 3,\n  \"tempo\": 120.0,\n  \"values\": [\n    1.0,\n    2,\n    NaN\n  ]\n}",
            PythonOutput.ToJson(PythonJson.Loads(json)));

        var record = JsonSerializer.Serialize(new Sample(2, 0.5f, [1.0, 1e-6]), PythonOutput.SerializerOptions);
        Assert.Equal("""{"n":2,"f":0.5,"values":[1.0,1e-6]}""", record);
    }

    private sealed record Sample(
        [property: System.Text.Json.Serialization.JsonPropertyName("n")] int N,
        [property: System.Text.Json.Serialization.JsonPropertyName("f")] float F,
        [property: System.Text.Json.Serialization.JsonPropertyName("values")] double[] Values);
}
