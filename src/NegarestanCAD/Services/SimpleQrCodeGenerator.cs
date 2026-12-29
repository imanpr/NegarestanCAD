using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NegarestanCAD.Services;

/// <summary>
/// مولد سبک و بدون وابستگی خارجی QR Code (استاندارد ISO/IEC 18004 — نسخه ۱ تا ۶، حالت Byte، تصحیح خطای M)
/// برای تولید QR Code مسیریابی بازدید میدانی (گوگل‌مپ، نشان، بلد) به‌صورت کاملاً آفلاین
/// </summary>
public static class SimpleQrCodeGenerator
{
    // ظرفیت بایت برای سطح تصحیح خطای M (نسخه‌های 1 تا 6)
    private static readonly (int Ver, int Size, int TotalCodewords, int EccPerBlock, int Blocks)[] Versions =
    {
        (1, 21, 26, 10, 1),
        (2, 25, 44, 16, 1),
        (3, 29, 70, 26, 1),
        (4, 33, 100, 18, 2),
        (5, 37, 134, 24, 2),
        (6, 41, 172, 16, 4)
    };

    private static readonly int[][] AlignCoords =
    {
        Array.Empty<int>(),
        new[] { 6, 18 },
        new[] { 6, 22 },
        new[] { 6, 26 },
        new[] { 6, 30 },
        new[] { 6, 34 }
    };

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static SimpleQrCodeGenerator()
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

    public static bool[,] Encode(string text)
    {
        byte[] data = Encoding.UTF8.GetBytes(text ?? string.Empty);
        var spec = Versions[^1];
        foreach (var v in Versions)
        {
            int dataCap = v.TotalCodewords - v.EccPerBlock * v.Blocks;
            if (data.Length + 2 <= dataCap)
            {
                spec = v;
                break;
            }
        }

        int dataCapacity = spec.TotalCodewords - spec.EccPerBlock * spec.Blocks;
        if (data.Length > dataCapacity - 2)
            data = data[..(dataCapacity - 2)];

        // ساخت جریان بیت (Mode 0100 = Byte, Length 8-bit, Data, Terminator, Padding)
        var bits = new List<bool>(dataCapacity * 8);
        void AppendBits(int val, int count)
        {
            for (int i = count - 1; i >= 0; i--)
                bits.Add(((val >> i) & 1) != 0);
        }

        AppendBits(0b0100, 4);
        AppendBits(data.Length, 8);
        foreach (byte b in data) AppendBits(b, 8);
        int termLen = Math.Min(4, dataCapacity * 8 - bits.Count);
        AppendBits(0, termLen);
        while (bits.Count % 8 != 0) bits.Add(false);

        var codewords = new List<byte>(dataCapacity);
        for (int i = 0; i < bits.Count; i += 8)
        {
            byte b = 0;
            for (int j = 0; j < 8; j++)
                if (bits[i + j]) b |= (byte)(1 << (7 - j));
            codewords.Add(b);
        }

        byte[] padBytes = { 0xEC, 0x11 };
        int padIdx = 0;
        while (codewords.Count < dataCapacity)
            codewords.Add(padBytes[padIdx++ & 1]);

        // تقسیم به بلوک‌ها و محاسبه Reed-Solomon ECC
        int blockDataLen = dataCapacity / spec.Blocks;
        var dataBlocks = new List<byte[]>(spec.Blocks);
        var eccBlocks = new List<byte[]>(spec.Blocks);
        int offset = 0;
        for (int b = 0; b < spec.Blocks; b++)
        {
            byte[] blk = codewords.GetRange(offset, blockDataLen).ToArray();
            offset += blockDataLen;
            dataBlocks.Add(blk);
            eccBlocks.Add(ComputeReedSolomon(blk, spec.EccPerBlock));
        }

        // Interleave
        var finalBytes = new List<byte>(spec.TotalCodewords);
        for (int i = 0; i < blockDataLen; i++)
            for (int b = 0; b < spec.Blocks; b++)
                finalBytes.Add(dataBlocks[b][i]);
        for (int i = 0; i < spec.EccPerBlock; i++)
            for (int b = 0; b < spec.Blocks; b++)
                finalBytes.Add(eccBlocks[b][i]);

        int size = spec.Size;
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFinder(modules, isFunction, 0, 0);
        DrawFinder(modules, isFunction, size - 7, 0);
        DrawFinder(modules, isFunction, 0, size - 7);

        // خطوط Timing
        for (int i = 8; i < size - 8; i++)
        {
            SetFunc(modules, isFunction, i, 6, i % 2 == 0);
            SetFunc(modules, isFunction, 6, i, i % 2 == 0);
        }

        // الگوهای Alignment
        int[] aligns = AlignCoords[spec.Ver - 1];
        foreach (int ay in aligns)
        {
            foreach (int ax in aligns)
            {
                if ((ax == 6 && ay == 6) || (ax == 6 && ay == size - 7) || (ax == size - 7 && ay == 6)) continue;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                        SetFunc(modules, isFunction, ax + dx, ay + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        }

        // ناحیه Format Info رزرو می‌شود
        ReserveFormat(isFunction, size);
        SetFunc(modules, isFunction, 8, size - 8, true); // Dark module

        // قرار دادن بیت‌های داده به صورت زیگزاگ
        int bitIdx = 0;
        int totalBits = finalBytes.Count * 8;
        bool upward = true;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < size; vert++)
            {
                int y = upward ? size - 1 - vert : vert;
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    if (isFunction[y, x]) continue;
                    bool bit = bitIdx < totalBits && ((finalBytes[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                    bitIdx++;
                    // ماسک ۰ (ساده و استاندارد: (y + x) % 2 == 0)
                    modules[y, x] = ((y + x) % 2 == 0) ? !bit : bit;
                }
            }
            upward = !upward;
        }

        // نوشتن Format Info برای ECC=M (00) و Mask=0 (000) => 15-bit BCH + XOR mask = 0x5412
        const int formatBits = 0x5412;
        for (int i = 0; i <= 5; i++) modules[8, i] = ((formatBits >> (14 - i)) & 1) != 0;
        modules[8, 7] = ((formatBits >> 8) & 1) != 0;
        modules[8, 8] = ((formatBits >> 7) & 1) != 0;
        modules[7, 8] = ((formatBits >> 6) & 1) != 0;
        for (int i = 9; i < 15; i++) modules[14 - i, 8] = ((formatBits >> (14 - i)) & 1) != 0;

        for (int i = 0; i < 8; i++) modules[8, size - 1 - i] = ((formatBits >> i) & 1) != 0;
        for (int i = 8; i < 15; i++) modules[size - 15 + i, 8] = ((formatBits >> i) & 1) != 0;

        return modules;
    }

    public static BitmapSource RenderToBitmap(string text, int pixelsPerModule = 7, int quietZoneModules = 4)
    {
        bool[,] matrix = Encode(text);
        int n = matrix.GetLength(0);
        int totalMods = n + quietZoneModules * 2;
        int imgSize = totalMods * pixelsPerModule;

        var wb = new WriteableBitmap(imgSize, imgSize, 96, 96, PixelFormats.Bgra32, null);
        byte[] pixels = new byte[imgSize * imgSize * 4];

        // پس‌زمینه سفید خالص
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 255; pixels[i + 1] = 255; pixels[i + 2] = 255; pixels[i + 3] = 255;
        }

        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x < n; x++)
            {
                if (!matrix[y, x]) continue;
                int px0 = (x + quietZoneModules) * pixelsPerModule;
                int py0 = (y + quietZoneModules) * pixelsPerModule;
                for (int dy = 0; dy < pixelsPerModule; dy++)
                {
                    int rowOff = (py0 + dy) * imgSize * 4;
                    for (int dx = 0; dx < pixelsPerModule; dx++)
                    {
                        int idx = rowOff + (px0 + dx) * 4;
                        pixels[idx] = 15;     // B
                        pixels[idx + 1] = 23; // G
                        pixels[idx + 2] = 42; // R (#0F172A تیره خوانا برای اسکنر)
                        pixels[idx + 3] = 255;
                    }
                }
            }
        }

