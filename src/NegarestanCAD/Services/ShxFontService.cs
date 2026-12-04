using System.Collections.Concurrent;
using System.IO;
using System.Text;
using NegarestanCAD.Models;


namespace NegarestanCAD.Services;

/// <summary>
/// موتور بومی خواندن و رسم برداری فونت‌های AutoCAD SHX (نسخه shapes 1.0/1.1 و unifont 1.0)
/// برای نمایش ۱۰۰٪ منطبق با اتوکد متون فارسی (FARSI.SHX، nazanin.shx، MITRA.SHX، SINA.SHX و...)
/// </summary>
public static class ShxFontService
{
    private static readonly ConcurrentDictionary<string, ShxFont?> FontCache = new(StringComparer.OrdinalIgnoreCase);

    // ۱۶ جهت استاندارد وکتورهای SHX اتوکد
    private static readonly (double dx, double dy)[] DirVectors =
    {
        ( 1.0,  0.0), ( 1.0,  0.5), ( 1.0,  1.0), ( 0.5,  1.0),
        ( 0.0,  1.0), (-0.5,  1.0), (-1.0,  1.0), (-1.0,  0.5),
        (-1.0,  0.0), (-1.0, -0.5), (-1.0, -1.0), (-0.5, -1.0),
        ( 0.0, -1.0), ( 0.5, -1.0), ( 1.0, -1.0), ( 1.0, -0.5)
    };

    static ShxFontService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static string FontsDirectory => Path.Combine(AppContext.BaseDirectory, "CadFonts");

    public static bool TryRenderText(
        string? styleFontFilename,
        string rawText,
        double anchorX,
        double anchorY,
        double height,
        double widthFactor,
        double rotationRad,
        CadTextAlign align,
        out List<List<WorldPoint>> strokes)
    {
        strokes = new List<List<WorldPoint>>();
        if (string.IsNullOrWhiteSpace(styleFontFilename) || string.IsNullOrEmpty(rawText))
            return false;

        string fileName = Path.GetFileName(styleFontFilename.Trim());
        if (!fileName.EndsWith(".shx", StringComparison.OrdinalIgnoreCase))
            fileName += ".shx";

        ShxFont? font = LoadFont(fileName);
        if (font == null) return false;

        // تبدیل متن به بایت‌های اصلی کدپیج (1256 / 1252) برای تطابق دقیق با کد گلیف‌های SHX
        byte[] bytes = ConvertTextToShxBytes(rawText);
        if (bytes.Length == 0) return false;

        double baseScale = height / Math.Max(1.0, font.Above);
        double wf = widthFactor > 0.05 ? widthFactor : 1.0;

        var localStrokes = new List<List<(double x, double y)>>();
        double penX = 0.0;
        double penY = 0.0;

        foreach (byte b in bytes)
        {
            if (font.Glyphs.TryGetValue(b, out byte[]? glyphData))
            {
                font.ExecuteGlyph(glyphData, ref penX, ref penY, 1.0, localStrokes, 0);
            }
            else if (b == 32) // فاصله
            {
                penX += font.Above * 0.5;
            }
        }

        if (localStrokes.Count == 0) return false;

        // فونت‌های SHX فارسی اتوکد به صورت قرینه افقی (Backwards) از راست به چپ رسم می‌شوند
        bool isBackward = IsPersianShxFont(fileName);

        double totalWidth = penX * baseScale * wf;
        double alignOffsetX = isBackward
            ? align switch
            {
                CadTextAlign.Right => totalWidth,
                CadTextAlign.Center => totalWidth * 0.5,
                _ => 0.0
            }
            : align switch
            {
                CadTextAlign.Right => -totalWidth,
                CadTextAlign.Center => -totalWidth * 0.5,
                _ => 0.0
            };

        double cos = Math.Cos(rotationRad);
        double sin = Math.Sin(rotationRad);

        foreach (var poly in localStrokes)
        {
            if (poly.Count < 2) continue;
            var worldPoly = new List<WorldPoint>(poly.Count);
            foreach (var (lx, ly) in poly)
            {
                double sx = (isBackward ? -lx : lx) * baseScale * wf + alignOffsetX;
                double sy = ly * baseScale;
                double wx = anchorX + sx * cos - sy * sin;
                double wy = anchorY + sx * sin + sy * cos;
                worldPoly.Add(new WorldPoint(wx, wy));
            }
            strokes.Add(worldPoly);
        }

        return strokes.Count > 0;
    }

