using System.Globalization;
using System.Text;
using System.Windows;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// تولیدکننده بومی و برداری کد QR مطابق استاندارد ISO/IEC 18004 (حالت Byte، سطح تصحیح خطای L، نسخه‌های ۱ تا ۱۴ تا ۴۵۸ بایت)
/// بدون نیاز به کتابخانه خارجی — خروجی برداری شفاف برای چاپ 300 DPI (مناسب لینک گوگل‌مپ و محدوده geojson.io)
/// </summary>
public static class QrCodeGeneratorService
{
    // ظرفیت نسخه‌های ۱ تا ۱۴ در سطح تصحیح خطای L:
    // (TotalCodewords, DataCodewords, EcPerBlock, Group1Blocks, Group1Data, Group2Blocks, Group2Data)
    private static readonly (int total, int data, int ecPerBlock, int g1Blocks, int g1Data, int g2Blocks, int g2Data)[] VersionTable =
    {
        (0,    0,   0,  0,   0, 0,  0),   // 0
        (26,   19,  7,  1,  19, 0,  0),   // V1  (21x21)
        (44,   34,  10, 1,  34, 0,  0),   // V2  (25x25)
        (70,   55,  15, 1,  55, 0,  0),   // V3  (29x29)
        (100,  80,  20, 1,  80, 0,  0),   // V4  (33x33)
        (134,  108, 26, 1, 108, 0,  0),   // V5  (37x37)
        (172,  136, 18, 2,  68, 0,  0),   // V6  (41x41)
        (196,  156, 20, 2,  78, 0,  0),   // V7  (45x45)
        (242,  194, 24, 2,  97, 0,  0),   // V8  (49x49)
        (292,  232, 30, 2, 116, 0,  0),   // V9  (53x53)
        (346,  274, 18, 2,  68, 2, 69),   // V10 (57x57)
        (404,  324, 20, 4,  81, 0,  0),   // V11 (61x61)
        (466,  370, 24, 2,  92, 2, 93),   // V12 (65x65)
        (532,  428, 26, 4, 107, 0,  0),   // V13 (69x69)
        (581,  461, 30, 3, 115, 1, 116),  // V14 (73x73)
    };

