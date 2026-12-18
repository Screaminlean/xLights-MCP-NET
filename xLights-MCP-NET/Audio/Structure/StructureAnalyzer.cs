using System.Text.Json.Serialization;
using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Dsp;

namespace XLightsMcp.Audio.Structure;

/// <summary>A detected section, with a heuristic (not calibrated) label confidence (upstream <c>SongSection</c>).</summary>
public sealed class SongSection
{
    /// <summary>intro, verse, chorus, bridge, outro, or unknown when the song is silent.</summary>
    [JsonPropertyName("label")] public string Label { get; set; } = "unknown";

    [JsonPropertyName("start_time")] public double StartTime { get; init; }
    [JsonPropertyName("end_time")] public double EndTime { get; init; }

    /// <summary>Mean loudness relative to the loudest section, 0-1.</summary>
    [JsonPropertyName("energy_level")] public double EnergyLevel { get; set; }

    [JsonPropertyName("confidence")] public double Confidence { get; set; }

    [JsonIgnore] public double Duration => EndTime - StartTime;
}

/// <summary>The <c>get_song_structure</c> result: <c>{"sections": [...]}</c>, as upstream returns it.</summary>
public sealed record SongStructure([property: JsonPropertyName("sections")] SongSection[] Sections);

/// <summary>
/// Port of upstream <c>structure._analyze_structure</c>: section boundaries from beat-synchronous novelty in
/// timbre (MFCC), harmony (chroma), brightness (centroid) and loudness (RMS), snapped to downbeats when those
/// are reliable, with loudness-change boundaries as the fallback. Labels come from energy, position and repetition.
/// </summary>
public static class StructureAnalyzer
{
    private const int HopLength = 512;

