using System.Globalization;
using System.Text;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

public class DwgParcelMatchCandidate
{
    public string SourceLayer { get; set; } = string.Empty;
    public List<WorldPoint> Vertices { get; set; } = new();
    public double AreaSqMeters { get; set; }
    public double DistanceToPointMeters { get; set; }
    public bool ContainsPoint { get; set; }
    public double MatchScorePercent { get; set; }
    public string EdgeSummary { get; set; } = string.Empty;

    public string DisplayLine =>
        $"تطابق {MatchScorePercent:F0}% | مساحت {AreaSqMeters:F1} m² | {Vertices.Count} گوشه | لایه: {SourceLayer}" +
        (ContainsPoint ? " (شامل نقطه)" : $" (فاصله {DistanceToPointMeters:F1}m)");
}

/// <summary>
/// سرویس جانمایی سند تک‌برگ (پارس کد ۲۳ رقمی جام، تطبیق هوشمند با قطعات DWG و ساخت چهارضلعی/پنج‌ضلعی فرضی با چرخش و جابه‌جایی)
/// </summary>
public static class JamDeedPlacementService
{
    /// <summary>تبدیل ارقام فارسی/عربی به انگلیسی و حذف فاصله و خط تیره</summary>
    public static string NormalizeDigits(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (c >= '۰' && c <= '۹') sb.Append((char)('0' + (c - '۰')));
            else if (c >= '٠' && c <= '٩') sb.Append((char)('0' + (c - '٠')));
            else if (char.IsDigit(c)) sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// استخراج مختصات UTM و زون از شناسه ملی جغرافیایی املاک و مستغلات (کد جام ۲۳ رقمی یا ۱۵ رقمی)
    /// ساختار استاندارد ایران: ۶ رقم اول = Easting (X)، ۷ رقم بعدی = Northing (Y)، ۲ رقم بعدی = Zone (مثلاً 41)
    /// </summary>
    public static bool TryParseJamCode(string? rawCode, out double easting, out double northing, out int zone, out string error)
    {
        easting = 0;
        northing = 0;
        zone = 41;
        error = string.Empty;

        string digits = NormalizeDigits(rawCode);
        if (digits.Length < 15)
        {
            error = $"کد جام باید حداقل ۱۵ رقم (معمولاً ۲۳ رقم) باشد. تعداد ارقام واردشده: {digits.Length}";
            return false;
        }

        string xStr = digits.Substring(0, 6);
        string yStr = digits.Substring(6, 7);
        string zStr = digits.Substring(13, 2);

        if (!double.TryParse(xStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out easting) ||
            !double.TryParse(yStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out northing) ||
            !int.TryParse(zStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out zone))
        {
            error = "ساختار عددی کد جام نامعتبر است.";
            return false;
        }

        if (easting < 100000 || easting > 900000 || northing < 1000000 || northing > 6000000 || zone < 1 || zone > 60)
        {
            error = $"مقادیر استخراج‌شده (X={easting:F0}, Y={northing:F0}, Zone={zone}) در بازه معتبر UTM نیستند.";
            return false;
        }

        return true;
    }

    /// <summary>تولید کد جام ۲۳ رقمی استاندارد از مختصات UTM</summary>
    public static string BuildJamCode(double easting, double northing, int zone, string suffix = "00000000")
    {
        int x = Math.Clamp((int)Math.Round(easting), 100000, 999999);
        int y = Math.Clamp((int)Math.Round(northing), 1000000, 9999999);
        int z = Math.Clamp(zone, 1, 60);
        string cleanSuffix = NormalizeDigits(suffix).PadRight(8, '0')[..8];
        return $"{x:D6}{y:D7}{z:D2}{cleanSuffix}";
    }

    /// <summary>
    /// حالت اول: جستجوی هوشمند قطعات بسته داخل فایل DWG در اطراف نقطه UTM سند تک‌برگ
    /// و امتیازدهی بر اساس قرارگیری نقطه داخل قطعه، مساحت سند و طول اضلاع
    /// </summary>
    public static List<DwgParcelMatchCandidate> FindMatchingDwgParcels(
        CadRenderModel? cad,
        double centerX,
        double centerY,
        double? deedAreaSqMeters,
        IReadOnlyList<double> deedSides,
        double searchRadiusMeters = 25.0)
    {
        var results = new List<DwgParcelMatchCandidate>();
        if (cad == null) return results;

        var rawLoops = new List<(string Layer, List<WorldPoint> Pts)>();

        foreach (var poly in cad.Polylines)
        {
            if (poly.Points.Count < 3) continue;
            bool isClosed = poly.IsClosed || Distance(poly.Points[0], poly.Points[^1]) < 0.25;
            if (!isClosed) continue;
            if (centerX < poly.MinX - searchRadiusMeters || centerX > poly.MaxX + searchRadiusMeters ||
                centerY < poly.MinY - searchRadiusMeters || centerY > poly.MaxY + searchRadiusMeters)
                continue;
            rawLoops.Add((poly.LayerName, CleanLoop(poly.Points)));
        }

        foreach (var hatch in cad.Hatches)
        {
            if (centerX < hatch.MinX - searchRadiusMeters || centerX > hatch.MaxX + searchRadiusMeters ||
                centerY < hatch.MinY - searchRadiusMeters || centerY > hatch.MaxY + searchRadiusMeters)
                continue;
            foreach (var loop in hatch.Loops)
            {
                if (loop.Count >= 3)
                    rawLoops.Add((hatch.LayerName, CleanLoop(loop)));
            }
        }

        var seenKeys = new HashSet<string>();
        var sortedDeedSides = deedSides.Where(s => s > 0.1).OrderBy(s => s).ToList();

        foreach (var (layer, pts) in rawLoops)
        {
            if (pts.Count < 3 || pts.Count > 24) continue;
            double area = Math.Abs(GeometryAnalysisService.SignedArea(pts));
            if (area < 10.0 || area > 500000.0) continue;

            var centroid = ComputeCentroid(pts);
            string key = $"{Math.Round(centroid.X, 1)}_{Math.Round(centroid.Y, 1)}_{Math.Round(area, 1)}";
            if (!seenKeys.Add(key)) continue;

            bool contains = GeometryAnalysisService.PointInWorldPolygon(centerX, centerY, pts);
            double dist = Distance(centroid, new WorldPoint(centerX, centerY));
            if (!contains && dist > searchRadiusMeters) continue;

            double score = 0;
            score += contains ? 45.0 : Math.Max(0, 30.0 * (1.0 - dist / searchRadiusMeters));

            if (deedAreaSqMeters.HasValue && deedAreaSqMeters.Value > 1.0)
            {
                double relDiff = Math.Abs(area - deedAreaSqMeters.Value) / deedAreaSqMeters.Value;
                score += Math.Max(0, 35.0 * (1.0 - relDiff * 3.0));
            }
            else
            {
                score += 20.0;
            }

            var edges = ComputeEdgeLengths(pts);
            if (sortedDeedSides.Count >= 3)
            {
                var sortedEdges = edges.OrderBy(e => e).ToList();
                int countDiff = Math.Abs(sortedEdges.Count - sortedDeedSides.Count);
                if (countDiff == 0)
                {
                    double avgRel = 0;
                    for (int i = 0; i < sortedEdges.Count; i++)
                        avgRel += Math.Abs(sortedEdges[i] - sortedDeedSides[i]) / Math.Max(0.5, sortedDeedSides[i]);
                    avgRel /= sortedEdges.Count;
                    score += Math.Max(0, 20.0 * (1.0 - avgRel * 2.5));
                }
                else if (countDiff == 1)
                {
                    score += 6.0;
                }
            }
            else
            {
                score += 10.0;
            }

            results.Add(new DwgParcelMatchCandidate
            {
                SourceLayer = layer,
                Vertices = pts,
                AreaSqMeters = area,
                DistanceToPointMeters = dist,
                ContainsPoint = contains,
                MatchScorePercent = Math.Clamp(score, 1, 100),
                EdgeSummary = string.Join(" × ", edges.Take(6).Select(e => e.ToString("F2", CultureInfo.InvariantCulture)))
            });
        }

        return results
            .OrderByDescending(r => r.MatchScorePercent)
            .ThenBy(r => r.DistanceToPointMeters)
            .Take(12)
            .ToList();
    }

    /// <summary>
    /// تشخیص زاویه چرخش نزدیک‌ترین خط معبر یا پلاک در فایل DWG برای هم‌ترازسازی تک‌کلیکی ملک فرضی
    /// </summary>
    public static double? DetectNearestDwgAzimuthDeg(CadRenderModel? cad, double centerX, double centerY, double searchRadius = 40.0)
    {
        if (cad == null) return null;
        double bestDist = double.PositiveInfinity;
        double bestAngle = 0;
        bool found = false;

        foreach (var poly in cad.Polylines)
        {
            if (poly.Points.Count < 2) continue;
            if (centerX < poly.MinX - searchRadius || centerX > poly.MaxX + searchRadius ||
                centerY < poly.MinY - searchRadius || centerY > poly.MaxY + searchRadius)
                continue;

            int count = poly.IsClosed ? poly.Points.Count : poly.Points.Count - 1;
            for (int i = 0; i < count; i++)
            {
                var a = poly.Points[i];
                var b = poly.Points[(i + 1) % poly.Points.Count];
                double len = Distance(a, b);
                if (len < 2.0) continue;

                double d = PointToSegmentDistance(centerX, centerY, a.X, a.Y, b.X, b.Y);
                if (d < bestDist && d <= searchRadius)
                {
                    bestDist = d;
                    // زاویه ضلع نسبت به محور X شرق (ساعتگرد به سمت شمال برای مطابقت با اسلایدر)
                    double dx = b.X - a.X;
                    double dy = b.Y - a.Y;
                    double deg = Math.Atan2(-dy, dx) * 180.0 / Math.PI;
                    // نرمال‌سازی به [-90, 90] تا کمترین چرخش ممکن اعمال شود
                    while (deg > 90) deg -= 180;
                    while (deg < -90) deg += 180;
                    bestAngle = deg;
                    found = true;
                }
            }
        }

        return found ? Math.Round(bestAngle, 1) : null;
    }

    /// <summary>
    /// حالت دوم: ساخت چهارضلعی فرضی از روی طول ۴ ضلع (شمال، شرق، جنوب، غرب) و مساحت اختیاری سند،
    /// با مرکزیت نقطه UTM و قابلیت چرخش و جابه‌جایی دقیق
    /// </summary>
    public static List<WorldPoint> BuildHypotheticalQuad(
        double centerX,
        double centerY,
        double northLen,
        double eastLen,
        double southLen,
        double westLen,
        double? targetAreaSqMeters,
        double rotationClockwiseDeg = 0.0,
        double offsetX = 0.0,
        double offsetY = 0.0)
    {
        northLen = Math.Max(0.5, northLen);
        eastLen = Math.Max(0.5, eastLen);
        southLen = Math.Max(0.5, southLen);
        westLen = Math.Max(0.5, westLen);

        // ضلع جنوب = s (پایین از چپ به راست)، غرب = w (چپ به بالا)، شمال = n، شرق = e
        // جستجو روی زاویه گوشه جنوب‌غربی alpha بین 25 تا 155 درجه تا چهارضلعی بسته شود و بیشترین تطابق با مساحت سند داشته باشد
        double bestAlpha = Math.PI / 2.0;
        double bestErr = double.PositiveInfinity;
        List<WorldPoint>? bestLocal = null;

        for (int step = 0; step <= 260; step++)
        {
            double alpha = (25.0 + step * 0.5) * Math.PI / 180.0;
            var pSW = new WorldPoint(0, 0);
            var pSE = new WorldPoint(southLen, 0);
            var pNW = new WorldPoint(westLen * Math.Cos(alpha), westLen * Math.Sin(alpha));

            // تقاطع دایره به مرکز pNW با شعاع northLen و دایره به مرکز pSE با شعاع eastLen
            double dx = pSE.X - pNW.X;
            double dy = pSE.Y - pNW.Y;
            double diag = Math.Sqrt(dx * dx + dy * dy);
            if (diag < 1e-6 || diag > northLen + eastLen - 1e-4 || diag < Math.Abs(northLen - eastLen) + 1e-4)
                continue;

            double a = (northLen * northLen - eastLen * eastLen + diag * diag) / (2.0 * diag);
            double hSq = northLen * northLen - a * a;
            if (hSq < 0) continue;
            double h = Math.Sqrt(hSq);

            double mx = pNW.X + a * dx / diag;
            double my = pNW.Y + a * dy / diag;

            // انتخاب نقطه تقاطع بالایی/شرقی (pNE)
            var cand1 = new WorldPoint(mx - h * dy / diag, my + h * dx / diag);
            var cand2 = new WorldPoint(mx + h * dy / diag, my - h * dx / diag);
            var pNE = cand1.Y >= cand2.Y ? cand1 : cand2;

            // ترتیب ساعتگرد از شمال‌غربی: A(NW) -> B(NE) -> C(SE) -> D(SW)
            var poly = new List<WorldPoint> { pNW, pNE, pSE, pSW };
            double area = Math.Abs(GeometryAnalysisService.SignedArea(poly));
            if (area < 0.5) continue;

            double err = targetAreaSqMeters.HasValue && targetAreaSqMeters.Value > 1.0
                ? Math.Abs(area - targetAreaSqMeters.Value) + Math.Abs(alpha - Math.PI / 2.0) * 0.15
                : Math.Abs(alpha - Math.PI / 2.0);

            if (err < bestErr)
            {
                bestErr = err;
                bestAlpha = alpha;
                bestLocal = poly;
            }
        }

        // اگر اضلاع نابرابری مثلثی را نقض کردند، مستطیل میانگین می‌سازیم
        if (bestLocal == null)
        {
            double w = (northLen + southLen) / 2.0;
            double h = (eastLen + westLen) / 2.0;
            bestLocal = new List<WorldPoint>
            {
                new(-w / 2.0, h / 2.0),
                new(w / 2.0, h / 2.0),
                new(w / 2.0, -h / 2.0),
                new(-w / 2.0, -h / 2.0)
            };
        }

        return PlaceAndRotate(bestLocal, centerX + offsetX, centerY + offsetY, rotationClockwiseDeg);
    }

    /// <summary>
    /// ساخت پنج‌ضلعی (یا چندضلعی n-گوشه) فرضی محاط در دایره با طول اضلاع دقیق سند،
    /// با مرکزیت نقطه UTM و قابلیت چرخش و جابه‌جایی
    /// </summary>
    public static List<WorldPoint> BuildHypotheticalPentagon(
        double centerX,
        double centerY,
        IReadOnlyList<double> sideLengths,
        double rotationClockwiseDeg = 0.0,
        double offsetX = 0.0,
        double offsetY = 0.0)
    {
        var sides = sideLengths.Where(s => s > 0.2).ToList();
        if (sides.Count < 3)
            return BuildHypotheticalQuad(centerX, centerY, 15, 20, 15, 20, null, rotationClockwiseDeg, offsetX, offsetY);
        if (sides.Count == 4)
            return BuildHypotheticalQuad(centerX, centerY, sides[0], sides[1], sides[2], sides[3], null, rotationClockwiseDeg, offsetX, offsetY);

        // پیدا کردن شعاع دایره محیطی R به طوری که sum(2 * asin(s_i / (2R))) == 2*PI
        double maxSide = sides.Max();
        double sumOthers = sides.Sum() - maxSide;
        if (maxSide >= sumOthers * 0.98)
            sides[sides.IndexOf(maxSide)] = sumOthers * 0.95;

        double low = sides.Max() / 2.0 + 1e-4;
        double high = sides.Sum() * 4.0;
        for (int iter = 0; iter < 80; iter++)
        {
            double mid = (low + high) / 2.0;
            double angleSum = 0;
            foreach (double s in sides)
                angleSum += 2.0 * Math.Asin(Math.Clamp(s / (2.0 * mid), -1.0, 1.0));

            if (angleSum > 2.0 * Math.PI) low = mid;
            else high = mid;
        }

        double R = (low + high) / 2.0;
        var local = new List<WorldPoint>(sides.Count);
        double curAngle = Math.PI / 2.0 + Math.Asin(Math.Clamp(sides[0] / (2.0 * R), -1.0, 1.0));

        // چیدمان ساعتگرد از شمال‌غربی
        for (int i = 0; i < sides.Count; i++)
        {
            local.Add(new WorldPoint(R * Math.Cos(curAngle), R * Math.Sin(curAngle)));
            double stepAngle = 2.0 * Math.Asin(Math.Clamp(sides[i] / (2.0 * R), -1.0, 1.0));
            curAngle -= stepAngle;
        }

        return PlaceAndRotate(local, centerX + offsetX, centerY + offsetY, rotationClockwiseDeg);
    }

    private static List<WorldPoint> PlaceAndRotate(List<WorldPoint> local, double targetX, double targetY, double rotationClockwiseDeg)
    {
        var c = ComputeCentroid(local);
        double rad = -rotationClockwiseDeg * Math.PI / 180.0; // ساعتگرد
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);

        var placed = new List<WorldPoint>(local.Count);
        foreach (var p in local)
        {
            double dx = p.X - c.X;
            double dy = p.Y - c.Y;
            double rx = dx * cos - dy * sin;
            double ry = dx * sin + dy * cos;
            placed.Add(new WorldPoint(Math.Round(targetX + rx, 3), Math.Round(targetY + ry, 3)));
        }
        return placed;
    }

