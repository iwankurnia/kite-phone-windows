// A QR code encoder for the pairing code (KiteOS draws it with python3-qrcode / qrencode). Byte mode, error
// correction level M, versions 1 to 10 (up to 213 bytes: the pairing payload is about 50), the mask with the lowest
// penalty (ISO/IEC 18004 section 7.8.3). The construction follows the standard; the module placement is laid out as in
// Project Nayuki's reference encoder.
namespace KitePhone.Agent;

public static class QrCode
{
    const int Ecl = 0;      // M: format bits 00

    // per version 1..10, level M: (EC codewords per block, blocks in group 1, data codewords there, blocks in group 2)
    static readonly (int Ec, int B1, int D1, int B2)[] Blocks =
    [
        (10, 1, 16, 0), (16, 1, 28, 0), (26, 1, 44, 0), (18, 2, 32, 0), (24, 2, 43, 0),
        (16, 4, 27, 0), (18, 4, 31, 0), (22, 2, 38, 2), (22, 3, 36, 2), (26, 4, 43, 1),
    ];

    static readonly int[][] Alignment =
    [
        [], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50],
    ];

    /// <summary>The modules, [row, column]; true = dark. No quiet zone (leave four modules round it).</summary>
    public static bool[,] Encode(string text) => Encode(text, out _, out _);

    internal static bool[,] Encode(string text, out int version, out int mask)
    {
        var codewords = Codewords(Encoding.UTF8.GetBytes(text ?? ""), out version);
        var size = version * 4 + 17;
        var modules = new bool[size, size];
        var function = new bool[size, size];
        DrawFunctionPatterns(modules, function, version);
        DrawCodewords(modules, function, codewords);
        var best = -1;
        var bestPenalty = int.MaxValue;
        for (var m = 0; m < 8; m++)
        {
            ApplyMask(modules, function, m);
            DrawFormatBits(modules, function, m);
            var p = Penalty(modules);
            if (p < bestPenalty)
            {
                best = m;
                bestPenalty = p;
            }
            ApplyMask(modules, function, m);    // undo (XOR)
        }
        mask = best;
        ApplyMask(modules, function, best);
        DrawFormatBits(modules, function, best);
        return modules;
    }

    internal static (int Ec, int B1, int D1, int B2) Layout(int version) => Blocks[version - 1];

    /// <summary>Which modules are function patterns (finders, timing, alignment, format and version areas).</summary>
    internal static bool[,] FunctionModules(int version)
    {
        var size = version * 4 + 17;
        var f = new bool[size, size];
        DrawFunctionPatterns(new bool[size, size], f, version);
        return f;
    }

    internal static int DataCodewords(int version)
    {
        var b = Blocks[version - 1];
        return b.B1 * b.D1 + b.B2 * (b.D1 + 1);
    }

    /// <summary>The largest number of bytes VERSION holds in byte mode at level M.</summary>
    internal static int ByteCapacity(int version) => (DataCodewords(version) * 8 - 4 - (version < 10 ? 8 : 16)) / 8;

    /// <summary>The data codewords (mode, count, data, terminator, padding) for the smallest version, without EC.</summary>
    internal static byte[] DataBits(byte[] data, out int version)
    {
        version = 0;
        for (var v = 1; v <= 10; v++)
            if (data.Length <= ByteCapacity(v))
            {
                version = v;
                break;
            }
        if (version == 0)
            throw new ArgumentException("The text is too long for a QR code here (213 bytes at most).");
        var capacity = DataCodewords(version) * 8;
        var bits = new List<bool>();
        void Put(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
                bits.Add(((value >> i) & 1) != 0);
        }
        Put(0b0100, 4);
        Put(data.Length, version < 10 ? 8 : 16);
        foreach (var b in data)
            Put(b, 8);
        Put(0, Math.Min(4, capacity - bits.Count));
        Put(0, (8 - bits.Count % 8) % 8);
        for (var pad = 0xEC; bits.Count < capacity; pad ^= 0xEC ^ 0x11)
            Put(pad, 8);
        var output = new byte[bits.Count / 8];
        for (var i = 0; i < bits.Count; i++)
            if (bits[i])
                output[i >> 3] |= (byte)(0x80 >> (i & 7));
        return output;
    }

    /// <summary>The final sequence: data and EC codewords of each block, interleaved.</summary>
    internal static byte[] Codewords(byte[] data, out int version)
    {
        var bytes = DataBits(data, out version);
        var (ec, b1, d1, b2) = Blocks[version - 1];
        var blocks = new List<byte[]>();
        var ecs = new List<byte[]>();
        var k = 0;
        for (var i = 0; i < b1 + b2; i++)
        {
            var len = i < b1 ? d1 : d1 + 1;
            var block = bytes[k..(k + len)];
            k += len;
            blocks.Add(block);
            ecs.Add(ReedSolomon(block, ec));
        }
        var output = new List<byte>();
        for (var i = 0; i <= d1; i++)
            foreach (var block in blocks)
                if (i < block.Length)
                    output.Add(block[i]);
        for (var i = 0; i < ec; i++)
            foreach (var e in ecs)
                output.Add(e[i]);
        return [.. output];
    }

    // ---- Reed-Solomon over GF(256), x^8 + x^4 + x^3 + x^2 + 1 ----
    internal static int Multiply(int x, int y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return z;
    }

    /// <summary>The generator polynomial of DEGREE, highest power first, without its leading 1.</summary>
    internal static byte[] Generator(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = (byte)Multiply(result[j], root);
                if (j + 1 < degree)
                    result[j] ^= result[j + 1];
            }
            root = Multiply(root, 2);
        }
        return result;
    }

    /// <summary>The DEGREE error correction codewords of DATA.</summary>
    internal static byte[] ReedSolomon(byte[] data, int degree)
    {
        var divisor = Generator(degree);
        var result = new byte[degree];
        foreach (var b in data)
        {
            var factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, degree - 1);
            result[degree - 1] = 0;
            for (var i = 0; i < degree; i++)
                result[i] ^= (byte)Multiply(divisor[i], factor);
        }
        return result;
    }

    /// <summary>The 15 format bits for level M and MASK (BCH, XOR 101010000010010).</summary>
    internal static int FormatBits(int mask)
    {
        var data = (Ecl << 3) | mask;
        var rem = data;
        for (var i = 0; i < 10; i++)
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        return ((data << 10) | rem) ^ 0x5412;
    }

    /// <summary>The 18 version bits (BCH (18,6)), for versions 7 and up.</summary>
    internal static int VersionBits(int version)
    {
        var rem = version;
        for (var i = 0; i < 12; i++)
            rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        return (version << 12) | rem;
    }

    static bool Bit(int x, int i) => ((x >> i) & 1) != 0;

    static void Set(bool[,] m, bool[,] f, int x, int y, bool dark)
    {
        m[y, x] = dark;
        f[y, x] = true;
    }

    static void DrawFunctionPatterns(bool[,] m, bool[,] f, int version)
    {
        var size = m.GetLength(0);
        for (var i = 0; i < size; i++)
        {
            Set(m, f, 6, i, i % 2 == 0);
            Set(m, f, i, 6, i % 2 == 0);
        }
        foreach (var (cx, cy) in new[] { (3, 3), (size - 4, 3), (3, size - 4) })
            for (var dy = -4; dy <= 4; dy++)
                for (var dx = -4; dx <= 4; dx++)
                {
                    int x = cx + dx, y = cy + dy;
                    var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    if (x >= 0 && x < size && y >= 0 && y < size)
                        Set(m, f, x, y, dist != 2 && dist != 4);
                }
        var pos = Alignment[version - 1];
        for (var i = 0; i < pos.Length; i++)
            for (var j = 0; j < pos.Length; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == pos.Length - 1) || (i == pos.Length - 1 && j == 0))
                    continue;
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                        Set(m, f, pos[i] + dx, pos[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        DrawFormatBits(m, f, 0);      // reserves the area; drawn again with the mask chosen
        if (version >= 7)
        {
            var bits = VersionBits(version);
            for (var i = 0; i < 18; i++)
            {
                int a = size - 11 + i % 3, b = i / 3;
                Set(m, f, a, b, Bit(bits, i));
                Set(m, f, b, a, Bit(bits, i));
            }
        }
    }

    static void DrawFormatBits(bool[,] m, bool[,] f, int mask)
    {
        var size = m.GetLength(0);
        var bits = FormatBits(mask);
        for (var i = 0; i <= 5; i++)
            Set(m, f, 8, i, Bit(bits, i));
        Set(m, f, 8, 7, Bit(bits, 6));
        Set(m, f, 8, 8, Bit(bits, 7));
        Set(m, f, 7, 8, Bit(bits, 8));
        for (var i = 9; i < 15; i++)
            Set(m, f, 14 - i, 8, Bit(bits, i));
        for (var i = 0; i < 8; i++)
            Set(m, f, size - 1 - i, 8, Bit(bits, i));
        for (var i = 8; i < 15; i++)
            Set(m, f, 8, size - 15 + i, Bit(bits, i));
        Set(m, f, 8, size - 8, true);     // the dark module
    }

    /// <summary>The data modules in order (two columns at a time, up and down, skipping the timing column).</summary>
    internal static IEnumerable<(int X, int Y)> DataOrder(bool[,] function)
    {
        var size = function.GetLength(0);
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
                right = 5;
            for (var vert = 0; vert < size; vert++)
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vert : vert;
                    if (!function[y, x])
                        yield return (x, y);
                }
        }
    }

    static void DrawCodewords(bool[,] m, bool[,] f, byte[] data)
    {
        var i = 0;
        foreach (var (x, y) in DataOrder(f))
        {
            if (i < data.Length * 8)
                m[y, x] = ((data[i >> 3] >> (7 - (i & 7))) & 1) != 0;
            i++;            // the remainder bits stay light
        }
    }

    internal static bool MaskBit(int mask, int x, int y) => mask switch
    {
        0 => (x + y) % 2 == 0,
        1 => y % 2 == 0,
        2 => x % 3 == 0,
        3 => (x + y) % 3 == 0,
        4 => (x / 3 + y / 2) % 2 == 0,
        5 => x * y % 2 + x * y % 3 == 0,
        6 => (x * y % 2 + x * y % 3) % 2 == 0,
        _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
    };

    internal static void ApplyMask(bool[,] m, bool[,] f, int mask)
    {
        var size = m.GetLength(0);
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                if (!f[y, x] && MaskBit(mask, x, y))
                    m[y, x] = !m[y, x];
    }

    /// <summary>The penalty score (N1 runs, N2 blocks, N3 finder-like patterns, N4 balance).</summary>
    internal static int Penalty(bool[,] m)
    {
        var size = m.GetLength(0);
        var score = 0;
        for (var pass = 0; pass < 2; pass++)
            for (var a = 0; a < size; a++)
            {
                var run = 1;
                for (var b = 1; b <= size; b++)
                {
                    if (b < size && At(a, b) == At(a, b - 1))
                    {
                        run++;
                        continue;
                    }
                    if (run >= 5)
                        score += 3 + (run - 5);
                    run = 1;
                }
                // 1:1:3:1:1 with four light modules on one side (outside the symbol counts as light)
                for (var b = -4; b < size; b++)
                {
                    if (Pattern(a, b, [false, false, false, false, true, false, true, true, true, false, true]) ||
                        Pattern(a, b, [true, false, true, true, true, false, true, false, false, false, false]))
                        score += 40;
                }
                bool At(int row, int col) => pass == 0 ? m[row, col] : m[col, row];
                bool Pattern(int row, int start, bool[] want)
                {
                    for (var k = 0; k < want.Length; k++)
                    {
                        var col = start + k;
                        var v = col >= 0 && col < size && At(row, col);
                        if (v != want[k])
                            return false;
                    }
                    return true;
                }
            }
        for (var y = 0; y < size - 1; y++)
            for (var x = 0; x < size - 1; x++)
            {
                var c = m[y, x];
                if (c == m[y, x + 1] && c == m[y + 1, x] && c == m[y + 1, x + 1])
                    score += 3;
            }
        var dark = 0;
        foreach (var v in m)
            if (v)
                dark++;
        var total = size * size;
        var k5 = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        return score + Math.Max(0, k5) * 10;
    }

    /// <summary>Text rows for a terminal: two modules a character (upper and lower half blocks), with a quiet zone.
    /// LIGHT is drawn as the block, so a dark terminal shows dark modules on light.</summary>
    public static IReadOnlyList<string> ToHalfBlocks(bool[,] modules, int quiet = 2, bool invert = true)
    {
        var size = modules.GetLength(0);
        var full = size + quiet * 2;
        bool Dark(int x, int y)
        {
            x -= quiet;
            y -= quiet;
            var d = x >= 0 && y >= 0 && x < size && y < size && modules[y, x];
            return invert ? !d : d;
        }
        var rows = new List<string>();
        for (var y = 0; y < full; y += 2)
        {
            var sb = new StringBuilder();
            for (var x = 0; x < full; x++)
            {
                var top = Dark(x, y);
                var bottom = y + 1 < full ? Dark(x, y + 1) : invert;
                sb.Append((top, bottom) switch
                {
                    (true, true) => '█',
                    (true, false) => '▀',
                    (false, true) => '▄',
                    _ => ' ',
                });
            }
            rows.Add(sb.ToString());
        }
        return rows;
    }
}