    /// <param name="sampleCount">Length of the audio in samples (sets the duration).</param>
    /// <param name="magnitude">Magnitude spectrogram (2048 FFT, 512 hop).</param>
    /// <param name="rms">RMS per frame (2048 frame, 512 hop).</param>
    /// <param name="chroma">Normalized chroma of the harmonic part, per frame.</param>
    public static SongSection[] Analyze(
        int sampleCount, int sampleRate, BeatMap beats, Spectrogram magnitude, double[] rms, double[][] chroma)
    {
        double duration = (double)sampleCount / sampleRate;
        var frameTimes = Framing.FrameTimes(rms.Length, HopLength, sampleRate);

        var power = magnitude.Frames.Select(f => f.Select(v => v * v).ToArray()).ToArray();
        var mel = MelFilterBank.Create(sampleRate, magnitude.FftSize).Apply(power);
        var mfcc = Mfcc.FromLogMel(MelFilterBank.PowerToDb(mel), 13);
        var centroid = SpectralFeatures.Centroid(magnitude);

        int count = new[] { mfcc.Length, chroma.Length, centroid.Length, rms.Length }.Min();
        var acoustic = new List<double[]>(); // feature-major: acoustic[feature][frame]
        acoustic.AddRange(Standardize(Rows(mfcc, 13, count)));
        acoustic.AddRange(Standardize(Rows(chroma, ChromaFilterBank.ClassCount, count)));
        acoustic.AddRange(Standardize([centroid[..count]]));
        acoustic.AddRange(Standardize([rms[..count]]));

        double rmsMax = rms.Length > 0 ? rms.Max() : 0;
        double[] boundaries = [0.0, duration];
        if (beats.BeatTimes.Length >= 8 && rmsMax > 1e-8)
        {
            // time_to_frames: int(t * sr) // hop; then edges at 0 and the end, sorted and unique.
            var edges = beats.BeatTimes.Select(t => (int)(t * sampleRate) / HopLength)
                .Prepend(0).Append(count)
                .Select(e => Math.Clamp(e, 0, count))
                .Distinct().Order().ToArray();
            var synchronized = Synchronize(acoustic, edges);
            var times = edges[..^1].Select(e => (double)e * HopLength / sampleRate).ToArray();
            boundaries = SectionBoundaries(Novelty(synchronized), times, beats, duration);
        }

        if (boundaries.Length == 2)
        {
            boundaries = EnergyBoundaries(rms, sampleRate, duration);
        }

        var sections = new List<SongSection>();
        var descriptors = new List<double[]>();
        for (int b = 0; b + 1 < boundaries.Length; b++)
        {
            double start = boundaries[b], end = boundaries[b + 1];
            var inSection = new List<float>();
            for (int i = 0; i < rms.Length; i++)
            {
                if (frameTimes[i] >= start && frameTimes[i] < end)
                {
                    inSection.Add((float)rms[i]);
                }
            }

            sections.Add(new SongSection
            {
                StartTime = start, EndTime = end, EnergyLevel = inSection.Count > 0 ? Float32Mean(inSection) : 0.0,
            });

            var descriptor = new double[acoustic.Count];
            int m = 0;
            for (int i = 0; i < count; i++)
            {
                if (frameTimes[i] >= start && frameTimes[i] < end)
                {
                    for (int f = 0; f < descriptor.Length; f++)
                    {
                        descriptor[f] += acoustic[f][i];
                    }

                    m++;
                }
            }

            if (m > 0)
            {
                for (int f = 0; f < descriptor.Length; f++)
                {
                    descriptor[f] /= m;
                }
            }

            descriptors.Add(descriptor);
        }

        double peak = sections.Count > 0 ? sections.Max(s => s.EnergyLevel) : 0.0;
        if (peak < 1e-8)
        {
            return [.. sections];
        }

        // util.normalize(axis=0): each descriptor scaled by its largest absolute value; similarity is the dot product.
        foreach (var d in descriptors)
        {
            NormalizeMax(d);
        }

        for (int i = 0; i < sections.Count; i++)
        {
            var section = sections[i];
            section.EnergyLevel /= peak;
            bool repeated = false;
            if (sections.Count > 2)
            {
                for (int j = 0; j < sections.Count && !repeated; j++)
                {
                    repeated = j != i && Dot(descriptors[i], descriptors[j]) > 0.8;
                }
            }

            double position = section.StartTime / duration;
            if (i == 0 && section.Duration < 15 && section.EnergyLevel < 0.7)
            {
                section.Label = "intro";
            }
            else if (i == sections.Count - 1 && position > 0.8 && section.EnergyLevel < 0.7)
            {
                section.Label = "outro";
            }
            else if (section.EnergyLevel > 0.7)
            {
                // Too few sections cannot establish repetition; keep the energy fallback.
                section.Label = repeated || sections.Count < 3 ? "chorus" : "verse";
            }
            else if (position > 0.45 && section.EnergyLevel < 0.3 && !repeated)
            {
                section.Label = "bridge";
            }
            else
            {
                section.Label = "verse";
            }

            section.Confidence = repeated ? 0.6 : 0.4;
        }

        return [.. sections];
    }

    /// <summary>
    /// Upstream <c>_novelty</c>: for each column, the squared distance between the mean of the
    /// <paramref name="halfWindow"/> columns before it and the mean of it and the ones after, scaled to a peak of 1.
    /// </summary>
    internal static double[] Novelty(IReadOnlyList<double[]> features, int halfWindow = 4)
    {
        int count = features.Count == 0 ? 0 : features[0].Length;
        var result = new double[count];
        int width = Math.Min(halfWindow, FloorDiv(count - 1, 2));
        if (width < 1)
        {
            return result;
        }

        // Running sums per feature, with a leading zero column, as np.cumsum + pad.
        var sums = features.Select(row =>
        {
            var s = new double[count + 1];
            for (int i = 0; i < count; i++)
            {
                s[i + 1] = s[i] + row[i];
            }

            return s;
        }).ToArray();

        for (int c = width; c <= count - width; c++)
        {
            double acc = 0;
            foreach (var s in sums)
            {
                double left = (s[c] - s[c - width]) / width;
                double right = (s[c + width] - s[c]) / width;
                acc += (left - right) * (left - right);
            }

            result[c] = acc;
        }

        double max = Math.Max(result.Max(), 1e-8);
        for (int i = 0; i < count; i++)
        {
            result[i] /= max;
        }

        return result;
    }

