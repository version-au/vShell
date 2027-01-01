using System;
using System.Collections.Generic;
using System.Text;

namespace vShell.Core
{
    /// <summary>
    /// A small QR code maker (ISO 18004): bytes only, medium error correction, versions 1 to 10 (up to 213 bytes) - enough for a pairing
    /// code, without a package. Make(text)[y, x] = true for a dark square; no quiet zone around it (the drawing adds the 4 squares).
    /// </summary>
    public static class QrCode
    {
        // medium error correction, per version (1 - 10)
        static readonly int[] EccPerBlock = { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
        static readonly int[] Blocks = { 0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };
        static readonly int[] Total = { 0, 26, 44, 70, 100, 134, 172, 196, 242, 292, 346 };

        public static bool[,] Make(string text)
        {
            byte[] data = Encoding.UTF8.GetBytes(text ?? "");
            int ver = 1;
            while (ver <= 10 && data.Length > Room(ver)) ver++;
            if (ver > 10) throw new ArgumentException("Too long for a QR code");
            byte[] words = AddEcc(DataWords(data, ver), ver);

            int size = ver * 4 + 17;
            bool[,] best = null;
            int bestPenalty = int.MaxValue;
            for (int mask = 0; mask < 8; mask++)
            {
                var m = new bool[size, size];
                var fixedAt = new bool[size, size];
                DrawFixed(m, fixedAt, ver);
                DrawFormat(m, fixedAt, mask);
                DrawWords(m, fixedAt, words, mask);
                int p = Penalty(m);
                if (p < bestPenalty) { bestPenalty = p; best = m; }
            }
            return best;
        }

        /// <summary>How many bytes of text fit (after the mode and the length).</summary>
        static int Room(int ver) { return Total[ver] - EccPerBlock[ver] * Blocks[ver] - (ver < 10 ? 2 : 3); }

        static byte[] DataWords(byte[] data, int ver)
        {
            int count = Total[ver] - EccPerBlock[ver] * Blocks[ver];
            var bits = new List<bool>();
            Add(bits, 4, 4);                                    // bytes
            Add(bits, data.Length, ver < 10 ? 8 : 16);
            foreach (byte b in data) Add(bits, b, 8);
            for (int i = 0; i < 4 && bits.Count < count * 8; i++) bits.Add(false);
            while (bits.Count % 8 != 0) bits.Add(false);
            var words = new byte[count];
            for (int i = 0; i < bits.Count; i++) if (bits[i]) words[i >> 3] |= (byte)(0x80 >> (i & 7));
            for (int i = bits.Count / 8, pad = 0xEC; i < count; i++, pad ^= 0xEC ^ 0x11) words[i] = (byte)pad;
            return words;
        }

        static void Add(List<bool> bits, int value, int length)
        {
            for (int i = length - 1; i >= 0; i--) bits.Add((value >> i & 1) != 0);
        }

        /// <summary>Split into blocks, each with its error correction, then dealt out one word from each block at a time.</summary>
        static byte[] AddEcc(byte[] data, int ver)
        {
            int blocks = Blocks[ver], ecc = EccPerBlock[ver], total = Total[ver];
            int shortBlocks = blocks - total % blocks, shortLength = total / blocks - ecc;
            byte[] divisor = Divisor(ecc);
            var d = new byte[blocks][];
            var e = new byte[blocks][];
            for (int i = 0, k = 0; i < blocks; i++)
            {
                d[i] = new byte[shortLength + (i < shortBlocks ? 0 : 1)];
                Array.Copy(data, k, d[i], 0, d[i].Length);
                k += d[i].Length;
                e[i] = Remainder(d[i], divisor);
            }
            var r = new List<byte>(total);
            for (int i = 0; i <= shortLength; i++) foreach (byte[] b in d) if (i < b.Length) r.Add(b[i]);
            for (int i = 0; i < ecc; i++) foreach (byte[] b in e) r.Add(b[i]);
            return r.ToArray();
        }

        static byte Times(int x, int y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= (y >> i & 1) * x;
            }
            return (byte)z;
        }

