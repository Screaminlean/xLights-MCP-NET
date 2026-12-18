using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using XLightsMcp.Tools;

namespace XLightsMcp.Audio.Tests;

/// <summary>
/// PythonJson against CPython 3.13's json.loads on bytes. The fixture is written by tools/json_oracle.py: hand-made
/// documents, broken UTF-8 and other encodings, and random mutations of valid documents.
/// </summary>
public sealed class PythonJsonTests
{
    public static TheoryData<int> Cases()
    {
        var data = new TheoryData<int>();
        for (int i = 0; i < Fixture.Count; i++)
        {
            data.Add(i);
        }

        return data;
    }

    private static readonly JsonArray Fixture = (JsonArray)PythonJson.Loads(
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "python_json.json")))!;

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesPython(int index)
    {
        var testCase = (JsonObject)Fixture[index]!;
        var input = Convert.FromHexString(testCase["input"]!.GetValue<string>());
        if (testCase["error"] is { } error)
        {
            var ex = Assert.Throws<PythonJson.DecodeException>(() => PythonJson.Loads(input));
            Assert.Equal(error.GetValue<string>(), ex.Message);
        }
        else
        {
            var value = PythonJson.Loads(input);
            if (!SameValue(testCase["value"], value))
            {
                Assert.Fail($"expected {PythonOutput.ToJson(testCase["value"])}, got {PythonOutput.ToJson(value)}");
            }
        }
    }

    [Fact]
    public void RepeatedKeyKeepsFirstPlaceAndLastValue()
    {
        var obj = (JsonObject)PythonJson.Loads("""{"a": 1, "b": 2, "a": 3}""")!;
        Assert.Equal(["a", "b"], obj.Select(p => p.Key));
        Assert.Equal(3, obj["a"]!.GetValue<int>());
    }

    /// <summary>Numbers compare by value: Python prints 1E5 as 100000.0, and -0 as 0.</summary>
    private static bool SameValue(JsonNode? expected, JsonNode? actual)
    {
        switch (expected, actual)
        {
            case (null, null):
                return true;
            case (JsonObject e, JsonObject a):
                return e.Count == a.Count
                    && e.Zip(a).All(p => p.First.Key == p.Second.Key && SameValue(p.First.Value, p.Second.Value));
            case (JsonArray e, JsonArray a):
                return e.Count == a.Count && e.Zip(a).All(p => SameValue(p.First, p.Second));
            case (JsonValue e, JsonValue a) when a.GetValue<object>() is double d:
                // NaN and the infinities: the fixture names them, PythonJson holds the double
                return e.GetValueKind() == JsonValueKind.String && e.GetValue<string>() == PythonOutput.FormatFloat(d);
            case (JsonValue e, JsonValue a) when e.GetValueKind() == JsonValueKind.Number && a.GetValueKind() == JsonValueKind.Number:
                var (et, at) = (e.ToJsonString(), a.ToJsonString());
                bool eInt = !et.AsSpan().ContainsAny(".eE"), aInt = !at.AsSpan().ContainsAny(".eE");
                return eInt && aInt
                    ? BigInteger.Parse(et, CultureInfo.InvariantCulture) == BigInteger.Parse(at, CultureInfo.InvariantCulture)
                    : eInt == aInt && double.Parse(et, CultureInfo.InvariantCulture) == double.Parse(at, CultureInfo.InvariantCulture);
            case (JsonValue e, JsonValue a):
                return e.GetValueKind() == a.GetValueKind() && e.ToJsonString() == a.ToJsonString();
            default:
                return false;
        }
    }
}
