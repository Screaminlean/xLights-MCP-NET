using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace XLightsMcp.Tools;

/// <summary>
/// Tool results as text exactly as the Python server sends them. Its MCP framework (FastMCP) turns a returned value
/// into content with <c>_convert_to_content</c>: a list becomes one block per item, a string is sent as it is, None
/// becomes no content, and anything else is <c>pydantic_core.to_json(value, indent=2)</c>.
/// </summary>
/// <remarks>
/// C# writes the double 1.0 as <c>1</c>, losing the difference between Python's int and float that the text shows.
/// So tools are serialized with <see cref="SerializerOptions"/>, which writes every double as pydantic would; the
/// tool-call filter then reads that JSON back with <see cref="PythonJson"/> and renders it with <see cref="Content"/>.
/// </remarks>
internal static class PythonOutput
{
    /// <summary>The SDK's options, with doubles and JSON nodes written so floats stay floats.</summary>
    public static JsonSerializerOptions SerializerOptions { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions);
        options.Converters.Add(new DoubleConverter());
        options.Converters.Add(new SingleConverter());
        options.Converters.Add(new NodeConverterFactory());
        options.MakeReadOnly();
        return options;
    }

    /// <summary>FastMCP's <c>_convert_to_content</c> for a value read back from a tool's JSON.</summary>
    public static List<ContentBlock> Content(JsonNode? value)
    {
        var blocks = new List<ContentBlock>();
        Convert(value, blocks);
        return blocks;
    }

    private static void Convert(JsonNode? value, List<ContentBlock> blocks)
    {
        switch (value)
        {
            case null:
                return;
            case JsonArray array:
                foreach (var item in array)
                {
                    Convert(item, blocks);
                }

                return;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                blocks.Add(new TextContentBlock { Text = v.GetValue<string>() });
                return;
            default:
                blocks.Add(new TextContentBlock { Text = ToJson(value) });
                return;
        }
    }

    /// <summary><c>pydantic_core.to_json(value, indent=2)</c>.</summary>
    public static string ToJson(JsonNode? value)
    {
        var sb = new StringBuilder();
        Write(sb, value, 0);
        return sb.ToString();
    }

    private static void Write(StringBuilder sb, JsonNode? node, int depth)
    {
        switch (node)
        {
            case null:
                sb.Append("null");
                break;
            case JsonObject obj when obj.Count == 0:
                sb.Append("{}");
                break;
            case JsonObject obj:
                sb.Append('{');
                bool firstProperty = true;
                foreach (var (key, item) in obj)
                {
                    sb.Append(firstProperty ? "\n" : ",\n").Append(' ', 2 * (depth + 1));
                    WriteString(sb, key);
                    sb.Append(": ");
                    Write(sb, item, depth + 1);
                    firstProperty = false;
                }

                sb.Append('\n').Append(' ', 2 * depth).Append('}');
                break;
            case JsonArray array when array.Count == 0:
                sb.Append("[]");
                break;
            case JsonArray array:
                sb.Append('[');
                for (int i = 0; i < array.Count; i++)
                {
                    sb.Append(i == 0 ? "\n" : ",\n").Append(' ', 2 * (depth + 1));
                    Write(sb, array[i], depth + 1);
                }

                sb.Append('\n').Append(' ', 2 * depth).Append(']');
                break;
            case JsonValue value:
                WriteValue(sb, value);
                break;
        }
    }

    private static void WriteValue(StringBuilder sb, JsonValue value)
    {
        switch (value.GetValue<object>())
        {
            case JsonElement e:
                switch (e.ValueKind)
                {
                    case JsonValueKind.String:
                        WriteString(sb, e.GetString()!);
                        break;
                    case JsonValueKind.Number:
                        sb.Append(FormatNumber(e.GetRawText()));
                        break;
                    case JsonValueKind.True:
                        sb.Append("true");
                        break;
                    case JsonValueKind.False:
                        sb.Append("false");
                        break;
                    default:
                        sb.Append("null");
                        break;
                }

                break;
            case string s:
                WriteString(sb, s);
                break;
            case bool b:
                sb.Append(b ? "true" : "false");
                break;
            case double d:
                sb.Append(FormatFloat(d));
                break;
            case float f:
                sb.Append(FormatFloat(f));
                break;
            case decimal m:
                sb.Append(FormatFloat((double)m));
                break;
            case IFormattable integer:
                sb.Append(integer.ToString(null, CultureInfo.InvariantCulture));
                break;
            default:
                sb.Append(value.ToJsonString());
                break;
        }
    }

    /// <summary>A JSON number as Python reads and pydantic prints it: with a fraction or exponent it's a float.</summary>
    private static string FormatNumber(string raw) =>
        raw.AsSpan().IndexOfAny('.', 'e', 'E') >= 0
            ? FormatFloat(double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture))
            : BigInteger.Parse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// A float as pydantic prints it (Ryu's format): the shortest digits that read back exactly, written plainly
    /// from 1e-5 up to 1e16 (whole numbers with <c>.0</c>), otherwise with an exponent such as <c>1e-6</c> or
    /// <c>1.5e+16</c>; NaN and the infinities by name.
    /// </summary>
    public static string FormatFloat(double x)
    {
        if (double.IsNaN(x))
        {
            return "NaN";
        }

        if (double.IsInfinity(x))
        {
            return x > 0 ? "Infinity" : "-Infinity";
        }

        if (x == 0)
        {
            return double.IsNegative(x) ? "-0.0" : "0.0";
        }

        // Shortest round-trip digits, and kk such that x = 0.DIGITS × 10^kk.
        var r = Math.Abs(x).ToString("R", CultureInfo.InvariantCulture);
        int e = r.IndexOf('E');
        int exponent = e < 0 ? 0 : int.Parse(r.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var mantissa = e < 0 ? r : r[..e];
        int dot = mantissa.IndexOf('.');
        int intDigits = dot < 0 ? mantissa.Length : dot;
        var digits = mantissa.Replace(".", "", StringComparison.Ordinal);
        int leading = digits.Length - digits.TrimStart('0').Length;
        digits = digits.Trim('0');
        int kk = intDigits - leading + exponent;
        int n = digits.Length;
        int k = kk - n;

        var sb = new StringBuilder(x < 0 ? "-" : "");
        if (k >= 0 && kk <= 16)
        {
            sb.Append(digits).Append('0', k).Append(".0");
        }
        else if (kk > 0 && kk <= 16)
        {
            sb.Append(digits, 0, kk).Append('.').Append(digits, kk, n - kk);
        }
        else if (kk > -5 && kk <= 0)
        {
            sb.Append("0.").Append('0', -kk).Append(digits);
        }
        else
        {
            sb.Append(digits[0]);
            if (n > 1)
            {
                sb.Append('.').Append(digits, 1, n - 1);
            }

            int exp = kk - 1;
            sb.Append('e').Append(exp < 0 ? '-' : '+').Append(Math.Abs(exp));
        }

        return sb.ToString();
    }

    /// <summary>A JSON string as pydantic writes it: only quotes, backslashes and control characters escaped.</summary>
    private static void WriteString(StringBuilder sb, string s)
    {
        sb.Append('"');
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case < ' ':
                    sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    break;
                default:
                    if (char.IsSurrogate(c) && !(char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])))
                    {
                        throw new McpException(
                            "Error serializing to JSON: UnicodeEncodeError: 'utf-8' codec can't encode character " +
                            $"'\\u{(int)c:x4}' in position {CodePointIndex(s, i)}: surrogates not allowed");
                    }

                    sb.Append(c);
                    if (char.IsHighSurrogate(c))
                    {
                        sb.Append(s[++i]);
                    }

                    break;
            }
        }

        sb.Append('"');
    }

    private static int CodePointIndex(string s, int charIndex)
    {
        int count = 0;
        for (int i = 0; i < charIndex; i++)
        {
            if (!(char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])))
            {
                count++;
            }
            else
            {
                count++;
                i++;
            }
        }

        return count;
    }

    /// <summary>Writes a double as pydantic's float text, which is valid JSON except for NaN and the infinities.</summary>
    private sealed class DoubleConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
            writer.WriteRawValue(FormatFloat(value), skipInputValidation: true);
    }

    private sealed class SingleConverter : JsonConverter<float>
    {
        public override float Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetSingle();

        public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options) =>
            writer.WriteRawValue(FormatFloat(value), skipInputValidation: true);
    }

    /// <summary>JSON nodes, with any double inside written as a float (a node's own writer would drop the .0).</summary>
    private sealed class NodeConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeof(JsonNode).IsAssignableFrom(typeToConvert);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(NodeConverter<>).MakeGenericType(typeToConvert))!;
    }

    private sealed class NodeConverter<T> : JsonConverter<T> where T : JsonNode
    {
        public override bool HandleNull => true;

        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            (T?)JsonNode.Parse(ref reader);

        public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options) => WriteNode(writer, value);

        private static void WriteNode(Utf8JsonWriter writer, JsonNode? node)
        {
            switch (node)
            {
                case null:
                    writer.WriteNullValue();
                    break;
                case JsonObject obj:
                    writer.WriteStartObject();
                    foreach (var (key, item) in obj)
                    {
                        writer.WritePropertyName(key);
                        WriteNode(writer, item);
                    }

                    writer.WriteEndObject();
                    break;
                case JsonArray array:
                    writer.WriteStartArray();
                    foreach (var item in array)
                    {
                        WriteNode(writer, item);
                    }

                    writer.WriteEndArray();
                    break;
                case JsonValue value:
                    switch (value.GetValue<object>())
                    {
                        case double d:
                            writer.WriteRawValue(FormatFloat(d), skipInputValidation: true);
                            break;
                        case float f:
                            writer.WriteRawValue(FormatFloat(f), skipInputValidation: true);
                            break;
                        default:
                            value.WriteTo(writer);
                            break;
                    }

                    break;
            }
        }
    }
}