    private static bool IsPersianShxFont(string fileName)
    {
        string f = fileName.ToLowerInvariant();
        return f.Contains("farsi") || f.Contains("khat") || f.Contains("nazanin") ||
               f.Contains("mitra") || f.Contains("sina") || f.Contains("titr") ||
               f.Contains("pars") || f.Contains("katib") || f.Contains("iran") ||
               f.Contains("ipt") || f.Contains("zar") || f.Contains("roya") ||
               f.Contains("yagut") || f.Contains("naskh") || f.Contains("maryam");
    }


    private static byte[] ConvertTextToShxBytes(string raw)
    {
        // حذف کدهای فرمت ساده اتوکد
        string clean = raw.Replace("%%u", "", StringComparison.OrdinalIgnoreCase)
                          .Replace("%%o", "", StringComparison.OrdinalIgnoreCase);

        try
        {
            // اگر کاراکترهای یونیکد عربی/فارسی دارد از 1256، در غیر این صورت از 1252 برمی‌گردانیم
            bool hasArabic = clean.Any(c => c is >= '\u0600' and <= '\u06FF');
            var enc = Encoding.GetEncoding(hasArabic ? 1256 : 1252);
            return enc.GetBytes(clean);
        }
        catch
        {
            return Encoding.Latin1.GetBytes(clean);
        }
    }

    private static ShxFont? LoadFont(string fileName)
    {
        return FontCache.GetOrAdd(fileName, name =>
        {
            string? path = FindFontFile(name);
            if (path == null) return null;
            try { return ShxFont.Parse(File.ReadAllBytes(path)); }
            catch { return null; }
        });
    }

