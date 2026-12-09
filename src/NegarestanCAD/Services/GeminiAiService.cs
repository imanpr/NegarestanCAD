using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// سرویس هوش مصنوعی Google AI Studio (Gemini 2.5 Flash) برای نگارستان کَد
/// کلید API توسط کاربر در تنظیمات محلی ذخیره می‌شود و هرگز داخل سورس قرار نمی‌گیرد.
/// </summary>
public static class GeminiAiService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };

    public static async Task<string> GenerateTextAsync(string apiKey, string prompt)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return "کلید API هوش مصنوعی Google AI Studio در پنجره تنظیمات وارد نشده است.";

        var payload = new
        {
            contents = new[]
            {
                new { parts = new object[] { new { text = prompt } } }
            }
        };
        return await SendGeminiRequestAsync(apiKey, payload);
    }

    public static async Task<string> AnalyzeImagesAsync(string apiKey, string prompt, IEnumerable<string> imagePaths)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return "کلید API هوش مصنوعی Google AI Studio در پنجره تنظیمات وارد نشده است.";

        var parts = new List<object> { new { text = prompt } };
        foreach (var path in imagePaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            byte[] bytes = await File.ReadAllBytesAsync(path);
            string ext = Path.GetExtension(path).ToLowerInvariant();
            string mime = ext switch
            {
                ".png" => "image/png",
                ".webp" => "image/webp",
                ".pdf" => "application/pdf",
                _ => "image/jpeg"
            };
            parts.Add(new { inline_data = new { mime_type = mime, data = Convert.ToBase64String(bytes) } });
        }

        var payload = new { contents = new[] { new { parts = parts.ToArray() } } };
        return await SendGeminiRequestAsync(apiKey, payload);
    }

    public static string BuildProjectContextPrompt(IReadOnlyList<SurveyFeature> features, SurveyFeature? activeFeature)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"تعداد کل محدوده‌های پروژه: {features.Count}");
        if (activeFeature != null)
            sb.AppendLine($"محدوده فعال فعلی: {activeFeature.DisplayTitleWithDate} | مساحت: {activeFeature.Metrics.GroundAreaSqMeters:N2} م² | کاربری: {activeFeature.LandUse} | وضعیت: {activeFeature.CaseStatus}");
        sb.AppendLine("خلاصه محدوده‌ها:");
        foreach (var f in features.Take(80))
        {
            sb.AppendLine($"- {f.DisplayTitleWithDate} | مالک: {f.EffectiveOwnerName} | پلاک: {f.ParcelNumber} | محله: {f.GroupName} | کاربری: {f.LandUse} | مساحت: {f.Metrics.GroundAreaSqMeters:N2} م² | اصلاحی: {f.ReformAreaSqMeters:N2} م² | وضعیت: {f.CaseStatus} | حریم: {(f.IsProtectedZone ? "بله" : "خیر")}");
        }
        return sb.ToString();
    }

    public static string BuildOfficialReportPrompt(
        SurveyFeature feature,
        string reportKind,
        string autoAnalysis,
        string orgName)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"شما یک کارشناس ارشد شهرسازی و نقشه‌برداری در «{orgName}» هستید.");
        sb.AppendLine($"یک متن رسمی، اداری، دقیق و آماده درج در نامه به زبان فارسی برای «{reportKind}» تنظیم کنید (فقط متن نهایی بدون مقدمه اضافی).");
        sb.AppendLine("مشخصات ملک:");
        sb.AppendLine($"- نام مالک / متقاضی: {feature.EffectiveOwnerName}");
        sb.AppendLine($"- پلاک ثبتی / قطعه: {(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "ذکر نشده" : feature.ParcelNumber)}");
        sb.AppendLine($"- محله / گروه: {(string.IsNullOrWhiteSpace(feature.GroupName) ? "ذکر نشده" : feature.GroupName)}");
        sb.AppendLine($"- کاربری: {(string.IsNullOrWhiteSpace(feature.LandUse) ? "ذکر نشده" : feature.LandUse)}");
        sb.AppendLine($"- مساحت واقعی زمین: {feature.Metrics.GroundAreaSqMeters.ToString("N2", inv)} مترمربع | محیط: {feature.Metrics.GroundPerimeterMeters.ToString("N2", inv)} متر");
        if (feature.ReformAreaSqMeters > 0.01)
            sb.AppendLine($"- مساحت در مسیر اصلاحی: {feature.ReformAreaSqMeters.ToString("N2", inv)} مترمربع | مساحت خالص باقیمانده: {feature.NetRemainingAreaSqMeters.ToString("N2", inv)} مترمربع");
        if (!string.IsNullOrWhiteSpace(autoAnalysis))
            sb.AppendLine($"- تحلیل مکانی و معابر: {autoAnalysis}");
        if (!string.IsNullOrWhiteSpace(feature.Notes))
            sb.AppendLine($"- یادداشت کارشناس: {feature.Notes}");
        if (feature.InspectionHistory.Count > 0)
        {
            sb.AppendLine("- سوابق بازدید میدانی:");
            foreach (var rec in feature.InspectionHistory)
                sb.AppendLine($"  * {rec.DisplayLine} ({rec.Notes})");
        }
        return sb.ToString();
    }

    private static async Task<string> SendGeminiRequestAsync(string apiKey, object payload)
    {
        try
        {
            string url = $"https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent?key={Uri.EscapeDataString(apiKey.Trim())}";
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(url, content);
            string body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                return $"خطا در ارتباط با Google AI Studio (کد {(int)resp.StatusCode}). لطفاً کلید API یا اتصال اینترنت را بررسی کنید.";

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("candidates", out var cands) && cands.GetArrayLength() > 0)
            {
                var parts = cands[0].GetProperty("content").GetProperty("parts");
                var sb = new StringBuilder();
                foreach (var p in parts.EnumerateArray())
                {
                    if (p.TryGetProperty("text", out var t))
                        sb.AppendLine(t.GetString());
                }
                return sb.ToString().Trim();
            }
            return "پاسخی از مدل دریافت نشد.";
        }
        catch (Exception ex)
        {
            return $"خطا در فراخوانی هوش مصنوعی: {ex.Message}";
        }
    }
}