    /// <summary>
    /// Upstream <c>_section_boundaries</c>: novelty peaks (at least 8 beats apart), snapped to the nearest
    /// downbeat when downbeats are reliable, then kept only if they leave a section of at least four beats
    /// (and at least a second) on each side.
    /// </summary>
    internal static double[] SectionBoundaries(double[] novelty, double[] times, BeatMap beats, double duration)
    {
        var peaks = Onset.PeakPick(novelty, 4, 4, 8, 8, 0.1, 8);
        var candidates = peaks.Where(i => i < times.Length).Select(i => times[i]).ToList();
        if ((beats.DownbeatConfidence > 0 || beats.RhythmMethod == "madmom") && beats.DownbeatTimes.Length > 0)
        {
            var bars = beats.DownbeatTimes;
            double tolerance = Math.Min(1.0, 30 / Math.Max(beats.Tempo, 1));
            candidates = candidates.Select(t =>
            {
                int nearest = 0;
                for (int i = 1; i < bars.Length; i++)
                {
                    if (Math.Abs(bars[i] - t) < Math.Abs(bars[nearest] - t))
                    {
                        nearest = i;
                    }
                }

                return Math.Abs(bars[nearest] - t) <= tolerance ? bars[nearest] : t;
            }).ToList();
        }

        double minimum = Math.Max(1.0, 4 * 60 / Math.Max(beats.Tempo, 60));
        var boundaries = new List<double> { 0.0 };
        foreach (double candidate in candidates.Distinct().Order())
        {
            if (candidate - boundaries[^1] >= minimum && duration - candidate >= minimum)
            {
                boundaries.Add(candidate);
            }
        }

        boundaries.Add(duration);
        return [.. boundaries];
    }

    /// <summary>
    /// Upstream <c>_energy_boundaries</c>: places where one-second-smoothed loudness changes fastest
    /// (local peaks above 40% of the largest change), at least four seconds apart and from the ends.
    /// </summary>
    internal static double[] EnergyBoundaries(double[] rms, int sampleRate, double duration)
    {
        if (rms.Length < 3 || rms.Max() < 1e-8)
        {
            return [0.0, duration];
        }

        int width = Math.Min(rms.Length, Math.Max(1, (int)Math.Round((double)sampleRate / HopLength, MidpointRounding.ToEven)));
        int padLeft = width / 2;
        var smooth = new double[rms.Length];
        for (int i = 0; i < rms.Length; i++)
        {
            double sum = 0;
            for (int j = 0; j < width; j++)
            {
                // np.pad(mode="edge"): indices past either end repeat the end value.
                sum += rms[Math.Clamp(i + j - padLeft, 0, rms.Length - 1)];
            }

            smooth[i] = sum / width;
        }

        var derivative = new double[smooth.Length - 1];
        for (int i = 0; i < derivative.Length; i++)
        {
            derivative[i] = Math.Abs(smooth[i + 1] - smooth[i]);
        }

        double threshold = Math.Max(derivative.Max() * 0.4, rms.Max() * 0.005);
        var boundaries = new List<double> { 0.0 };
        for (int i = 1; i < derivative.Length - 1; i++)
        {
            double time = (double)i * HopLength / sampleRate;
            if (derivative[i] > threshold
                && derivative[i] > derivative[i - 1]
                && derivative[i] >= derivative[i + 1]
                && time - boundaries[^1] >= 4
                && duration - time >= 4)
            {
                boundaries.Add(time);
            }
        }

        boundaries.Add(duration);
        return [.. boundaries];
    }

