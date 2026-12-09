using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

public sealed record ElevationPointResult(
    string Label,
    double DistanceFromStartMeters,
    double Latitude,
    double Longitude,
    double ElevationMeters);

public sealed record TerrainSlopeSummary(
    List<ElevationPointResult> Samples,
    double MinElevationMeters,
    double MaxElevationMeters,
    double AverageSlopePercent,
    double MaxSlopePercent,
    string FlowDirectionText,
    bool UsedOnlineDem);

/// <summary>
/// سرویس استخراج ارتفاع (DEM / SRTM)، محاسبه شیب زمین، جهت جریان آب‌های سطحی و پروفیل طولی
/// با استفاده از سرویس رایگان Open-Meteo Elevation API و کش حافظه
/// </summary>
public static class ElevationService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly ConcurrentDictionary<string, double> ElevCache = new();

    public static async Task<TerrainSlopeSummary> AnalyzeFeatureTerrainAsync(SurveyFeature feature, CancellationToken ct = default)
    {
        var sampleCoords = new List<(string Label, double Dist, double Lat, double Lon)>();
        if (feature.Points.Count == 0)
            return new TerrainSlopeSummary(new List<ElevationPointResult>(), 0, 0, 0, 0, "نامشخص", false);

        double cumDist = 0;
        for (int i = 0; i < feature.Points.Count; i++)
        {
            var p = feature.Points[i];
            if (i > 0)
            {
                var prev = feature.Points[i - 1];
                cumDist += Math.Sqrt((p.Easting - prev.Easting) * (p.Easting - prev.Easting) +
                                     (p.Northing - prev.Northing) * (p.Northing - prev.Northing));
            }
            sampleCoords.Add((p.Label, cumDist, p.Latitude, p.Longitude));

            // نمونه‌برداری میانی برای پروفیل نرم‌تر روی اضلاع بلند
            if (i + 1 < feature.Points.Count)
            {
                var nxt = feature.Points[i + 1];
                double segLen = Math.Sqrt((nxt.Easting - p.Easting) * (nxt.Easting - p.Easting) +
                                          (nxt.Northing - p.Northing) * (nxt.Northing - p.Northing));
                int subs = Math.Clamp((int)(segLen / 25.0), 0, 4);
                for (int s = 1; s <= subs; s++)
                {
                    double t = (double)s / (subs + 1);
                    sampleCoords.Add(("", cumDist + segLen * t,
                        p.Latitude + (nxt.Latitude - p.Latitude) * t,
                        p.Longitude + (nxt.Longitude - p.Longitude) * t));
                }
            }
        }

        var (elevations, onlineOk) = await FetchElevationsAsync(sampleCoords.Select(c => (c.Lat, c.Lon)).ToList(), ct);

        var results = new List<ElevationPointResult>(sampleCoords.Count);
        for (int i = 0; i < sampleCoords.Count; i++)
        {
            var c = sampleCoords[i];
            results.Add(new ElevationPointResult(c.Label, c.Dist, c.Lat, c.Lon, elevations[i]));
        }

        double minZ = results.Min(r => r.ElevationMeters);
        double maxZ = results.Max(r => r.ElevationMeters);
        double maxSlope = 0, sumSlope = 0;
        int slopeCount = 0;

        for (int i = 1; i < results.Count; i++)
        {
            double dDist = results[i].DistanceFromStartMeters - results[i - 1].DistanceFromStartMeters;
            if (dDist > 0.1)
            {
                double sl = Math.Abs(results[i].ElevationMeters - results[i - 1].ElevationMeters) / dDist * 100.0;
                if (sl > maxSlope) maxSlope = sl;
                sumSlope += sl;
                slopeCount++;
            }
        }

        double avgSlope = slopeCount > 0 ? sumSlope / slopeCount : 0;

        // محاسبه جهت جریان آب‌های سطحی (از بالاترین نقطه به سمت پایین‌ترین نقطه)
        var hiPt = results.OrderByDescending(r => r.ElevationMeters).First();
        var loPt = results.OrderBy(r => r.ElevationMeters).First();
        string flowDir = ComputeFlowDirectionPersian(hiPt.Latitude, hiPt.Longitude, loPt.Latitude, loPt.Longitude, maxZ - minZ);

        return new TerrainSlopeSummary(results, minZ, maxZ, avgSlope, maxSlope, flowDir, onlineOk);
    }

    private static async Task<(double[] Elevations, bool OnlineOk)> FetchElevationsAsync(
        IReadOnlyList<(double Lat, double Lon)> coords,
        CancellationToken ct)
    {
        var output = new double[coords.Count];
        var missingIndices = new List<int>();

        for (int i = 0; i < coords.Count; i++)
        {
            string key = string.Format(CultureInfo.InvariantCulture, "{0:F5},{1:F5}", coords[i].Lat, coords[i].Lon);
            if (ElevCache.TryGetValue(key, out double z))
                output[i] = z;
            else
                missingIndices.Add(i);
        }

        if (missingIndices.Count == 0)
            return (output, true);

        try
        {
            // Open-Meteo Elevation API (رایگان، سریع، بدون نیاز به API Key، تا 100 نقطه در هر درخواست)
            string lats = string.Join(",", missingIndices.Select(i => coords[i].Lat.ToString("F6", CultureInfo.InvariantCulture)));
            string lons = string.Join(",", missingIndices.Select(i => coords[i].Lon.ToString("F6", CultureInfo.InvariantCulture)));
            string url = $"https://api.open-meteo.com/v1/elevation?latitude={lats}&longitude={lons}";

            string json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("elevation", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                int k = 0;
                foreach (var el in arr.EnumerateArray())
                {
                    if (k >= missingIndices.Count) break;
                    int idx = missingIndices[k++];
                    double val = el.GetDouble();
                    output[idx] = val;
                    string key = string.Format(CultureInfo.InvariantCulture, "{0:F5},{1:F5}", coords[idx].Lat, coords[idx].Lon);
                    ElevCache[key] = val;
                }
                return (output, true);
            }
        }
        catch { }

        return (output, false);
    }

    private static string ComputeFlowDirectionPersian(double lat1, double lon1, double lat2, double lon2, double dZ)
    {
        if (Math.Abs(dZ) < 0.15) return "تخت / بدون شیب محسوس";
        double dLat = lat2 - lat1;
        double dLon = lon2 - lon1;
        double az = (Math.Atan2(dLon, dLat) * 180.0 / Math.PI + 360.0) % 360.0;
        string dir = az switch
        {
            >= 337.5 or < 22.5 => "به سمت شمال (N)",
            >= 22.5 and < 67.5 => "به سمت شمال‌شرق (NE)",
            >= 67.5 and < 112.5 => "به سمت شرق (E)",
            >= 112.5 and < 157.5 => "به سمت جنوب‌شرق (SE)",
            >= 157.5 and < 202.5 => "به سمت جنوب (S)",
            >= 202.5 and < 247.5 => "به سمت جنوب‌غرب (SW)",
            >= 247.5 and < 292.5 => "به سمت غرب (W)",
            _ => "به سمت شمال‌غرب (NW)"
        };
        return $"{dir} (اختلاف ارتفاع {dZ:F1} متر)";
    }
}