        static byte[] Divisor(int degree)
        {
            var r = new byte[degree];
            r[degree - 1] = 1;
            int root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    r[j] = Times(r[j], root);
                    if (j + 1 < degree) r[j] ^= r[j + 1];
                }
                root = Times(root, 2);
            }
            return r;
        }

        static byte[] Remainder(byte[] data, byte[] divisor)
        {
            var r = new byte[divisor.Length];
            foreach (byte b in data)
            {
                int f = b ^ r[0];
                Array.Copy(r, 1, r, 0, r.Length - 1);
                r[r.Length - 1] = 0;
                for (int i = 0; i < r.Length; i++) r[i] ^= Times(divisor[i], f);
            }
            return r;
        }

        static void Set(bool[,] m, bool[,] fixedAt, int x, int y, bool dark) { m[y, x] = dark; fixedAt[y, x] = true; }

        static void DrawFixed(bool[,] m, bool[,] fixedAt, int ver)
        {
            int size = m.GetLength(0);
            for (int i = 0; i < size; i++) { Set(m, fixedAt, 6, i, i % 2 == 0); Set(m, fixedAt, i, 6, i % 2 == 0); }
            foreach (int[] c in new[] { new[] { 3, 3 }, new[] { size - 4, 3 }, new[] { 3, size - 4 } })
                for (int dy = -4; dy <= 4; dy++)
                    for (int dx = -4; dx <= 4; dx++)
                    {
                        int x = c[0] + dx, y = c[1] + dy, far = Math.Max(Math.Abs(dx), Math.Abs(dy));
                        if (x >= 0 && x < size && y >= 0 && y < size) Set(m, fixedAt, x, y, far != 2 && far != 4);
                    }
            int[] at = Alignment(ver);
            for (int i = 0; i < at.Length; i++)
                for (int j = 0; j < at.Length; j++)
                {
                    if (i == 0 && j == 0 || i == 0 && j == at.Length - 1 || i == at.Length - 1 && j == 0) continue;     // the corners are taken
                    for (int dy = -2; dy <= 2; dy++)
                        for (int dx = -2; dx <= 2; dx++) Set(m, fixedAt, at[i] + dx, at[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                }
            if (ver < 7) return;
            int rem = ver;
            for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            int bits = ver << 12 | rem;
            for (int i = 0; i < 18; i++)
            {
                bool dark = (bits >> i & 1) != 0;
                int a = size - 11 + i % 3, b = i / 3;
                Set(m, fixedAt, a, b, dark);
                Set(m, fixedAt, b, a, dark);
            }
        }

        static int[] Alignment(int ver)
        {
            if (ver == 1) return new int[0];
            int count = ver / 7 + 2, step = (ver * 8 + count * 3 + 5) / (count * 4 - 4) * 2;
            var r = new int[count];
            r[0] = 6;
            for (int i = count - 1, pos = ver * 4 + 10; i >= 1; i--, pos -= step) r[i] = pos;
            return r;
        }

        static void DrawFormat(bool[,] m, bool[,] fixedAt, int mask)
        {
            int size = m.GetLength(0), rem = mask;              // medium error correction = 0
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int bits = (mask << 10 | rem) ^ 0x5412;
            Func<int, bool> bit = delegate (int i) { return (bits >> i & 1) != 0; };
            for (int i = 0; i <= 5; i++) Set(m, fixedAt, 8, i, bit(i));
            Set(m, fixedAt, 8, 7, bit(6));
            Set(m, fixedAt, 8, 8, bit(7));
            Set(m, fixedAt, 7, 8, bit(8));
            for (int i = 9; i < 15; i++) Set(m, fixedAt, 14 - i, 8, bit(i));
            for (int i = 0; i < 8; i++) Set(m, fixedAt, size - 1 - i, 8, bit(i));
            for (int i = 8; i < 15; i++) Set(m, fixedAt, 8, size - 15 + i, bit(i));
            Set(m, fixedAt, 8, size - 8, true);
        }

        /// <summary>The words, two columns at a time from the bottom right, up and down, with the mask over them.</summary>
        static void DrawWords(bool[,] m, bool[,] fixedAt, byte[] words, int mask)
        {
            int size = m.GetLength(0), i = 0;
            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int v = 0; v < size; v++)
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j, y = ((right + 1) & 2) == 0 ? size - 1 - v : v;
                        if (fixedAt[y, x]) continue;
                        bool dark = i < words.Length * 8 && (words[i >> 3] >> (7 - (i & 7)) & 1) != 0;
                        i++;
                        m[y, x] = dark ^ Masked(mask, x, y);
                    }
            }
        }

        static bool Masked(int mask, int x, int y)
        {
            switch (mask)
            {
                case 0: return (x + y) % 2 == 0;
                case 1: return y % 2 == 0;
                case 2: return x % 3 == 0;
                case 3: return (x + y) % 3 == 0;
                case 4: return (x / 3 + y / 2) % 2 == 0;
                case 5: return x * y % 2 + x * y % 3 == 0;
                case 6: return (x * y % 2 + x * y % 3) % 2 == 0;
                default: return ((x + y) % 2 + x * y % 3) % 2 == 0;
            }
        }

        /// <summary>How hard it is to read: long runs, 2 x 2 blocks, and too much dark or light (any mask is valid, this picks a good one).</summary>
        static int Penalty(bool[,] m)
        {
            int size = m.GetLength(0), p = 0, dark = 0;
            for (int a = 0; a < size; a++)
            {
                int runX = 0, runY = 0;
                for (int b = 0; b < size; b++)
                {
                    runX = b > 0 && m[a, b] == m[a, b - 1] ? runX + 1 : 1;
                    runY = b > 0 && m[b, a] == m[b - 1, a] ? runY + 1 : 1;
                    p += (runX == 5 ? 3 : runX > 5 ? 1 : 0) + (runY == 5 ? 3 : runY > 5 ? 1 : 0);
                    if (m[a, b]) dark++;
                    if (a > 0 && b > 0 && m[a, b] == m[a - 1, b] && m[a, b] == m[a, b - 1] && m[a, b] == m[a - 1, b - 1]) p += 3;
                }
            }
            return p + Math.Abs(dark * 20 - size * size * 10) / (size * size) * 10;
        }
    }
}
