using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// سرویس پیشرفته دریافت، کش حافظه/دیسک و دانلود آفلاین تایل‌های نقشه ماهواره‌ای (نسخه 1.6.0):
/// پشتیبانی از Google، Esri، Esri Wayback (آرشیو تاریخی)، Bing (QuadKey)، Yandex (EPSG:3395)،
/// OpenTopoMap، OpenStreetMap، Mapbox، نشان و لایه‌های سفارشی پهپاد (Custom XYZ)
/// </summary>
public static class SatelliteTileService
{
    private const double InitialResolution = 156543.03392804097; // متر بر پیکسل در زوم 0 روی استوا
    private const int MaxMemoryTiles = 650;

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly ConcurrentDictionary<string, BitmapImage> MemoryCache = new();
    private static readonly ConcurrentDictionary<string, byte> MissingTiles = new();
    private static readonly ConcurrentDictionary<string, byte> InFlight = new();
    private static readonly SemaphoreSlim DownloadGate = new(8, 8);

    // تنظیمات زنده سرویس‌دهنده‌ها (بروزرسانی از AppSettings)
    public static string EsriWaybackReleaseId { get; set; } = "64776";
    public static string MapboxApiKey { get; set; } = string.Empty;
    public static string NeshanApiKey { get; set; } = string.Empty;
    public static CustomMapProviderItem? ActiveCustomProvider { get; set; }

    /// <summary>نسخه‌های منتخب آرشیو تاریخی Esri World Imagery Wayback برای مقایسه ساخت‌وساز در سال‌های مختلف</summary>
    public static readonly (string ReleaseId, string Label)[] WaybackPresets =
    {
        ("64776", "آرشیو ۲۰۲۴ (Esri Wayback 2024)"),
        ("45441", "آرشیو ۲۰۲۳ (Esri Wayback 2023)"),
        ("23001", "آرشیو ۲۰۲۲ (Esri Wayback 2022)"),
        ("1034",  "آرشیو ۲۰۲۰ (Esri Wayback 2020)"),
        ("13161", "آرشیو ۲۰۱۸ (Esri Wayback 2018)"),
        ("7110",  "آرشیو ۲۰۱۶ (Esri Wayback 2016)"),
        ("10",    "آرشیو ۲۰۱۴ (Esri Wayback 2014)")
    };

    public static void ApplySettings(AppSettings settings)
    {
        if (settings == null) return;
        EsriWaybackReleaseId = string.IsNullOrWhiteSpace(settings.EsriWaybackReleaseId) ? "64776" : settings.EsriWaybackReleaseId.Trim();
        MapboxApiKey = settings.MapboxApiKey?.Trim() ?? string.Empty;
        NeshanApiKey = settings.NeshanApiKey?.Trim() ?? string.Empty;
        ActiveCustomProvider = settings.CustomMapProviders?
            .FirstOrDefault(c => c.Id == settings.ActiveCustomMapId && c.IsEnabled)
            ?? settings.CustomMapProviders?.FirstOrDefault(c => c.IsEnabled && !string.IsNullOrWhiteSpace(c.UrlTemplate));
        MissingTiles.Clear();
    }

