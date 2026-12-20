using System.Buffers.Binary;
using System.Text.Json;

namespace XLightsMcp.Audio.Separation;

/// <summary>
/// Reads a <c>.safetensors</c> file: an 8-byte header length, a JSON header naming each tensor's dtype, shape and byte
/// range, then the raw little-endian data. Only F16 and F32 tensors are needed for Demucs models.
/// </summary>
internal sealed class SafeTensors
{
    private SafeTensors(Dictionary<string, float[]> tensors, Dictionary<string, int[]> shapes, Dictionary<string, string> metadata)
    {
        Tensors = tensors;
        Shapes = shapes;
        Metadata = metadata;
    }

    public IReadOnlyDictionary<string, float[]> Tensors { get; }

    public IReadOnlyDictionary<string, int[]> Shapes { get; }

    /// <summary>The <c>__metadata__</c> entries (Demucs stores the model class and its arguments there).</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; }

    public static SafeTensors Load(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> lengthBytes = stackalloc byte[8];
        stream.ReadExactly(lengthBytes);
        long headerLength = BinaryPrimitives.ReadInt64LittleEndian(lengthBytes);
        if (headerLength <= 0 || headerLength > 100_000_000 || headerLength > stream.Length - 8)
        {
            throw new InvalidDataException($"Not a safetensors file: {path}");
        }

        var header = new byte[headerLength];
        stream.ReadExactly(header);
        long dataStart = 8 + headerLength;

        var tensors = new Dictionary<string, float[]>(StringComparer.Ordinal);
        var shapes = new Dictionary<string, int[]>(StringComparer.Ordinal);
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(header);
        foreach (var entry in doc.RootElement.EnumerateObject())
        {
            if (entry.Name == "__metadata__")
            {
                foreach (var m in entry.Value.EnumerateObject())
                {
                    metadata[m.Name] = m.Value.GetString() ?? "";
                }

                continue;
            }

            var dtype = entry.Value.GetProperty("dtype").GetString();
            int size = dtype switch
            {
                "F16" => 2,
                "F32" => 4,
                _ => throw new InvalidDataException($"Unsupported tensor type {dtype} for {entry.Name}."),
            };
            var shape = entry.Value.GetProperty("shape").EnumerateArray().Select(d => d.GetInt32()).ToArray();
            var offsets = entry.Value.GetProperty("data_offsets");
            long begin = offsets[0].GetInt64(), end = offsets[1].GetInt64();
            long count = shape.Aggregate(1L, (a, d) => a * d);
            if (end - begin != count * size || dataStart + end > stream.Length)
            {
                throw new InvalidDataException($"Bad data range for tensor {entry.Name}.");
            }

            var raw = new byte[end - begin];
            stream.Position = dataStart + begin;
            stream.ReadExactly(raw);
            var values = GC.AllocateUninitializedArray<float>(checked((int)count), pinned: true);
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = size == 2
                    ? (float)BinaryPrimitives.ReadHalfLittleEndian(raw.AsSpan(2 * i))
                    : BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(4 * i));
            }

            tensors[entry.Name] = values;
            shapes[entry.Name] = shape;
        }

        return new SafeTensors(tensors, shapes, metadata);
    }
}
