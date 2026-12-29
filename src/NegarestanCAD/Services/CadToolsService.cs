using System.Globalization;
using System.Text.RegularExpressions;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

public class ParcelOverlapResult
{
    public SurveyFeature OtherFeature { get; set; } = null!;
    public double OverlapAreaSqMeters { get; set; }
    public double ActivePercent { get; set; }
    public List<WorldPoint> OverlapPolygon { get; set; } = new();

    public string OtherName => OtherFeature.EffectiveOwnerName;
    public string ParcelNumber => string.IsNullOrWhiteSpace(OtherFeature.ParcelNumber) ? "—" : OtherFeature.ParcelNumber;
    public string AreaDisplay => $"{OverlapAreaSqMeters:F2} m² ({ActivePercent:F1}%)";
}

public class FrontageEdgeInfo
{
    public int EdgeIndex { get; set; }
    public string EdgeName { get; set; } = string.Empty;
    public string Direction { get; set; } = string.Empty;
    public double LengthMeters { get; set; }
    public bool IsAdjacentToStreet { get; set; }
    public string StreetLabel { get; set; } = "—";
    public double? StreetWidthMeters { get; set; }
}

public class ParcelFrontageReport
{
    public string ParcelType { get; set; } = "نامشخص";
    public int StreetFacingCount { get; set; }
    public double TotalFrontageMeters { get; set; }
    public List<FrontageEdgeInfo> Edges { get; set; } = new();
    public string SummaryText { get; set; } = string.Empty;
}

public class BuildingFootprintResult
{
    public List<WorldPoint> FootprintPolygon { get; set; } = new();
    public double ParcelAreaSqMeters { get; set; }
    public double BuildableAreaSqMeters { get; set; }
    public double CourtyardAreaSqMeters { get; set; }
    public double ActualOccupancyPercent { get; set; }
    public double MaxTotalFloorAreaSqMeters { get; set; }
    public string Summary { get; set; } = string.Empty;
}

/// <summary>
/// سرویس جامع ابزارهای هندسی، شهرسازی و اتوکد نسخه 1.8.0:
/// تشخیص معارض، تحلیل بَر معبر، ترسیم پاکات ساختمانی، دستور BO، تشخیص لایه LAYISO/LAYOFF،
/// تجمیع/تفریق، جابه‌جایی/چرخش/مقیاس با نقطه مبنا، تنظیم دقیق مساحت و ورودی پویا (@Length&lt;Angle)
/// </summary>
public static class CadToolsService
{
    private static readonly string[] StreetLayerKeywords =
        { "mabar", "road", "street", "khiaban", "kooche", "alley", "pass", "معبر", "خیابان", "کوچه", "گذر", "مسیر" };

    #region 1. تشخیص خودکار معارض و همپوشانی املاک (Overlap Detector)

    public static List<ParcelOverlapResult> DetectParcelOverlaps(SurveyFeature active, IEnumerable<SurveyFeature> allFeatures)
    {
        var results = new List<ParcelOverlapResult>();
        if (active == null || !active.IsClosedPolygon || active.Points.Count < 3)
            return results;

        var polyA = active.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        double areaA = Math.Abs(GeometryAnalysisService.SignedArea(polyA));
        if (areaA < 0.05) return results;
        GetBounds(polyA, out double aMinX, out double aMinY, out double aMaxX, out double aMaxY);

        foreach (var other in allFeatures)
        {
            if (other == null || other.Id == active.Id || !other.IsClosedPolygon || other.Points.Count < 3)
                continue;

            var polyB = other.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
            GetBounds(polyB, out double bMinX, out double bMinY, out double bMaxX, out double bMaxY);
            if (aMaxX < bMinX - 0.05 || bMaxX < aMinX - 0.05 || aMaxY < bMinY - 0.05 || bMaxY < aMinY - 0.05)
                continue;

            var inter = ComputePolygonIntersection(polyA, polyB);
            double interArea = inter.Count >= 3 ? Math.Abs(GeometryAnalysisService.SignedArea(inter)) : 0;

            // اگر یکی از پلیگون‌ها مقعر بود و Sutherland-Hodgman مساحت نداد، با شبکه نقاط دقیق بررسی می‌کنیم
            if (interArea < 0.05)
            {
                double est = EstimateIntersectionAreaGrid(polyA, polyB, Math.Max(aMinX, bMinX), Math.Max(aMinY, bMinY), Math.Min(aMaxX, bMaxX), Math.Min(aMaxY, bMaxY));
                if (est >= 0.15)
                {
                    interArea = est;
                    inter = BuildFallbackOverlapHull(polyA, polyB);
                }
            }

            if (interArea >= 0.10)
            {
                results.Add(new ParcelOverlapResult
                {
                    OtherFeature = other,
                    OverlapAreaSqMeters = interArea,
                    ActivePercent = Math.Min(100.0, (interArea / areaA) * 100.0),
                    OverlapPolygon = inter
                });
            }
        }

        return results.OrderByDescending(r => r.OverlapAreaSqMeters).ToList();
    }