    public static string TileCacheRoot
    {
        get
        {
            string dir = Path.Combine(SettingsService.AppDataDirectory, "TileCache");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NegarestanCAD/1.7 (Windows WPF Municipal GIS App)");
        return client;
    }

    public static int GetMaxZoom(SatelliteMapProvider provider) => provider switch
    {
        SatelliteMapProvider.GoogleHybrid => 21,
        SatelliteMapProvider.GoogleSatellite => 21,
        SatelliteMapProvider.EsriWorldImagery => 20, // هوشمند: در مناطق با پوشش بالا زوم ۱۹/۲۰ واقعی و در سایر مناطق بازگشت خودکار به آخرین زوم واقعی
        SatelliteMapProvider.EsriWayback => 20,
        SatelliteMapProvider.BingAerial => 20,
        SatelliteMapProvider.BingHybrid => 20,
        SatelliteMapProvider.YandexSatellite => 19,
        SatelliteMapProvider.OpenTopoMap => 17,
        SatelliteMapProvider.OpenStreetMap => 19,
        SatelliteMapProvider.MapboxSatellite => 21,
        SatelliteMapProvider.NeshanMap => 19,
        SatelliteMapProvider.CustomXyz => Math.Clamp(ActiveCustomProvider?.MaxZoom ?? 21, 10, 22),
        _ => 19
    };

    public static string GetProviderDisplayName(SatelliteMapProvider provider) => provider switch
    {
        SatelliteMapProvider.GoogleHybrid => "Google ماهواره + برچسب فارسی",
        SatelliteMapProvider.GoogleSatellite => "Google ماهواره خالص",
        SatelliteMapProvider.EsriWorldImagery => "Esri World Imagery (ماهواره)",
        SatelliteMapProvider.EsriWayback => $"Esri Wayback (آرشیو تاریخی {GetWaybackYearLabel()})",
        SatelliteMapProvider.BingAerial => "Bing Maps ماهواره (مایکروسافت)",
        SatelliteMapProvider.BingHybrid => "Bing Maps ترکیبی (ماهواره + معابر)",
        SatelliteMapProvider.YandexSatellite => "Yandex ماهواره (یاندکس)",
        SatelliteMapProvider.OpenTopoMap => "OpenTopoMap (توپوگرافی و خطوط میزان)",
        SatelliteMapProvider.OpenStreetMap => "OpenStreetMap (خیابان و معابر)",
        SatelliteMapProvider.MapboxSatellite => "Mapbox ماهواره (نیازمند API Key)",
        SatelliteMapProvider.NeshanMap => "نقشه فارسی نشان (نیازمند API Key)",
        SatelliteMapProvider.CustomXyz => ActiveCustomProvider != null ? $"سفارشی: {ActiveCustomProvider.Name}" : "لایه سفارشی (پهپاد / XYZ)",
        _ => provider.ToString()
    };

    private static string GetWaybackYearLabel()
    {
        var match = WaybackPresets.FirstOrDefault(p => p.ReleaseId == EsriWaybackReleaseId);
        return string.IsNullOrEmpty(match.Label) ? EsriWaybackReleaseId : match.Label.Split('(')[0].Replace("آرشیو", "").Trim();
    }

    public static string GetAttributionText(SatelliteMapProvider provider) => provider switch
    {
        SatelliteMapProvider.GoogleHybrid => "Imagery © Google (Hybrid)",
        SatelliteMapProvider.GoogleSatellite => "Imagery © Google",
        SatelliteMapProvider.EsriWorldImagery => "Imagery © Esri, Maxar, Earthstar Geographics",
        SatelliteMapProvider.EsriWayback => $"Imagery © Esri Wayback ({EsriWaybackReleaseId})",
        SatelliteMapProvider.BingAerial => "Imagery © Microsoft Bing Maps",
        SatelliteMapProvider.BingHybrid => "Imagery © Microsoft Bing Maps (Hybrid)",
        SatelliteMapProvider.YandexSatellite => "Imagery © Yandex Satellite",
        SatelliteMapProvider.OpenTopoMap => "© OpenTopoMap (CC-BY-SA) / OpenStreetMap",
        SatelliteMapProvider.OpenStreetMap => "© OpenStreetMap contributors",
        SatelliteMapProvider.MapboxSatellite => "Imagery © Mapbox / Maxar",
        SatelliteMapProvider.NeshanMap => "نقشه © نشان (Neshan.org)",
        SatelliteMapProvider.CustomXyz => ActiveCustomProvider?.Attribution ?? "Custom Tile Layer",
        _ => string.Empty
    };

    /// <summary>تبدیل مختصات تایل (x, y, z) به کلید QuadKey اختصاصی Bing Maps</summary>
    public static string TileXYToQuadKey(int tileX, int tileY, int levelOfDetail)
    {
        var sb = new StringBuilder(levelOfDetail);
        for (int i = levelOfDetail; i > 0; i--)
        {
            char digit = '0';
            int mask = 1 << (i - 1);
            if ((tileX & mask) != 0) digit++;
            if ((tileY & mask) != 0) { digit++; digit++; }
            sb.Append(digit);
        }
        return sb.ToString();
    }

    /// <summary>تبدیل ردیف Y از Web Mercator (EPSG:3857) به Mercator بیضوی یاندکس (EPSG:3395) برای هم‌ترازی دقیق روی UTM</summary>
    private static int ConvertYToYandexEllipsoidal(int z, int y)
    {
        double n = Math.Pow(2.0, z);
        double latRad = Math.Atan(Math.Sinh(Math.PI * (1.0 - 2.0 * (y + 0.5) / n)));
        const double e = 0.0818191908426215; // WGS84 eccentricity
        double eSin = e * Math.Sin(latRad);
        double factor = Math.Pow((1.0 - eSin) / (1.0 + eSin), e * 0.5);
        double merc = Math.Tan(Math.PI / 4.0 + latRad / 2.0) * factor;
        double yYandex = (1.0 - Math.Log(merc) / Math.PI) * 0.5 * n;
        return Math.Clamp((int)Math.Floor(yYandex), 0, (1 << z) - 1);
    }

    public static string BuildTileUrl(SatelliteMapProvider provider, int z, int x, int y)
    {
        int sub = Math.Abs((x + y) % 4);
        string abc = (Math.Abs(x + y) % 3) switch { 0 => "a", 1 => "b", _ => "c" };

        switch (provider)
        {
            case SatelliteMapProvider.GoogleHybrid:
                return $"https://mt{sub}.google.com/vt/lyrs=y&x={x}&y={y}&z={z}&hl=fa";

            case SatelliteMapProvider.GoogleSatellite:
                return $"https://mt{sub}.google.com/vt/lyrs=s&x={x}&y={y}&z={z}";

            case SatelliteMapProvider.EsriWorldImagery:
                return $"https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}";

            case SatelliteMapProvider.EsriWayback:
                return $"https://wayback.maptiles.arcgis.com/arcgis/rest/services/World_Imagery/WMTS/1.0.0/default028mm/MapServer/tile/{EsriWaybackReleaseId}/{z}/{y}/{x}";

            case SatelliteMapProvider.BingAerial:
                return $"https://ecn.t{sub}.tiles.virtualearth.net/tiles/a{TileXYToQuadKey(x, y, z)}.jpeg?g=14127";

            case SatelliteMapProvider.BingHybrid:
                return $"https://ecn.t{sub}.tiles.virtualearth.net/tiles/h{TileXYToQuadKey(x, y, z)}.jpeg?g=14127&mkt=fa-IR";

            case SatelliteMapProvider.YandexSatellite:
            {
                int yy = ConvertYToYandexEllipsoidal(z, y);
                int ySub = (Math.Abs(x + y) % 4) + 1;
                return $"https://sat0{ySub}.maps.yandex.net/tiles?l=sat&v=3.1124.0&x={x}&y={yy}&z={z}&lang=en_US";
            }

            case SatelliteMapProvider.OpenTopoMap:
                return $"https://{abc}.tile.opentopomap.org/{z}/{x}/{y}.png";

            case SatelliteMapProvider.OpenStreetMap:
                return $"https://tile.openstreetmap.org/{z}/{x}/{y}.png";

            case SatelliteMapProvider.MapboxSatellite:
                if (string.IsNullOrWhiteSpace(MapboxApiKey)) return string.Empty;
                return $"https://api.mapbox.com/styles/v1/mapbox/satellite-streets-v12/tiles/256/{z}/{x}/{y}?access_token={Uri.EscapeDataString(MapboxApiKey)}";

            case SatelliteMapProvider.NeshanMap:
                if (string.IsNullOrWhiteSpace(NeshanApiKey)) return string.Empty;
                return $"https://static.neshan.org/sdk/tiles/v1/neshan-day/{z}/{x}/{y}.png?api-key={Uri.EscapeDataString(NeshanApiKey)}";

            case SatelliteMapProvider.CustomXyz:
            {
                string tpl = ActiveCustomProvider?.UrlTemplate ?? string.Empty;
                if (string.IsNullOrWhiteSpace(tpl)) return string.Empty;
                int tmsY = (1 << z) - 1 - y;
                return tpl
                    .Replace("{z}", z.ToString(), StringComparison.OrdinalIgnoreCase)
                    .Replace("{x}", x.ToString(), StringComparison.OrdinalIgnoreCase)
                    .Replace("{y}", y.ToString(), StringComparison.OrdinalIgnoreCase)
                    .Replace("{-y}", tmsY.ToString(), StringComparison.OrdinalIgnoreCase)
                    .Replace("{s}", abc, StringComparison.OrdinalIgnoreCase)
                    .Replace("{q}", TileXYToQuadKey(x, y, z), StringComparison.OrdinalIgnoreCase);
            }

            default:
                return $"https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}";
        }
    }

    #region ریاضیات Web Mercator (EPSG:3857)

    public static (double px, double py) LatLonToWorldPixels(double latDeg, double lonDeg, double zoom)
    {
        double clampedLat = Math.Clamp(latDeg, -85.05112878, 85.05112878);
        double sinLat = Math.Sin(clampedLat * Math.PI / 180.0);
        double mapSize = 256.0 * Math.Pow(2.0, zoom);

        double px = ((lonDeg + 180.0) / 360.0) * mapSize;
        double py = (0.5 - Math.Log((1.0 + sinLat) / (1.0 - sinLat)) / (4.0 * Math.PI)) * mapSize;
        return (px, py);
    }

    public static (double lat, double lon) WorldPixelsToLatLon(double px, double py, double zoom)
    {
        double mapSize = 256.0 * Math.Pow(2.0, zoom);
        double x = (px / mapSize) - 0.5;
        double y = 0.5 - (py / mapSize);

        double lat = 90.0 - 360.0 * Math.Atan(Math.Exp(-y * 2.0 * Math.PI)) / Math.PI;
        double lon = 360.0 * x;
        return (Math.Clamp(lat, -85.05112878, 85.05112878), Math.Clamp(lon, -180.0, 180.0));
    }

    public static double MetersPerPixel(double latDeg, double zoom)
    {
        double cosLat = Math.Cos(Math.Clamp(latDeg, -85.0, 85.0) * Math.PI / 180.0);
        return (InitialResolution * cosLat) / Math.Pow(2.0, zoom);
    }

    public static double ZoomFromMetersPerPixel(double latDeg, double metersPerPixel)
    {
        if (metersPerPixel <= 1e-6) return 22.0;
        double cosLat = Math.Cos(Math.Clamp(latDeg, -85.0, 85.0) * Math.PI / 180.0);
        double z = Math.Log2((InitialResolution * cosLat) / metersPerPixel);
        return Math.Clamp(z, 2.0, 22.0);
    }

    public static (int x, int y) LatLonToTileXY(double latDeg, double lonDeg, int z)
    {
        var (px, py) = LatLonToWorldPixels(latDeg, lonDeg, z);
        int maxTile = (1 << z) - 1;
        return (Math.Clamp((int)Math.Floor(px / 256.0), 0, maxTile),
                Math.Clamp((int)Math.Floor(py / 256.0), 0, maxTile));
    }

    #endregion

    private static string GetProviderCacheTag(SatelliteMapProvider provider) => provider switch
    {
        SatelliteMapProvider.EsriWayback => $"EsriWayback_{EsriWaybackReleaseId}",
        SatelliteMapProvider.CustomXyz => $"Custom_{ActiveCustomProvider?.Id ?? "default"}",
        _ => provider.ToString()
    };

    private static string GetCacheKey(SatelliteMapProvider provider, int z, int x, int y)
        => $"{GetProviderCacheTag(provider)}_{z}_{x}_{y}";

    private static string GetDiskPath(SatelliteMapProvider provider, int z, int x, int y)
        => Path.Combine(TileCacheRoot, GetProviderCacheTag(provider), z.ToString(), $"{x}_{y}.tile");

    /// <summary>تشخیص تایل خاکستری «Map data not yet available» در سرور Esri و Wayback</summary>
    private static bool IsEsriNoDataTile(SatelliteMapProvider provider, int z, byte[] bytes, BitmapImage bmp)
    {
        if ((provider != SatelliteMapProvider.EsriWorldImagery && provider != SatelliteMapProvider.EsriWayback) || z < 14) return false;
        if (bytes.Length > 7500) return false;

        try
        {
            var converted = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
            int w = converted.PixelWidth, h = converted.PixelHeight;
            if (w < 64 || h < 64) return false;

            byte[] row = new byte[w * 4];
            converted.CopyPixels(new Int32Rect(0, 8, w, 1), row, w * 4, 0);
            for (int x = 8; x < w - 8; x += 24)
            {
                int idx = x * 4;
                byte b = row[idx], g = row[idx + 1], r = row[idx + 2];
                if (Math.Abs(r - 204) > 8 || Math.Abs(g - 204) > 8 || Math.Abs(b - 204) > 8)
                    return false;
            }
            return true;
        }
        catch { return false; }
    }

    public static BitmapImage? TryGetTile(SatelliteMapProvider provider, int z, int x, int y, Action? onDownloaded = null)
    {
        int maxTile = 1 << z;
        if (z < 0 || y < 0 || y >= maxTile) return null;
        x = ((x % maxTile) + maxTile) % maxTile;

        string key = GetCacheKey(provider, z, x, y);
        if (MissingTiles.ContainsKey(key)) return null;
        if (MemoryCache.TryGetValue(key, out var cached))
            return cached;

        string diskPath = GetDiskPath(provider, z, x, y);
        if (File.Exists(diskPath))
        {
            var diskBytes = SafeReadAllBytes(diskPath);
            var fromDisk = LoadBitmapFromBytes(diskBytes);
            if (fromDisk != null && diskBytes != null)
            {
                if (IsEsriNoDataTile(provider, z, diskBytes, fromDisk))
                {
                    MissingTiles[key] = 1;
                    try { File.Delete(diskPath); } catch { }
                    return null;
                }
                AddToMemoryCache(key, fromDisk);
                return fromDisk;
            }
        }

        string url = BuildTileUrl(provider, z, x, y);
        if (string.IsNullOrWhiteSpace(url)) return null;

        if (InFlight.TryAdd(key, 1))
        {
            _ = Task.Run(async () =>
            {
                await DownloadGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    byte[] bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
                    var bmp = LoadBitmapFromBytes(bytes);
                    if (bmp != null && !IsEsriNoDataTile(provider, z, bytes, bmp))
                    {
                        AddToMemoryCache(key, bmp);
                        SaveToDiskQuietly(diskPath, bytes);
                        onDownloaded?.Invoke();
                    }
                    else
                    {
                        MissingTiles[key] = 1;
                        onDownloaded?.Invoke();
                    }
                }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound || ex.StatusCode == System.Net.HttpStatusCode.BadRequest)
                {
                    MissingTiles[key] = 1;
                    onDownloaded?.Invoke();
                }
                catch { }
                finally
                {
                    DownloadGate.Release();
                    InFlight.TryRemove(key, out _);
                }
            });
        }

