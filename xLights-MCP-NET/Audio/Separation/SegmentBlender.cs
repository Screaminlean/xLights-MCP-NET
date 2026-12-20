namespace XLightsMcp.Audio.Separation;

/// <summary>
/// Demucs's <c>apply_model(model, mix, shifts=0, split=True, overlap=0.25)</c>: runs the model on overlapping
/// training-length segments and blends them with triangular weights. Upstream also passes <c>shifts=1</c>, which
/// offsets the audio by a random amount first; this port leaves that out so a song always separates the same way.
/// </summary>
internal static class SegmentBlender
{
    public const double Overlap = 0.25;

    /// <summary>Separates <paramref name="mix"/> (channels × samples, normalized); returns sources × channels arrays.</summary>
    public static float[][] Apply(HtDemucs model, float[][] mix, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var config = model.Config;
        int channels = mix.Length, length = mix[0].Length, segment = config.SegmentLength;
        int stride = (int)((1 - Overlap) * segment);
        int sources = config.Sources.Length;

        // weight = cat(arange(1, segment // 2 + 1), arange(segment - segment // 2, 0, -1)) / max
        var weight = new float[segment];
        int half = segment / 2;
        for (int i = 0; i < half; i++)
        {
            weight[i] = i + 1;
        }

        for (int i = half; i < segment; i++)
        {
            weight[i] = segment - i;
        }

        float max = weight.Max();
        for (int i = 0; i < segment; i++)
        {
            weight[i] /= max;
        }

        var output = new float[sources * channels][];
        for (int i = 0; i < output.Length; i++)
        {
            output[i] = new float[length];
        }

        var sumWeight = new float[length];
        int count = (length + stride - 1) / stride, done = 0;
        for (int offset = 0; offset < length; offset += stride)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int chunkLength = Math.Min(segment, length - offset);

            // TensorChunk.padded(segment): centred on the chunk, taking real audio around it where there is some.
            int delta = segment - chunkLength, start = offset - delta / 2;
            var padded = new float[channels][];
            for (int c = 0; c < channels; c++)
            {
                padded[c] = new float[segment];
                int from = Math.Max(0, start), to = Math.Min(length, start + segment);
                Array.Copy(mix[c], from, padded[c], from - start, to - from);
            }

            var chunkOut = model.Forward(padded);

            // center_trim(out, chunkLength), then accumulate the weighted chunk.
            int trim = delta / 2;
            for (int sc = 0; sc < chunkOut.Length; sc++)
            {
                var src = chunkOut[sc];
                var dst = output[sc];
                for (int i = 0; i < chunkLength; i++)
                {
                    dst[offset + i] += weight[i] * src[trim + i];
                }
            }

            for (int i = 0; i < chunkLength; i++)
            {
                sumWeight[offset + i] += weight[i];
            }

            progress?.Report((double)++done / count);
        }

        foreach (var o in output)
        {
            for (int i = 0; i < length; i++)
            {
                o[i] /= sumWeight[i];
            }
        }

        return output;
    }
}
