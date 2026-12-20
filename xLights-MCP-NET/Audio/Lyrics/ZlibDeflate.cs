// An altered C# port of zlib 1.3.2's deflate (deflate.c, trees.c) that measures its output instead of writing it;
// it is not the original zlib. zlib's notice:
//
//   Copyright (C) 1995-2026 Jean-loup Gailly and Mark Adler
//
//   This software is provided 'as-is', without any express or implied
//   warranty.  In no event will the authors be held liable for any damages
//   arising from the use of this software.
//
//   Permission is granted to anyone to use this software for any purpose,
//   including commercial applications, and to alter it and redistribute it
//   freely, subject to the following restrictions:
//
//   1. The origin of this software must not be misrepresented; you must not
//      claim that you wrote the original software. If you use this software
//      in a product, an acknowledgment in the product documentation would be
//      appreciated but is not required.
//   2. Altered source versions must be plainly marked as such, and must not be
//      misrepresented as being the original software.
//   3. This notice may not be removed or altered from any source distribution.
//
//   Jean-loup Gailly        Mark Adler
//   jloup@gzip.org          madler@alumni.caltech.edu

namespace XLightsMcp.Audio.Lyrics;

/// <summary>
/// The size of what Python's <c>zlib.compress(data)</c> returns: a port of zlib 1.3.2's deflate
/// at the default level 6 (lazy matching, 32 KB window, memLevel 8). Whisper retries a window at
/// a higher temperature when its text compresses too well, so the size has to match zlib's
/// exactly. .NET's own compressor is zlib-ng, whose output is a different size. Only the size is
/// needed, so blocks are measured, not written.
/// </summary>
internal static class ZlibDeflate
{
    private const int WSize = 1 << 15, WMask = WSize - 1;
    private const int HashSize = 1 << 15, HashMask = HashSize - 1, HashShift = 5;
    private const int MinMatch = 3, MaxMatch = 258, MinLookahead = MaxMatch + MinMatch + 1;
    private const int MaxDist = WSize - MinLookahead;
    private const int TooFar = 4096;
    private const int LitBufSize = 1 << 14, SymEnd = (LitBufSize - 1) * 3;

    // Level 6 in deflate.c's configuration table.
    private const int GoodLength = 8, MaxLazy = 16, NiceLength = 128, MaxChain = 128;

    private const int Literals = 256, LCodes = Literals + 1 + 29, DCodes = 30, BlCodes = 19;
    private const int HeapSize = 2 * LCodes + 1, MaxBits = 15, MaxBlBits = 7, EndBlock = 256;
    private const int Rep3To6 = 16, RepZ3To10 = 17, RepZ11To138 = 18;

