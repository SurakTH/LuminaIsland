using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LuminaIsland.Helpers;

/// <summary>
/// Pure C# zero-dependency ISO/IEC 18004 QR Code encoder (UTF-8 Byte mode, ECC Level M, Versions 1..12).
/// Renders razor-sharp NearestNeighbor-friendly BitmapSources for instant phone scanning.
/// </summary>
public static class QrCodeEncoder
{
    public const int MaxUtf8Bytes = 287; // Version 12, ECC Level M byte capacity

    private readonly record struct VersionSpec(
        int Version,
        int TotalCodewords,
        int EcPerBlock,
        int Group1Blocks,
        int Group1DataCw,
        int Group2Blocks,
        int Group2DataCw,
        int[] AlignmentCenters)
    {
        public int TotalDataCodewords => Group1Blocks * Group1DataCw + Group2Blocks * Group2DataCw;
        public int MaxByteCapacity => TotalDataCodewords - (Version >= 10 ? 3 : 2);
    }

    // ISO/IEC 18004 Table 9 (ECC Level M) & Annex E alignment pattern coordinates
    private static readonly VersionSpec[] Specs =
    [
        new(1,  26,  10, 1, 16, 0, 0,  []),
        new(2,  44,  16, 1, 28, 0, 0,  [6, 18]),
        new(3,  70,  26, 1, 44, 0, 0,  [6, 22]),
        new(4,  100, 18, 2, 32, 0, 0,  [6, 26]),
        new(5,  134, 24, 2, 43, 0, 0,  [6, 30]),
        new(6,  172, 16, 4, 27, 0, 0,  [6, 34]),
        new(7,  196, 18, 4, 31, 0, 0,  [6, 22, 38]),
        new(8,  242, 22, 2, 38, 2, 39, [6, 24, 42]),
        new(9,  292, 22, 3, 36, 2, 37, [6, 26, 46]),
        new(10, 346, 26, 4, 43, 1, 44, [6, 28, 50]),
        new(11, 404, 30, 1, 50, 4, 51, [6, 30, 54]),
        new(12, 466, 22, 6, 36, 2, 37, [6, 32, 58]),
    ];

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrCodeEncoder()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0) x ^= 0x11D;
        }
        for (int i = 255; i < 512; i++)
        {
            GfExp[i] = GfExp[i - 255];
        }
    }

    public static (bool[,] Matrix, bool WasTruncated) EncodeMatrix(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text ?? string.Empty);
        bool truncated = false;

        if (utf8.Length > MaxUtf8Bytes)
        {
            // Trim safely on UTF-8 character boundaries
            int len = MaxUtf8Bytes;
            while (len > 0 && (utf8[len] & 0xC0) == 0x80) len--;
            utf8 = utf8[..len];
            truncated = true;
        }

        VersionSpec spec = Specs[^1];
        foreach (var s in Specs)
        {
            if (utf8.Length <= s.MaxByteCapacity)
            {
                spec = s;
                break;
            }
        }

        byte[] dataCw = BuildDataCodewords(utf8, spec);
        byte[] finalCw = BuildInterleavedCodewords(dataCw, spec);

        int size = 17 + spec.Version * 4;
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFunctionPatterns(modules, isFunction, spec, size);
        DrawCodewords(modules, isFunction, finalCw, size);

        // Evaluate all 8 masks and pick the lowest penalty score per ISO/IEC 18004
        int bestMask = 0;
        int bestPenalty = int.MaxValue;
        bool[,]? bestMatrix = null;

        for (int mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])modules.Clone();
            ApplyMask(candidate, isFunction, mask, size);
            DrawFormatBits(candidate, mask, size);
            if (spec.Version >= 7) DrawVersionBits(candidate, spec.Version, size);

            int penalty = ComputePenalty(candidate, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
                bestMatrix = candidate;
            }
        }

        return (bestMatrix!, truncated);
    }

    public static (BitmapSource Image, bool WasTruncated) RenderBitmap(string text, int targetPixelSize = 240, int quietZoneModules = 3)
    {
        var (matrix, truncated) = EncodeMatrix(text);
        int n = matrix.GetLength(0);
        int totalModules = n + quietZoneModules * 2;
        int scale = Math.Max(2, targetPixelSize / totalModules);
        int imgPx = totalModules * scale;

        byte[] pixels = new byte[imgPx * imgPx * 4];
        // Fill crisp white background (BGRA = 255, 255, 255, 255)
        Array.Fill(pixels, (byte)255);

        // Near-black ink (#0B0D12) for high-contrast scanning & soft visual polish
        const byte bDark = 0x12;
        const byte gDark = 0x0D;
        const byte rDark = 0x0B;

        for (int r = 0; r < n; r++)
        {
            for (int c = 0; c < n; c++)
            {
                if (!matrix[r, c]) continue;

                int startY = (r + quietZoneModules) * scale;
                int startX = (c + quietZoneModules) * scale;
                for (int dy = 0; dy < scale; dy++)
                {
                    int rowOffset = (startY + dy) * imgPx * 4;
                    for (int dx = 0; dx < scale; dx++)
                    {
                        int idx = rowOffset + (startX + dx) * 4;
                        pixels[idx] = bDark;
                        pixels[idx + 1] = gDark;
                        pixels[idx + 2] = rDark;
                        pixels[idx + 3] = 255;
                    }
                }
            }
        }

        var bmp = BitmapSource.Create(
            imgPx, imgPx, 96, 96,
            PixelFormats.Bgra32, null,
            pixels, imgPx * 4);
        bmp.Freeze();
        return (bmp, truncated);
    }

    private static byte[] BuildDataCodewords(byte[] payload, VersionSpec spec)
    {
        int totalDataCw = spec.TotalDataCodewords;
        int maxBits = totalDataCw * 8;
        var bits = new List<bool>(maxBits);

        static void AppendBits(List<bool> list, int val, int bitCount)
        {
            for (int i = bitCount - 1; i >= 0; i--)
                list.Add(((val >> i) & 1) != 0);
        }

        // Byte mode indicator = 0100
        AppendBits(bits, 0b0100, 4);
        // Character count indicator (8 bits for V1..V9, 16 bits for V10..V26)
        AppendBits(bits, payload.Length, spec.Version >= 10 ? 16 : 8);

        foreach (byte b in payload)
            AppendBits(bits, b, 8);

        // Terminator (up to 4 zero bits)
        int termLen = Math.Min(4, maxBits - bits.Count);
        AppendBits(bits, 0, termLen);

        // Pad to byte boundary
        while ((bits.Count & 7) != 0) bits.Add(false);

        var bytes = new byte[totalDataCw];
        int cwIdx = 0;
        for (int i = 0; i < bits.Count; i += 8)
        {
            byte v = 0;
            for (int j = 0; j < 8; j++)
                v = (byte)((v << 1) | (bits[i + j] ? 1 : 0));
            bytes[cwIdx++] = v;
        }

        // Pad alternating 0xEC, 0x11
        byte[] padBytes = [0xEC, 0x11];
        int padIdx = 0;
        while (cwIdx < totalDataCw)
        {
            bytes[cwIdx++] = padBytes[padIdx & 1];
            padIdx++;
        }

        return bytes;
    }

    private static byte[] BuildInterleavedCodewords(byte[] dataCw, VersionSpec spec)
    {
        var dataBlocks = new List<byte[]>();
        var ecBlocks = new List<byte[]>();
        byte[] genPoly = BuildRsGenerator(spec.EcPerBlock);

        int offset = 0;
        for (int i = 0; i < spec.Group1Blocks; i++)
        {
            var block = new byte[spec.Group1DataCw];
            Array.Copy(dataCw, offset, block, 0, spec.Group1DataCw);
            offset += spec.Group1DataCw;
            dataBlocks.Add(block);
            ecBlocks.Add(ComputeRsRemainder(block, genPoly));
        }

        for (int i = 0; i < spec.Group2Blocks; i++)
        {
            var block = new byte[spec.Group2DataCw];
            Array.Copy(dataCw, offset, block, 0, spec.Group2DataCw);
            offset += spec.Group2DataCw;
            dataBlocks.Add(block);
            ecBlocks.Add(ComputeRsRemainder(block, genPoly));
        }

        var result = new List<byte>(spec.TotalCodewords);
        int maxDataLen = Math.Max(spec.Group1DataCw, spec.Group2DataCw);
        for (int i = 0; i < maxDataLen; i++)
        {
            foreach (var b in dataBlocks)
                if (i < b.Length) result.Add(b[i]);
        }

        for (int i = 0; i < spec.EcPerBlock; i++)
        {
            foreach (var e in ecBlocks)
                result.Add(e[i]);
        }

        return result.ToArray();
    }

    private static byte GfMul(byte a, byte b)
    {
        if (a == 0 || b == 0) return 0;
        return GfExp[GfLog[a] + GfLog[b]];
    }

    private static byte[] BuildRsGenerator(int degree)
    {
        // Generator polynomial in descending degree: g[0]*x^d + ... + g[d], with g[0] = 1
        var poly = new byte[degree + 1];
        poly[0] = 1;
        for (int i = 0; i < degree; i++)
        {
            byte root = GfExp[i];
            for (int j = i + 1; j >= 1; j--)
            {
                poly[j] = (byte)(poly[j] ^ GfMul(poly[j - 1], root));
            }
        }
        return poly;
    }

    private static byte[] ComputeRsRemainder(byte[] data, byte[] genPoly)
    {
        int ecLen = genPoly.Length - 1;
        var rem = new byte[ecLen];
        foreach (byte d in data)
        {
            byte factor = (byte)(d ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, ecLen - 1);
            rem[ecLen - 1] = 0;
            if (factor != 0)
            {
                for (int i = 0; i < ecLen; i++)
                    rem[i] = (byte)(rem[i] ^ GfMul(genPoly[i + 1], factor));
            }
        }
        return rem;
    }

    private static void DrawFunctionPatterns(bool[,] m, bool[,] fn, VersionSpec spec, int size)
    {
        // Timing patterns
        for (int i = 0; i < size; i++)
        {
            SetFn(m, fn, 6, i, (i & 1) == 0);
            SetFn(m, fn, i, 6, (i & 1) == 0);
        }

        // 3 Finder patterns + separators
        DrawFinder(m, fn, 3, 3, size);
        DrawFinder(m, fn, 3, size - 4, size);
        DrawFinder(m, fn, size - 4, 3, size);

        // Alignment patterns
        int[] centers = spec.AlignmentCenters;
        for (int i = 0; i < centers.Length; i++)
        {
            for (int j = 0; j < centers.Length; j++)
            {
                bool overlapsFinder =
                    (i == 0 && j == 0) ||
                    (i == 0 && j == centers.Length - 1) ||
                    (i == centers.Length - 1 && j == 0);
                if (!overlapsFinder)
                    DrawAlignment(m, fn, centers[i], centers[j]);
            }
        }

        // Reserve format info areas + fixed dark module
        for (int i = 0; i <= 8; i++)
        {
            if (i != 6)
            {
                SetFn(m, fn, 8, i, false);
                SetFn(m, fn, i, 8, false);
            }
        }
        for (int i = size - 8; i < size; i++)
        {
            SetFn(m, fn, 8, i, false);
            SetFn(m, fn, i, 8, false);
        }
        SetFn(m, fn, size - 8, 8, true); // Dark module

        // Reserve version info areas for Version 7+
        if (spec.Version >= 7)
        {
            for (int r = 0; r < 6; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    SetFn(m, fn, r, size - 11 + c, false);
                    SetFn(m, fn, size - 11 + c, r, false);
                }
            }
        }
    }

    private static void DrawFinder(bool[,] m, bool[,] fn, int cr, int cc, int size)
    {
        for (int dr = -4; dr <= 4; dr++)
        {
            for (int dc = -4; dc <= 4; dc++)
            {
                int r = cr + dr;
                int c = cc + dc;
                if (r < 0 || r >= size || c < 0 || c >= size) continue;
                int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                bool dark = dist != 2 && dist != 4;
                SetFn(m, fn, r, c, dark);
            }
        }
    }

    private static void DrawAlignment(bool[,] m, bool[,] fn, int cr, int cc)
    {
        for (int dr = -2; dr <= 2; dr++)
        {
            for (int dc = -2; dc <= 2; dc++)
            {
                int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                SetFn(m, fn, cr + dr, cc + dc, dist != 1);
            }
        }
    }

    private static void SetFn(bool[,] m, bool[,] fn, int r, int c, bool dark)
    {
        m[r, c] = dark;
        fn[r, c] = true;
    }

    private static void DrawCodewords(bool[,] m, bool[,] fn, byte[] data, int size)
    {
        int bitIdx = 0;
        int totalBits = data.Length * 8;
        bool upward = true;

        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5; // Skip vertical timing column
            for (int vert = 0; vert < size; vert++)
            {
                int r = upward ? (size - 1 - vert) : vert;
                for (int dx = 0; dx < 2; dx++)
                {
                    int c = right - dx;
                    if (!fn[r, c])
                    {
                        bool dark = false;
                        if (bitIdx < totalBits)
                        {
                            dark = ((data[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                            bitIdx++;
                        }
                        m[r, c] = dark;
                    }
                }
            }
            upward = !upward;
        }
    }

    private static void ApplyMask(bool[,] m, bool[,] fn, int mask, int size)
    {
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (fn[r, c]) continue;
                bool invert = mask switch
                {
                    0 => ((r + c) & 1) == 0,
                    1 => (r & 1) == 0,
                    2 => c % 3 == 0,
                    3 => (r + c) % 3 == 0,
                    4 => (((r / 2) + (c / 3)) & 1) == 0,
                    5 => ((r * c) & 1) + ((r * c) % 3) == 0,
                    6 => ((((r * c) & 1) + ((r * c) % 3)) & 1) == 0,
                    7 => ((((r + c) & 1) + ((r * c) % 3)) & 1) == 0,
                    _ => false
                };
                if (invert) m[r, c] = !m[r, c];
            }
        }
    }

    private static void DrawFormatBits(bool[,] m, int mask, int size)
    {
        // ECC Level M = 00
        int data5 = (0b00 << 3) | (mask & 7);
        int rem = data5 << 10;
        for (int i = 14; i >= 10; i--)
        {
            if (((rem >> i) & 1) != 0)
                rem ^= 0x537 << (i - 10);
        }
        int bits = ((data5 << 10) | rem) ^ 0x5412;

        // Top-left copy (MSB = bit 14 -> LSB = bit 0)
        for (int i = 0; i <= 5; i++) m[8, i] = ((bits >> (14 - i)) & 1) != 0;
        m[8, 7] = ((bits >> 8) & 1) != 0;
        m[8, 8] = ((bits >> 7) & 1) != 0;
        m[7, 8] = ((bits >> 6) & 1) != 0;
        for (int i = 0; i <= 5; i++) m[5 - i, 8] = ((bits >> (5 - i)) & 1) != 0;

        // Second copy (bottom-left & top-right)
        for (int i = 0; i <= 6; i++) m[size - 1 - i, 8] = ((bits >> (14 - i)) & 1) != 0;
        for (int i = 0; i <= 7; i++) m[8, size - 8 + i] = ((bits >> (7 - i)) & 1) != 0;
    }

    private static void DrawVersionBits(bool[,] m, int version, int size)
    {
        int rem = version << 12;
        for (int i = 17; i >= 12; i--)
        {
            if (((rem >> i) & 1) != 0)
                rem ^= 0x1F25 << (i - 12);
        }
        int bits = (version << 12) | rem;

        for (int i = 0; i < 18; i++)
        {
            bool dark = ((bits >> i) & 1) != 0;
            int a = size - 11 + (i % 3);
            int b = i / 3;
            m[b, a] = dark;
            m[a, b] = dark;
        }
    }

    private static int ComputePenalty(bool[,] m, int size)
    {
        int penalty = 0;

        // Rule 1: Adjacent runs of 5+ same color in rows and columns
        for (int r = 0; r < size; r++)
        {
            int runLen = 1;
            for (int c = 1; c < size; c++)
            {
                if (m[r, c] == m[r, c - 1]) runLen++;
                else
                {
                    if (runLen >= 5) penalty += 3 + (runLen - 5);
                    runLen = 1;
                }
            }
            if (runLen >= 5) penalty += 3 + (runLen - 5);
        }

        for (int c = 0; c < size; c++)
        {
            int runLen = 1;
            for (int r = 1; r < size; r++)
            {
                if (m[r, c] == m[r - 1, c]) runLen++;
                else
                {
                    if (runLen >= 5) penalty += 3 + (runLen - 5);
                    runLen = 1;
                }
            }
            if (runLen >= 5) penalty += 3 + (runLen - 5);
        }

        // Rule 2: 2x2 same-color blocks
        for (int r = 0; r < size - 1; r++)
        {
            for (int c = 0; c < size - 1; c++)
            {
                bool v = m[r, c];
                if (v == m[r, c + 1] && v == m[r + 1, c] && v == m[r + 1, c + 1])
                    penalty += 3;
            }
        }

        // Rule 3: Finder-like 1:1:3:1:1 patterns (10111010000 or 00001011101)
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c <= size - 11; c++)
            {
                if (IsFinderLikeRow(m, r, c)) penalty += 40;
            }
        }
        for (int c = 0; c < size; c++)
        {
            for (int r = 0; r <= size - 11; r++)
            {
                if (IsFinderLikeCol(m, r, c)) penalty += 40;
            }
        }

        // Rule 4: Balance of dark modules
        int darkCount = 0;
        for (int r = 0; r < size; r++)
            for (int c = 0; c < size; c++)
                if (m[r, c]) darkCount++;

        int total = size * size;
        int k = Math.Abs(darkCount * 20 - total * 10) / total;
        penalty += k * 10;

        return penalty;
    }

    private static bool IsFinderLikeRow(bool[,] m, int r, int c)
    {
        bool p1 = m[r, c] && !m[r, c + 1] && m[r, c + 2] && m[r, c + 3] && m[r, c + 4] && !m[r, c + 5] && m[r, c + 6]
               && !m[r, c + 7] && !m[r, c + 8] && !m[r, c + 9] && !m[r, c + 10];
        bool p2 = !m[r, c] && !m[r, c + 1] && !m[r, c + 2] && !m[r, c + 3]
               && m[r, c + 4] && !m[r, c + 5] && m[r, c + 6] && m[r, c + 7] && m[r, c + 8] && !m[r, c + 9] && m[r, c + 10];
        return p1 || p2;
    }

    private static bool IsFinderLikeCol(bool[,] m, int r, int c)
    {
        bool p1 = m[r, c] && !m[r + 1, c] && m[r + 2, c] && m[r + 3, c] && m[r + 4, c] && !m[r + 5, c] && m[r + 6, c]
               && !m[r + 7, c] && !m[r + 8, c] && !m[r + 9, c] && !m[r + 10, c];
        bool p2 = !m[r, c] && !m[r + 1, c] && !m[r + 2, c] && !m[r + 3, c]
               && m[r + 4, c] && !m[r + 5, c] && m[r + 6, c] && m[r + 7, c] && m[r + 8, c] && !m[r + 9, c] && m[r + 10, c];
        return p1 || p2;
    }
}
