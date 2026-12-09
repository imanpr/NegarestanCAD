using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NegarestanCAD.Services;

public class OcrUtmPointItem
{
    public string Label { get; set; } = string.Empty;
    public double Easting { get; set; }
    public double Northing { get; set; }
}

public class OcrUtmExtractionResult
{
    public List<OcrUtmPointItem> Points { get; set; } = new();
    public double? DeclaredAreaSqMeters { get; set; }
    public string DetectedOwner { get; set; } = string.Empty;
    public string RawExtractedText { get; set; } = string.Empty;
    public string MethodUsed { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
}

/// <summary>
/// استخراج خودکار مختصات UTM از برگه‌های نقشه (عکس موبایل، اسکن یا PDF برداری)
/// پشتیبانی از: ۱) استخراج مستقیم متن از PDF برداری ۲) OCR آفلاین ویندوز ۱۰/۱۱ با چرخش خودکار ۳) هوش مصنوعی Gemini Vision (اختیاری)
/// </summary>
public static class OcrUtmExtractorService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(35) };

    public static async Task<OcrUtmExtractionResult> ExtractFromFileAsync(string filePath, string? geminiApiKey = null)
    {
        if (!File.Exists(filePath))
            return new OcrUtmExtractionResult { ErrorMessage = "فایل انتخاب‌شده یافت نشد." };

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".pdf")
        {
            string pdfText = await Task.Run(() => ExtractTextFromVectorPdf(filePath));
            var parsed = ParseUtmFromText(pdfText);
            parsed.MethodUsed = "استخراج مستقیم از PDF برداری";
            if (parsed.Points.Count >= 3)
                return parsed;

            if (!string.IsNullOrWhiteSpace(geminiApiKey))
                return await ExtractWithGeminiVisionAsync(filePath, geminiApiKey, "application/pdf");

            parsed.ErrorMessage ??= "در این PDF متن برداری یافت نشد (احتمالاً PDF اسکن‌شده است). برای PDF اسکن‌شده از تصویر صفحه یا کلید هوش مصنوعی در تنظیمات استفاده کنید.";
            return parsed;
        }

        // اگر کلید Gemini در تنظیمات وارد شده باشد، بالاترین دقت را روی عکس‌های کج و چرخیده دارد
        if (!string.IsNullOrWhiteSpace(geminiApiKey))
        {
            var aiRes = await ExtractWithGeminiVisionAsync(filePath, geminiApiKey, GuessImageMime(ext));
            if (aiRes.Points.Count >= 3)
                return aiRes;
        }

        // OCR آفلاین ویندوز ۱۰/۱۱ با تست ۴ جهت چرخش (۰، ۹۰، ۱۸۰، ۲۷۰ درجه)
        return await RunWindowsOcrWithRotationsAsync(filePath);
    }

    public static OcrUtmExtractionResult ParseUtmFromText(string rawText)
    {
        var result = new OcrUtmExtractionResult { RawExtractedText = rawText ?? string.Empty };
        if (string.IsNullOrWhiteSpace(rawText)) return result;

        string norm = PersianTextHelper.ToEnglishDigits(rawText)
            .Replace('،', ',')
            .Replace('٫', '.');

        // استخراج مساحت درج‌شده روی برگه (مثلاً S=4409.77m2)
        var areaMatch = Regex.Match(norm, @"(?:S|Area|مساحت)\s*[:=]?\s*(\d{2,8}(?:\.\d{1,3})?)", RegexOptions.IgnoreCase);
        if (areaMatch.Success && double.TryParse(areaMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double declArea))
            result.DeclaredAreaSqMeters = declArea;

        var lines = norm.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var xyRx = new Regex(@"(?:X|E)\s*[:=]?\s*(\d{5,7}(?:\.\d{1,4})?)\s*[,;\s]+(?:Y|N)\s*[:=]?\s*(\d{6,8}(?:\.\d{1,4})?)", RegexOptions.IgnoreCase);
        var pairRx = new Regex(@"\b([2-8]\d{5}(?:\.\d{1,4})?)\s+([2-4]\d{6}(?:\.\d{1,4})?)\b");

        int idx = 1;
        foreach (var rawLine in lines)
        {
            string line = rawLine.Trim();
            // حذف خط مرکز ملک (CN = X=... Y=...) تا شکل پلیگن خراب نشود
            if (Regex.IsMatch(line, @"\bCN\b|Centroid|مرکز", RegexOptions.IgnoreCase))
                continue;

            var m = xyRx.Match(line);
            if (!m.Success) m = pairRx.Match(line);
            if (m.Success &&
                double.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double x) &&
                double.TryParse(m.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double y))
            {
                if (x >= 100000 && x <= 900000 && y >= 1000000 && y <= 9999999)
                {
                    if (!result.Points.Any(p => Math.Abs(p.Easting - x) < 0.005 && Math.Abs(p.Northing - y) < 0.005))
                    {
                        result.Points.Add(new OcrUtmPointItem
                        {
                            Label = $"P{idx++}",
                            Easting = x,
                            Northing = y
                        });
                    }
                }
            }
        }

        // اگر در یک خط X و Y پیدا نشد، کل متن را برای الگوی X=... Y=... پیوسته جستجو کن (به جز CN)
        if (result.Points.Count < 3)
        {
            string noCn = Regex.Replace(norm, @"CN\s*=\s*[^\r\n]+", "", RegexOptions.IgnoreCase);
            foreach (Match m in xyRx.Matches(noCn))
            {
                if (double.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double x) &&
                    double.TryParse(m.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double y))
                {
                    if (!result.Points.Any(p => Math.Abs(p.Easting - x) < 0.005 && Math.Abs(p.Northing - y) < 0.005))
                    {
                        result.Points.Add(new OcrUtmPointItem { Label = $"P{idx++}", Easting = x, Northing = y });
                    }
                }
            }
        }

        return result;
    }

    private static string ExtractTextFromVectorPdf(string pdfPath)
    {
        byte[] bytes = File.ReadAllBytes(pdfPath);
        string latin1 = Encoding.Latin1.GetString(bytes);
        var sb = new StringBuilder();

        var streamMatches = Regex.Matches(latin1, @"stream\r?\n(.*?)\r?\nendstream", RegexOptions.Singleline);
        foreach (Match sm in streamMatches)
        {
            int start = sm.Groups[1].Index;
            int len = sm.Groups[1].Length;
            if (len <= 0 || start + len > bytes.Length) continue;

            byte[] rawStream = new byte[len];
            Buffer.BlockCopy(bytes, start, rawStream, 0, len);

            string decoded = TryDecompressStream(rawStream) ?? Encoding.Latin1.GetString(rawStream);
            foreach (Match tm in Regex.Matches(decoded, @"\(([^()\\]*(?:\\.[^()\\]*)*)\)\s*Tj", RegexOptions.Singleline))
                sb.AppendLine(UnescapePdfString(tm.Groups[1].Value));

            foreach (Match tjm in Regex.Matches(decoded, @"\[(.*?)\]\s*TJ", RegexOptions.Singleline))
            {
                var lineSb = new StringBuilder();
                foreach (Match part in Regex.Matches(tjm.Groups[1].Value, @"\(([^()\\]*(?:\\.[^()\\]*)*)\)"))
                    lineSb.Append(UnescapePdfString(part.Groups[1].Value));
                if (lineSb.Length > 0) sb.AppendLine(lineSb.ToString());
            }
        }

        return sb.ToString();
    }

    private static string? TryDecompressStream(byte[] data)
    {
        try
        {
            using var ms = new MemoryStream(data);
            using var zs = new ZLibStream(ms, CompressionMode.Decompress);
            using var sr = new StreamReader(zs, Encoding.Latin1);
            return sr.ReadToEnd();
        }
        catch
        {
            try
            {
                using var ms = new MemoryStream(data);
                using var ds = new DeflateStream(ms, CompressionMode.Decompress);
                using var sr = new StreamReader(ds, Encoding.Latin1);
                return sr.ReadToEnd();
            }
            catch { return null; }
        }
    }

    private static string UnescapePdfString(string s) =>
        s.Replace(@"\(", "(").Replace(@"\)", ")").Replace(@"\\", @"\");

    private static async Task<OcrUtmExtractionResult> RunWindowsOcrWithRotationsAsync(string imagePath)
    {
        OcrUtmExtractionResult best = new() { MethodUsed = "OCR آفلاین ویندوز" };
        string tempDir = Path.Combine(Path.GetTempPath(), "NegarestanOcr_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            int[] angles = { 0, 90, 270, 180 };
            foreach (int angle in angles)
            {
                string rotatedPath = Path.Combine(tempDir, $"rot_{angle}.png");
                SaveRotatedPng(imagePath, rotatedPath, angle);
                string text = await InvokeWindowsOcrPowerShellAsync(rotatedPath);
                var parsed = ParseUtmFromText(text);
                parsed.MethodUsed = $"OCR آفلاین ویندوز (چرخش {angle}°)";
                if (parsed.Points.Count > best.Points.Count)
                    best = parsed;
                if (best.Points.Count >= 4)
                    break;
            }
        }
        catch (Exception ex)
        {
            best.ErrorMessage = $"خطا در OCR ویندوز: {ex.Message}";
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        if (best.Points.Count < 3 && string.IsNullOrWhiteSpace(best.ErrorMessage))
            best.ErrorMessage = "نقاط UTM کافی از تصویر استخراج نشد. در صورت تار یا کج بودن عکس، می‌توانید متن را ویرایش کنید یا کلید Gemini Vision را در تنظیمات وارد نمایید.";
        return best;
    }

    private static void SaveRotatedPng(string srcPath, string dstPath, int angle)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(srcPath, UriKind.Absolute);
        bmp.EndInit();

        BitmapSource src = bmp;
        if (angle != 0)
            src = new TransformedBitmap(bmp, new RotateTransform(angle));

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var fs = File.Create(dstPath);
        enc.Save(fs);
    }

    private static async Task<string> InvokeWindowsOcrPowerShellAsync(string pngPath)
    {
        string escaped = pngPath.Replace("'", "''");
        string psScript = $@"
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Storage.StorageFile,Windows.Storage,ContentType=WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapDecoder,Windows.Graphics.Imaging,ContentType=WindowsRuntime]
$null = [Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
function Await($op, $type) {{
  $m = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {{ $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.IsGenericMethod }} | Select-Object -First 1
  $gm = $m.MakeGenericMethod($type)
  $t = $gm.Invoke($null, @($op))
  $t.Wait()
  return $t.Result
}}
$file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync('{escaped}')) ([Windows.Storage.StorageFile])
$stream = Await ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
$dec = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
$sb = Await ($dec.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
$lang = New-Object Windows.Globalization.Language('en-US')
$engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($lang)
if ($null -eq $engine) {{ $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages() }}
$res = Await ($engine.RecognizeAsync($sb)) ([Windows.Media.Ocr.OcrResult])
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Write-Output $res.Text
";
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -ExecutionPolicy Bypass -Command -",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8
        };

        using var proc = Process.Start(psi);
        if (proc == null) return string.Empty;
        await proc.StandardInput.WriteAsync(psScript);
        proc.StandardInput.Close();
        string output = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return output;
    }

    private static async Task<OcrUtmExtractionResult> ExtractWithGeminiVisionAsync(string filePath, string apiKey, string mimeType)
    {
        var result = new OcrUtmExtractionResult { MethodUsed = "هوش مصنوعی Gemini Vision" };
        try
        {
            string b64 = Convert.ToBase64String(await File.ReadAllBytesAsync(filePath));
            var payload = new
            {
                contents = new[]
                {
                    new
                    {
                        parts = new object[]
                        {
                            new
                            {
                                text = "Extract all corner UTM coordinates (X=Easting, Y=Northing) from this survey map sheet. " +
                                       "IMPORTANT: Do NOT include CN (centroid) in the corner points list. " +
                                       "Return ONLY valid JSON: {\"points\":[{\"label\":\"P1\",\"x\":318555.96,\"y\":2780246.32}],\"area\":4409.77,\"owner\":\"...\"}"
                            },
                            new { inline_data = new { mime_type = mimeType, data = b64 } }
                        }
                    }
                }
            };

            string url = $"https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent?key={Uri.EscapeDataString(apiKey.Trim())}";
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(url, content);
            string body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                result.ErrorMessage = $"خطای سرویس هوش مصنوعی ({(int)resp.StatusCode})";
                return result;
            }

            using var doc = JsonDocument.Parse(body);
            string? text = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString();
            result.RawExtractedText = text ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(text))
            {
                var jm = Regex.Match(text, @"\{.*\}", RegexOptions.Singleline);
                if (jm.Success)
                {
                    using var jdoc = JsonDocument.Parse(jm.Value);
                    if (jdoc.RootElement.TryGetProperty("area", out var aEl) && aEl.ValueKind == JsonValueKind.Number)
                        result.DeclaredAreaSqMeters = aEl.GetDouble();
                    if (jdoc.RootElement.TryGetProperty("owner", out var oEl) && oEl.ValueKind == JsonValueKind.String)
                        result.DetectedOwner = oEl.GetString() ?? string.Empty;
                    if (jdoc.RootElement.TryGetProperty("points", out var ptsEl) && ptsEl.ValueKind == JsonValueKind.Array)
                    {
                        int i = 1;
                        foreach (var item in ptsEl.EnumerateArray())
                        {
                            double x = item.GetProperty("x").GetDouble();
                            double y = item.GetProperty("y").GetDouble();
                            string lbl = item.TryGetProperty("label", out var lEl) ? (lEl.GetString() ?? $"P{i}") : $"P{i}";
                            result.Points.Add(new OcrUtmPointItem { Label = lbl, Easting = x, Northing = y });
                            i++;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            result.ErrorMessage = ex.Message;
        }
        return result;
    }

    private static string GuessImageMime(string ext) => ext switch
    {
        ".png" => "image/png",
        ".webp" => "image/webp",
        _ => "image/jpeg"
    };
}