    private static List<WorldPoint> CleanLoop(List<WorldPoint> pts)
    {
        var list = new List<WorldPoint>(pts.Count);
        foreach (var p in pts)
        {
            if (list.Count == 0 || Distance(list[^1], p) > 0.05)
                list.Add(p);
        }
        if (list.Count > 2 && Distance(list[0], list[^1]) < 0.05)
            list.RemoveAt(list.Count - 1);
        return list;
    }

    private static List<double> ComputeEdgeLengths(List<WorldPoint> pts)
    {
        var res = new List<double>(pts.Count);
        for (int i = 0; i < pts.Count; i++)
            res.Add(Distance(pts[i], pts[(i + 1) % pts.Count]));
        return res;
    }

    private static WorldPoint ComputeCentroid(List<WorldPoint> pts)
    {
        double sx = 0, sy = 0;
        foreach (var p in pts) { sx += p.X; sy += p.Y; }
        return new WorldPoint(sx / Math.Max(1, pts.Count), sy / Math.Max(1, pts.Count));
    }

    private static double Distance(WorldPoint a, WorldPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double PointToSegmentDistance(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-9) return Math.Sqrt((px - ax) * (px - ax) + (py - ay) * (py - ay));
        double t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0.0, 1.0);
        double projX = ax + t * dx, projY = ay + t * dy;
        return Math.Sqrt((px - projX) * (px - projX) + (py - projY) * (py - projY));
    }
}