    /// <summary>Upstream <c>_standardize</c>: each feature to zero mean and unit (population) deviation.</summary>
    internal static double[][] Standardize(double[][] rows)
    {
        return rows.Select(row =>
        {
            double mean = row.Average();
            double spread = Math.Sqrt(row.Average(v => (v - mean) * (v - mean)));
            double scale = Math.Max(spread, 1e-6);
            return row.Select(v => (v - mean) / scale).ToArray();
        }).ToArray();
    }

    /// <summary><c>librosa.util.sync(aggregate=np.mean, pad=False)</c> then <c>util.normalize(axis=0)</c>.</summary>
    private static double[][] Synchronize(IReadOnlyList<double[]> features, int[] edges)
    {
        int segments = edges.Length - 1;
        var result = features.Select(_ => new double[segments]).ToArray();
        for (int s = 0; s < segments; s++)
        {
            int from = edges[s], to = edges[s + 1];
            for (int f = 0; f < features.Count; f++)
            {
                double sum = 0;
                for (int i = from; i < to; i++)
                {
                    sum += features[f][i];
                }

                result[f][s] = sum / (to - from);
            }
        }

        for (int s = 0; s < segments; s++)
        {
            double max = 0;
            for (int f = 0; f < result.Length; f++)
            {
                max = Math.Max(max, Math.Abs(result[f][s]));
            }

            if (max >= 2.2250738585072014e-308)
            {
                for (int f = 0; f < result.Length; f++)
                {
                    result[f][s] /= max;
                }
            }
        }

        return result;
    }

    /// <summary>Frame-major <c>[t][k]</c> to feature-major rows, truncated to <paramref name="count"/> frames.</summary>
    private static double[][] Rows(double[][] frames, int width, int count)
    {
        var rows = new double[width][];
        for (int k = 0; k < width; k++)
        {
            rows[k] = new double[count];
            for (int t = 0; t < count; t++)
            {
                rows[k][t] = frames[t][k];
            }
        }

        return rows;
    }

    private static void NormalizeMax(double[] values)
    {
        double max = values.Max(Math.Abs);
        if (max >= 2.2250738585072014e-308)
        {
            for (int i = 0; i < values.Length; i++)
            {
                values[i] /= max;
            }
        }
    }

    private static double Dot(double[] a, double[] b)
    {
        double acc = 0;
        for (int i = 0; i < a.Length; i++)
        {
            acc += a[i] * b[i];
        }

        return acc;
    }

    private static int FloorDiv(int a, int b) => (int)Math.Floor((double)a / b);

    /// <summary>
    /// <c>np.mean</c> of a float32 array, as upstream takes it on librosa's float32 RMS: summed in float32 with
    /// numpy's pairwise summation, then divided in float32.
    /// </summary>
    internal static double Float32Mean(List<float> values)
    {
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(values);
        return (float)(PairwiseSum(span) / values.Count);
    }

    /// <summary>numpy's <c>pairwise_sum</c> for float32: eight running sums in blocks of up to 128, halves above.</summary>
    private static float PairwiseSum(ReadOnlySpan<float> a)
    {
        int n = a.Length;
        if (n < 8)
        {
            float res = 0f;
            for (int i = 0; i < n; i++)
            {
                res += a[i];
            }

            return res;
        }

        if (n <= 128)
        {
            Span<float> r = stackalloc float[8];
            a[..8].CopyTo(r);
            int i = 8;
            for (; i < n - (n % 8); i += 8)
            {
                for (int j = 0; j < 8; j++)
                {
                    r[j] += a[i + j];
                }
            }

            float res = ((r[0] + r[1]) + (r[2] + r[3])) + ((r[4] + r[5]) + (r[6] + r[7]));
            for (; i < n; i++)
            {
                res += a[i];
            }

            return res;
        }

        int n2 = n / 2;
        n2 -= n2 % 8;
        return PairwiseSum(a[..n2]) + PairwiseSum(a[n2..]);
    }
}
