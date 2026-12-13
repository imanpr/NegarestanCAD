using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// سرویس هوش مصنوعی چندسرویسه نگارستان کد:
/// پشتیبانی از OpenRouter (رایگان)، Groq (رایگان و فوق‌سریع)، AvalAI (ایرانی بدون نیاز به VPN)،
/// GitHub Models (رایگان)، Ollama (آفلاین محلی) و Google AI Studio (با پشتیبانی از Base URL دلخواه)
/// </summary>
public static class GeminiAiService
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = true,
        Proxy = WebRequest.DefaultWebProxy,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        ConnectCallback = async (context, ct) =>
        {
            var entry = await Dns.GetHostEntryAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, ct);
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(entry.AddressList, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    })
    {
        Timeout = TimeSpan.FromSeconds(45)
    };

    public static string CurrentProvider { get; set; } = "OpenRouter";
    public static string CurrentBaseUrl { get; set; } = "https://openrouter.ai/api/v1";
    public static string CurrentModelName { get; set; } = "openrouter/free";

    public static void Configure(AppSettings settings)
    {
        if (settings == null) return;
        CurrentProvider = string.IsNullOrWhiteSpace(settings.AiProvider) ? "OpenRouter" : settings.AiProvider.Trim();
        CurrentBaseUrl = string.IsNullOrWhiteSpace(settings.AiBaseUrl) ? GetDefaultBaseUrl(CurrentProvider) : settings.AiBaseUrl.Trim().TrimEnd('/');
        CurrentModelName = string.IsNullOrWhiteSpace(settings.AiModelName) ? GetDefaultModel(CurrentProvider) : settings.AiModelName.Trim();
    }

    public static string GetDefaultBaseUrl(string provider) => provider switch
    {
        "Groq" => "https://api.groq.com/openai/v1",
        "AvalAI" => "https://api.avalai.ir/v1",
        "GitHubModels" => "https://models.github.ai/inference",
        "Ollama" => "http://localhost:11434/v1",
        "GoogleAI" => "https://generativelanguage.googleapis.com/v1beta",
        _ => "https://openrouter.ai/api/v1"
    };

    public static string GetDefaultModel(string provider) => provider switch
    {
        "Groq" => "llama-3.3-70b-versatile",
        "AvalAI" => "gemini-2.5-flash",
        "GitHubModels" => "openai/gpt-4o-mini",
        "Ollama" => "qwen2.5:7b",
        "GoogleAI" => "gemini-flash-latest",
        _ => "openrouter/free"
    };

    public static async Task<(bool Ok, string Message)> TestConnectionAsync(string provider, string baseUrl, string modelName, string apiKey)
    {
        string prevP = CurrentProvider, prevU = CurrentBaseUrl, prevM = CurrentModelName;
        try
        {
            CurrentProvider = string.IsNullOrWhiteSpace(provider) ? "OpenRouter" : provider.Trim();
            CurrentBaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? GetDefaultBaseUrl(CurrentProvider) : baseUrl.Trim().TrimEnd('/');
            CurrentModelName = string.IsNullOrWhiteSpace(modelName) ? GetDefaultModel(CurrentProvider) : modelName.Trim();

            string reply = await GenerateTextAsync(apiKey, "فقط بنویس: اتصال برقرار شد.");
            bool ok = !reply.StartsWith("خطا") && !reply.StartsWith("کلید API");
            return (ok, ok ? $"✅ اتصال موفق ({CurrentProvider} / {CurrentModelName}):\n{reply}" : reply);
        }
        finally
        {
            CurrentProvider = prevP;
            CurrentBaseUrl = prevU;
            CurrentModelName = prevM;
        }
    }

    public static async Task<string> GenerateTextAsync(string apiKey, string prompt)
    {
        bool requiresKey = !string.Equals(CurrentProvider, "Ollama", StringComparison.OrdinalIgnoreCase);
        if (requiresKey && string.IsNullOrWhiteSpace(apiKey))
            return $"کلید API برای سرویس «{CurrentProvider}» در پنجره تنظیمات وارد نشده است.";

        if (string.Equals(CurrentProvider, "GoogleAI", StringComparison.OrdinalIgnoreCase))
        {
            var payload = new { contents = new[] { new { parts = new object[] { new { text = prompt } } } } };
            return await SendGoogleAiAsync(apiKey, payload);
        }

        return await SendOpenAiCompatibleAsync(apiKey, prompt, null);
    }

    public static async Task<string> AnalyzeImagesAsync(string apiKey, string prompt, IEnumerable<string> imagePaths)
    {
        bool requiresKey = !string.Equals(CurrentProvider, "Ollama", StringComparison.OrdinalIgnoreCase);
        if (requiresKey && string.IsNullOrWhiteSpace(apiKey))
            return $"کلید API برای سرویس «{CurrentProvider}» در پنجره تنظیمات وارد نشده است.";

        var validImages = new List<(string Mime, string Base64)>();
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
            validImages.Add((mime, Convert.ToBase64String(bytes)));
        }

        if (string.Equals(CurrentProvider, "GoogleAI", StringComparison.OrdinalIgnoreCase))
        {
            var parts = new List<object> { new { text = prompt } };
            foreach (var img in validImages)
                parts.Add(new { inline_data = new { mime_type = img.Mime, data = img.Base64 } });
            return await SendGoogleAiAsync(apiKey, new { contents = new[] { new { parts = parts.ToArray() } } });
        }

        return await SendOpenAiCompatibleAsync(apiKey, prompt, validImages);
    }

    private static async Task<string> SendOpenAiCompatibleAsync(string apiKey, string prompt, List<(string Mime, string Base64)>? images)
    {
        try
        {
            string baseUrl = string.IsNullOrWhiteSpace(CurrentBaseUrl) ? GetDefaultBaseUrl(CurrentProvider) : CurrentBaseUrl.TrimEnd('/');
            string url = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
                ? baseUrl
                : $"{baseUrl}/chat/completions";

            object userContent;
            if (images != null && images.Count > 0)
            {
                var contentParts = new List<object> { new { type = "text", text = prompt } };
                foreach (var img in images)
                    contentParts.Add(new { type = "image_url", image_url = new { url = $"data:{img.Mime};base64,{img.Base64}" } });
                userContent = contentParts.ToArray();
            }
            else
            {
                userContent = prompt;
            }

            var payload = new
            {
                model = string.IsNullOrWhiteSpace(CurrentModelName) ? GetDefaultModel(CurrentProvider) : CurrentModelName,
                messages = new object[]
                {
                    new { role = "system", content = "شما دستیار تخصصی شهرسازی، نقشه‌برداری و GIS در نرم‌افزار نگارستان کد (شهرداری بریس) هستید و به فارسی دقیق و رسمی پاسخ می‌دهید." },
                    new { role = "user", content = userContent }
                },
                temperature = 0.3
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {apiKey.Trim()}");
            if (string.Equals(CurrentProvider, "OpenRouter", StringComparison.OrdinalIgnoreCase))
            {
                req.Headers.TryAddWithoutValidation("HTTP-Referer", "https://beris.ir");
                req.Headers.TryAddWithoutValidation("X-Title", "NegarestanCAD");
            }
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            using var resp = await Http.SendAsync(req);
            string body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                return FormatFriendlyError(resp.StatusCode, ExtractApiErrorMessage(body));

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
            {
                var msg = choices[0].GetProperty("message");
                if (msg.TryGetProperty("content", out var contentEl))
                    return (contentEl.GetString() ?? string.Empty).Trim();
            }
            return "پاسخی از مدل دریافت نشد.";
        }
        catch (TaskCanceledException)
        {
            return $"خطا در ارتباط با {CurrentProvider}: زمان انتظار (Timeout) به پایان رسید. اگر سرویس خارجی انتخاب کرده‌اید، از روشن بودن VPN سیستمی ویندوز مطمئن شوید یا از سرویس ایرانی (AvalAI) یا Ollama آفلاین استفاده کنید.";
        }
        catch (Exception ex)
        {
            return $"خطا در فراخوانی هوش مصنوعی ({CurrentProvider}): {ex.Message}";
        }
    }

    private static async Task<string> SendGoogleAiAsync(string apiKey, object payload)
    {
        try
        {
            string baseUrl = string.IsNullOrWhiteSpace(CurrentBaseUrl) ? "https://generativelanguage.googleapis.com/v1beta" : CurrentBaseUrl.TrimEnd('/');
            string model = string.IsNullOrWhiteSpace(CurrentModelName) ? "gemini-flash-latest" : CurrentModelName.Trim();
            if (model.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                model = model.Substring("models/".Length);

            string url = $"{baseUrl}/models/{model}:generateContent";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Add("x-goog-api-key", apiKey.Trim());
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            using var resp = await Http.SendAsync(req);
            string body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                return FormatFriendlyError(resp.StatusCode, ExtractApiErrorMessage(body));

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("candidates", out var cands) && cands.GetArrayLength() > 0)
            {
                var parts = cands[0].GetProperty("content").GetProperty("parts");
                var sb = new StringBuilder();
                foreach (var p in parts.EnumerateArray())
                    if (p.TryGetProperty("text", out var t)) sb.AppendLine(t.GetString());
                return sb.ToString().Trim();
            }
            return "پاسخی از مدل دریافت نشد.";
        }
        catch (TaskCanceledException)
        {
            return "خطا در ارتباط با Google AI Studio: زمان انتظار (Timeout) به پایان رسید. در ایران برای استفاده مستقیم نیاز به VPN سیستمی ویندوز دارید، یا می‌توانید در تنظیمات سرویس را روی AvalAI (بدون VPN) یا OpenRouter / Groq قرار دهید.";
        }
        catch (Exception ex)
        {
            return $"خطا در فراخوانی Google AI Studio: {ex.Message}";
        }
    }

    public static string BuildProjectContextPrompt(IReadOnlyList<SurveyFeature> features, SurveyFeature? activeFeature)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"تعداد کل محدوده‌های پروژه: {features.Count}");
        if (activeFeature != null)
            sb.AppendLine($"محدوده فعال فعلی: {activeFeature.DisplayTitleWithDate} | مساحت: {activeFeature.Metrics.GroundAreaSqMeters:N2} م² | کاربری: {activeFeature.LandUse} | وضعیت: {activeFeature.CaseStatus}");
        sb.AppendLine("خلاصه محدوده‌ها:");
        foreach (var f in features.Take(80))
            sb.AppendLine($"- {f.DisplayTitleWithDate} | مالک: {f.EffectiveOwnerName} | پلاک: {f.ParcelNumber} | محله: {f.GroupName} | کاربری: {f.LandUse} | مساحت: {f.Metrics.GroundAreaSqMeters:N2} م² | اصلاحی: {f.ReformAreaSqMeters:N2} م² | وضعیت: {f.CaseStatus} | حریم: {(f.IsProtectedZone ? "بله" : "خیر")}");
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

    private static string? ExtractApiErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var msg))
                    return msg.GetString();
                if (err.ValueKind == JsonValueKind.String)
                    return err.GetString();
            }
        }
        catch { }
        return null;
    }

    private static string FormatFriendlyError(HttpStatusCode status, string? detail)
    {
        string hint = status switch
        {
            HttpStatusCode.BadRequest when detail != null && detail.Contains("location", StringComparison.OrdinalIgnoreCase)
                => "این سرویس از آی‌پی فعلی در دسترس نیست (نیاز به VPN سیستمی یا تغییر سرویس به AvalAI / Ollama).",
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "کلید API نامعتبر است یا دسترسی مدل فعال نیست.",
            HttpStatusCode.NotFound => "نام مدل یا آدرس سرور (Base URL) یافت نشد.",
            (HttpStatusCode)429 => "سقف سهمیه رایگان (Rate Limit) تکمیل شده است؛ لحظاتی بعد مجدداً تلاش کنید.",
            _ => "اتصال اینترنت، کلید API یا تنظیمات سرویس‌دهنده را بررسی کنید."
        };
        string suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $"\nجزئیات سرور: {detail}";
        return $"خطا در ارتباط با {CurrentProvider} (کد {(int)status}). {hint}{suffix}";
    }
}