        return null;
    }

    public static BitmapImage? GetTileForPrint(SatelliteMapProvider provider, int z, int x, int y)
    {
        int maxTile = 1 << z;
        if (z < 0 || y < 0 || y >= maxTile) return null;
        x = ((x % maxTile) + maxTile) % maxTile;

        string key = GetCacheKey(provider, z, x, y);
        if (MissingTiles.ContainsKey(key)) return null;
        if (MemoryCache.TryGetValue(key, out var cached))
            return cached;

        string diskPath = GetDiskPath(provider, z, x, y);
        if (File.Exists(diskPath))
        {
            var diskBytes = SafeReadAllBytes(diskPath);
            var fromDisk = LoadBitmapFromBytes(diskBytes);
            if (fromDisk != null && diskBytes != null && !IsEsriNoDataTile(provider, z, diskBytes, fromDisk))
            {
                AddToMemoryCache(key, fromDisk);
                return fromDisk;
            }
        }

        string url = BuildTileUrl(provider, z, x, y);
        if (string.IsNullOrWhiteSpace(url)) return null;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            byte[] bytes = Http.GetByteArrayAsync(url, cts.Token).GetAwaiter().GetResult();
            var bmp = LoadBitmapFromBytes(bytes);
            if (bmp != null && !IsEsriNoDataTile(provider, z, bytes, bmp))
            {
                AddToMemoryCache(key, bmp);
                SaveToDiskQuietly(diskPath, bytes);
                return bmp;
            }
            MissingTiles[key] = 1;
        }
        catch { }

        return null;
    }

    #region دانلود آفلاین نقشه ماهواره‌ای برای محدوده انتخابی (نسخه 1.6.0)

    public static int EstimateAreaTileCount(double minLat, double maxLat, double minLon, double maxLon, int minZoom, int maxZoom)
    {
        int total = 0;
        for (int z = minZoom; z <= maxZoom; z++)
        {
            var (x1, y1) = LatLonToTileXY(maxLat, minLon, z);
            var (x2, y2) = LatLonToTileXY(minLat, maxLon, z);
            int w = Math.Abs(x2 - x1) + 1;
            int h = Math.Abs(y2 - y1) + 1;
            total += w * h;
        }
        return total;
    }

    public static async Task<(int downloaded, int skipped, int failed)> DownloadAreaTilesAsync(
        SatelliteMapProvider provider,
        double minLat, double maxLat, double minLon, double maxLon,
        int minZoom, int maxZoom,
        IProgress<(int done, int total, int downloaded, int skipped)>? progress,
        CancellationToken ct)
    {
        int cappedMaxZ = Math.Min(maxZoom, GetMaxZoom(provider));
        var jobs = new List<(int z, int x, int y)>();

        for (int z = minZoom; z <= cappedMaxZ; z++)
        {
            var (x1, y1) = LatLonToTileXY(maxLat, minLon, z);
            var (x2, y2) = LatLonToTileXY(minLat, maxLon, z);
            int sx = Math.Min(x1, x2), ex = Math.Max(x1, x2);
            int sy = Math.Min(y1, y2), ey = Math.Max(y1, y2);
            for (int x = sx; x <= ex; x++)
                for (int y = sy; y <= ey; y++)
                    jobs.Add((z, x, y));
        }

        int total = jobs.Count;
        int done = 0, downloaded = 0, skipped = 0, failed = 0;

        using var gate = new SemaphoreSlim(6, 6);
        var tasks = jobs.Select(async job =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                string diskPath = GetDiskPath(provider, job.z, job.x, job.y);
                if (File.Exists(diskPath))
                {
                    Interlocked.Increment(ref skipped);
                }
                else
                {
                    string url = BuildTileUrl(provider, job.z, job.x, job.y);
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        byte[] bytes = await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
                        if (bytes.Length > 64)
                        {
                            SaveToDiskQuietly(diskPath, bytes);
                            Interlocked.Increment(ref downloaded);
                        }
                        else Interlocked.Increment(ref failed);
                    }
                    else Interlocked.Increment(ref failed);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { Interlocked.Increment(ref failed); }
            finally
            {
                int d = Interlocked.Increment(ref done);
                progress?.Report((d, total, Volatile.Read(ref downloaded), Volatile.Read(ref skipped)));
                gate.Release();
            }
        });

        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch (OperationCanceledException) { }

        return (downloaded, skipped, failed);
    }

    #endregion

    public static long GetDiskCacheSizeBytes()
    {
        try
        {
            if (!Directory.Exists(TileCacheRoot)) return 0;
            return Directory.EnumerateFiles(TileCacheRoot, "*", SearchOption.AllDirectories)
                .Sum(f => new FileInfo(f).Length);
        }
        catch { return 0; }
    }

    public static void ClearCache()
    {
        MemoryCache.Clear();
        MissingTiles.Clear();
        try
        {
            if (Directory.Exists(TileCacheRoot))
                Directory.Delete(TileCacheRoot, recursive: true);
            Directory.CreateDirectory(TileCacheRoot);
        }
        catch { }
    }

    private static void AddToMemoryCache(string key, BitmapImage bmp)
    {
        if (MemoryCache.Count >= MaxMemoryTiles)
        {
            foreach (var oldKey in MemoryCache.Keys.Take(150))
                MemoryCache.TryRemove(oldKey, out _);
        }
        MemoryCache[key] = bmp;
    }

    private static BitmapImage? LoadBitmapFromBytes(byte[]? bytes)
    {
        if (bytes == null || bytes.Length < 64) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private static byte[]? SafeReadAllBytes(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch { return null; }
    }

    private static void SaveToDiskQuietly(string path, byte[] bytes)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, bytes);
        }
        catch { }
    }

    /// <summary>دریافت مستقیم تایل یک سال مشخص از آرشیو تاریخی Esri Wayback برای اسلایدر مقایسه زمانی (نسخه 1.7.0)</summary>
    public static BitmapImage? TryGetWaybackTile(string releaseId, int z, int x, int y, Action? onDownloaded = null)
    {
        if (string.IsNullOrWhiteSpace(releaseId)) releaseId = "13161";
        int maxTile = 1 << z;
        if (z < 0 || y < 0 || y >= maxTile) return null;
        x = ((x % maxTile) + maxTile) % maxTile;

        string key = $"TemporalWB_{releaseId}_{z}_{x}_{y}";
        if (MissingTiles.ContainsKey(key)) return null;
        if (MemoryCache.TryGetValue(key, out var cached)) return cached;

        string diskPath = Path.Combine(TileCacheRoot, $"EsriWayback_{releaseId}", z.ToString(), $"{x}_{y}.tile");
        if (File.Exists(diskPath))
        {
            var diskBytes = SafeReadAllBytes(diskPath);
            var fromDisk = LoadBitmapFromBytes(diskBytes);
            if (fromDisk != null && diskBytes != null)
            {
                if (IsEsriNoDataTile(SatelliteMapProvider.EsriWayback, z, diskBytes, fromDisk))
                {
                    MissingTiles[key] = 1;
                    try { File.Delete(diskPath); } catch { }
                    return null;
                }
                AddToMemoryCache(key, fromDisk);
                return fromDisk;
            }
        }

        string url = $"https://wayback.maptiles.arcgis.com/arcgis/rest/services/World_Imagery/WMTS/1.0.0/default028mm/MapServer/tile/{releaseId}/{z}/{y}/{x}";
        if (InFlight.TryAdd(key, 1))
        {
            _ = Task.Run(async () =>
            {
                await DownloadGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    byte[] bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
                    var bmp = LoadBitmapFromBytes(bytes);
                    if (bmp != null && !IsEsriNoDataTile(SatelliteMapProvider.EsriWayback, z, bytes, bmp))
                    {
                        AddToMemoryCache(key, bmp);
                        SaveToDiskQuietly(diskPath, bytes);
                        onDownloaded?.Invoke();
                    }
                    else
                    {
                        MissingTiles[key] = 1;
                        onDownloaded?.Invoke();
                    }
                }
                catch { MissingTiles[key] = 1; }
                finally
                {
                    DownloadGate.Release();
                    InFlight.TryRemove(key, out _);
                }
            });
        }
        return null;
    }
}