    private static string? FindFontFile(string fileName)
    {
        if (!Directory.Exists(FontsDirectory)) return null;
        string direct = Path.Combine(FontsDirectory, fileName);
        if (File.Exists(direct)) return direct;

        // جستجوی غیرحساس به حروف بزرگ/کوچک
        return Directory.EnumerateFiles(FontsDirectory, "*.shx", SearchOption.AllDirectories)
            .FirstOrDefault(f => Path.GetFileName(f).Equals(fileName, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class ShxFont
    {
        public int Above { get; private set; } = 6;
        public Dictionary<int, byte[]> Glyphs { get; } = new();

        public static ShxFont? Parse(byte[] data)
        {
            int eofIdx = Array.IndexOf(data, (byte)0x1A);
            if (eofIdx < 0 || eofIdx + 7 >= data.Length) return null;

            string header = Encoding.ASCII.GetString(data, 0, eofIdx);
            int pos = eofIdx + 1;
            var font = new ShxFont();

            if (header.Contains("unifont", StringComparison.OrdinalIgnoreCase))
            {
                int count = BitConverter.ToInt32(data, pos); pos += 4;
                int infoLen = BitConverter.ToUInt16(data, pos); pos += 2;
                int nul = Array.IndexOf(data, (byte)0, pos);
                if (nul >= 0 && nul + 1 < data.Length) font.Above = data[nul + 1];
                pos += infoLen;

                for (int i = 0; i < count && pos + 4 <= data.Length; i++)
                {
                    int code = BitConverter.ToUInt16(data, pos); pos += 2;
                    int len = BitConverter.ToUInt16(data, pos); pos += 2;
                    if (pos + len > data.Length) break;
                    var body = new byte[len];
                    Array.Copy(data, pos, body, 0, len);
                    font.Glyphs[code] = body;
                    pos += len;
                }
                return font;
            }

            // فرمت استاندارد AutoCAD-86 shapes 1.0 / 1.1
            pos += 4; // startCode, endCode
            int numItems = BitConverter.ToUInt16(data, pos); pos += 2;
            var table = new (int code, int len)[numItems];
            for (int i = 0; i < numItems && pos + 4 <= data.Length; i++)
            {
                table[i] = (BitConverter.ToUInt16(data, pos), BitConverter.ToUInt16(data, pos + 2));
                pos += 4;
            }

            foreach (var (code, len) in table)
            {
                if (pos + len > data.Length) break;
                int nul = Array.IndexOf(data, (byte)0, pos, len);
                int bodyStart = nul >= 0 ? nul + 1 : pos;
                int bodyLen = Math.Max(0, (pos + len) - bodyStart);
                var body = new byte[bodyLen];
                Array.Copy(data, bodyStart, body, 0, bodyLen);
                font.Glyphs[code] = body;
                pos += len;
            }

            if (font.Glyphs.TryGetValue(0, out var h0) && h0.Length >= 1 && h0[0] > 0)
                font.Above = h0[0];

            return font;
        }

        public void ExecuteGlyph(byte[] code, ref double x, ref double y, double scale,
                                 List<List<(double x, double y)>> outStrokes, int depth)
        {
            if (depth > 8) return;
            bool penDown = true;
            bool skipNext = false;
            var stack = new Stack<(double x, double y)>();
            List<(double x, double y)>? current = new() { (x, y) };

            void FinishStroke()
            {
                if (current != null && current.Count >= 2) outStrokes.Add(current);
                current = null;
            }

            int i = 0;
            while (i < code.Length)
            {
                byte op = code[i++];
                if (op == 0) break;

                if (skipNext)
                {
                    skipNext = false;
                    // رد کردن بایت‌های آرگومان دستور عمودی
                    i += op switch { 3 or 4 or 7 => 1, 8 or 10 => 2, 12 => 3, 11 => 5, _ => 0 };
                    continue;
                }

                switch (op)
                {
                    case 1: // Pen Down
                        penDown = true;
                        current = new List<(double, double)> { (x, y) };
                        break;
                    case 2: // Pen Up
                        penDown = false;
                        FinishStroke();
                        break;
                    case 3: // Divide vector lengths
                        if (i < code.Length && code[i] > 0) scale /= code[i];
                        i++;
                        break;
                    case 4: // Multiply vector lengths
                        if (i < code.Length && code[i] > 0) scale *= code[i];
                        i++;
                        break;
                    case 5: // Push position
                        stack.Push((x, y));
                        break;
                    case 6: // Pop position
                        if (stack.Count > 0)
                        {
                            FinishStroke();
                            (x, y) = stack.Pop();
                            if (penDown) current = new List<(double, double)> { (x, y) };
                        }
                        break;
                    case 7: // Subshape
                        if (i < code.Length)
                        {
                            int subCode = code[i++];
                            if (Glyphs.TryGetValue(subCode, out var subBody))
                            {
                                FinishStroke();
                                ExecuteGlyph(subBody, ref x, ref y, scale, outStrokes, depth + 1);
                                if (penDown) current = new List<(double, double)> { (x, y) };
                            }
                        }
                        break;
                    case 8: // Single (dx, dy)
                        if (i + 1 < code.Length)
                        {
                            x += (sbyte)code[i] * scale;
                            y += (sbyte)code[i + 1] * scale;
                            i += 2;
                            if (penDown) (current ??= new() { (x, y) }).Add((x, y));
                        }
                        break;
                    case 9: // Multiple (dx, dy) terminated by (0,0)
                        while (i + 1 < code.Length)
                        {
                            sbyte dx = (sbyte)code[i++];
                            sbyte dy = (sbyte)code[i++];
                            if (dx == 0 && dy == 0) break;
                            x += dx * scale;
                            y += dy * scale;
                            if (penDown) (current ??= new() { (x, y) }).Add((x, y));
                        }
                        break;
                    case 10: // Octant arc
                        if (i + 1 < code.Length)
                        {
                            double r = code[i++] * scale;
                            sbyte sc = (sbyte)code[i++];
                            int startOct = (Math.Abs(sc) >> 4) & 7;
                            int octCount = Math.Abs(sc) & 7;
                            if (octCount == 0) octCount = 8;
                            double startAng = startOct * Math.PI / 4.0;
                            double sweep = (sc >= 0 ? 1 : -1) * octCount * Math.PI / 4.0;
                            double cx = x - r * Math.Cos(startAng);
                            double cy = y - r * Math.Sin(startAng);
                            for (int s = 1; s <= octCount * 3; s++)
                            {
                                double a = startAng + sweep * s / (octCount * 3);
                                x = cx + r * Math.Cos(a);
                                y = cy + r * Math.Sin(a);
                                if (penDown) (current ??= new() { (x, y) }).Add((x, y));
                            }
                        }
                        break;
                    case 11: // Fractional arc
                        if (i + 4 < code.Length) i += 5;
                        break;
                    case 12: // Bulge arc
                        if (i + 2 < code.Length)
                        {
                            double dx = (sbyte)code[i++] * scale;
                            double dy = (sbyte)code[i++] * scale;
                            double bulge = (sbyte)code[i++] / 127.0;
                            AddBulgeSegment(ref x, ref y, dx, dy, bulge, penDown, ref current);
                        }
                        break;
                    case 13: // Polybulge terminated by (0,0)
                        while (i + 1 < code.Length)
                        {
                            sbyte dx = (sbyte)code[i++];
                            sbyte dy = (sbyte)code[i++];
                            if (dx == 0 && dy == 0) break;
                            double bulge = i < code.Length ? (sbyte)code[i++] / 127.0 : 0;
                            AddBulgeSegment(ref x, ref y, dx * scale, dy * scale, bulge, penDown, ref current);
                        }
                        break;
                    case 14: // Vertical text flag (skip next command in horizontal mode)
                        skipNext = true;
                        break;
                    default: // 0x10..0xFF: High nibble = length, Low nibble = direction (0..15)
                        int len = (op >> 4) & 0x0F;
                        int dir = op & 0x0F;
                        var (vx, vy) = DirVectors[dir];
                        x += vx * len * scale;
                        y += vy * len * scale;
                        if (penDown) (current ??= new() { (x, y) }).Add((x, y));
                        break;
                }
            }

            FinishStroke();
        }

        private static void AddBulgeSegment(ref double x, ref double y, double dx, double dy, double bulge,
                                            bool penDown, ref List<(double x, double y)>? current)
        {
            double nx = x + dx, ny = y + dy;
            if (Math.Abs(bulge) < 1e-3 || !penDown)
            {
                x = nx; y = ny;
                if (penDown) (current ??= new() { (x, y) }).Add((x, y));
                return;
            }

            double chord = Math.Sqrt(dx * dx + dy * dy);
            if (chord < 1e-6) return;
            double theta = 4.0 * Math.Atan(bulge);
            double r = chord / (2.0 * Math.Sin(Math.Abs(theta) / 2.0));
            double h = Math.Sqrt(Math.Max(0, r * r - chord * chord * 0.25));
            double ux = -dy / chord, uy = dx / chord;
            double sign = (bulge > 0 ? 1.0 : -1.0) * (Math.Abs(theta) > Math.PI ? -1.0 : 1.0);
            double cx = (x + nx) * 0.5 + sign * h * ux;
            double cy = (y + ny) * 0.5 + sign * h * uy;
            double sAng = Math.Atan2(y - cy, x - cx);

            const int steps = 8;
            for (int k = 1; k <= steps; k++)
            {
                double a = sAng + theta * k / steps;
                x = cx + r * Math.Cos(a);
                y = cy + r * Math.Sin(a);
                (current ??= new() { (x, y) }).Add((x, y));
            }
            x = nx; y = ny;
        }
    }
}