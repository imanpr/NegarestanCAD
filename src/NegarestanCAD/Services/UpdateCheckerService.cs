using System.Net.Http;
using System.Text.Json;

namespace NegarestanCAD.Services;

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseTitle,
    string ReleaseNotes,
    string DownloadPageUrl);

/// <summary>
/// سرویس بررسی خودکار انتشار نسخه جدید نگارستان کَد از مخزن رسمی گیت‌هاب
/// </summary>
public static class UpdateCheckerService
{
    public const string CurrentAppVersion = "1.7.0";
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/imanpr/NegarestanCAD/releases/latest";
    private const string OfficialPageUrl = "https://beris.ir/negarestancad";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"NegarestanCAD/{CurrentAppVersion}");
        return c;
    }

    public static async Task<UpdateCheckResult?> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            string json = await Http.GetStringAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tEl) ? (tEl.GetString() ?? string.Empty) : string.Empty;
            string name = root.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? tag) : tag;
            string body = root.TryGetProperty("body", out var bEl) ? (bEl.GetString() ?? string.Empty) : string.Empty;
            string htmlUrl = root.TryGetProperty("html_url", out var uEl) ? (uEl.GetString() ?? OfficialPageUrl) : OfficialPageUrl;

            string cleanLatest = tag.Trim().TrimStart('v', 'V');
            if (!Version.TryParse(cleanLatest, out var latestVer) || !Version.TryParse(CurrentAppVersion, out var currVer))
                return new UpdateCheckResult(false, CurrentAppVersion, cleanLatest, name, body, OfficialPageUrl);

            bool newer = latestVer > currVer;
            return new UpdateCheckResult(newer, CurrentAppVersion, cleanLatest, name, body, string.IsNullOrWhiteSpace(htmlUrl) ? OfficialPageUrl : htmlUrl);
        }
        catch
        {
            return null;
        }
    }
}