        wb.WritePixels(new Int32Rect(0, 0, imgSize, imgSize), pixels, imgSize * 4, 0);
        wb.Freeze();
        return wb;
    }

    public static void SaveQrPng(string filePath, string text, int pixelsPerModule = 9)
    {
        var bmp = RenderToBitmap(text, pixelsPerModule);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(filePath);
        enc.Save(fs);
    }

    private static void SetFunc(bool[,] m, bool[,] f, int x, int y, bool val)
    {
        m[y, x] = val;
        f[y, x] = true;
    }

    private static void DrawFinder(bool[,] m, bool[,] f, int x0, int y0)
    {
        int size = m.GetLength(0);
        for (int dy = -1; dy <= 7; dy++)
        {
            for (int dx = -1; dx <= 7; dx++)
            {
                int x = x0 + dx, y = y0 + dy;
                if (x < 0 || y < 0 || x >= size || y >= size) continue;
                bool dark = dx >= 0 && dx <= 6 && dy >= 0 && dy <= 6 &&
                            (dx == 0 || dx == 6 || dy == 0 || dy == 6 || (dx >= 2 && dx <= 4 && dy >= 2 && dy <= 4));
                SetFunc(m, f, x, y, dark);
            }
        }
    }

    private static void ReserveFormat(bool[,] f, int size)
    {
        for (int i = 0; i <= 8; i++) { f[8, i] = true; f[i, 8] = true; }
        for (int i = size - 8; i < size; i++) { f[8, i] = true; f[i, 8] = true; }
    }

    private static byte[] ComputeReedSolomon(byte[] data, int eccCount)
    {
        byte[] gen = new byte[eccCount + 1];
        gen[0] = 1;
        for (int i = 0; i < eccCount; i++)
        {
            byte root = GfExp[i];
            for (int j = i + 1; j >= 1; j--)
                gen[j] = (byte)(gen[j - 1] ^ GfMul(gen[j], root));
            gen[0] = GfMul(gen[0], root);
        }

        byte[] rem = new byte[eccCount];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, eccCount - 1);
            rem[eccCount - 1] = 0;
            if (factor != 0)
            {
                for (int i = 0; i < eccCount; i++)
                    rem[i] ^= GfMul(gen[eccCount - 1 - i], factor);
            }
        }
        return rem;
    }

    private static byte GfMul(byte a, byte b)
        => (a == 0 || b == 0) ? (byte)0 : GfExp[GfLog[a] + GfLog[b]];
}