    private static readonly int[] ExtraLBits = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    private static readonly int[] ExtraDBits = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];
    private static readonly int[] ExtraBlBits = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 3, 7];
    private static readonly int[] BlOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    private static readonly byte[] LengthCode = new byte[256];
    private static readonly byte[] DistCode = new byte[512];
    private static readonly int[] StaticLLen = new int[LCodes + 2];
    private static readonly int[] StaticDLen = new int[DCodes];

    static ZlibDeflate()
    {
        // tr_static_init
        var length = 0;
        int code;
        for (code = 0; code < 28; code++)
            for (var n = 0; n < 1 << ExtraLBits[code]; n++) LengthCode[length++] = (byte)code;
        LengthCode[length - 1] = (byte)code;

        var dist = 0;
        for (code = 0; code < 16; code++)
            for (var n = 0; n < 1 << ExtraDBits[code]; n++) DistCode[dist++] = (byte)code;
        dist >>= 7;
        for (; code < DCodes; code++)
            for (var n = 0; n < 1 << (ExtraDBits[code] - 7); n++) DistCode[256 + dist++] = (byte)code;

        for (var n = 0; n <= 143; n++) StaticLLen[n] = 8;
        for (var n = 144; n <= 255; n++) StaticLLen[n] = 9;
        for (var n = 256; n <= 279; n++) StaticLLen[n] = 7;
        for (var n = 280; n <= 287; n++) StaticLLen[n] = 8;
        Array.Fill(StaticDLen, 5);
    }

    private static int DCode(int dist) => dist < 256 ? DistCode[dist] : DistCode[256 + (dist >> 7)];

    /// <summary>The length in bytes of <c>zlib.compress(data)</c>.</summary>
    public static int CompressedLength(ReadOnlySpan<byte> data)
    {
        var s = new State(data);
        s.DeflateSlow();
        // 2-byte header, the blocks (the last one padded to a byte), 4-byte Adler-32.
        return 2 + (int)(s.Bits / 8) + 4;
    }

    /// <summary>Python's <c>len(text_bytes) / len(zlib.compress(text_bytes))</c> on UTF-8.</summary>
    public static double CompressionRatio(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        return bytes.Length / (double)CompressedLength(bytes);
    }

    private sealed class Tree(int size)
    {
        public readonly int[] Freq = new int[size];
        public readonly int[] Len = new int[size];
        public readonly int[] Dad = new int[size];
        public int MaxCode;
    }

    private sealed class State
    {
        private readonly byte[] _input;
        private int _inputPos;
        private readonly byte[] _window = new byte[2 * WSize];
        private readonly int[] _head = new int[HashSize];
        private readonly int[] _prev = new int[WSize];
        private int _insH, _strStart, _blockStart, _lookahead, _insert;
        private int _matchLength = MinMatch - 1, _prevLength = MinMatch - 1, _matchStart, _prevMatch;
        private bool _matchAvailable;

        private readonly Tree _lTree = new(HeapSize), _dTree = new(2 * DCodes + 1), _blTree = new(2 * BlCodes + 1);
        private readonly int[] _heap = new int[2 * LCodes + 1];
        private readonly int[] _depth = new int[2 * LCodes + 1];
        private readonly int[] _blCount = new int[MaxBits + 1];
        private int _heapLen, _heapMax;
        private long _optLen, _staticLen;
        private int _symNext;

        /// <summary>Bits written so far.</summary>
        public long Bits;

        public State(ReadOnlySpan<byte> data)
        {
            _input = data.ToArray();
            InitBlock();
        }

        private void UpdateHash(int c) => _insH = ((_insH << HashShift) ^ c) & HashMask;

        private int InsertString(int str)
        {
            UpdateHash(_window[str + MinMatch - 1]);
            var matchHead = _prev[str & WMask] = _head[_insH];
            _head[_insH] = str;
            return matchHead;
        }

        private void FillWindow()
        {
            do
            {
                var more = 2 * WSize - _lookahead - _strStart;
                if (_strStart >= WSize + MaxDist)
                {
                    Array.Copy(_window, WSize, _window, 0, WSize - more);
                    _matchStart -= WSize;
                    _strStart -= WSize;
                    _blockStart -= WSize;
                    if (_insert > _strStart) _insert = _strStart;
                    for (var n = 0; n < HashSize; n++) _head[n] = _head[n] >= WSize ? _head[n] - WSize : 0;
                    for (var n = 0; n < WSize; n++) _prev[n] = _prev[n] >= WSize ? _prev[n] - WSize : 0;
                    more += WSize;
                }
                if (_inputPos == _input.Length) break;

                var n2 = Math.Min(more, _input.Length - _inputPos);
                Array.Copy(_input, _inputPos, _window, _strStart + _lookahead, n2);
                _inputPos += n2;
                _lookahead += n2;

                if (_lookahead + _insert >= MinMatch)
                {
                    var str = _strStart - _insert;
                    _insH = _window[str];
                    UpdateHash(_window[str + 1]);
                    while (_insert != 0)
                    {
                        UpdateHash(_window[str + MinMatch - 1]);
                        _prev[str & WMask] = _head[_insH];
                        _head[_insH] = str;
                        str++;
                        _insert--;
                        if (_lookahead + _insert < MinMatch) break;
                    }
                }
            }
            while (_lookahead < MinLookahead && _inputPos != _input.Length);
            // zlib zeroes never-written window bytes past the data; a new array already is zero.
        }

        private int LongestMatch(int curMatch)
        {
            var chainLength = MaxChain;
            var w = _window;
            var scan = _strStart;
            var bestLen = _prevLength;
            var niceMatch = NiceLength;
            var limit = _strStart > MaxDist ? _strStart - MaxDist : 0;
            var strend = _strStart + MaxMatch;
            var scanEnd1 = w[scan + bestLen - 1];
            var scanEnd = w[scan + bestLen];

            if (_prevLength >= GoodLength) chainLength >>= 2;
            if (niceMatch > _lookahead) niceMatch = _lookahead;

            do
            {
                var match = curMatch;
                if (w[match + bestLen] != scanEnd || w[match + bestLen - 1] != scanEnd1 ||
                    w[match] != w[scan] || w[++match] != w[scan + 1])
                    continue;

                scan += 2;
                match++;
                while (w[++scan] == w[++match] && w[++scan] == w[++match] &&
                       w[++scan] == w[++match] && w[++scan] == w[++match] &&
                       w[++scan] == w[++match] && w[++scan] == w[++match] &&
                       w[++scan] == w[++match] && w[++scan] == w[++match] &&
                       scan < strend)
                {
                }

                var len = MaxMatch - (strend - scan);
                scan = strend - MaxMatch;

                if (len > bestLen)
                {
                    _matchStart = curMatch;
                    bestLen = len;
                    if (len >= niceMatch) break;
                    scanEnd1 = w[scan + bestLen - 1];
                    scanEnd = w[scan + bestLen];
                }
            }
            while ((curMatch = _prev[curMatch & WMask]) > limit && --chainLength != 0);

            return bestLen <= _lookahead ? bestLen : _lookahead;
        }

        private bool TallyLit(int c)
        {
            _symNext += 3;
            _lTree.Freq[c]++;
            return _symNext == SymEnd;
        }

        private bool TallyDist(int distance, int length)
        {
            _symNext += 3;
            _lTree.Freq[LengthCode[length] + Literals + 1]++;
            _dTree.Freq[DCode(distance - 1)]++;
            return _symNext == SymEnd;
        }

        private void FlushBlock(bool last)
        {
            // zlib passes no buffer, ruling out a stored block, once the block's start has slid out.
            TrFlushBlock(_strStart - _blockStart, _blockStart >= 0, last);
            _blockStart = _strStart;
        }

        public void DeflateSlow()
        {
            while (true)
            {
                if (_lookahead < MinLookahead)
                {
                    FillWindow();
                    if (_lookahead == 0) break;
                }

                var hashHead = 0;
                if (_lookahead >= MinMatch) hashHead = InsertString(_strStart);

                _prevLength = _matchLength;
                _prevMatch = _matchStart;
                _matchLength = MinMatch - 1;

                if (hashHead != 0 && _prevLength < MaxLazy && _strStart - hashHead <= MaxDist)
                {
                    _matchLength = LongestMatch(hashHead);
                    if (_matchLength <= 5 && _matchLength == MinMatch && _strStart - _matchStart > TooFar)
                        _matchLength = MinMatch - 1;
                }

                if (_prevLength >= MinMatch && _matchLength <= _prevLength)
                {
                    var maxInsert = _strStart + _lookahead - MinMatch;
                    var flush = TallyDist(_strStart - 1 - _prevMatch, _prevLength - MinMatch);
                    _lookahead -= _prevLength - 1;
                    _prevLength -= 2;
                    do
                    {
                        if (++_strStart <= maxInsert) InsertString(_strStart);
                    }
                    while (--_prevLength != 0);
                    _matchAvailable = false;
                    _matchLength = MinMatch - 1;
                    _strStart++;
                    if (flush) FlushBlock(false);
                }
                else if (_matchAvailable)
                {
                    if (TallyLit(_window[_strStart - 1])) FlushBlock(false);
                    _strStart++;
                    _lookahead--;
                }
                else
                {
                    _matchAvailable = true;
                    _strStart++;
                    _lookahead--;
                }
            }

            if (_matchAvailable)
            {
                TallyLit(_window[_strStart - 1]);
                _matchAvailable = false;
            }
            _insert = _strStart < MinMatch - 1 ? _strStart : MinMatch - 1;
            FlushBlock(true);
        }

        // trees.c

        private void InitBlock()
        {
            Array.Clear(_lTree.Freq, 0, LCodes);
            Array.Clear(_dTree.Freq, 0, DCodes);
            Array.Clear(_blTree.Freq, 0, BlCodes);
            _lTree.Freq[EndBlock] = 1;
            _optLen = _staticLen = 0;
            _symNext = 0;
        }

        private bool Smaller(Tree tree, int n, int m) =>
            tree.Freq[n] < tree.Freq[m] || (tree.Freq[n] == tree.Freq[m] && _depth[n] <= _depth[m]);

        private void PqDownHeap(Tree tree, int k)
        {
            var v = _heap[k];
            var j = k << 1;
            while (j <= _heapLen)
            {
                if (j < _heapLen && Smaller(tree, _heap[j + 1], _heap[j])) j++;
                if (Smaller(tree, v, _heap[j])) break;
                _heap[k] = _heap[j];
                k = j;
                j <<= 1;
            }
            _heap[k] = v;
        }

        private void GenBitLen(Tree tree, int[]? staticLen, int[] extra, int extraBase, int maxLength)
        {
            var maxCode = tree.MaxCode;
            var overflow = 0;
            Array.Clear(_blCount);

            tree.Len[_heap[_heapMax]] = 0;
            int h;
            for (h = _heapMax + 1; h < HeapSize; h++)
            {
                var n = _heap[h];
                var bits = tree.Len[tree.Dad[n]] + 1;
                if (bits > maxLength) { bits = maxLength; overflow++; }
                tree.Len[n] = bits;
                if (n > maxCode) continue;

                _blCount[bits]++;
                var xbits = n >= extraBase ? extra[n - extraBase] : 0;
                long f = tree.Freq[n];
                _optLen += f * (bits + xbits);
                if (staticLen is not null) _staticLen += f * (staticLen[n] + xbits);
            }
            if (overflow == 0) return;

            do
            {
                var bits = maxLength - 1;
                while (_blCount[bits] == 0) bits--;
                _blCount[bits]--;
                _blCount[bits + 1] += 2;
                _blCount[maxLength]--;
                overflow -= 2;
            }
            while (overflow > 0);

            for (var bits = maxLength; bits != 0; bits--)
            {
                var n = _blCount[bits];
                while (n != 0)
                {
                    var m = _heap[--h];
                    if (m > maxCode) continue;
                    if (tree.Len[m] != bits)
                    {
                        _optLen += ((long)bits - tree.Len[m]) * tree.Freq[m];
                        tree.Len[m] = bits;
                    }
                    n--;
                }
            }
        }

        private void BuildTree(Tree tree, int[]? staticLen, int[] extra, int extraBase, int elems, int maxLength)
        {
            var maxCode = -1;
            _heapLen = 0;
            _heapMax = HeapSize;

            for (var n = 0; n < elems; n++)
            {
                if (tree.Freq[n] != 0)
                {
                    _heap[++_heapLen] = maxCode = n;
                    _depth[n] = 0;
                }
                else
                {
                    tree.Len[n] = 0;
                }
            }

            while (_heapLen < 2)
            {
                var node = _heap[++_heapLen] = maxCode < 2 ? ++maxCode : 0;
                tree.Freq[node] = 1;
                _depth[node] = 0;
                _optLen--;
                if (staticLen is not null) _staticLen -= staticLen[node];
            }
            tree.MaxCode = maxCode;

            for (var n = _heapLen / 2; n >= 1; n--) PqDownHeap(tree, n);

            var next = elems;
            do
            {
                var n = _heap[1];
                _heap[1] = _heap[_heapLen--];
                PqDownHeap(tree, 1);
                var m = _heap[1];

                _heap[--_heapMax] = n;
                _heap[--_heapMax] = m;

                tree.Freq[next] = tree.Freq[n] + tree.Freq[m];
                _depth[next] = (byte)((_depth[n] >= _depth[m] ? _depth[n] : _depth[m]) + 1);
                tree.Dad[n] = tree.Dad[m] = next;
                _heap[1] = next++;
                PqDownHeap(tree, 1);
            }
            while (_heapLen >= 2);

            _heap[--_heapMax] = _heap[1];
            GenBitLen(tree, staticLen, extra, extraBase, maxLength);
            // gen_codes only assigns the codes; sizes need nothing from it.
        }

        private void ScanTree(Tree tree, int maxCode)
        {
            var prevLen = -1;
            var nextLen = tree.Len[0];
            var count = 0;
            int maxCount = 7, minCount = 4;
            if (nextLen == 0) { maxCount = 138; minCount = 3; }
            tree.Len[maxCode + 1] = 0xffff;

            for (var n = 0; n <= maxCode; n++)
            {
                var curLen = nextLen;
                nextLen = tree.Len[n + 1];
                if (++count < maxCount && curLen == nextLen) continue;
                if (count < minCount) _blTree.Freq[curLen] += count;
                else if (curLen != 0)
                {
                    if (curLen != prevLen) _blTree.Freq[curLen]++;
                    _blTree.Freq[Rep3To6]++;
                }
                else if (count <= 10) _blTree.Freq[RepZ3To10]++;
                else _blTree.Freq[RepZ11To138]++;

                count = 0;
                prevLen = curLen;
                if (nextLen == 0) { maxCount = 138; minCount = 3; }
                else if (curLen == nextLen) { maxCount = 6; minCount = 3; }
                else { maxCount = 7; minCount = 4; }
            }
        }

        private void TrFlushBlock(long storedLen, bool haveBuffer, bool last)
        {
            BuildTree(_lTree, StaticLLen, ExtraLBits, Literals + 1, LCodes, MaxBits);
            BuildTree(_dTree, StaticDLen, ExtraDBits, 0, DCodes, MaxBits);

            ScanTree(_lTree, _lTree.MaxCode);
            ScanTree(_dTree, _dTree.MaxCode);
            BuildTree(_blTree, null, ExtraBlBits, 0, BlCodes, MaxBlBits);
            int maxBlIndex;
            for (maxBlIndex = BlCodes - 1; maxBlIndex >= 3; maxBlIndex--)
                if (_blTree.Len[BlOrder[maxBlIndex]] != 0) break;
            _optLen += 3 * ((long)maxBlIndex + 1) + 5 + 5 + 4;

            var optLenB = (_optLen + 3 + 7) >> 3;
            var staticLenB = (_staticLen + 3 + 7) >> 3;
            if (staticLenB <= optLenB) optLenB = staticLenB;

            if (storedLen + 4 <= optLenB && haveBuffer)
                Bits = ((Bits + 3 + 7) & ~7L) + ((storedLen + 4) << 3);
            else if (staticLenB == optLenB)
                Bits += 3 + _staticLen;
            else
                Bits += 3 + _optLen;

            InitBlock();
            if (last) Bits = (Bits + 7) & ~7L;
        }
    }
}
