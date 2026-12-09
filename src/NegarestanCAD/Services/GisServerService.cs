using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// سرویس اتصال به سرورهای GIS سازمانی (WMS / WFS / ArcGIS REST)،
/// همگام‌سازی پایگاه داده مشترک تیمی (.ngdb) و تولید اسکریپت مستقیم PostGIS (.sql)
/// </summary>
public static class GisServerService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(18) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("NegarestanCAD/1.7 (Municipal GIS Client)");
        return c;
    }

    #region WMS GetMap Overlay

    public static string BuildWmsGetMapUrl(GisServerConnection conn, double minLon, double minLat, double maxLon, double maxLat, int widthPx, int heightPx)
    {
        if (string.IsNullOrWhiteSpace(conn.BaseUrl)) return string.Empty;
        string sep = conn.BaseUrl.Contains('?') ? "&" : "?";
        string bbox = string.Format(CultureInfo.InvariantCulture, "{0:F7},{1:F7},{2:F7},{3:F7}", minLon, minLat, maxLon, maxLat);
        string url = $"{conn.BaseUrl.Trim()}{sep}SERVICE=WMS&VERSION=1.1.1&REQUEST=GetMap" +
                     $"&LAYERS={Uri.EscapeDataString(conn.LayerName ?? string.Empty)}" +
                     $"&STYLES=&SRS=EPSG:4326&BBOX={bbox}&WIDTH={Math.Clamp(widthPx, 64, 2048)}&HEIGHT={Math.Clamp(heightPx, 64, 2048)}" +
                     "&FORMAT=image/png&TRANSPARENT=TRUE";
        if (!string.IsNullOrWhiteSpace(conn.ApiKeyOrToken))
            url += $"&token={Uri.EscapeDataString(conn.ApiKeyOrToken.Trim())}";
        return url;
    }

    public static async Task<BitmapImage?> FetchWmsOverlayAsync(
        GisServerConnection conn,
        double minLon, double minLat, double maxLon, double maxLat,
        int widthPx, int heightPx,
        CancellationToken ct = default)
    {
        string url = BuildWmsGetMapUrl(conn, minLon, minLat, maxLon, maxLat, widthPx, heightPx);
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            byte[] bytes = await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
            if (bytes.Length < 64) return null;
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    #endregion

    #region WFS & ArcGIS REST Feature Fetch

    public static async Task<List<SurveyFeature>> FetchVectorFeaturesAsync(
        GisServerConnection conn,
        int utmZone,
        bool isNorthern,
        (double minLat, double maxLat, double minLon, double maxLon)? bbox = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(conn.BaseUrl))
            throw new InvalidOperationException("آدرس سرور GIS وارد نشده است.");

        string url;
        string sep = conn.BaseUrl.Contains('?') ? "&" : "?";

        if (conn.ServerType == GisServerType.Wfs)
        {
            url = $"{conn.BaseUrl.Trim()}{sep}service=WFS&version=2.0.0&request=GetFeature" +
                  $"&typeNames={Uri.EscapeDataString(conn.LayerName ?? string.Empty)}" +
                  "&outputFormat=application/json&srsName=EPSG:4326&count=500";
            if (bbox.HasValue)
            {
                var b = bbox.Value;
                url += string.Format(CultureInfo.InvariantCulture, "&bbox={0:F6},{1:F6},{2:F6},{3:F6},EPSG:4326",
                    b.minLon, b.minLat, b.maxLon, b.maxLat);
            }
        }
        else if (conn.ServerType == GisServerType.ArcGisRest)
        {
            string baseClean = conn.BaseUrl.Trim().TrimEnd('/');
            if (!baseClean.EndsWith("/query", StringComparison.OrdinalIgnoreCase))
                baseClean += "/query";
            url = $"{baseClean}?where=1%3D1&outFields=*&outSR=4326&f=geojson&resultRecordCount=500";
            if (bbox.HasValue)
            {
                var b = bbox.Value;
                string geom = string.Format(CultureInfo.InvariantCulture, "{0:F6},{1:F6},{2:F6},{3:F6}",
                    b.minLon, b.minLat, b.maxLon, b.maxLat);
                url += $"&geometry={Uri.EscapeDataString(geom)}&geometryType=esriGeometryEnvelope&inSR=4326&spatialRel=esriSpatialRelIntersects";
            }
            if (!string.IsNullOrWhiteSpace(conn.ApiKeyOrToken))
                url += $"&token={Uri.EscapeDataString(conn.ApiKeyOrToken.Trim())}";
        }
        else
        {
            throw new InvalidOperationException("برای دریافت عوارض برداری نوع سرور باید WFS یا ArcGIS REST باشد.");
        }

        string json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
        var features = GisExchangeService.ImportGeoJsonFromString(json, utmZone, isNorthern);
        foreach (var f in features)
        {
            GeometryCalculator.ReindexAndRelabel(f.Points);
            f.Metrics = GeometryCalculator.CalculateMetrics(f.Points, f.IsClosedPolygon);
            f.UpdateBounds();
        }
        return features;
    }

    #endregion

    #region پایگاه داده مشترک تیمی (.ngdb) و خروجی PostGIS (.sql)

    public sealed class SharedTeamDatabase
    {
        public string FormatVersion { get; set; } = "1.7";
        public DateTime LastSyncedUtc { get; set; } = DateTime.UtcNow;
        public string LastUpdatedByMachine { get; set; } = Environment.MachineName;
        public List<SurveyFeature> Features { get; set; } = new();
    }

    /// <summary>همگام‌سازی دوطرفه و ایمن با فایل پایگاه داده مشترک روی شبکه داخلی (.ngdb)</summary>
    public static (List<SurveyFeature> merged, int addedFromRemote, int pushedToRemote) SyncSharedDatabase(
        string dbPath,
        IReadOnlyList<SurveyFeature> localFeatures)
    {
        var opts = new JsonSerializerOptions { WriteIndented = true, PropertyNameCaseInsensitive = true };
        var remoteMap = new Dictionary<string, SurveyFeature>(StringComparer.OrdinalIgnoreCase);

        if (File.Exists(dbPath))
        {
            try
            {
                string raw = File.ReadAllText(dbPath, Encoding.UTF8);
                var db = JsonSerializer.Deserialize<SharedTeamDatabase>(raw, opts);
                if (db?.Features != null)
                {
                    foreach (var rf in db.Features)
                    {
                        if (!string.IsNullOrWhiteSpace(rf.Id))
                            remoteMap[rf.Id] = rf;
                    }
                }
            }
            catch { }
        }

        var localIds = new HashSet<string>(localFeatures.Select(f => f.Id), StringComparer.OrdinalIgnoreCase);
        int addedFromRemote = 0;
        int pushedToRemote = 0;

        var merged = new List<SurveyFeature>();
        foreach (var lf in localFeatures)
        {
            if (lf.Points.Count == 0) continue;
            if (!remoteMap.ContainsKey(lf.Id)) pushedToRemote++;
            remoteMap[lf.Id] = lf;
            merged.Add(lf);
        }

        foreach (var kv in remoteMap)
        {
            if (!localIds.Contains(kv.Key) && kv.Value.Points.Count > 0)
            {
                GeometryCalculator.ReindexAndRelabel(kv.Value.Points);
                kv.Value.Metrics = GeometryCalculator.CalculateMetrics(kv.Value.Points, kv.Value.IsClosedPolygon);
                kv.Value.UpdateBounds();
                merged.Add(kv.Value);
                addedFromRemote++;
            }
        }

        string? dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var outDb = new SharedTeamDatabase
        {
            LastSyncedUtc = DateTime.UtcNow,
            LastUpdatedByMachine = Environment.MachineName,
            Features = merged
        };

        string tmp = dbPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(outDb, opts), Encoding.UTF8);
        File.Move(tmp, dbPath, overwrite: true);

        return (merged, addedFromRemote, pushedToRemote);
    }

    /// <summary>تولید اسکریپت SQL استاندارد PostGIS (EPSG:4326) برای ورود یک‌کلیکی به PostgreSQL/PostGIS</summary>
    public static void ExportPostGisSql(string sqlPath, IReadOnlyList<SurveyFeature> features, string tableName = "negarestan_parcels", bool useGround = true)
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- اسکریپت استاندارد PostGIS تولیدشده توسط نگارستان کَد v1.7.0 (شهرداری بریس)");
        sb.AppendLine($"CREATE TABLE IF NOT EXISTS {tableName} (");
        sb.AppendLine("    id VARCHAR(64) PRIMARY KEY,");
        sb.AppendLine("    name TEXT,");
        sb.AppendLine("    owner_name TEXT,");
        sb.AppendLine("    phone TEXT,");
        sb.AppendLine("    parcel_no TEXT,");
        sb.AppendLine("    land_use TEXT,");
        sb.AppendLine("    group_name TEXT,");
        sb.AppendLine("    case_status TEXT,");
        sb.AppendLine("    address TEXT,");
        sb.AppendLine("    area_m2 DOUBLE PRECISION,");
        sb.AppendLine("    perimeter_m DOUBLE PRECISION,");
        sb.AppendLine("    geom GEOMETRY(Geometry, 4326)");
        sb.AppendLine(");");
        sb.AppendLine();

        foreach (var f in features)
        {
            if (f.Points.Count == 0) continue;
            string wkt;
            if (f.IsClosedPolygon && f.Points.Count >= 3)
            {
                var ring = f.Points.Concat(new[] { f.Points[0] })
                    .Select(p => string.Format(CultureInfo.InvariantCulture, "{0:F7} {1:F7}", p.Longitude, p.Latitude));
                wkt = $"POLYGON(({string.Join(", ", ring)}))";
            }
            else if (f.Points.Count >= 2)
            {
                var line = f.Points.Select(p => string.Format(CultureInfo.InvariantCulture, "{0:F7} {1:F7}", p.Longitude, p.Latitude));
                wkt = $"LINESTRING({string.Join(", ", line)})";
            }
            else
            {
                wkt = string.Format(CultureInfo.InvariantCulture, "POINT({0:F7} {1:F7})", f.Points[0].Longitude, f.Points[0].Latitude);
            }

            double area = useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters;
            double perim = useGround ? f.Metrics.GroundPerimeterMeters : f.Metrics.PlanarPerimeterMeters;

            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "INSERT INTO {0} (id, name, owner_name, phone, parcel_no, land_use, group_name, case_status, address, area_m2, perimeter_m, geom) VALUES ('{1}', '{2}', '{3}', '{4}', '{5}', '{6}', '{7}', '{8}', '{9}', {10:F2}, {11:F2}, ST_GeomFromText('{12}', 4326)) ON CONFLICT (id) DO UPDATE SET name=EXCLUDED.name, owner_name=EXCLUDED.owner_name, area_m2=EXCLUDED.area_m2, geom=EXCLUDED.geom;",
                tableName,
                SqlEsc(f.Id), SqlEsc(f.Name), SqlEsc(f.EffectiveOwnerName), SqlEsc(f.PhoneNumber),
                SqlEsc(f.ParcelNumber), SqlEsc(f.LandUse), SqlEsc(f.GroupName), SqlEsc(f.CaseStatus),
                SqlEsc(f.Address), area, perim, wkt));
        }

        File.WriteAllText(sqlPath, sb.ToString(), new UTF8Encoding(true));
    }

    private static string SqlEsc(string? s) => (s ?? string.Empty).Replace("'", "''").Replace("\r", " ").Replace("\n", " ");

    #endregion
}