    /// <summary>تقاطع دو چندضلعی (الگوریتم Sutherland-Hodgman برای چندضلعی‌های محدب/شبه محدب)</summary>
    public static List<WorldPoint> ComputePolygonIntersection(IReadOnlyList<WorldPoint> subjectPoly, IReadOnlyList<WorldPoint> clipPoly)
    {
        if (subjectPoly.Count < 3 || clipPoly.Count < 3) return new List<WorldPoint>();

        var output = EnsureCcw(subjectPoly);
        var clip = EnsureCcw(clipPoly);

        for (int i = 0; i < clip.Count; i++)
        {
            var cp1 = clip[i];
            var cp2 = clip[(i + 1) % clip.Count];
            var input = output;
            output = new List<WorldPoint>();
            if (input.Count == 0) break;

            var s = input[^1];
            foreach (var e in input)
            {
                bool eInside = Cross(cp1, cp2, e) >= -1e-7;
                bool sInside = Cross(cp1, cp2, s) >= -1e-7;

                if (eInside)
                {
                    if (!sInside)
                        output.Add(LineIntersect(s, e, cp1, cp2));
                    output.Add(e);
                }
                else if (sInside)
                {
                    output.Add(LineIntersect(s, e, cp1, cp2));
                }
                s = e;
            }
        }
        return CleanLoop(output);
    }

    private static double EstimateIntersectionAreaGrid(List<WorldPoint> a, List<WorldPoint> b, double minX, double minY, double maxX, double maxY)
    {
        double w = maxX - minX, h = maxY - minY;
        if (w <= 0.05 || h <= 0.05) return 0;
        const int N = 36;
        double dx = w / N, dy = h / N;
        int hits = 0;
        for (int ix = 0; ix < N; ix++)
        {
            double x = minX + (ix + 0.5) * dx;
            for (int iy = 0; iy < N; iy++)
            {
                double y = minY + (iy + 0.5) * dy;
                if (GeometryAnalysisService.PointInWorldPolygon(x, y, a) &&
                    GeometryAnalysisService.PointInWorldPolygon(x, y, b))
                    hits++;
            }
        }
        return hits * dx * dy;
    }

    private static List<WorldPoint> BuildFallbackOverlapHull(List<WorldPoint> a, List<WorldPoint> b)
    {
        var pts = new List<WorldPoint>();
        foreach (var p in a) if (GeometryAnalysisService.PointInWorldPolygon(p.X, p.Y, b)) pts.Add(p);
        foreach (var p in b) if (GeometryAnalysisService.PointInWorldPolygon(p.X, p.Y, a)) pts.Add(p);
        for (int i = 0; i < a.Count; i++)
        {
            var a1 = a[i]; var a2 = a[(i + 1) % a.Count];
            for (int j = 0; j < b.Count; j++)
            {
                var b1 = b[j]; var b2 = b[(j + 1) % b.Count];
                if (TrySegmentIntersection(a1, a2, b1, b2, out var ip)) pts.Add(ip);
            }
        }
        if (pts.Count < 3) return pts;
        double cx = pts.Average(p => p.X), cy = pts.Average(p => p.Y);
        return pts.OrderBy(p => Math.Atan2(p.Y - cy, p.X - cx)).ToList();
    }

    #endregion

    #region 2. تشخیص خودکار نوع قطعه (یک‌بر، دوبر/نبش، سه‌بر) و طول بَرِ معبر

