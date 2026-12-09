// The QR encoder against published vectors (ISO/IEC 18004 annex I, Thonky's tables) and a decoder written here from
// the standard: the code must read back to the text it was made from.
using KitePhone.Agent;

namespace KitePhone.Tests;

public static class QrTests
{
    static byte[] B(params int[] v) => v.Select(x => (byte)x).ToArray();

    public static void ReedSolomonVectors()
    {
        // 1-M "HELLO WORLD" (alphanumeric, annex I)
        Assert.Seq(B(196, 35, 39, 119, 235, 215, 231, 226, 93, 23),
            QrCode.ReedSolomon(B(32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236, 17, 236, 17), 10));
        // 1-Q "HELLO WORLD"
        Assert.Seq(B(168, 72, 22, 82, 217, 54, 156, 0, 46, 15, 180, 122, 16),
            QrCode.ReedSolomon(B(32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236), 13));
    }

    public static void GeneratorPolynomial()
    {
        int Alpha(int e)
        {
            var v = 1;
            for (var i = 0; i < e; i++)
                v = QrCode.Multiply(v, 2);
            return v;
        }
        Assert.Seq(new[] { 251, 67, 46, 61, 118, 70, 64, 94, 32, 45 }.Select(e => (byte)Alpha(e)), QrCode.Generator(10));
    }

    public static void FormatAndVersionBits()
    {
        string[] m = ["101010000010010", "101000100100101", "101111001111100", "101101101001011",
            "100010111111001", "100000011001110", "100111110010111", "100101010100000"];
        for (var i = 0; i < 8; i++)
            Assert.Equal(Convert.ToInt32(m[i], 2), QrCode.FormatBits(i), $"M-{i}");
        Assert.Equal(Convert.ToInt32("000111110010010100", 2), QrCode.VersionBits(7));
    }

    public static void CapacityAtLevelM()
    {
        Assert.Seq([14, 26, 42, 62, 84, 106, 122, 152, 180, 213], Enumerable.Range(1, 10).Select(QrCode.ByteCapacity));
        Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('x', 214)));
    }

    public static void ReadsBackToItsText()
    {
        foreach (var text in new[] { "", "HELLO WORLD", "WIFI:T:ADB;S:kiteos-ab12cd34;P:Xy7Pq2Rs9Tu4;;",
                     "WIFI:T:ADB;S:a\\;b;P:c\\:\\\"d éè;;", new string('k', 62), new string('w', 63), new string('z', 122),
                     new string('q', 123), new string('m', 213) })
        {
            var modules = QrCode.Encode(text, out var version, out var mask);
            Assert.Equal(version * 4 + 17, modules.GetLength(0));
            Assert.Equal(text, Decode(modules, out var readMask), $"read back ({text.Length} bytes, version {version})");
            Assert.Equal(mask, readMask);
        }
        QrCode.Encode(new string('w', 63), out var v63, out _);
        Assert.Equal(5, v63);
        QrCode.Encode("WIFI:T:ADB;S:kiteos-ab12cd34;P:Xy7Pq2Rs9Tu4;;", out var vPair, out _);
        Assert.Equal(4, vPair);       // 46 bytes: version 3 holds 42
    }

    public static void FinderPatternsAndTiming()
    {
        var m = QrCode.Encode("HELLO");
        var size = m.GetLength(0);
        foreach (var (r0, c0) in new[] { (0, 0), (0, size - 7), (size - 7, 0) })
            for (var r = 0; r < 7; r++)
                for (var c = 0; c < 7; c++)
                {
                    var ring = Math.Max(Math.Abs(r - 3), Math.Abs(c - 3));
                    Assert.Equal(ring != 2, m[r0 + r, c0 + c], $"finder at {r0},{c0}");
                }
        for (var i = 8; i < size - 8; i++)
            Assert.True(m[6, i] == (i % 2 == 0) && m[i, 6] == (i % 2 == 0), "timing");
        Assert.True(m[size - 8, 8], "the dark module");
    }

    public static void TerminalRows()
    {
        var rows = QrCode.ToHalfBlocks(new bool[2, 2] { { true, false }, { false, true } }, quiet: 1);
        Assert.Equal(2, rows.Count);
        Assert.Equal(4, rows[0].Length);
    }

    /// <summary>Reads a level M code: format bits, mask, data modules, blocks (checked against their EC), byte mode.</summary>
    static string Decode(bool[,] modules, out int mask)
    {
        var size = modules.GetLength(0);
        var version = (size - 17) / 4;
        int first = 0, second = 0;
        // first copy round the top-left finder; second copy split between the other two (ISO 18004 figure 25)
        (int R, int C)[] one = [(8, 0), (8, 1), (8, 2), (8, 3), (8, 4), (8, 5), (8, 7), (8, 8), (7, 8), (5, 8), (4, 8), (3, 8), (2, 8), (1, 8), (0, 8)];
        for (var i = 0; i < 15; i++)
            if (modules[one[i].R, one[i].C])
                first |= 1 << (14 - i);
        for (var i = 0; i < 7; i++)
            if (modules[size - 1 - i, 8])
                second |= 1 << (14 - i);
        for (var i = 0; i < 8; i++)
            if (modules[8, size - 8 + i])
                second |= 1 << (7 - i);
        Assert.Equal(first, second, "both format copies");
        mask = Enumerable.Range(0, 8).Single(k => QrCode.FormatBits(k) == first);
        var function = QrCode.FunctionModules(version);
        var bits = new List<bool>();
        foreach (var (x, y) in QrCode.DataOrder(function))
            bits.Add(modules[y, x] ^ QrCode.MaskBit(mask, x, y));
        var (ec, b1, d1, b2) = QrCode.Layout(version);
        var count = b1 * d1 + b2 * (d1 + 1) + ec * (b1 + b2);
        var raw = new byte[count];
        for (var i = 0; i < count * 8; i++)
            if (bits[i])
                raw[i >> 3] |= (byte)(0x80 >> (i & 7));
        var data = Enumerable.Range(0, b1 + b2).Select(i => new List<byte>()).ToList();
        var k = 0;
        for (var i = 0; i <= d1; i++)
            for (var b = 0; b < b1 + b2; b++)
                if (i < (b < b1 ? d1 : d1 + 1))
                    data[b].Add(raw[k++]);
        var ecs = Enumerable.Range(0, b1 + b2).Select(i => new List<byte>()).ToList();
        for (var i = 0; i < ec; i++)
            for (var b = 0; b < b1 + b2; b++)
                ecs[b].Add(raw[k++]);
        for (var b = 0; b < b1 + b2; b++)
            Assert.Seq(QrCode.ReedSolomon([.. data[b]], ec), ecs[b], $"block {b} EC");
        var stream = data.SelectMany(d => d).ToArray();
        var pos = 0;
        int Take(int n)
        {
            var v = 0;
            for (var i = 0; i < n; i++, pos++)
                v = (v << 1) | ((stream[pos >> 3] >> (7 - (pos & 7))) & 1);
            return v;
        }
        Assert.Equal(0b0100, Take(4), "byte mode");
        var length = Take(version < 10 ? 8 : 16);
        var bytes = Enumerable.Range(0, length).Select(_ => (byte)Take(8)).ToArray();
        return Encoding.UTF8.GetString(bytes);
    }
}