    private static readonly int[][] AlignmentCoords =
    {
        Array.Empty<int>(),
        Array.Empty<int>(),
        new[] { 6, 18 },
        new[] { 6, 22 },
        new[] { 6, 26 },
        new[] { 6, 30 },
        new[] { 6, 34 },
        new[] { 6, 22, 38 },
        new[] { 6, 24, 42 },
        new[] { 6, 26, 46 },
        new[] { 6, 28, 50 },
        new[] { 6, 30, 54 },
        new[] { 6, 32, 58 },
        new[] { 6, 34, 62 },
        new[] { 6, 26, 46, 66 }
    };

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrCodeGeneratorService()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0) x ^= 0x11D;
        }
        for (int i = 255; i < 512; i++) GfExp[i] = GfExp[i - 255];
    }

    /// <summary>ساخت لینک فشرده geojson.io جهت نمایش کل محدوده و گوشه‌های ملک روی موبایل با اسکن QR</summary>
    public static string BuildGeoJsonIoUrl(IReadOnlyList<SurveyPoint> points, bool isClosed)
    {
        if (points.Count == 0) return string.Empty;
        var inv = CultureInfo.InvariantCulture;

        // در صورت زیاد بودن گوشه‌ها، نمونه‌برداری هوشمند انجام می‌شود تا در ظرفیت QR جا شود
        var pts = points.ToList();
        if (pts.Count > 14)
        {
            var sampled = new List<SurveyPoint>();
            double step = (double)pts.Count / 14.0;
            for (int i = 0; i < 14; i++) sampled.Add(pts[(int)(i * step)]);
            pts = sampled;
        }

        var sb = new StringBuilder();
        if (isClosed && pts.Count >= 3)
        {
            sb.Append("{\"type\":\"Polygon\",\"coordinates\":[[");
            for (int i = 0; i < pts.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('[').Append(pts[i].Longitude.ToString("F5", inv)).Append(',').Append(pts[i].Latitude.ToString("F5", inv)).Append(']');
            }
            sb.Append(",[").Append(pts[0].Longitude.ToString("F5", inv)).Append(',').Append(pts[0].Latitude.ToString("F5", inv)).Append("]]]}");
        }
        else if (pts.Count >= 2)
        {
            sb.Append("{\"type\":\"LineString\",\"coordinates\":[");
            for (int i = 0; i < pts.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('[').Append(pts[i].Longitude.ToString("F5", inv)).Append(',').Append(pts[i].Latitude.ToString("F5", inv)).Append(']');
            }
            sb.Append("]}");
        }
        else
        {
            sb.Append("{\"type\":\"Point\",\"coordinates\":[")
              .Append(pts[0].Longitude.ToString("F5", inv)).Append(',')
              .Append(pts[0].Latitude.ToString("F5", inv)).Append("]}");
        }

        return "https://geojson.io/#data=data:application/json," + Uri.EscapeDataString(sb.ToString());
    }

    public static bool[,]? Encode(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        byte[] utf8 = Encoding.UTF8.GetBytes(text);

        int ver = 0;
        for (int v = 1; v < VersionTable.Length; v++)
        {
            int countBits = v >= 10 ? 16 : 8;
            int headerBytes = (4 + countBits + 7) / 8;
            if (utf8.Length <= VersionTable[v].data - headerBytes)
            {
                ver = v;
                break;
            }
        }
        if (ver == 0) return null;

        var info = VersionTable[ver];
        int size = 17 + ver * 4;
        int charCountBits = ver >= 10 ? 16 : 8;

        // 1. ساخت بیت‌استریم داده (Mode 0100 = Byte)
        var bits = new List<bool>(info.data * 8);
        AppendBits(bits, 0b0100, 4);
        AppendBits(bits, utf8.Length, charCountBits);
        foreach (byte b in utf8) AppendBits(bits, b, 8);

        int maxDataBits = info.data * 8;
        int termLen = Math.Min(4, maxDataBits - bits.Count);
        AppendBits(bits, 0, termLen);
        while (bits.Count % 8 != 0) bits.Add(false);

        byte[] dataBytes = new byte[info.data];
        for (int i = 0; i < bits.Count / 8; i++)
        {
            byte val = 0;
            for (int b = 0; b < 8; b++)
                val = (byte)((val << 1) | (bits[i * 8 + b] ? 1 : 0));
            dataBytes[i] = val;
        }
        int padIdx = 0;
        for (int i = bits.Count / 8; i < info.data; i++)
            dataBytes[i] = (padIdx++ % 2 == 0) ? (byte)0xEC : (byte)0x11;

        // 2. محاسبه Reed-Solomon برای تمام بلوک‌های گروه ۱ و ۲
        int totalBlocks = info.g1Blocks + info.g2Blocks;
        var dataBlocks = new byte[totalBlocks][];
        var ecBlocks = new byte[totalBlocks][];
        int offset = 0;
        for (int b = 0; b < info.g1Blocks; b++)
        {
            dataBlocks[b] = new byte[info.g1Data];
            Array.Copy(dataBytes, offset, dataBlocks[b], 0, info.g1Data);
            offset += info.g1Data;
            ecBlocks[b] = ComputeReedSolomon(dataBlocks[b], info.ecPerBlock);
        }
        for (int b = 0; b < info.g2Blocks; b++)
        {
            int bi = info.g1Blocks + b;
            dataBlocks[bi] = new byte[info.g2Data];
            Array.Copy(dataBytes, offset, dataBlocks[bi], 0, info.g2Data);
            offset += info.g2Data;
            ecBlocks[bi] = ComputeReedSolomon(dataBlocks[bi], info.ecPerBlock);
        }

        int maxBlockData = Math.Max(info.g1Data, info.g2Data);
        var codewords = new List<byte>(info.total);
        for (int i = 0; i < maxBlockData; i++)
            for (int b = 0; b < totalBlocks; b++)
                if (i < dataBlocks[b].Length) codewords.Add(dataBlocks[b][i]);
        for (int i = 0; i < info.ecPerBlock; i++)
            for (int b = 0; b < totalBlocks; b++)
                codewords.Add(ecBlocks[b][i]);

        // 3. آماده‌سازی ماتریس و الگوهای ثابت
        bool[,] modules = new bool[size, size];
        bool[,] isFunc = new bool[size, size];

        DrawFinder(modules, isFunc, 0, 0);
        DrawFinder(modules, isFunc, size - 7, 0);
        DrawFinder(modules, isFunc, 0, size - 7);

        for (int i = 8; i < size - 8; i++)
        {
            bool dark = (i % 2) == 0;
            modules[6, i] = dark; isFunc[6, i] = true;
            modules[i, 6] = dark; isFunc[i, 6] = true;
        }

        int[] aligns = AlignmentCoords[ver];
        foreach (int r in aligns)
        {
            foreach (int c in aligns)
            {
                if (isFunc[r, c]) continue;
                for (int dr = -2; dr <= 2; dr++)
                    for (int dc = -2; dc <= 2; dc++)
                    {
                        bool dark = Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1;
                        modules[r + dr, c + dc] = dark;
                        isFunc[r + dr, c + dc] = true;
                    }
            }
        }

        modules[size - 8, 8] = true;
        isFunc[size - 8, 8] = true;
        for (int i = 0; i < 9; i++) { isFunc[8, i] = true; isFunc[i, 8] = true; }
        for (int i = 0; i < 8; i++) { isFunc[8, size - 1 - i] = true; isFunc[size - 1 - i, 8] = true; }

        // Version Info Bits برای نسخه‌های ۷ به بالا
        if (ver >= 7)
            WriteVersionBits(modules, isFunc, ver);

        // 4. درج بیت‌های داده به صورت زیگزاگ
        int bitIdx = 0;
        int totalBits = codewords.Count * 8;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            bool upward = (((size - 1 - right) / 2) % 2 == 0);
            for (int v = 0; v < size; v++)
            {
                int row = upward ? (size - 1 - v) : v;
                for (int dx = 0; dx < 2; dx++)
                {
                    int col = right - dx;
                    if (isFunc[row, col]) continue;
                    bool dark = false;
                    if (bitIdx < totalBits)
                    {
                        dark = ((codewords[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                        bitIdx++;
                    }
                    modules[row, col] = dark;
                }
            }
        }

        // 5. انتخاب بهترین ماسک
        int bestPenalty = int.MaxValue;
        bool[,] bestMatrix = modules;
        for (int m = 0; m < 8; m++)
        {
            var candidate = (bool[,])modules.Clone();
            ApplyMask(candidate, isFunc, m);
            WriteFormatBits(candidate, m);
            int pen = EvaluatePenalty(candidate);
            if (pen < bestPenalty)
            {
                bestPenalty = pen;
                bestMatrix = candidate;
            }
        }
        return bestMatrix;
    }

    public static DrawingImage? CreateQrDrawingImage(string text, Brush? foreground = null, Brush? background = null)
    {
        var matrix = Encode(text);
        if (matrix == null) return null;

        int n = matrix.GetLength(0);
        int quiet = 2;
        int total = n + quiet * 2;

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(background ?? Brushes.White, null, new RectangleGeometry(new Rect(0, 0, total, total))));

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (int r = 0; r < n; r++)
            {
                for (int c = 0; c < n; c++)
                {
                    if (!matrix[r, c]) continue;
                    double x = c + quiet, y = r + quiet;
                    ctx.BeginFigure(new Point(x, y), true, true);
                    ctx.LineTo(new Point(x + 1, y), false, false);
                    ctx.LineTo(new Point(x + 1, y + 1), false, false);
                    ctx.LineTo(new Point(x, y + 1), false, false);
                }
            }
        }
        geo.Freeze();
        group.Children.Add(new GeometryDrawing(foreground ?? Brushes.Black, null, geo));
        group.Freeze();

        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }

    public static byte[]? RenderQrPngBytes(string text, int pixelSize = 220)
    {
        var drawingImg = CreateQrDrawingImage(text);
        if (drawingImg == null) return null;

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(drawingImg, new Rect(0, 0, pixelSize, pixelSize));
        }
        var rtb = new RenderTargetBitmap(pixelSize, pixelSize, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static void WriteVersionBits(bool[,] m, bool[,] isFunc, int ver)
    {
        int size = m.GetLength(0);
        int rem = ver;
        for (int i = 0; i < 12; i++)
            rem = (rem << 1) ^ (((rem >> 11) & 1) * 0x1F25);
        int bits = (ver << 12) | rem;

        for (int i = 0; i < 18; i++)
        {
            bool dark = ((bits >> i) & 1) != 0;
            int a = size - 11 + (i % 3);
            int b = i / 3;
            m[a, b] = dark; isFunc[a, b] = true;
            m[b, a] = dark; isFunc[b, a] = true;
        }
    }

    private static void DrawFinder(bool[,] m, bool[,] isFunc, int top, int left)
    {
        int size = m.GetLength(0);
        for (int dr = -1; dr <= 7; dr++)
        {
            for (int dc = -1; dc <= 7; dc++)
            {
                int r = top + dr, c = left + dc;
                if (r < 0 || r >= size || c < 0 || c >= size) continue;
                bool dark = dr >= 0 && dr <= 6 && dc >= 0 && dc <= 6 &&
                            (dr == 0 || dr == 6 || dc == 0 || dc == 6 || (dr >= 2 && dr <= 4 && dc >= 2 && dc <= 4));
                m[r, c] = dark;
                isFunc[r, c] = true;
            }
        }
    }

    private static void ApplyMask(bool[,] m, bool[,] isFunc, int mask)
    {
        int size = m.GetLength(0);
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (isFunc[r, c]) continue;
                bool invert = mask switch
                {
                    0 => (r + c) % 2 == 0,
                    1 => r % 2 == 0,
                    2 => c % 3 == 0,
                    3 => (r + c) % 3 == 0,
                    4 => (r / 2 + c / 3) % 2 == 0,
                    5 => (r * c) % 2 + (r * c) % 3 == 0,
                    6 => ((r * c) % 2 + (r * c) % 3) % 2 == 0,
                    _ => ((r + c) % 2 + (r * c) % 3) % 2 == 0
                };
                if (invert) m[r, c] = !m[r, c];
            }
        }
    }

    private static void WriteFormatBits(bool[,] m, int mask)
    {
        int size = m.GetLength(0);
        int data = (0b01 << 3) | mask;
        int rem = data;
        for (int i = 0; i < 10; i++)
            rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537);
        int bits = ((data << 10) | rem) ^ 0x5412;

        for (int i = 0; i <= 5; i++) m[8, i] = ((bits >> (14 - i)) & 1) != 0;
        m[8, 7] = ((bits >> 8) & 1) != 0;
        m[8, 8] = ((bits >> 7) & 1) != 0;
        m[7, 8] = ((bits >> 6) & 1) != 0;
        for (int i = 0; i <= 5; i++) m[5 - i, 8] = ((bits >> (5 - i)) & 1) != 0;

        for (int i = 0; i < 8; i++) m[8, size - 1 - i] = ((bits >> i) & 1) != 0;
        for (int i = 0; i < 7; i++) m[size - 1 - i, 8] = ((bits >> (14 - i)) & 1) != 0;
    }

    private static int EvaluatePenalty(bool[,] m)
    {
        int n = m.GetLength(0);
        int pen = 0;
        for (int r = 0; r < n; r++)
        {
            int run = 1;
            for (int c = 1; c < n; c++)
            {
                if (m[r, c] == m[r, c - 1]) { run++; if (run == 5) pen += 3; else if (run > 5) pen += 1; }
                else run = 1;
            }
        }
        for (int c = 0; c < n; c++)
        {
            int run = 1;
            for (int r = 1; r < n; r++)
            {
                if (m[r, c] == m[r - 1, c]) { run++; if (run == 5) pen += 3; else if (run > 5) pen += 1; }
                else run = 1;
            }
        }
        return pen;
    }

    private static void AppendBits(List<bool> bits, int value, int count)
    {
        for (int i = count - 1; i >= 0; i--)
            bits.Add(((value >> i) & 1) != 0);
    }

    private static byte[] ComputeReedSolomon(byte[] data, int ecLen)
    {
        byte[] gen = new byte[ecLen + 1];
        gen[0] = 1;
        for (int i = 0; i < ecLen; i++)
        {
            byte factor = GfExp[i];
            for (int j = i + 1; j >= 1; j--)
                gen[j] = (byte)(gen[j] ^ GfMul(gen[j - 1], factor));
        }

        byte[] rem = new byte[ecLen];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, ecLen - 1);
            rem[ecLen - 1] = 0;
            if (factor != 0)
            {
                for (int i = 0; i < ecLen; i++)
                    rem[i] = (byte)(rem[i] ^ GfMul(gen[i + 1], factor));
            }
        }
        return rem;
    }

    private static byte GfMul(byte a, byte b)
        => (a == 0 || b == 0) ? (byte)0 : GfExp[GfLog[a] + GfLog[b]];
}