    public static ParcelFrontageReport AnalyzeParcelFrontage(SurveyFeature feature, CadRenderModel? cad)
    {
        var report = new ParcelFrontageReport();
        if (feature == null || feature.Points.Count < 3)
        {
            report.SummaryText = "محدوده معتبر انتخاب نشده است.";
            return report;
        }

        var poly = feature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        var centroid = ComputeCentroid(poly);
        int n = poly.Count;

        // جمع‌آوری متن‌های عرض معبر در DWG (مثل ST14:m یا ST12:m یا عرض 10)
        var streetTexts = new List<(double X, double Y, string Text, double? Width)>();
        if (cad != null)
        {
            foreach (var t in cad.Texts)
            {
                string txtVal = string.IsNullOrWhiteSpace(t.CleanedText) ? t.RawText : t.CleanedText;
                if (string.IsNullOrWhiteSpace(txtVal)) continue;
                var width = TryExtractStreetWidth(txtVal);
                if (width.HasValue || IsStreetLayer(t.LayerName))
                    streetTexts.Add((t.X, t.Y, txtVal.Trim(), width));
            }
        }

        var streetDirections = new HashSet<string>();
        for (int i = 0; i < n; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % n];
            double len = Distance(a, b);
            string fromLbl = feature.Points[i].Label;
            string toLbl = feature.Points[(i + 1) % n].Label;

            // جهت بیرونی ضلع
            double mx = (a.X + b.X) / 2.0, my = (a.Y + b.Y) / 2.0;
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double nx = -dy, ny = dx;
            double nLen = Math.Sqrt(nx * nx + ny * ny);
            if (nLen > 1e-6) { nx /= nLen; ny /= nLen; }
            if ((mx + nx - centroid.X) * (mx + nx - centroid.X) + (my + ny - centroid.Y) * (my + ny - centroid.Y) <
                (mx - nx - centroid.X) * (mx - nx - centroid.X) + (my - ny - centroid.Y) * (my - ny - centroid.Y))
            {
                nx = -nx; ny = -ny;
            }
            string dir = CardinalDirection(nx, ny);

            bool adjacentStreet = false;
            string streetLabel = "مجاور ملک / همسایه";
            double? streetWidth = null;

            if (cad != null)
            {
                // بررسی خطوط لایه معبر نزدیک به این ضلع (حداکثر 3.5 متر فاصله و هم‌راستا)
                double probeX = mx + nx * 2.5, probeY = my + ny * 2.5;
                foreach (var p in cad.Polylines)
                {
                    if (!IsStreetLayer(p.LayerName) || p.Points.Count < 2) continue;
                    if (mx < p.MinX - 5 || mx > p.MaxX + 5 || my < p.MinY - 5 || my > p.MaxY + 5) continue;

                    int segs = p.IsClosed ? p.Points.Count : p.Points.Count - 1;
                    for (int s = 0; s < segs; s++)
                    {
                        var s1 = p.Points[s];
                        var s2 = p.Points[(s + 1) % p.Points.Count];
                        double dMid = PointToSegmentDistance(mx, my, s1.X, s1.Y, s2.X, s2.Y);
                        if (dMid <= 3.5)
                        {
                            // بررسی هم‌راستایی نسبی
                            double sdx = s2.X - s1.X, sdy = s2.Y - s1.Y;
                            double sLen = Math.Sqrt(sdx * sdx + sdy * sdy);
                            if (sLen > 0.5 && nLen > 0.5)
                            {
                                double cosAngle = Math.Abs((dx * sdx + dy * sdy) / (nLen * sLen));
                                if (cosAngle > 0.72)
                                {
                                    adjacentStreet = true;
                                    streetLabel = $"معبر ({p.LayerName})";
                                    break;
                                }
                            }
                        }
                    }
                    if (adjacentStreet) break;
                }

                // یافتن نزدیک‌ترین برچسب عرض معبر (مثل ST14:m) در جهت بیرونی ضلع
                double bestTxtDist = 22.0;
                foreach (var st in streetTexts)
                {
                    double d = Math.Sqrt((st.X - probeX) * (st.X - probeX) + (st.Y - probeY) * (st.Y - probeY));
                    if (d < bestTxtDist)
                    {
                        // بررسی اینکه متن واقعاً در سمت بیرونی ضلع باشد
                        double dotOut = (st.X - mx) * nx + (st.Y - my) * ny;
                        if (dotOut > -1.0)
                        {
                            bestTxtDist = d;
                            if (st.Width.HasValue)
                            {
                                streetWidth = st.Width;
                                streetLabel = $"معبر {st.Width.Value:0.#} متری ({st.Text})";
                                if (d <= 14.0) adjacentStreet = true;
                            }
                        }
                    }
                }
            }

            if (adjacentStreet)
            {
                report.StreetFacingCount++;
                report.TotalFrontageMeters += len;
                streetDirections.Add(dir);
            }

            report.Edges.Add(new FrontageEdgeInfo
            {
                EdgeIndex = i,
                EdgeName = $"{fromLbl} → {toLbl}",
                Direction = dir,
                LengthMeters = len,
                IsAdjacentToStreet = adjacentStreet,
                StreetLabel = streetLabel,
                StreetWidthMeters = streetWidth
            });
        }

        int distinctDirs = streetDirections.Count;
        report.ParcelType = distinctDirs switch
        {
            0 => "نامشخص / بدون معبر شناسایی‌شده در DWG",
            1 => "یک‌بَر (قطعه میانی)",
            2 => (streetDirections.Contains("شمال") && streetDirections.Contains("جنوب")) ||
                 (streetDirections.Contains("شرق") && streetDirections.Contains("غرب"))
                    ? "دوبَر (دوکله / شمالی-جنوبی یا شرقی-غربی)"
                    : "دوبَر (قطعه نبش)",
            3 => "سه‌بَر (قطعه شاخص)",
            _ => "چهاربَر (آزاد از همه طرف)"
        };

