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
/// Python's <c>hash()</c> of a string with hash randomisation off (<c>PYTHONHASHSEED=0</c>): SipHash-1-3 with a zero
/// key over the string's internal 1, 2 or 4 bytes per character. Upstream seeds its effect choices from
/// <c>hash()</c>, which normally changes with every Python process; this fixes it to one reproducible value.
/// </summary>
internal static class PythonHash
{
    public static long Hash(string s)
    {
        if (s.Length == 0)
        {
            return 0;
        }

        var runes = s.EnumerateRunes().Select(r => r.Value).ToList();
        int max = runes.Max();
        int width = max < 0x100 ? 1 : max < 0x10000 ? 2 : 4;
        var bytes = new byte[runes.Count * width];
        for (int i = 0; i < runes.Count; i++)
        {
            for (int b = 0; b < width; b++)
            {
                bytes[i * width + b] = (byte)(runes[i] >> (8 * b));
            }
        }

        long h = unchecked((long)SipHash13(bytes));
        return h == -1 ? -2 : h;
    }

    private static ulong SipHash13(ReadOnlySpan<byte> data)
    {
        ulong v0 = 0x736f6d6570736575UL, v1 = 0x646f72616e646f6dUL, v2 = 0x6c7967656e657261UL, v3 = 0x7465646279746573UL;
        ulong b = (ulong)data.Length << 56;
        int i = 0;
        for (; i + 8 <= data.Length; i += 8)
        {
            ulong m = BitConverter.ToUInt64(data.Slice(i, 8));
            v3 ^= m;
            Round(ref v0, ref v1, ref v2, ref v3);
            v0 ^= m;
        }

        ulong t = 0;
        for (int j = data.Length - i - 1; j >= 0; j--)
        {
            t = (t << 8) | data[i + j];
        }

        b |= t;
        v3 ^= b;
        Round(ref v0, ref v1, ref v2, ref v3);
        v0 ^= b;
        v2 ^= 0xff;
        Round(ref v0, ref v1, ref v2, ref v3);
        Round(ref v0, ref v1, ref v2, ref v3);
        Round(ref v0, ref v1, ref v2, ref v3);
        return (v0 ^ v1) ^ (v2 ^ v3);
    }

    private static void Round(ref ulong v0, ref ulong v1, ref ulong v2, ref ulong v3)
    {
        v0 += v1; v2 += v3; v1 = BitOperations.RotateLeft(v1, 13) ^ v0; v3 = BitOperations.RotateLeft(v3, 16) ^ v2; v0 = BitOperations.RotateLeft(v0, 32);
        v2 += v1; v0 += v3; v1 = BitOperations.RotateLeft(v1, 17) ^ v2; v3 = BitOperations.RotateLeft(v3, 21) ^ v0; v2 = BitOperations.RotateLeft(v2, 32);
    }

    /// <summary>Python's <c>a % n</c> for a positive n: the result takes n's sign, so it is never negative.</summary>
    public static int FloorMod(long a, int n) => (int)(((a % n) + n) % n);

    /// <summary>
    /// The order CPython iterates <c>set(items)</c> of strings in (with the hashes above): open addressing in a table
    /// of 8 slots, probing 10 slots at a time when they fit and perturbing otherwise, growing ×4 at 60% full.
    /// </summary>
    public static List<string> SetOrder(IEnumerable<string> items)
    {
        const int linearProbes = 9;
        var table = new (string? Key, long Hash)[8];
        int fill = 0;

        static void InsertClean((string? Key, long Hash)[] t, string key, long hash)
        {
            ulong mask = (ulong)t.Length - 1;
            ulong perturb = unchecked((ulong)hash);
            ulong i = unchecked((ulong)hash) & mask;
            while (true)
            {
                if (t[i].Key is null)
                {
                    t[i] = (key, hash);
                    return;
                }

                if (i + linearProbes <= mask)
                {
                    for (ulong j = 1; j <= linearProbes; j++)
                    {
                        if (t[i + j].Key is null)
                        {
                            t[i + j] = (key, hash);
                            return;
                        }
                    }
                }

                perturb >>= 5;
                i = (i * 5 + 1 + perturb) & mask;
            }
        }

        foreach (var item in items)
        {
            long hash = Hash(item);
            ulong mask = (ulong)table.Length - 1;
            ulong perturb = unchecked((ulong)hash);
            ulong i = unchecked((ulong)hash) & mask;
            bool present = false;
            int slot = -1;
            while (slot < 0 && !present)
            {
                int probes = i + linearProbes <= mask ? linearProbes : 0;
                for (int p = 0; p <= probes; p++)
                {
                    var entry = table[i + (ulong)p];
                    if (entry.Key is null)
                    {
                        slot = (int)(i + (ulong)p);
                        break;
                    }

                    if (entry.Hash == hash && entry.Key == item)
                    {
                        present = true;
                        break;
                    }
                }

                perturb >>= 5;
                i = (i * 5 + 1 + perturb) & mask;
            }

            if (present)
            {
                continue;
            }

            table[slot] = (item, hash);
            fill++;
            if ((ulong)fill * 5 >= mask * 3)
            {
                int size = 8;
                while (size <= fill * 4)
                {
                    size <<= 1;
                }

                var grown = new (string? Key, long Hash)[size];
                foreach (var e in table)
                {
                    if (e.Key is not null)
                    {
                        InsertClean(grown, e.Key, e.Hash);
                    }
                }

                table = grown;
            }
        }

        return [.. table.Where(e => e.Key is not null).Select(e => e.Key!)];
    }

    /// <summary><c>max(set(items), key=items.count)</c>: the most common item, ties going to the first in set order.</summary>
    public static string MostCommon(IReadOnlyList<string> items)
    {
        var counts = items.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        string best = null!;
        int bestCount = -1;
        foreach (var item in SetOrder(items))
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
