using System.Numerics;

namespace XLightsMcp.Tools;

/// <summary>
/// Python's <c>random.Random</c> (MT19937, seeded from an integer as CPython does), so effect choices match upstream's.
/// Only what the sequencer uses is ported: integer seeding and <see cref="Choice{T}"/>.
/// </summary>
internal sealed class PythonRandom
{
    private const int N = 624;
    private const int M = 397;
    private readonly uint[] _mt = new uint[N];
    private int _index;

    /// <summary><c>random.Random(seed)</c>: the key is |seed| split into 32-bit words, least significant first.</summary>
    public PythonRandom(BigInteger seed)
    {
        var n = BigInteger.Abs(seed);
        var key = new List<uint>();
        do
        {
            key.Add((uint)(n & uint.MaxValue));
            n >>= 32;
        }
        while (n > 0);

        InitByArray([.. key]);
    }

    private void InitGenrand(uint s)
    {
        _mt[0] = s;
        for (int i = 1; i < N; i++)
        {
            _mt[i] = 1812433253u * (_mt[i - 1] ^ (_mt[i - 1] >> 30)) + (uint)i;
        }

        _index = N;
    }

    private void InitByArray(uint[] key)
    {
        InitGenrand(19650218u);
        int i = 1, j = 0;
        for (int k = Math.Max(N, key.Length); k > 0; k--)
        {
            _mt[i] = (_mt[i] ^ ((_mt[i - 1] ^ (_mt[i - 1] >> 30)) * 1664525u)) + key[j] + (uint)j;
            i++;
            j++;
            if (i >= N)
            {
                _mt[0] = _mt[N - 1];
                i = 1;
            }

            if (j >= key.Length)
            {
                j = 0;
            }
        }

        for (int k = N - 1; k > 0; k--)
        {
            _mt[i] = (_mt[i] ^ ((_mt[i - 1] ^ (_mt[i - 1] >> 30)) * 1566083941u)) - (uint)i;
            i++;
            if (i >= N)
            {
                _mt[0] = _mt[N - 1];
                i = 1;
            }
        }

        _mt[0] = 0x80000000u;
    }

    private uint NextUInt32()
    {
        if (_index >= N)
        {
            int kk;
            uint y;
            for (kk = 0; kk < N - M; kk++)
            {
                y = (_mt[kk] & 0x80000000u) | (_mt[kk + 1] & 0x7fffffffu);
                _mt[kk] = _mt[kk + M] ^ (y >> 1) ^ ((y & 1) * 0x9908b0dfu);
            }

            for (; kk < N - 1; kk++)
            {
                y = (_mt[kk] & 0x80000000u) | (_mt[kk + 1] & 0x7fffffffu);
                _mt[kk] = _mt[kk + (M - N)] ^ (y >> 1) ^ ((y & 1) * 0x9908b0dfu);
            }

            y = (_mt[N - 1] & 0x80000000u) | (_mt[0] & 0x7fffffffu);
            _mt[N - 1] = _mt[M - 1] ^ (y >> 1) ^ ((y & 1) * 0x9908b0dfu);
            _index = 0;
        }

        uint r = _mt[_index++];
        r ^= r >> 11;
        r ^= (r << 7) & 0x9d2c5680u;
        r ^= (r << 15) & 0xefc60000u;
        r ^= r >> 18;
        return r;
    }

    /// <summary><c>getrandbits(k)</c> for 1 ≤ k ≤ 32.</summary>
    private uint GetRandBits(int k) => NextUInt32() >> (32 - k);

    /// <summary><c>_randbelow(n)</c>: rejection sampling on <c>n.bit_length()</c> random bits.</summary>
    public int RandBelow(int n)
    {
        int k = 32 - BitOperations.LeadingZeroCount((uint)n);
        uint r = GetRandBits(k);
        while (r >= (uint)n)
        {
            r = GetRandBits(k);
        }

        return (int)r;
    }

    /// <summary><c>random.choice(seq)</c>.</summary>
    public T Choice<T>(IReadOnlyList<T> items) =>
        items.Count == 0 ? throw new IndexOutOfRangeException("Cannot choose from an empty sequence") : items[RandBelow(items.Count)];
}

/// <summary>
/// The stable seeds upstream derives from strings: <c>zlib.crc32(value.encode("utf-8"))</c>.
/// </summary>
internal static class PythonSeed
{
    private static readonly uint[] Table = BuildTable();

    /// <summary>Upstream's <c>_seed</c>: the CRC-32 (zlib's polynomial) of the string's UTF-8 bytes.</summary>
    public static uint Crc32(string value)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in System.Text.Encoding.UTF8.GetBytes(value))
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    /// <summary><c>max(dict.fromkeys(items), key=items.count)</c>: the most common item, ties going to the first seen.</summary>
    public static string MostCommon(IReadOnlyList<string> items)
    {
        var counts = new Dictionary<string, int>();
        foreach (var item in items)
        {
            counts[item] = counts.GetValueOrDefault(item) + 1;
        }

        string best = null!;
        int bestCount = -1;
        foreach (var item in items)
        {
            if (counts[item] > bestCount)
            {
                best = item;
                bestCount = counts[item];
            }
        }

        return best;
    }
}