        report.SummaryText = $"نوع قطعه: {report.ParcelType} | مجموع طول بَرِ معبر: {report.TotalFrontageMeters:F2} متر ({report.StreetFacingCount} ضلع مجاور معبر)";
        return report;
    }

    private static bool IsStreetLayer(string? layerName)
    {
        if (string.IsNullOrWhiteSpace(layerName)) return false;
        string lower = layerName.ToLowerInvariant();
        foreach (var kw in StreetLayerKeywords)
            if (lower.Contains(kw)) return true;
        return Regex.IsMatch(lower, @"(^|[^a-z])st\d");
    }

    private static double? TryExtractStreetWidth(string text)
    {
        // الگوهای رایج در نقشه‌های ایرانی: ST14:m ، ST24:m ، 12M ، عرض 10 ، W=14
        var m = Regex.Match(text, @"(?:ST|W|عرض|معبر|کوچه|خیابان)\s*[:=\-]?\s*(\d{1,2}(?:\.\d+)?)", RegexOptions.IgnoreCase);
        if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double w) && w >= 3 && w <= 80)
            return w;
        var m2 = Regex.Match(text, @"\b(\d{1,2}(?:\.\d+)?)\s*(?:m|متر)\b", RegexOptions.IgnoreCase);
        if (m2.Success && double.TryParse(m2.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double w2) && w2 >= 4 && w2 <= 60)
            return w2;
        return null;
    }

    private static string CardinalDirection(double nx, double ny)
    {
        if (Math.Abs(ny) >= Math.Abs(nx))
            return ny >= 0 ? "شمال" : "جنوب";
        return nx >= 0 ? "شرق" : "غرب";
    }

    #endregion

    #region 3. ترسیم خودکار سطح اشغال و پاکات ساختمانی مجاز (Building Footprint)

    /// <summary>
    /// ساخت محدوده مجاز ساخت بنا (پاکات ساختمانی) با دو روش:
    /// 1) بر اساس درصد سطح اشغال (مثلاً 60% + 2 متر از سمت شمال یا جنوب)
    /// 2) بر اساس عقب‌نشینی ۴ جهت (شمال، جنوب، شرق، غرب به متر)
    /// </summary>
    public static BuildingFootprintResult BuildBuildingFootprint(
        SurveyFeature feature,
        bool useOccupancyPercentMode,
        double occupancyPercent,
        double extraDepthMeters,
        bool buildFromNorth,
        double setbackNorth,
        double setbackSouth,
        double setbackEast,
        double setbackWest,
        int allowedFloors = 2)
    {
        var res = new BuildingFootprintResult();
        if (feature == null || !feature.IsClosedPolygon || feature.Points.Count < 3)
        {
            res.Summary = "محدوده بسته معتبر انتخاب نشده است.";
            return res;
        }

        var poly = EnsureCcw(feature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList());
        res.ParcelAreaSqMeters = Math.Abs(GeometryAnalysisService.SignedArea(poly));
        if (res.ParcelAreaSqMeters < 1.0) return res;

        // هم‌راستاسازی هوشمند محور برش با زاویه اصلی اضلاع ملک (جلوگیری از برش کج روی پلاک‌های مایل)
        double pivotX = poly.Average(p => p.X);
        double pivotY = poly.Average(p => p.Y);
        double bestAngle = 0.0;
        double bestHorizLen = -1.0;
        for (int i = 0; i < poly.Count; i++)
        {
            var p1 = poly[i];
            var p2 = poly[(i + 1) % poly.Count];
            double dx = p2.X - p1.X, dy = p2.Y - p1.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1.0) continue;
            double ang = Math.Atan2(dy, dx);
            // نرمال‌سازی زاویه به بازه [-45°, +45°] تا جهت شمال/جنوب حفظ شود
            while (ang > Math.PI / 4.0) ang -= Math.PI / 2.0;
            while (ang < -Math.PI / 4.0) ang += Math.PI / 2.0;
            if (len > bestHorizLen)
            {
                bestHorizLen = len;
                bestAngle = ang;
            }
        }

        double cosA = Math.Cos(-bestAngle), sinA = Math.Sin(-bestAngle);
        double cosB = Math.Cos(bestAngle), sinB = Math.Sin(bestAngle);
        WorldPoint ToLocal(WorldPoint p)
        {
            double x = p.X - pivotX, y = p.Y - pivotY;
            return new WorldPoint(x * cosA - y * sinA, x * sinA + y * cosA);
        }
        WorldPoint ToWorld(WorldPoint p)
            => new WorldPoint(pivotX + p.X * cosB - p.Y * sinB, pivotY + p.X * sinB + p.Y * cosB);

        var localPoly = EnsureCcw(poly.Select(ToLocal).ToList());
        GetBounds(localPoly, out double minX, out double minY, out double maxX, out double maxY);
        List<WorldPoint> localFootprint;

        if (!useOccupancyPercentMode)
        {
            // برش با مستطیل عقب‌نشینی‌شده هم‌راستا با اضلاع ملک در ۴ جهت
            double cMinX = minX + Math.Max(0, setbackWest);
            double cMaxX = maxX - Math.Max(0, setbackEast);
            double cMinY = minY + Math.Max(0, setbackSouth);
            double cMaxY = maxY - Math.Max(0, setbackNorth);

            if (cMaxX <= cMinX + 0.5 || cMaxY <= cMinY + 0.5)
            {
                res.Summary = "میزان عقب‌نشینی واردشده از ابعاد زمین بیشتر است.";
                return res;
            }

            var clipRect = new List<WorldPoint>
            {
                new(cMinX, cMinY), new(cMaxX, cMinY), new(cMaxX, cMaxY), new(cMinX, cMaxY)
            };
            localFootprint = ComputePolygonIntersection(localPoly, clipRect);
        }
        else
        {
            // محاسبه دقیق درصد سطح اشغال موازی با ضلع اصلی ملک از سمت شمال یا جنوب + پیش‌آمدگی
            double targetArea = res.ParcelAreaSqMeters * Math.Clamp(occupancyPercent, 10, 95) / 100.0;
            double lo = minY, hi = maxY;
            for (int iter = 0; iter < 40; iter++)
            {
                double mid = (lo + hi) / 2.0;
                var rect = buildFromNorth
                    ? new List<WorldPoint> { new(minX - 10, mid), new(maxX + 10, mid), new(maxX + 10, maxY + 10), new(minX - 10, maxY + 10) }
                    : new List<WorldPoint> { new(minX - 10, minY - 10), new(maxX + 10, minY - 10), new(maxX + 10, mid), new(minX - 10, mid) };
                var clipped = ComputePolygonIntersection(localPoly, rect);
                double a = clipped.Count >= 3 ? Math.Abs(GeometryAnalysisService.SignedArea(clipped)) : 0;

                if (buildFromNorth)
                {
                    if (a > targetArea) lo = mid; else hi = mid;
                }
                else
                {
                    if (a < targetArea) lo = mid; else hi = mid;
                }
            }

            double cutY = (lo + hi) / 2.0;
            if (extraDepthMeters > 0)
                cutY = buildFromNorth ? Math.Max(minY + 1.0, cutY - extraDepthMeters) : Math.Min(maxY - 1.0, cutY + extraDepthMeters);

            var finalRect = buildFromNorth
                ? new List<WorldPoint> { new(minX - 10, cutY), new(maxX + 10, cutY), new(maxX + 10, maxY + 10), new(minX - 10, maxY + 10) }
                : new List<WorldPoint> { new(minX - 10, minY - 10), new(maxX + 10, minY - 10), new(maxX + 10, cutY), new(minX - 10, cutY) };

            localFootprint = ComputePolygonIntersection(localPoly, finalRect);
        }

        var footprint = localFootprint.Select(ToWorld).ToList();

        res.FootprintPolygon = footprint;
        res.BuildableAreaSqMeters = footprint.Count >= 3 ? Math.Abs(GeometryAnalysisService.SignedArea(footprint)) : 0;
        res.CourtyardAreaSqMeters = Math.Max(0, res.ParcelAreaSqMeters - res.BuildableAreaSqMeters);
        res.ActualOccupancyPercent = res.ParcelAreaSqMeters > 0 ? (res.BuildableAreaSqMeters / res.ParcelAreaSqMeters) * 100.0 : 0;
        res.MaxTotalFloorAreaSqMeters = res.BuildableAreaSqMeters * Math.Max(1, allowedFloors);
        res.Summary =
            $"مساحت پاکات ساختمانی مجاز: {res.BuildableAreaSqMeters:F2} m² ({res.ActualOccupancyPercent:F1}%) | " +
            $"حیاط و فضای باز: {res.CourtyardAreaSqMeters:F2} m² | " +
            $"زیربنای کل مجاز ({allowedFloors} طبقه): {res.MaxTotalFloorAreaSqMeters:F1} m²";
        return res;
    }

    #endregion

    #region 4. دستور BO اتوکد (تشخیص خودکار مرز بسته با یک کلیک داخل قطعه DWG) و LAYISO/LAYOFF

    /// <summary>
    /// با یک کلیک داخل هر قطعه در نقشه DWG، کوچک‌ترین مرز بسته (پلی‌لاین یا هاشور) احاطه‌کننده آن نقطه را پیدا می‌کند
    /// </summary>
    public static (List<WorldPoint> Boundary, string LayerName, double Area)? FindEnclosingDwgBoundary(
        CadRenderModel? cad,
        HashSet<string>? visibleLayers,
        double clickX,
        double clickY)
    {
        if (cad == null) return null;

        List<WorldPoint>? bestLoop = null;
        string bestLayer = string.Empty;
        double bestArea = double.PositiveInfinity;

        foreach (var poly in cad.Polylines)
        {
            if (visibleLayers != null && !visibleLayers.Contains(poly.LayerName)) continue;
            if (poly.Points.Count < 3) continue;
            bool isClosed = poly.IsClosed || Distance(poly.Points[0], poly.Points[^1]) < 0.3;
            if (!isClosed) continue;
            if (clickX < poly.MinX || clickX > poly.MaxX || clickY < poly.MinY || clickY > poly.MaxY) continue;

            var cleaned = CleanLoop(poly.Points);
            if (cleaned.Count < 3) continue;
            if (!GeometryAnalysisService.PointInWorldPolygon(clickX, clickY, cleaned)) continue;

            double area = Math.Abs(GeometryAnalysisService.SignedArea(cleaned));
            if (area >= 4.0 && area < bestArea)
            {
                bestArea = area;
                bestLoop = cleaned;
                bestLayer = poly.LayerName;
            }
        }

        foreach (var hatch in cad.Hatches)
        {
            if (visibleLayers != null && !visibleLayers.Contains(hatch.LayerName)) continue;
            if (clickX < hatch.MinX || clickX > hatch.MaxX || clickY < hatch.MinY || clickY > hatch.MaxY) continue;

            foreach (var loop in hatch.Loops)
            {
                if (loop.Count < 3) continue;
                var cleaned = CleanLoop(loop);
                if (cleaned.Count < 3) continue;
                if (!GeometryAnalysisService.PointInWorldPolygon(clickX, clickY, cleaned)) continue;

                double area = Math.Abs(GeometryAnalysisService.SignedArea(cleaned));
                if (area >= 4.0 && area < bestArea)
                {
                    bestArea = area;
                    bestLoop = cleaned;
                    bestLayer = hatch.LayerName;
                }
            }
        }

        if (bestLoop == null) return null;
        return (bestLoop, bestLayer, bestArea);
    }

    /// <summary>شناسایی لایه دقیق المان DWG زیر کلیک موس (برای ابزارهای LAYOFF / LAYISO)</summary>
    public static string? HitTestDwgLayerAt(
        CadRenderModel? cad,
        HashSet<string>? visibleLayers,
        double worldX,
        double worldY,
        double toleranceMeters)
    {
        if (cad == null) return null;

        // 1. اول نزدیک‌ترین خط/پلی‌لاین را بررسی می‌کنیم
        double bestDist = toleranceMeters;
        string? bestLayer = null;

        foreach (var poly in cad.Polylines)
        {
            if (visibleLayers != null && !visibleLayers.Contains(poly.LayerName)) continue;
            if (poly.Points.Count < 2) continue;
            if (worldX < poly.MinX - toleranceMeters || worldX > poly.MaxX + toleranceMeters ||
                worldY < poly.MinY - toleranceMeters || worldY > poly.MaxY + toleranceMeters)
                continue;

            int segs = poly.IsClosed ? poly.Points.Count : poly.Points.Count - 1;
            for (int i = 0; i < segs; i++)
            {
                var a = poly.Points[i];
                var b = poly.Points[(i + 1) % poly.Points.Count];
                double d = PointToSegmentDistance(worldX, worldY, a.X, a.Y, b.X, b.Y);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestLayer = poly.LayerName;
                }
            }
        }
        if (bestLayer != null) return bestLayer;

        // 2. بررسی دایره‌ها
        foreach (var c in cad.Circles)
        {
            if (visibleLayers != null && !visibleLayers.Contains(c.LayerName)) continue;
            double d = Math.Abs(Math.Sqrt((worldX - c.CenterX) * (worldX - c.CenterX) + (worldY - c.CenterY) * (worldY - c.CenterY)) - c.Radius);
            if (d <= toleranceMeters) return c.LayerName;
        }

        // 3. بررسی متن‌ها
        foreach (var t in cad.Texts)
        {
            if (visibleLayers != null && !visibleLayers.Contains(t.LayerName)) continue;
            double d = Math.Sqrt((worldX - t.X) * (worldX - t.X) + (worldY - t.Y) * (worldY - t.Y));
            if (d <= Math.Max(toleranceMeters * 1.8, t.Height * 1.5)) return t.LayerName;
        }

        // 4. در نهایت کوچک‌ترین هاشور شامل نقطه
        double bestArea = double.PositiveInfinity;
        foreach (var h in cad.Hatches)
        {
            if (visibleLayers != null && !visibleLayers.Contains(h.LayerName)) continue;
            if (worldX < h.MinX || worldX > h.MaxX || worldY < h.MinY || worldY > h.MaxY) continue;
            foreach (var loop in h.Loops)
            {
                if (loop.Count >= 3 && GeometryAnalysisService.PointInWorldPolygon(worldX, worldY, loop))
                {
                    double area = Math.Abs(GeometryAnalysisService.SignedArea(loop));
                    if (area < bestArea)
                    {
                        bestArea = area;
                        bestLayer = h.LayerName;
                    }
                }
            }
        }

        return bestLayer;
    }

    #endregion

    #region 5. ابزارهای هندسی اتوکد: تجمیع (Union)، تفریق (Subtract)، جابه‌جایی/چرخش/مقیاس و تنظیم دقیق مساحت

    /// <summary>تجمیع (Union) دو پلاک مجاور یا همپوشان به یک چندضلعی واحد</summary>
    public static List<WorldPoint> UnionPolygons(IReadOnlyList<WorldPoint> a, IReadOnlyList<WorldPoint> b)
    {
        if (a.Count < 3) return b.ToList();
        if (b.Count < 3) return a.ToList();

        // استخراج رئوس بیرونی هر دو چندضلعی + نقاط تقاطع اضلاع
        var pts = new List<WorldPoint>();
        foreach (var p in a)
            if (!IsStrictlyInside(p, b)) pts.Add(p);
        foreach (var p in b)
            if (!IsStrictlyInside(p, a)) pts.Add(p);

        for (int i = 0; i < a.Count; i++)
        {
            var a1 = a[i]; var a2 = a[(i + 1) % a.Count];
            for (int j = 0; j < b.Count; j++)
            {
                var b1 = b[j]; var b2 = b[(j + 1) % b.Count];
                if (TrySegmentIntersection(a1, a2, b1, b2, out var ip))
                    pts.Add(ip);
            }
        }

        // حذف نقاط تکراری خیلی نزدیک
        var unique = new List<WorldPoint>();
        foreach (var p in pts)
            if (unique.All(u => Distance(u, p) > 0.08))
                unique.Add(p);

        if (unique.Count < 3) return a.ToList();

        // مرتب‌سازی ساعتگرد پیرامون مرکز ثقل ترکیبی (مناسب پلاک‌های مجاور شهری)
        double cx = unique.Average(p => p.X);
        double cy = unique.Average(p => p.Y);
        var ordered = unique.OrderByDescending(p => Math.Atan2(p.Y - cy, p.X - cx)).ToList();
        return CleanLoop(ordered);
    }

    /// <summary>تفریق (Subtract) چندضلعی B از چندضلعی A</summary>
    public static List<WorldPoint> SubtractPolygon(IReadOnlyList<WorldPoint> subject, IReadOnlyList<WorldPoint> clip)
    {
        if (subject.Count < 3 || clip.Count < 3) return subject.ToList();

        // پیدا کردن نقاط A که بیرون B هستند + نقاط B که داخل A هستند + نقاط تقاطع
        var pts = new List<WorldPoint>();
        foreach (var p in subject)
            if (!IsStrictlyInside(p, clip)) pts.Add(p);
        foreach (var p in clip)
            if (IsStrictlyInside(p, subject)) pts.Add(p);

        for (int i = 0; i < subject.Count; i++)
        {
            var a1 = subject[i]; var a2 = subject[(i + 1) % subject.Count];
            for (int j = 0; j < clip.Count; j++)
            {
                var b1 = clip[j]; var b2 = clip[(j + 1) % clip.Count];
                if (TrySegmentIntersection(a1, a2, b1, b2, out var ip))
                    pts.Add(ip);
            }
        }

        var unique = new List<WorldPoint>();
        foreach (var p in pts)
            if (unique.All(u => Distance(u, p) > 0.08))
                unique.Add(p);

        if (unique.Count < 3) return subject.ToList();
        double cx = unique.Average(p => p.X);
        double cy = unique.Average(p => p.Y);
        return CleanLoop(unique.OrderByDescending(p => Math.Atan2(p.Y - cy, p.X - cx)).ToList());
    }

    /// <summary>جابه‌جایی (Move)، چرخش (Rotate) و تغییر مقیاس (Scale) دقیق حول نقطه مبنا</summary>
    public static List<WorldPoint> TransformPoints(
        IReadOnlyList<WorldPoint> points,
        double deltaX,
        double deltaY,
        double rotateClockwiseDeg,
        double scaleFactor,
        WorldPoint basePoint)
    {
        double rad = -rotateClockwiseDeg * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        scaleFactor = Math.Max(0.01, scaleFactor);

        var result = new List<WorldPoint>(points.Count);
        foreach (var p in points)
        {
            double lx = (p.X - basePoint.X) * scaleFactor;
            double ly = (p.Y - basePoint.Y) * scaleFactor;
            double rx = lx * cos - ly * sin;
            double ry = lx * sin + ly * cos;
            result.Add(new WorldPoint(Math.Round(basePoint.X + rx + deltaX, 3), Math.Round(basePoint.Y + ry + deltaY, 3)));
        }
        return result;
    }

    /// <summary>
    /// تنظیم دقیق مساحت محدوده با جابه‌جایی موازی یک ضلع انتخاب‌شده تا مساحت کل دقیقاً به عدد هدف برسد
    /// </summary>
    public static (List<WorldPoint> AdjustedPoints, double ShiftMeters, double FinalArea) AdjustEdgeToExactArea(
        IReadOnlyList<WorldPoint> points,
        int edgeIndex,
        double targetAreaSqMeters)
    {
        int n = points.Count;
        if (n < 3 || targetAreaSqMeters <= 0.5)
            return (points.ToList(), 0, Math.Abs(GeometryAnalysisService.SignedArea(points)));

        edgeIndex = ((edgeIndex % n) + n) % n;
        int nextIdx = (edgeIndex + 1) % n;

        var a = points[edgeIndex];
        var b = points[nextIdx];
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6)
            return (points.ToList(), 0, Math.Abs(GeometryAnalysisService.SignedArea(points)));

        // بردار نرمال بیرونی ضلع
        var c = ComputeCentroid(points);
        double nx = -dy / len, ny = dx / len;
        double mx = (a.X + b.X) / 2.0, my = (a.Y + b.Y) / 2.0;
        if ((mx + nx - c.X) * (mx + nx - c.X) + (my + ny - c.Y) * (my + ny - c.Y) <
            (mx - nx - c.X) * (mx - nx - c.X) + (my - ny - c.Y) * (my - ny - c.Y))
        {
            nx = -nx; ny = -ny;
        }

        double currentArea = Math.Abs(GeometryAnalysisService.SignedArea(points));
        double estShift = (targetAreaSqMeters - currentArea) / Math.Max(0.5, len);
        double lo = estShift - Math.Max(15.0, Math.Abs(estShift) * 2.0);
        double hi = estShift + Math.Max(15.0, Math.Abs(estShift) * 2.0);

        List<WorldPoint> ApplyShift(double shift)
        {
            var copy = points.ToList();
            copy[edgeIndex] = new WorldPoint(Math.Round(a.X + nx * shift, 3), Math.Round(a.Y + ny * shift, 3));
            copy[nextIdx] = new WorldPoint(Math.Round(b.X + nx * shift, 3), Math.Round(b.Y + ny * shift, 3));
            return copy;
        }

        for (int iter = 0; iter < 50; iter++)
        {
            double mid = (lo + hi) / 2.0;
            double areaMid = Math.Abs(GeometryAnalysisService.SignedArea(ApplyShift(mid)));
            if (areaMid < targetAreaSqMeters) lo = mid;
            else hi = mid;
        }

        double bestShift = (lo + hi) / 2.0;
        var finalPts = ApplyShift(bestShift);
        double finalArea = Math.Abs(GeometryAnalysisService.SignedArea(finalPts));
        return (finalPts, Math.Round(bestShift, 3), finalArea);
    }

    #endregion

    #region 6. مفسر ورودی پویای اتوکد (@Length<Angle و @dX,dY و X,Y)

    /// <summary>
    /// پشتیبانی از ورودی‌های سریع اتوکد:
    /// @20&lt;90 (طول ۲۰ متر با آزیموت ۹۰ درجه از شمال ساعتگرد)، @15,10 (نسبی dX,dY)، 318562,2780693 (مطلق UTM)
    /// </summary>
    public static bool TryParseDynamicInput(string? raw, WorldPoint? lastPoint, out WorldPoint nextPoint, out string description)
    {
        nextPoint = default;
        description = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim()
            .Replace('۰', '0').Replace('۱', '1').Replace('۲', '2').Replace('۳', '3').Replace('۴', '4')
            .Replace('۵', '5').Replace('۶', '6').Replace('۷', '7').Replace('۸', '8').Replace('۹', '9')
            .Replace('،', ',');

        // 1. فرم قطبی: @Length<AzimuthDeg یا Length<AzimuthDeg
        var mPolar = Regex.Match(s, @"^@?\s*([0-9]+(?:\.[0-9]+)?)\s*<\s*(-?[0-9]+(?:\.[0-9]+)?)$");
        if (mPolar.Success && lastPoint.HasValue)
        {
            double dist = double.Parse(mPolar.Groups[1].Value, CultureInfo.InvariantCulture);
            double azDeg = double.Parse(mPolar.Groups[2].Value, CultureInfo.InvariantCulture);
            // آزیموت نقشه‌برداری: ۰ = شمال (+Y)، ۹۰ = شرق (+X)، ۱۸۰ = جنوب (-Y)، ۲۷۰ = غرب (-X)
            double rad = azDeg * Math.PI / 180.0;
            double nx = lastPoint.Value.X + dist * Math.Sin(rad);
            double ny = lastPoint.Value.Y + dist * Math.Cos(rad);
            nextPoint = new WorldPoint(Math.Round(nx, 3), Math.Round(ny, 3));
            description = $"نقطه قطبی با طول {dist:F2}m و آزیموت {azDeg:F1}° ثبت شد.";
            return true;
        }

        // 2. فرم نسبی دکارتی: @dX,dY
        var mRel = Regex.Match(s, @"^@\s*(-?[0-9]+(?:\.[0-9]+)?)\s*[,\s;]\s*(-?[0-9]+(?:\.[0-9]+)?)$");
        if (mRel.Success && lastPoint.HasValue)
        {
            double dx = double.Parse(mRel.Groups[1].Value, CultureInfo.InvariantCulture);
            double dy = double.Parse(mRel.Groups[2].Value, CultureInfo.InvariantCulture);
            nextPoint = new WorldPoint(Math.Round(lastPoint.Value.X + dx, 3), Math.Round(lastPoint.Value.Y + dy, 3));
            description = $"نقطه نسبی (ΔX={dx:F2}, ΔY={dy:F2}) ثبت شد.";
            return true;
        }

        // 3. فرم مطلق UTM: X,Y
        var mAbs = Regex.Match(s, @"^([0-9]{5,7}(?:\.[0-9]+)?)\s*[,\s;]\s*([0-9]{6,7}(?:\.[0-9]+)?)$");
        if (mAbs.Success)
        {
            double x = double.Parse(mAbs.Groups[1].Value, CultureInfo.InvariantCulture);
            double y = double.Parse(mAbs.Groups[2].Value, CultureInfo.InvariantCulture);
            nextPoint = new WorldPoint(Math.Round(x, 3), Math.Round(y, 3));
            description = $"نقطه مطلق UTM ({x:F3}, {y:F3}) ثبت شد.";
            return true;
        }

        return false;
    }

    #endregion

    #region توابع کمکی هندسی

    private static bool IsStrictlyInside(WorldPoint p, IReadOnlyList<WorldPoint> poly)
    {
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % poly.Count];
            if (PointToSegmentDistance(p.X, p.Y, a.X, a.Y, b.X, b.Y) < 0.08)
                return false;
        }
        return GeometryAnalysisService.PointInWorldPolygon(p.X, p.Y, poly);
    }

    private static List<WorldPoint> EnsureCcw(IReadOnlyList<WorldPoint> pts)
    {
        var list = pts.ToList();
        if (GeometryAnalysisService.SignedArea(list) < 0) list.Reverse();
        return list;
    }

    private static double Cross(WorldPoint o, WorldPoint a, WorldPoint b)
        => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    private static WorldPoint LineIntersect(WorldPoint p1, WorldPoint p2, WorldPoint p3, WorldPoint p4)
    {
        double a1 = p2.Y - p1.Y, b1 = p1.X - p2.X, c1 = a1 * p1.X + b1 * p1.Y;
        double a2 = p4.Y - p3.Y, b2 = p3.X - p4.X, c2 = a2 * p3.X + b2 * p3.Y;
        double det = a1 * b2 - a2 * b1;
        if (Math.Abs(det) < 1e-12) return p2;
        return new WorldPoint((b2 * c1 - b1 * c2) / det, (a1 * c2 - a2 * c1) / det);
    }

    private static bool TrySegmentIntersection(WorldPoint p1, WorldPoint p2, WorldPoint p3, WorldPoint p4, out WorldPoint inter)
    {
        inter = default;
        double d1x = p2.X - p1.X, d1y = p2.Y - p1.Y;
        double d2x = p4.X - p3.X, d2y = p4.Y - p3.Y;
        double denom = d1x * d2y - d1y * d2x;
        if (Math.Abs(denom) < 1e-9) return false;
        double t = ((p3.X - p1.X) * d2y - (p3.Y - p1.Y) * d2x) / denom;
        double u = ((p3.X - p1.X) * d1y - (p3.Y - p1.Y) * d1x) / denom;
        if (t >= 0 && t <= 1 && u >= 0 && u <= 1)
        {
            inter = new WorldPoint(p1.X + t * d1x, p1.Y + t * d1y);
            return true;
        }
        return false;
    }

    private static void GetBounds(IReadOnlyList<WorldPoint> pts, out double minX, out double minY, out double maxX, out double maxY)
    {
        minX = minY = double.PositiveInfinity;
        maxX = maxY = double.NegativeInfinity;
        foreach (var p in pts)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
    }

    private static List<WorldPoint> CleanLoop(IReadOnlyList<WorldPoint> pts)
    {
        var list = new List<WorldPoint>(pts.Count);
        foreach (var p in pts)
            if (list.Count == 0 || Distance(list[^1], p) > 0.04)
                list.Add(p);
        if (list.Count > 2 && Distance(list[0], list[^1]) < 0.04)
            list.RemoveAt(list.Count - 1);
        return list;
    }

    private static WorldPoint ComputeCentroid(IReadOnlyList<WorldPoint> pts)
    {
        double sx = 0, sy = 0;
        foreach (var p in pts) { sx += p.X; sy += p.Y; }
        return new WorldPoint(sx / Math.Max(1, pts.Count), sy / Math.Max(1, pts.Count));
    }

    private static double Distance(WorldPoint a, WorldPoint b)
        => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

    private static double PointToSegmentDistance(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-9) return Math.Sqrt((px - ax) * (px - ax) + (py - ay) * (py - ay));
        double t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0.0, 1.0);
        double projX = ax + t * dx, projY = ay + t * dy;
        return Math.Sqrt((px - projX) * (px - projX) + (py - projY) * (py - projY));
    }

    #endregion
}
