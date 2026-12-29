using System.Globalization;
using System.Text.RegularExpressions;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// تحلیل‌های هندسی پیشرفته: حریم‌گذاری (Offset/Buffer)، تشخیص دقیق همپوشانی (تداخل املاک)،
/// افراز و تقسیم خودکار قطعه برحسب مساحت، و استخراج هوشمند مختصات از لینک گوگل‌مپ و متن
/// </summary>
public static class GeometryAnalysisService
{
    #region حریم‌گذاری و عقب‌نشینی (Offset / Buffer)

    public static void ComputeFeatureOffset(SurveyFeature feature)
    {
        feature.OffsetPolygon = new List<WorldPoint>();
        feature.OffsetAreaSqMeters = 0;
        feature.OffsetAreaDeltaSqMeters = 0;

        if (Math.Abs(feature.OffsetMeters) < 1e-4 || feature.Points.Count < 2)
            return;

        var rawPts = feature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        double cx = rawPts.Average(p => p.X);
        double cy = rawPts.Average(p => p.Y);
        var localPts = rawPts.Select(p => new WorldPoint(p.X - cx, p.Y - cy)).ToList();

        List<WorldPoint> resultLocal = (feature.IsClosedPolygon && localPts.Count >= 3)
            ? ComputeClosedPolygonOffset(localPts, feature.OffsetMeters)
            : ComputeOpenRouteBuffer(localPts, Math.Abs(feature.OffsetMeters));

        if (resultLocal.Count < 3) return;

        feature.OffsetPolygon = resultLocal.Select(p => new WorldPoint(p.X + cx, p.Y + cy)).ToList();

        double offsetPlanarArea = Math.Abs(SignedArea(resultLocal));
        double k = feature.Metrics.AverageScaleFactor > 0.5 ? feature.Metrics.AverageScaleFactor : 1.0;
        double offsetGroundArea = offsetPlanarArea / (k * k);
        feature.OffsetAreaSqMeters = offsetGroundArea;

        feature.OffsetAreaDeltaSqMeters = (feature.IsClosedPolygon && feature.Metrics.IsPolygonClosed)
            ? Math.Abs(offsetGroundArea - feature.Metrics.GroundAreaSqMeters)
            : offsetGroundArea;
    }

    private static List<WorldPoint> ComputeClosedPolygonOffset(List<WorldPoint> poly, double offset)
    {
        int n = poly.Count;
        if (n < 3) return new List<WorldPoint>();

        double signedArea = SignedArea(poly);
        if (Math.Abs(signedArea) < 1e-6) return new List<WorldPoint>();

        double orientSign = signedArea > 0 ? 1.0 : -1.0;
        var shiftedStart = new WorldPoint[n];
        var shiftedEnd = new WorldPoint[n];

        for (int i = 0; i < n; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % n];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9)
            {
                shiftedStart[i] = a; shiftedEnd[i] = b;
                continue;
            }
            double nx = (dy / len) * orientSign;
            double ny = (-dx / len) * orientSign;
            shiftedStart[i] = new WorldPoint(a.X + nx * offset, a.Y + ny * offset);
            shiftedEnd[i] = new WorldPoint(b.X + nx * offset, b.Y + ny * offset);
        }

        var result = new List<WorldPoint>(n);
        double maxMiter = Math.Abs(offset) * 3.5;

        for (int i = 0; i < n; i++)
        {
            int prev = (i - 1 + n) % n;
            if (TryLineIntersection(shiftedStart[prev], shiftedEnd[prev], shiftedStart[i], shiftedEnd[i], out var inter))
            {
                double distFromCorner = Math.Sqrt(
                    (inter.X - poly[i].X) * (inter.X - poly[i].X) +
                    (inter.Y - poly[i].Y) * (inter.Y - poly[i].Y));
                if (distFromCorner <= maxMiter)
                    result.Add(inter);
                else
                {
                    result.Add(shiftedEnd[prev]);
                    result.Add(shiftedStart[i]);
                }
            }
            else
            {
                result.Add(shiftedStart[i]);
            }
        }

        double newSignedArea = SignedArea(result);
        if (offset < 0 && (Math.Sign(newSignedArea) != Math.Sign(signedArea) || Math.Abs(newSignedArea) < 1e-4))
            return new List<WorldPoint>();

        return result;
    }

    private static List<WorldPoint> ComputeOpenRouteBuffer(List<WorldPoint> pts, double halfWidth)
    {
        int n = pts.Count;
        if (n < 2 || halfWidth <= 1e-4) return new List<WorldPoint>();

        var leftSide = new List<WorldPoint>(n);
        var rightSide = new List<WorldPoint>(n);
        double maxMiter = halfWidth * 3.0;

        for (int i = 0; i < n; i++)
        {
            if (i == 0)
            {
                var nLeft = LeftUnitNormal(pts[0], pts[1]);
                leftSide.Add(new WorldPoint(pts[0].X + nLeft.X * halfWidth, pts[0].Y + nLeft.Y * halfWidth));
                rightSide.Add(new WorldPoint(pts[0].X - nLeft.X * halfWidth, pts[0].Y - nLeft.Y * halfWidth));
            }
            else if (i == n - 1)
            {
                var nLeft = LeftUnitNormal(pts[n - 2], pts[n - 1]);
                leftSide.Add(new WorldPoint(pts[n - 1].X + nLeft.X * halfWidth, pts[n - 1].Y + nLeft.Y * halfWidth));
                rightSide.Add(new WorldPoint(pts[n - 1].X - nLeft.X * halfWidth, pts[n - 1].Y - nLeft.Y * halfWidth));
            }
            else
            {
                var n1 = LeftUnitNormal(pts[i - 1], pts[i]);
                var n2 = LeftUnitNormal(pts[i], pts[i + 1]);
                double bx = n1.X + n2.X, by = n1.Y + n2.Y;
                double bLen = Math.Sqrt(bx * bx + by * by);
                if (bLen < 1e-6)
                {
                    leftSide.Add(new WorldPoint(pts[i].X + n1.X * halfWidth, pts[i].Y + n1.Y * halfWidth));
                    rightSide.Add(new WorldPoint(pts[i].X - n1.X * halfWidth, pts[i].Y - n1.Y * halfWidth));
                }
                else
                {
                    bx /= bLen; by /= bLen;
                    double dot = Math.Max(0.25, bx * n1.X + by * n1.Y);
                    double miterLen = Math.Min(maxMiter, halfWidth / dot);
                    leftSide.Add(new WorldPoint(pts[i].X + bx * miterLen, pts[i].Y + by * miterLen));
                    rightSide.Add(new WorldPoint(pts[i].X - bx * miterLen, pts[i].Y - by * miterLen));
                }
            }
        }

        var poly = new List<WorldPoint>(leftSide.Count + rightSide.Count);
        poly.AddRange(leftSide);
        for (int i = rightSide.Count - 1; i >= 0; i--)
            poly.Add(rightSide[i]);
        return poly;
    }

    private static WorldPoint LeftUnitNormal(WorldPoint a, WorldPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        return len < 1e-9 ? new WorldPoint(0, 1) : new WorldPoint(-dy / len, dx / len);
    }

    private static bool TryLineIntersection(WorldPoint p1, WorldPoint p2, WorldPoint p3, WorldPoint p4, out WorldPoint inter)
    {
        double x1 = p1.X, y1 = p1.Y, x2 = p2.X, y2 = p2.Y;
        double x3 = p3.X, y3 = p3.Y, x4 = p4.X, y4 = p4.Y;
        double denom = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4);
        if (Math.Abs(denom) < 1e-9) { inter = p3; return false; }
        double a = x1 * y2 - y1 * x2;
        double b = x3 * y4 - y3 * x4;
        inter = new WorldPoint(
            (a * (x3 - x4) - (x1 - x2) * b) / denom,
            (a * (y3 - y4) - (y1 - y2) * b) / denom);
        return true;
    }

    #endregion

    #region تشخیص دقیق همپوشانی (تداخل املاک — بهینه برای ۱۰۰۰+ محدوده)

    public static List<FeatureOverlapInfo> DetectAllOverlaps(
        IReadOnlyList<SurveyFeature> features,
        bool useGroundArea = true,
        string? onlyAgainstFeatureId = null)
    {
        var results = new List<FeatureOverlapInfo>();
        static bool IsDerivedFootprint(SurveyFeature f) =>
            (!string.IsNullOrWhiteSpace(f.Name) && f.Name.StartsWith("پاکات ساختمانی", StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(f.GroupName) && f.GroupName.Contains("پاکات", StringComparison.OrdinalIgnoreCase));

        var closedFeatures = features
            .Where(f => f.IsVisible && f.IsClosedPolygon && f.Points.Count >= 3 && !f.Metrics.HasSelfIntersection && !IsDerivedFootprint(f))
            .ToList();

        foreach (var f in closedFeatures)
        {
            if (!f.HasBounds) f.UpdateBounds();
        }

        if (!string.IsNullOrEmpty(onlyAgainstFeatureId))
        {
            var target = closedFeatures.FirstOrDefault(f => f.Id == onlyAgainstFeatureId);
            if (target == null) return results;
            foreach (var other in closedFeatures)
            {
                if (other.Id == target.Id) continue;
                var ov = ComputePairOverlap(target, other, useGroundArea);
                if (ov != null && ov.OverlapAreaSqMeters >= 0.05) results.Add(ov);
            }
            return results;
        }

        for (int i = 0; i < closedFeatures.Count; i++)
        {
            var fa = closedFeatures[i];
            for (int j = i + 1; j < closedFeatures.Count; j++)
            {
                var fb = closedFeatures[j];
                if (fa.MaxX <= fb.MinX || fb.MaxX <= fa.MinX || fa.MaxY <= fb.MinY || fb.MaxY <= fa.MinY)
                    continue;
                var overlap = ComputePairOverlap(fa, fb, useGroundArea);
                if (overlap != null && overlap.OverlapAreaSqMeters >= 0.05)
                    results.Add(overlap);
            }
        }

        return results;
    }

    private static FeatureOverlapInfo? ComputePairOverlap(SurveyFeature fa, SurveyFeature fb, bool useGroundArea)
    {
        if (fa.MaxX <= fb.MinX || fb.MaxX <= fa.MinX || fa.MaxY <= fb.MinY || fb.MaxY <= fa.MinY)
            return null;

        double ox = (fa.MinX + fa.MaxX) * 0.5;
        double oy = (fa.MinY + fa.MaxY) * 0.5;

        var polyA = EnsureCcw(fa.Points.Select(p => new WorldPoint(p.Easting - ox, p.Northing - oy)).ToList());
        var polyB = EnsureCcw(fb.Points.Select(p => new WorldPoint(p.Easting - ox, p.Northing - oy)).ToList());

        var trisA = TriangulateEarClipping(polyA);
        var trisB = TriangulateEarClipping(polyB);
        if (trisA.Count == 0 || trisB.Count == 0) return null;

        double totalPlanarArea = 0;
        double weightedCx = 0, weightedCy = 0;
        var overlapPolys = new List<List<WorldPoint>>();

        foreach (var ta in trisA)
        {
            foreach (var tb in trisB)
            {
                var clipped = ClipConvexPolygon(ta, tb);
                if (clipped.Count < 3) continue;
                double area = Math.Abs(SignedArea(clipped));
                if (area < 1e-4) continue;

                totalPlanarArea += area;
                weightedCx += clipped.Average(p => p.X) * area;
                weightedCy += clipped.Average(p => p.Y) * area;
                overlapPolys.Add(clipped.Select(p => new WorldPoint(p.X + ox, p.Y + oy)).ToList());
            }
        }

        if (totalPlanarArea < 0.05 || overlapPolys.Count == 0)
            return null;

        double k = fa.Metrics.AverageScaleFactor > 0.5 ? fa.Metrics.AverageScaleFactor : 1.0;
        double finalArea = useGroundArea ? totalPlanarArea / (k * k) : totalPlanarArea;

        return new FeatureOverlapInfo
        {
            FeatureAId = fa.Id,
            FeatureAName = fa.EffectiveOwnerName,
            FeatureBId = fb.Id,
            FeatureBName = fb.EffectiveOwnerName,
            OverlapAreaSqMeters = finalArea,
            CentroidX = (weightedCx / totalPlanarArea) + ox,
            CentroidY = (weightedCy / totalPlanarArea) + oy,
            OverlapPolygons = overlapPolys
        };
    }

    #endregion

    #region افراز و تقسیم خودکار قطعه برحسب مساحت (Parcel Splitting)

    public sealed record ParcelSplitResult(
        List<WorldPoint> PartA,
        List<WorldPoint> PartB,
        double AreaASqMeters,
        double AreaBSqMeters);

    /// <summary>
    /// تقسیم یک قطعه بسته به دو قطعه جدید با مساحت دقیق هدف (به مترمربع) و زاویه خط برش دلخواه
    /// </summary>
    public static ParcelSplitResult? SplitPolygonByArea(
        IReadOnlyList<SurveyPoint> points,
        double targetAreaSqMeters,
        double cutAngleDegrees,
        bool useGroundArea = true)
    {
        if (points.Count < 3) return null;

        double cx = points.Average(p => p.Easting);
        double cy = points.Average(p => p.Northing);
        double k = CoordinateConverter.ComputeUtmPointScaleFactor(cx, cy, points[0].UtmZone, points[0].IsNorthernHemisphere);
        double areaFactor = useGroundArea ? (1.0 / (k * k)) : 1.0;

        double rad = cutAngleDegrees * Math.PI / 180.0;
        double cos = Math.Cos(-rad), sin = Math.Sin(-rad);
        double invCos = Math.Cos(rad), invSin = Math.Sin(rad);

        var rotPoly = points.Select(p =>
        {
            double lx = p.Easting - cx, ly = p.Northing - cy;
            return new WorldPoint(lx * cos - ly * sin, lx * sin + ly * cos);
        }).ToList();

        rotPoly = EnsureCcw(rotPoly);
        double totalArea = Math.Abs(SignedArea(rotPoly)) * areaFactor;
        if (totalArea < 1e-2 || targetAreaSqMeters <= 0.1 || targetAreaSqMeters >= totalArea - 0.1)
            return null;

        double minX = rotPoly.Min(p => p.X);
        double maxX = rotPoly.Max(p => p.X);
        double lo = minX, hi = maxX;
        List<WorldPoint> bestLeft = new();

        for (int iter = 0; iter < 40; iter++)
        {
            double mid = (lo + hi) * 0.5;
            var left = ClipHalfPlaneX(rotPoly, mid, keepLeft: true);
            double leftArea = Math.Abs(SignedArea(left)) * areaFactor;
            bestLeft = left;
            if (leftArea < targetAreaSqMeters)
                lo = mid;
            else
                hi = mid;
        }

        double finalCut = (lo + hi) * 0.5;
        var leftPart = CleanCloseVertices(ClipHalfPlaneX(rotPoly, finalCut, keepLeft: true));
        var rightPart = CleanCloseVertices(ClipHalfPlaneX(rotPoly, finalCut, keepLeft: false));
        if (leftPart.Count < 3 || rightPart.Count < 3) return null;

        double areaA = Math.Abs(SignedArea(leftPart)) * areaFactor;
        double areaB = Math.Abs(SignedArea(rightPart)) * areaFactor;

        List<WorldPoint> Unrotate(List<WorldPoint> pts) => pts.Select(p =>
            new WorldPoint(p.X * invCos - p.Y * invSin + cx, p.X * invSin + p.Y * invCos + cy)).ToList();

        return new ParcelSplitResult(Unrotate(leftPart), Unrotate(rightPart), areaA, areaB);
    }

    private static List<WorldPoint> ClipHalfPlaneX(List<WorldPoint> poly, double cutX, bool keepLeft)
    {
        var output = new List<WorldPoint>();
        if (poly.Count < 3) return output;

        bool IsInside(WorldPoint p) => keepLeft ? p.X <= cutX + 1e-9 : p.X >= cutX - 1e-9;

        var s = poly[^1];
        foreach (var e in poly)
        {
            bool eIn = IsInside(e);
            bool sIn = IsInside(s);
            if (eIn)
            {
                if (!sIn) output.Add(IntersectVertical(s, e, cutX));
                output.Add(e);
            }
            else if (sIn)
            {
                output.Add(IntersectVertical(s, e, cutX));
            }
            s = e;
        }
        return output;
    }

    private static WorldPoint IntersectVertical(WorldPoint a, WorldPoint b, double cutX)
    {
        double dx = b.X - a.X;
        if (Math.Abs(dx) < 1e-12) return new WorldPoint(cutX, a.Y);
        double t = (cutX - a.X) / dx;
        return new WorldPoint(cutX, a.Y + t * (b.Y - a.Y));
    }

    private static List<WorldPoint> CleanCloseVertices(List<WorldPoint> pts)
    {
        var res = new List<WorldPoint>();
        foreach (var p in pts)
        {
            if (res.Count == 0 ||
                Math.Sqrt((p.X - res[^1].X) * (p.X - res[^1].X) + (p.Y - res[^1].Y) * (p.Y - res[^1].Y)) > 1e-3)
                res.Add(p);
        }
        if (res.Count > 2 &&
            Math.Sqrt((res[0].X - res[^1].X) * (res[0].X - res[^1].X) + (res[0].Y - res[^1].Y) * (res[0].Y - res[^1].Y)) <= 1e-3)
            res.RemoveAt(res.Count - 1);
        return res;
    }

    #endregion

    #region پارسر هوشمند لینک گوگل‌مپ و مختصات کپی‌شده

    public static bool TryParseGoogleMapsOrCoords(
        string? input,
        int defaultZone,
        bool defaultNorthern,
        out double easting,
        out double northing,
        out double lat,
        out double lon,
        out bool wasGeographic)
    {
        easting = northing = lat = lon = 0;
        wasGeographic = false;
        if (string.IsNullOrWhiteSpace(input)) return false;

        string text = PersianTextHelper.ToEnglishDigits(input.Trim());

        // 1. استخراج از لینک‌های Google Maps (!3d...!4d... یا @lat,lon یا q=lat,lon یا ll=lat,lon)
        var m3d = Regex.Match(text, @"!3d(-?\d+(?:\.\d+)?)!4d(-?\d+(?:\.\d+)?)");
        if (m3d.Success &&
            double.TryParse(m3d.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lat) &&
            double.TryParse(m3d.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
        {
            var u = CoordinateConverter.LatLonToUtm(lat, lon, defaultZone);
            easting = u.Easting; northing = u.Northing; wasGeographic = true;
            return true;
        }

        var mUrl = Regex.Match(text, @"(?:@|[?&](?:q|ll|query|center)=)(-?\d+(?:\.\d+)?)\s*[,،\s+]\s*(-?\d+(?:\.\d+)?)");
        if (mUrl.Success &&
            double.TryParse(mUrl.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lat) &&
            double.TryParse(mUrl.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lon) &&
            Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180)
        {
            var u = CoordinateConverter.LatLonToUtm(lat, lon, defaultZone);
            easting = u.Easting; northing = u.Northing; wasGeographic = true;
            return true;
        }

        // 2. دو عدد جداشده با اسپیس، کاما، ویرگول فارسی، سمی‌کالن یا Tab
        var parts = text.Split(new[] { ',', '،', ';', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double v1) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double v2))
        {
            if (Math.Abs(v1) <= 90.0 && Math.Abs(v2) <= 180.0)
            {
                lat = v1; lon = v2; wasGeographic = true;
                var u = CoordinateConverter.LatLonToUtm(lat, lon, defaultZone);
                easting = u.Easting; northing = u.Northing;
                return true;
            }
            if (v1 > 1000 && v2 > 1000)
            {
                easting = v1; northing = v2; wasGeographic = false;
                var g = CoordinateConverter.UtmToLatLon(easting, northing, defaultZone, defaultNorthern);
                lat = g.Latitude; lon = g.Longitude;
                return true;
            }
        }

        return false;
    }

    #endregion

    #region توابع کمکی هندسی پایه

    private static List<WorldPoint> EnsureCcw(List<WorldPoint> pts)
    {
        if (SignedArea(pts) < 0) pts.Reverse();
        return pts;
    }

    private static List<List<WorldPoint>> TriangulateEarClipping(List<WorldPoint> poly)
    {
        var result = new List<List<WorldPoint>>();
        if (poly.Count < 3) return result;
        if (poly.Count == 3) { result.Add(new List<WorldPoint>(poly)); return result; }

        var verts = new List<WorldPoint>(poly);
        int guard = verts.Count * verts.Count + 16;

        while (verts.Count > 3 && guard-- > 0)
        {
            bool earFound = false;
            int n = verts.Count;
            for (int i = 0; i < n; i++)
            {
                var prev = verts[(i - 1 + n) % n];
                var curr = verts[i];
                var next = verts[(i + 1) % n];
                if (Cross2D(prev, curr, next) <= 1e-9) continue;

                bool containsOther = false;
                for (int j = 0; j < n; j++)
                {
                    if (j == i || j == (i - 1 + n) % n || j == (i + 1) % n) continue;
                    if (PointInTriangle(verts[j], prev, curr, next)) { containsOther = true; break; }
                }

                if (!containsOther)
                {
                    result.Add(new List<WorldPoint> { prev, curr, next });
                    verts.RemoveAt(i);
                    earFound = true;
                    break;
                }
            }
            if (!earFound) break;
        }
        if (verts.Count == 3) result.Add(verts);
        return result;
    }

    private static List<WorldPoint> ClipConvexPolygon(List<WorldPoint> subject, List<WorldPoint> clip)
    {
        var output = new List<WorldPoint>(subject);
        int cn = clip.Count;
        for (int i = 0; i < cn; i++)
        {
            var cp1 = clip[i];
            var cp2 = clip[(i + 1) % cn];
            var input = output;
            output = new List<WorldPoint>();
            if (input.Count == 0) break;

            var s = input[^1];
            foreach (var e in input)
            {
                bool eInside = Cross2D(cp1, cp2, e) >= -1e-9;
                bool sInside = Cross2D(cp1, cp2, s) >= -1e-9;
                if (eInside)
                {
                    if (!sInside && TryLineIntersection(s, e, cp1, cp2, out var inter)) output.Add(inter);
                    output.Add(e);
                }
                else if (sInside && TryLineIntersection(s, e, cp1, cp2, out var inter2))
                {
                    output.Add(inter2);
                }
                s = e;
            }
        }
        return output;
    }

    public static bool PointInPolygon(double x, double y, IReadOnlyList<SurveyPoint> pts)
    {
        int n = pts.Count;
        if (n < 3) return false;
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = pts[i].Easting, yi = pts[i].Northing;
            double xj = pts[j].Easting, yj = pts[j].Northing;
            bool intersect = ((yi > y) != (yj > y)) &&
                             (x < (xj - xi) * (y - yi) / ((yj - yi) == 0 ? 1e-12 : (yj - yi)) + xi);
            if (intersect) inside = !inside;
        }
        return inside;
    }

    public static bool PointInWorldPolygon(double x, double y, IReadOnlyList<WorldPoint> pts)
    {
        int n = pts.Count;
        if (n < 3) return false;
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = pts[i].X, yi = pts[i].Y;
            double xj = pts[j].X, yj = pts[j].Y;
            bool intersect = ((yi > y) != (yj > y)) &&
                             (x < (xj - xi) * (y - yi) / ((yj - yi) == 0 ? 1e-12 : (yj - yi)) + xi);
            if (intersect) inside = !inside;
        }
        return inside;
    }

    private static bool PointInTriangle(WorldPoint p, WorldPoint a, WorldPoint b, WorldPoint c)
        => Cross2D(a, b, p) >= -1e-9 && Cross2D(b, c, p) >= -1e-9 && Cross2D(c, a, p) >= -1e-9;

    private static double Cross2D(WorldPoint a, WorldPoint b, WorldPoint c)
        => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    public static double SignedArea(IReadOnlyList<WorldPoint> pts)
    {
        if (pts.Count < 3) return 0;
        double sum = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % pts.Count];
            sum += (a.X * b.Y - b.X * a.Y);
        }
        return sum * 0.5;
    }

    #endregion

    /// <summary>افراز یک پلیگون به N قطعه کاملاً مساوی (۲ تا ۲۰ قطعه) در راستای زاویه دلخواه</summary>
    public static List<List<WorldPoint>> SplitPolygonIntoEqualParts(
        IReadOnlyList<WorldPoint> worldPoly,
        int partsCount,
        double cutAngleDegrees)
    {
        var result = new List<List<WorldPoint>>();
        if (worldPoly.Count < 3 || partsCount < 2)
        {
            if (worldPoly.Count >= 3) result.Add(worldPoly.ToList());
            return result;
        }

        var remaining = EnsureCcw(worldPoly.ToList());
        double rad = cutAngleDegrees * Math.PI / 180.0;
        double cos = Math.Cos(-rad), sin = Math.Sin(-rad);
        double invCos = Math.Cos(rad), invSin = Math.Sin(rad);

        for (int k = partsCount; k >= 2; k--)
        {
            if (remaining.Count < 3) break;
            double cx = remaining.Average(p => p.X);
            double cy = remaining.Average(p => p.Y);

            var rot = remaining.Select(p =>
            {
                double lx = p.X - cx, ly = p.Y - cy;
                return new WorldPoint(lx * cos - ly * sin, lx * sin + ly * cos);
            }).ToList();

            double remArea = Math.Abs(SignedArea(rot));
            if (remArea < 1e-4) break;
            double sliceTarget = remArea / k;

            double lo = rot.Min(p => p.X), hi = rot.Max(p => p.X);
            for (int iter = 0; iter < 40; iter++)
            {
                double mid = (lo + hi) * 0.5;
                var left = ClipHalfPlaneX(rot, mid, keepLeft: true);
                if (Math.Abs(SignedArea(left)) < sliceTarget) lo = mid;
                else hi = mid;
            }

            double cutX = (lo + hi) * 0.5;
            var pieceRot = ClipHalfPlaneX(rot, cutX, keepLeft: true);
            var restRot = ClipHalfPlaneX(rot, cutX, keepLeft: false);

            var pieceWorld = pieceRot.Select(p => new WorldPoint(cx + p.X * invCos - p.Y * invSin, cy + p.X * invSin + p.Y * invCos)).ToList();
            if (pieceWorld.Count >= 3) result.Add(pieceWorld);

            remaining = restRot.Select(p => new WorldPoint(cx + p.X * invCos - p.Y * invSin, cy + p.X * invSin + p.Y * invCos)).ToList();
        }

        if (remaining.Count >= 3) result.Add(remaining);
        return result;
    }

    /// <summary>افراز دو محوره (شطرنجی): تقسیم به ردیف × ستون قطعه مساوی در راستای دو محور عمود بر هم</summary>
    public static List<List<WorldPoint>> SplitPolygonGrid(
        IReadOnlyList<WorldPoint> worldPoly,
        int rows,
        int cols,
        double primaryAngleDegrees)
    {
        var strips = rows > 1
            ? SplitPolygonIntoEqualParts(worldPoly, rows, primaryAngleDegrees)
            : new List<List<WorldPoint>> { worldPoly.ToList() };

        if (cols <= 1) return strips;

        double secondaryAngle = (primaryAngleDegrees + 90.0) % 180.0;
        var allCells = new List<List<WorldPoint>>();
        foreach (var strip in strips)
        {
            var cells = SplitPolygonIntoEqualParts(strip, cols, secondaryAngle);
            allCells.AddRange(cells);
        }
        return allCells;
    }


    #region نسخه 1.7.0 — محاسبه اصلاحی یک ضلع، تجمیع/کسر قطعات و کروکی‌ساز پیمایش (Traverse)

    public sealed record EdgeSetbackResult(
        List<WorldPoint> RemainingPolygon,
        List<WorldPoint> CutStripPolygon,
        double BeforeAreaSqMeters,
        double CutAreaSqMeters,
        double RemainingAreaSqMeters);

    /// <summary>
    /// محاسبه اصلاحی و عقب‌نشینی یک ضلع مشخص (مثلاً عقب‌نشینی ۳ متری از ضلع A-B):
    /// مساحت قبل از اصلاحی، مساحت در مسیر تعریض و مساحت باقیمانده را همراه با هر دو پلیگون برمی‌گرداند.
    /// </summary>
    public static EdgeSetbackResult? ComputeEdgeSetbackCut(
        IReadOnlyList<SurveyPoint> points,
        int edgeIndex,
        double setbackMeters,
        bool useGroundArea = true)
    {
        if (points.Count < 3 || edgeIndex < 0 || edgeIndex >= points.Count || setbackMeters <= 1e-4)
            return null;

        double cx = points.Average(p => p.Easting);
        double cy = points.Average(p => p.Northing);
        double k = CoordinateConverter.ComputeUtmPointScaleFactor(cx, cy, points[0].UtmZone, points[0].IsNorthernHemisphere);
        double areaFactor = useGroundArea ? (1.0 / (k * k)) : 1.0;

        var rawLocal = points.Select(p => new WorldPoint(p.Easting - cx, p.Northing - cy)).ToList();
        bool wasCw = SignedArea(rawLocal) < 0;

        // مختصات دو سر ضلع انتخابی در فضای محلی
        var pA = rawLocal[edgeIndex];
        var pB = rawLocal[(edgeIndex + 1) % rawLocal.Count];
        double dx = pB.X - pA.X;
        double dy = pB.Y - pA.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) return null;

        // بردار نرمال به سمت داخل پلیگون
        // برای CCW: چپ ضلع (-dy, dx) داخل است؛ برای CW: راست ضلع (dy, -dx) داخل است
        double nx = wasCw ? (dy / len) : (-dy / len);
        double ny = wasCw ? (-dx / len) : (dx / len);

        // زاویه چرخش تا نرمال داخلی منطبق بر محور +X شود
        double angleRad = Math.Atan2(ny, nx);
        double cos = Math.Cos(-angleRad), sin = Math.Sin(-angleRad);
        double invCos = Math.Cos(angleRad), invSin = Math.Sin(angleRad);

        var rotPoly = rawLocal.Select(p => new WorldPoint(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos)).ToList();
        rotPoly = EnsureCcw(rotPoly);

        double edgeX = pA.X * cos - pA.Y * sin;
        double cutX = edgeX + setbackMeters;

        var cutRot = CleanCloseVertices(ClipHalfPlaneX(rotPoly, cutX, keepLeft: true));
        var remRot = CleanCloseVertices(ClipHalfPlaneX(rotPoly, cutX, keepLeft: false));

        if (cutRot.Count < 3 || remRot.Count < 3) return null;

        double beforeArea = Math.Abs(SignedArea(rotPoly)) * areaFactor;
        double cutArea = Math.Abs(SignedArea(cutRot)) * areaFactor;
        double remArea = Math.Abs(SignedArea(remRot)) * areaFactor;

        List<WorldPoint> Unrot(List<WorldPoint> pts) => pts.Select(p =>
            new WorldPoint(p.X * invCos - p.Y * invSin + cx, p.X * invSin + p.Y * invCos + cy)).ToList();

        return new EdgeSetbackResult(Unrot(remRot), Unrot(cutRot), beforeArea, cutArea, remArea);
    }

    /// <summary>تجمیع (ادغام) دو یا چند محدوده بسته به یک محدوده بیرونی یکپارچه (با حفظ گوشه‌های دقیق)</summary>
    public static List<WorldPoint> MergePolygons(IReadOnlyList<SurveyFeature> features)
    {
        var valid = features.Where(f => f.IsClosedPolygon && f.Points.Count >= 3).ToList();
        if (valid.Count == 0) return new List<WorldPoint>();
        if (valid.Count == 1) return valid[0].Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();

        // استخراج اضلاع غیرمشترک و ساخت حلقه بیرونی (یا پوش محدب/مقعر دقیق برای قطعات همپوشان یا مجاور)
        double ox = valid.SelectMany(f => f.Points).Average(p => p.Easting);
        double oy = valid.SelectMany(f => f.Points).Average(p => p.Northing);

        var polys = valid.Select(f =>
            EnsureCcw(f.Points.Select(p => new WorldPoint(p.Easting - ox, p.Northing - oy)).ToList())).ToList();

        // جمع‌آوری تمام اضلاع شکسته‌شده در نقاط تقاطع و فیلتر اضلاع درونی
        var allEdges = new List<(WorldPoint A, WorldPoint B)>();
        foreach (var poly in polys)
        {
            for (int i = 0; i < poly.Count; i++)
                allEdges.Add((poly[i], poly[(i + 1) % poly.Count]));
        }

        var splitSegments = new List<(WorldPoint A, WorldPoint B)>();
        for (int i = 0; i < allEdges.Count; i++)
        {
            var e = allEdges[i];
            var ts = new List<double> { 0.0, 1.0 };
            for (int j = 0; j < allEdges.Count; j++)
            {
                if (i == j) continue;
                if (TrySegmentIntersectionT(e.A, e.B, allEdges[j].A, allEdges[j].B, out double t) && t > 1e-5 && t < 1.0 - 1e-5)
                    ts.Add(t);
            }
            ts.Sort();
            for (int k = 0; k < ts.Count - 1; k++)
            {
                if (ts[k + 1] - ts[k] < 1e-5) continue;
                var a = Lerp(e.A, e.B, ts[k]);
                var b = Lerp(e.A, e.B, ts[k + 1]);
                var mid = new WorldPoint((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
                // بررسی اینکه نقطه میانی کمی به سمت بیرون (سمت راست ضلع CCW) داخل هیچ پلیگونی نباشد
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-5) continue;
                var outProbe = new WorldPoint(mid.X + (dy / len) * 0.02, mid.Y - (dx / len) * 0.02);
                bool outIsInsideAny = polys.Any(p => PointInWorldPolygon(outProbe.X, outProbe.Y, p));
                if (!outIsInsideAny)
                    splitSegments.Add((a, b));
            }
        }

        // زنجیره‌سازی اضلاع بیرونی به یک حلقه بسته
        var stitched = StitchLongestLoop(splitSegments);
        if (stitched.Count >= 3)
            return CleanCloseVertices(stitched).Select(p => new WorldPoint(p.X + ox, p.Y + oy)).ToList();

        // Fallback امن: پوش محدب تمام نقاط
        var allPts = polys.SelectMany(p => p).ToList();
        return ComputeConvexHull(allPts).Select(p => new WorldPoint(p.X + ox, p.Y + oy)).ToList();
    }

    /// <summary>کسر محدوده B از محدوده A (محاسبه بخش باقی‌مانده از A پس از حذف اشتراک با B)</summary>
    public static List<WorldPoint> SubtractPolygon(SurveyFeature subjectFeature, SurveyFeature clipFeature)
    {
        if (subjectFeature.Points.Count < 3 || clipFeature.Points.Count < 3)
            return subjectFeature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();

        double ox = subjectFeature.Points.Average(p => p.Easting);
        double oy = subjectFeature.Points.Average(p => p.Northing);

        var polyA = EnsureCcw(subjectFeature.Points.Select(p => new WorldPoint(p.Easting - ox, p.Northing - oy)).ToList());
        var polyB = EnsureCcw(clipFeature.Points.Select(p => new WorldPoint(p.Easting - ox, p.Northing - oy)).ToList());

        var edgesA = Enumerable.Range(0, polyA.Count).Select(i => (A: polyA[i], B: polyA[(i + 1) % polyA.Count])).ToList();
        var edgesB = Enumerable.Range(0, polyB.Count).Select(i => (A: polyB[i], B: polyB[(i + 1) % polyB.Count])).ToList();

        var keepSegs = new List<(WorldPoint A, WorldPoint B)>();

        // بخش‌هایی از اضلاع A که بیرون B هستند
        foreach (var e in edgesA)
        {
            var ts = new List<double> { 0.0, 1.0 };
            foreach (var eb in edgesB)
                if (TrySegmentIntersectionT(e.A, e.B, eb.A, eb.B, out double t) && t > 1e-5 && t < 1.0 - 1e-5) ts.Add(t);
            ts.Sort();
            for (int k = 0; k < ts.Count - 1; k++)
            {
                if (ts[k + 1] - ts[k] < 1e-5) continue;
                var a = Lerp(e.A, e.B, ts[k]);
                var b = Lerp(e.A, e.B, ts[k + 1]);
                var mid = new WorldPoint((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
                if (!PointInWorldPolygon(mid.X, mid.Y, polyB))
                    keepSegs.Add((a, b));
            }
        }

        // بخش‌هایی از اضلاع B (معکوس‌شده) که داخل A هستند
        foreach (var e in edgesB)
        {
            var ts = new List<double> { 0.0, 1.0 };
            foreach (var ea in edgesA)
                if (TrySegmentIntersectionT(e.A, e.B, ea.A, ea.B, out double t) && t > 1e-5 && t < 1.0 - 1e-5) ts.Add(t);
            ts.Sort();
            for (int k = 0; k < ts.Count - 1; k++)
            {
                if (ts[k + 1] - ts[k] < 1e-5) continue;
                var a = Lerp(e.A, e.B, ts[k]);
                var b = Lerp(e.A, e.B, ts[k + 1]);
                var mid = new WorldPoint((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
                if (PointInWorldPolygon(mid.X, mid.Y, polyA))
                    keepSegs.Add((b, a)); // جهت معکوس برای بستن حلقه تفاضل
            }
        }

        var loop = StitchLongestLoop(keepSegs);
        if (loop.Count >= 3)
            return CleanCloseVertices(loop).Select(p => new WorldPoint(p.X + ox, p.Y + oy)).ToList();

        return subjectFeature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
    }

    public sealed record TraverseLeg(double LengthMeters, double AzimuthDegrees);
    public sealed record TraverseBuildResult(List<WorldPoint> Points, double ClosureErrorMeters, double TotalLengthMeters);

    /// <summary>ساخت پلیگون دقیق از روی نقطه شروع و جدول طول اضلاع و آزیموت‌ها (کروکی‌ساز / پیمایش)</summary>
    public static TraverseBuildResult BuildTraversePolygon(double startEasting, double startNorthing, IReadOnlyList<TraverseLeg> legs, bool autoClose = true)
    {
        var pts = new List<WorldPoint> { new WorldPoint(startEasting, startNorthing) };
        double curE = startEasting, curN = startNorthing;
        double totalLen = 0;

        foreach (var leg in legs)
        {
            if (leg.LengthMeters <= 0) continue;
            double rad = leg.AzimuthDegrees * Math.PI / 180.0;
            curE += leg.LengthMeters * Math.Sin(rad);
            curN += leg.LengthMeters * Math.Cos(rad);
            totalLen += leg.LengthMeters;
            pts.Add(new WorldPoint(curE, curN));
        }

        double closureErr = Math.Sqrt((curE - startEasting) * (curE - startEasting) + (curN - startNorthing) * (curN - startNorthing));

        // اگر نقطه پایانی خیلی نزدیک نقطه شروع است یا autoClose فعال و بیش از ۳ نقطه داریم، نقطه تکراری آخر را حذف می‌کنیم
        if (autoClose && pts.Count > 3 && closureErr < Math.Max(0.25, totalLen * 0.01))
            pts.RemoveAt(pts.Count - 1);

        return new TraverseBuildResult(pts, closureErr, totalLen);
    }

    private static WorldPoint Lerp(WorldPoint a, WorldPoint b, double t)
        => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static bool TrySegmentIntersectionT(WorldPoint p1, WorldPoint p2, WorldPoint p3, WorldPoint p4, out double t)
    {
        t = 0;
        double dx1 = p2.X - p1.X, dy1 = p2.Y - p1.Y;
        double dx2 = p4.X - p3.X, dy2 = p4.Y - p3.Y;
        double denom = dx1 * dy2 - dy1 * dx2;
        if (Math.Abs(denom) < 1e-9) return false;
        double dx3 = p3.X - p1.X, dy3 = p3.Y - p1.Y;
        double t1 = (dx3 * dy2 - dy3 * dx2) / denom;
        double t2 = (dx3 * dy1 - dy3 * dx1) / denom;
        if (t1 >= -1e-6 && t1 <= 1.0 + 1e-6 && t2 >= -1e-6 && t2 <= 1.0 + 1e-6)
        {
            t = Math.Clamp(t1, 0.0, 1.0);
            return true;
        }
        return false;
    }

    private static List<WorldPoint> StitchLongestLoop(List<(WorldPoint A, WorldPoint B)> segments)
    {
        var remaining = new List<(WorldPoint A, WorldPoint B)>(segments);
        List<WorldPoint> bestLoop = new();
        double bestArea = 0;

        while (remaining.Count > 0)
        {
            var first = remaining[0];
            remaining.RemoveAt(0);
            var chain = new List<WorldPoint> { first.A, first.B };

            bool extended = true;
            while (extended && remaining.Count > 0)
            {
                extended = false;
                var tail = chain[^1];
                int bestIdx = -1;
                double bestDist = 0.15; // تلورانس اتصال 15 سانتی‌متر
                for (int i = 0; i < remaining.Count; i++)
                {
                    double d = Dist(tail, remaining[i].A);
                    if (d < bestDist) { bestDist = d; bestIdx = i; }
                }
                if (bestIdx >= 0)
                {
                    var seg = remaining[bestIdx];
                    remaining.RemoveAt(bestIdx);
                    chain.Add(seg.B);
                    extended = true;
                    if (chain.Count >= 4 && Dist(chain[0], chain[^1]) < 0.15)
                    {
                        chain.RemoveAt(chain.Count - 1);
                        break;
                    }
                }
            }

            if (chain.Count >= 3)
            {
                double area = Math.Abs(SignedArea(chain));
                if (area > bestArea)
                {
                    bestArea = area;
                    bestLoop = chain;
                }
            }
        }
        return bestLoop;
    }

    private static double Dist(WorldPoint a, WorldPoint b)
        => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static List<WorldPoint> ComputeConvexHull(List<WorldPoint> pts)
    {
        if (pts.Count <= 3) return pts;
        var sorted = pts.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        var lower = new List<WorldPoint>();
        foreach (var p in sorted)
        {
            while (lower.Count >= 2 && Cross2D(lower[^2], lower[^1], p) <= 0) lower.RemoveAt(lower.Count - 1);
            lower.Add(p);
        }
        var upper = new List<WorldPoint>();
        for (int i = sorted.Count - 1; i >= 0; i--)
        {
            var p = sorted[i];
            while (upper.Count >= 2 && Cross2D(upper[^2], upper[^1], p) <= 0) upper.RemoveAt(upper.Count - 1);
            upper.Add(p);
        }
        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower;
    }

    #endregion

    #region تحلیل حدود اربعه، معابر مجاور و تداخل (نسخه 1.7.0)

    public class ParcelContextAnalysis
    {
        public string NorthStreet { get; set; } = string.Empty;
        public string SouthStreet { get; set; } = string.Empty;
        public string EastStreet { get; set; } = string.Empty;
        public string WestStreet { get; set; } = string.Empty;

        public string NorthNeighbor { get; set; } = string.Empty;
        public string SouthNeighbor { get; set; } = string.Empty;
        public string EastNeighbor { get; set; } = string.Empty;
        public string WestNeighbor { get; set; } = string.Empty;

        public double GrossAreaSqMeters { get; set; }
        public double StreetDeductionSqMeters { get; set; }
        public double NetClearAreaSqMeters { get; set; }
        public bool HasDwgStreetLineCrossing { get; set; }
        public double NorthEdgeLengthMeters { get; set; }
        public double SouthEdgeLengthMeters { get; set; }
        public double EastEdgeLengthMeters { get; set; }
        public double WestEdgeLengthMeters { get; set; }

        public List<string> OverlapWarnings { get; set; } = new();
        public bool HasAnyDetectedInfo =>
            GrossAreaSqMeters > 0.01 ||
            !string.IsNullOrWhiteSpace(NorthStreet) || !string.IsNullOrWhiteSpace(SouthStreet) ||
            !string.IsNullOrWhiteSpace(EastStreet) || !string.IsNullOrWhiteSpace(WestStreet) ||
            !string.IsNullOrWhiteSpace(NorthNeighbor) || !string.IsNullOrWhiteSpace(SouthNeighbor) ||
            !string.IsNullOrWhiteSpace(EastNeighbor) || !string.IsNullOrWhiteSpace(WestNeighbor) ||
            OverlapWarnings.Count > 0;
    }

    public static ParcelContextAnalysis AnalyzeParcelContext(
        SurveyFeature target,
        IReadOnlyList<SurveyFeature> allFeatures,
        CadRenderModel? cadModel)
    {
        var result = new ParcelContextAnalysis();
        if (target.Points.Count < 3) return result;

        target.UpdateBounds();
        result.GrossAreaSqMeters = target.Metrics.GroundAreaSqMeters > 0 ? target.Metrics.GroundAreaSqMeters : target.Metrics.PlanarAreaSqMeters;
        result.StreetDeductionSqMeters = target.ReformAreaSqMeters;
        result.NetClearAreaSqMeters = target.ReformAreaSqMeters > 0.01
            ? target.NetRemainingAreaSqMeters
            : result.GrossAreaSqMeters;
        double cx = (target.MinX + target.MaxX) * 0.5;
        double cy = (target.MinY + target.MaxY) * 0.5;
        double halfW = Math.Max(1.0, (target.MaxX - target.MinX) * 0.5);
        double halfH = Math.Max(1.0, (target.MaxY - target.MinY) * 0.5);

        // ۱. تحلیل تداخل و هم‌جواری با سایر محدوده‌های پروژه
        var targetPoly = target.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        double bestN = double.MaxValue, bestS = double.MaxValue, bestE = double.MaxValue, bestW = double.MaxValue;

        foreach (var other in allFeatures)
        {
            if (ReferenceEquals(other, target) || other.Id == target.Id || !other.IsVisible || other.Points.Count < 3)
                continue;

            other.UpdateBounds();
            if (other.MaxX >= target.MinX && other.MinX <= target.MaxX &&
                other.MaxY >= target.MinY && other.MinY <= target.MaxY)
            {
                var ov = ComputePairOverlap(target, other, useGroundArea: true);
                if (ov != null && ov.OverlapAreaSqMeters > 0.05)
                {
                    result.OverlapWarnings.Add($"تداخل با محدوده «{other.EffectiveOwnerName}» به مساحت {ov.OverlapAreaSqMeters:N2} مترمربع");
                }
            }

            double ocx = (other.MinX + other.MaxX) * 0.5;
            double ocy = (other.MinY + other.MaxY) * 0.5;
            double dx = ocx - cx;
            double dy = ocy - cy;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist > halfW + halfH + 60.0) continue;

            string label = string.IsNullOrWhiteSpace(other.ParcelNumber)
                ? other.EffectiveOwnerName
                : $"پلاک {other.ParcelNumber} ({other.EffectiveOwnerName})";

            if (Math.Abs(dy) >= Math.Abs(dx))
            {
                if (dy > 0 && dist < bestN) { bestN = dist; result.NorthNeighbor = label; }
                else if (dy < 0 && dist < bestS) { bestS = dist; result.SouthNeighbor = label; }
            }
            else
            {
                if (dx > 0 && dist < bestE) { bestE = dist; result.EastNeighbor = label; }
                else if (dx < 0 && dist < bestW) { bestW = dist; result.WestNeighbor = label; }
            }
        }

        // ۲. استخراج دسترسی به معابر و عرض معبر از متون نقشه DWG
        if (cadModel != null && cadModel.Texts.Count > 0)
        {
            double searchMargin = 45.0;
            double dN = double.MaxValue, dS = double.MaxValue, dE = double.MaxValue, dW = double.MaxValue;
            var streetRx = new System.Text.RegularExpressions.Regex(
                @"(?:ST\s*[:\-]?\s*\d+(?:\.\d+)?|^\d+(?:\.\d+)?\s*(?:M|m|متر)|معبر|خیابان|کوچه|بلوار|گذر)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            foreach (var txt in cadModel.Texts)
            {
                string rawTxt = string.IsNullOrWhiteSpace(txt.CleanedText) ? txt.RawText : txt.CleanedText;
                if (string.IsNullOrWhiteSpace(rawTxt)) continue;
                if (txt.X < target.MinX - searchMargin || txt.X > target.MaxX + searchMargin ||
                    txt.Y < target.MinY - searchMargin || txt.Y > target.MaxY + searchMargin)
                    continue;

                bool isStreetLayer = txt.LayerName.Contains("mabar", StringComparison.OrdinalIgnoreCase) ||
                                     txt.LayerName.Contains("road", StringComparison.OrdinalIgnoreCase) ||
                                     txt.LayerName.Contains("street", StringComparison.OrdinalIgnoreCase) ||
                                     txt.LayerName.Contains("arz", StringComparison.OrdinalIgnoreCase);

                string clean = rawTxt.Trim();
                if (!isStreetLayer && !streetRx.IsMatch(clean))
                    continue;

                // اگر داخل خود ملک بود صرف‌نظر کن
                if (PointInPolygon(txt.X, txt.Y, target.Points))
                    continue;

                double dx = txt.X - cx;
                double dy = txt.Y - cy;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                string formatted = FormatStreetLabel(clean);

                if (Math.Abs(dy) >= Math.Abs(dx))
                {
                    if (dy > 0 && dist < dN) { dN = dist; result.NorthStreet = formatted; }
                    else if (dy < 0 && dist < dS) { dS = dist; result.SouthStreet = formatted; }
                }
                else
                {
                    if (dx > 0 && dist < dE) { dE = dist; result.EastStreet = formatted; }
                    else if (dx < 0 && dist < dW) { dW = dist; result.WestStreet = formatted; }
                }
            }
        }

        // ۳. بررسی برخورد خطوط معبر طرح تفصیلی (DWG) با داخل ملک
        if (cadModel != null && cadModel.Polylines.Count > 0)
        {
            foreach (var pl in cadModel.Polylines)
            {
                if (pl.Points.Count < 2) continue;
                bool isMabar = pl.LayerName.Contains("mabar", StringComparison.OrdinalIgnoreCase) ||
                               pl.LayerName.Contains("road", StringComparison.OrdinalIgnoreCase) ||
                               pl.LayerName.Contains("street", StringComparison.OrdinalIgnoreCase);
                if (!isMabar) continue;
                if (pl.MaxX < target.MinX || pl.MinX > target.MaxX || pl.MaxY < target.MinY || pl.MinY > target.MaxY) continue;
                for (int i = 0; i < pl.Points.Count; i++)
                {
                    if (PointInPolygon(pl.Points[i].X, pl.Points[i].Y, target.Points))
                    {
                        result.HasDwgStreetLineCrossing = true;
                        break;
                    }
                }
                if (result.HasDwgStreetLineCrossing) break;
            }
        }

        // محاسبه طول اضلاع در چهار جهت اصلی (شمال، جنوب، شرق، غرب)
        if (target.Metrics?.Edges != null && target.Metrics.Edges.Count > 0)
        {
            foreach (var edge in target.Metrics.Edges)
            {
                double edx = edge.MidX - cx;
                double edy = edge.MidY - cy;
                double elen = edge.GroundLengthMeters > 0 ? edge.GroundLengthMeters : edge.PlanarLengthMeters;
                if (Math.Abs(edy) >= Math.Abs(edx))
                {
                    if (edy >= 0) result.NorthEdgeLengthMeters += elen;
                    else result.SouthEdgeLengthMeters += elen;
                }
                else
                {
                    if (edx >= 0) result.EastEdgeLengthMeters += elen;
                    else result.WestEdgeLengthMeters += elen;
                }
            }
        }

        var pzWarnings = CheckProtectedZoneCollisions(target, allFeatures);
        result.OverlapWarnings.AddRange(pzWarnings);
        return result;
    }

    private static string FormatStreetLabel(string raw)
    {
        var m = System.Text.RegularExpressions.Regex.Match(raw, @"ST\s*[:\-]?\s*(\d+(?:\.\d+)?)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success) return $"معبر به عرض {m.Groups[1].Value} متر ({raw})";
        var m2 = System.Text.RegularExpressions.Regex.Match(raw, @"(\d+(?:\.\d+)?)\s*(?:m|متر)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m2.Success && !raw.Contains("متر")) return $"معبر به عرض {m2.Groups[1].Value} متر ({raw})";
        return raw;
    }

    public static string BuildAutoParcelDescription(ParcelContextAnalysis a, bool persianDigits)
    {
        if (!a.HasAnyDetectedInfo) return string.Empty;
        var lines = new List<string>();

        if (a.StreetDeductionSqMeters > 0.01)
        {
            lines.Add($"وضعیت قرارگیری در مسیر معبر: این ملک به مساحت {a.StreetDeductionSqMeters:N2} مترمربع در مسیر تعریض و اصلاحی معبر قرار گرفته است که پس از کسر مقدار مذکور، مساحت {a.NetClearAreaSqMeters:N2} مترمربع از کل عرصه ({a.GrossAreaSqMeters:N2} مترمربع) بلامانع باقی می‌ماند.");
        }
        else if (a.HasDwgStreetLineCrossing)
        {
            lines.Add($"وضعیت قرارگیری در مسیر معبر: بخشی از عرصه با خطوط معبر طرح تفصیلی تداخل دارد (جهت محاسبه دقیق متراژ کسری و مساحت بلامانع، ابزار اصلاحی معبر در بخش شهرسازی را اعمال نمایید).");
        }
        else if (a.GrossAreaSqMeters > 0.01)
        {
            lines.Add($"وضعیت قرارگیری در مسیر معبر: تداخلی با مسیر تعریض و اصلاحی معبر ثبت نشده و کل مساحت {a.GrossAreaSqMeters:N2} مترمربع بلامانع می‌باشد.");
        }
        string LenTag(double len) => len > 0.05 ? $" (به طول {len:N2} متر)" : string.Empty;
        var access = new List<string>();
        if (!string.IsNullOrWhiteSpace(a.NorthStreet)) access.Add($"شمالاً: {a.NorthStreet}{LenTag(a.NorthEdgeLengthMeters)}");
        if (!string.IsNullOrWhiteSpace(a.SouthStreet)) access.Add($"جنوباً: {a.SouthStreet}{LenTag(a.SouthEdgeLengthMeters)}");
        if (!string.IsNullOrWhiteSpace(a.EastStreet)) access.Add($"شرقاً: {a.EastStreet}{LenTag(a.EastEdgeLengthMeters)}");
        if (!string.IsNullOrWhiteSpace(a.WestStreet)) access.Add($"غرباً: {a.WestStreet}{LenTag(a.WestEdgeLengthMeters)}");

        if (access.Count > 0)
            lines.Add("وضعیت دسترسی به معابر: این ملک دارای دسترسی از " + string.Join("، ", access) + " است.");

        var adj = new List<string>();
        if (!string.IsNullOrWhiteSpace(a.NorthNeighbor)) adj.Add($"شمالاً به {a.NorthNeighbor}{LenTag(a.NorthEdgeLengthMeters)}");
        if (!string.IsNullOrWhiteSpace(a.SouthNeighbor)) adj.Add($"جنوباً به {a.SouthNeighbor}{LenTag(a.SouthEdgeLengthMeters)}");
        if (!string.IsNullOrWhiteSpace(a.EastNeighbor)) adj.Add($"شرقاً به {a.EastNeighbor}{LenTag(a.EastEdgeLengthMeters)}");
        if (!string.IsNullOrWhiteSpace(a.WestNeighbor)) adj.Add($"غرباً به {a.WestNeighbor}{LenTag(a.WestEdgeLengthMeters)}");

        if (adj.Count > 0)
            lines.Add("حدود اربعه مجاور: " + string.Join("، ", adj) + ".");

        if (a.OverlapWarnings.Count > 0)
            lines.Add("هشدار تداخل: " + string.Join("؛ ", a.OverlapWarnings) + ".");

        string text = string.Join(Environment.NewLine, lines);
        return persianDigits ? PersianTextHelper.ToPersianDigits(text) : text;
    }

    #endregion

    #region پَخ سر نبش، تفکیک چندقطعه‌ای و کنترل حریم قانونی (نسخه 1.7.0)

    public class ChamferResult
    {
        public List<WorldPoint> ResultingPolygon { get; set; } = new();
        public double OriginalAreaSqMeters { get; set; }
        public double CutAreaSqMeters { get; set; }
        public double RemainingAreaSqMeters { get; set; }
        public double ChamferEdgeLengthMeters { get; set; }
    }

    public static ChamferResult? ApplyCornerChamfer(IReadOnlyList<WorldPoint> poly, int cornerIndex, double chamferMeters)
    {
        if (poly.Count < 3 || cornerIndex < 0 || cornerIndex >= poly.Count || chamferMeters <= 0.05)
            return null;

        int n = poly.Count;
        var prev = poly[(cornerIndex - 1 + n) % n];
        var curr = poly[cornerIndex];
        var next = poly[(cornerIndex + 1) % n];

        double len1 = Dist(curr, prev);
        double len2 = Dist(curr, next);
        if (len1 <= chamferMeters * 1.05 || len2 <= chamferMeters * 1.05)
            return null;

        var p1 = new WorldPoint(
            curr.X + (prev.X - curr.X) * (chamferMeters / len1),
            curr.Y + (prev.Y - curr.Y) * (chamferMeters / len1));
        var p2 = new WorldPoint(
            curr.X + (next.X - curr.X) * (chamferMeters / len2),
            curr.Y + (next.Y - curr.Y) * (chamferMeters / len2));

        var newPoly = new List<WorldPoint>(n + 1);
        for (int i = 0; i < n; i++)
        {
            if (i == cornerIndex)
            {
                newPoly.Add(p1);
                newPoly.Add(p2);
            }
            else
            {
                newPoly.Add(poly[i]);
            }
        }

        double origArea = Math.Abs(SignedArea(poly));
        double newArea = Math.Abs(SignedArea(newPoly));
        return new ChamferResult
        {
            ResultingPolygon = newPoly,
            OriginalAreaSqMeters = origArea,
            RemainingAreaSqMeters = newArea,
            CutAreaSqMeters = Math.Max(0, origArea - newArea),
            ChamferEdgeLengthMeters = Dist(p1, p2)
        };
    }

    public class MultiLotResult
    {
        public List<List<WorldPoint>> Lots { get; set; } = new();
        public List<double> LotAreas { get; set; } = new();
        public List<List<WorldPoint>> RoadStrips { get; set; } = new();
        public double TotalRoadAreaSqMeters { get; set; }
    }

    public static MultiLotResult? SubdividePolygonIntoLots(
        IReadOnlyList<WorldPoint> poly,
        int lotCount,
        double roadWidthMeters,
        bool horizontalSplit)
    {
        if (poly.Count < 3 || lotCount < 2 || lotCount > 50) return null;

        // در صورت تقسیم افقی، مختصات را موقتاً 90 درجه می‌چرخانیم
        List<WorldPoint> work = horizontalSplit
            ? poly.Select(p => new WorldPoint(p.Y, -p.X)).ToList()
            : poly.ToList();

        double minX = work.Min(p => p.X);
        double maxX = work.Max(p => p.X);
        double totalSpan = maxX - minX;
        if (totalSpan <= 1.0) return null;

        roadWidthMeters = Math.Max(0, roadWidthMeters);
        double totalRoad = roadWidthMeters * (lotCount - 1);
        if (totalRoad >= totalSpan * 0.7) return null;

        double lotSpan = (totalSpan - totalRoad) / lotCount;
        var result = new MultiLotResult();

        for (int i = 0; i < lotCount; i++)
        {
            double x0 = minX + i * (lotSpan + roadWidthMeters);
            double x1 = x0 + lotSpan;

            var clipped = ClipHalfPlaneX(ClipHalfPlaneX(work, x0, keepLeft: false), x1, keepLeft: true);
            if (clipped.Count >= 3)
            {
                var unrot = horizontalSplit ? clipped.Select(p => new WorldPoint(-p.Y, p.X)).ToList() : clipped;
                result.Lots.Add(unrot);
                result.LotAreas.Add(Math.Abs(SignedArea(unrot)));
            }

            if (roadWidthMeters > 0.05 && i < lotCount - 1)
            {
                double rx0 = x1;
                double rx1 = x1 + roadWidthMeters;
                var road = ClipHalfPlaneX(ClipHalfPlaneX(work, rx0, keepLeft: false), rx1, keepLeft: true);
                if (road.Count >= 3)
                {
                    var unrotRoad = horizontalSplit ? road.Select(p => new WorldPoint(-p.Y, p.X)).ToList() : road;
                    result.RoadStrips.Add(unrotRoad);
                    result.TotalRoadAreaSqMeters += Math.Abs(SignedArea(unrotRoad));
                }
            }
        }

        return result.Lots.Count > 0 ? result : null;
    }

    public static List<string> CheckProtectedZoneCollisions(SurveyFeature target, IReadOnlyList<SurveyFeature> allFeatures)
    {
        var warnings = new List<string>();
        if (target.Points.Count < 2 || target.IsProtectedZone) return warnings;

        foreach (var zone in allFeatures)
        {
            if (!zone.IsProtectedZone || !zone.IsVisible || zone.Id == target.Id || zone.Points.Count < 2)
                continue;

            double buf = Math.Max(1.0, zone.ProtectedBufferMeters);
            double minDist = double.MaxValue;

            foreach (var tp in target.Points)
            {
                var p = new WorldPoint(tp.Easting, tp.Northing);
                int segCount = zone.IsClosedPolygon ? zone.Points.Count : zone.Points.Count - 1;
                for (int i = 0; i < segCount; i++)
                {
                    var a = new WorldPoint(zone.Points[i].Easting, zone.Points[i].Northing);
                    var b = new WorldPoint(zone.Points[(i + 1) % zone.Points.Count].Easting, zone.Points[(i + 1) % zone.Points.Count].Northing);
                    double d = DistancePointToSegment(p, a, b);
                    if (d < minDist) minDist = d;
                }
            }

            if (minDist <= buf)
            {
                warnings.Add($"قرارگیری در حریم قانونی «{zone.Name}» (شعاع حریم {buf:0.#} متر — حداقل فاصله {minDist:N1} متر)");
            }
        }
        return warnings;
    }

    private static double DistancePointToSegment(WorldPoint p, WorldPoint a, WorldPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-9) return Dist(p, a);
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0.0, 1.0);
        return Dist(p, new WorldPoint(a.X + t * dx, a.Y + t * dy));
    }

    #endregion

    #region کنترل کیفیت و خطایابی هندسی نقاط UTM (Geometry QA Check)

    public class GeometryQaReport
    {
        public List<string> Issues { get; set; } = new();
        public bool HasSwappedXY { get; set; }
        public bool HasDuplicates { get; set; }
        public bool HasSelfIntersection { get; set; }
        public bool IsOutsideCadBounds { get; set; }
        public bool HasAnyIssue => Issues.Count > 0;
    }

    public static GeometryQaReport CheckGeometryQuality(SurveyFeature feature, CadRenderModel? cadModel)
    {
        var rep = new GeometryQaReport();
        if (feature.Points.Count == 0) return rep;

        // ۱. تشخیص جابه‌جایی احتمالی X (Easting) و Y (Northing) در محدوده ایران
        int swappedCount = feature.Points.Count(p => p.Easting > 2_000_000 && p.Northing < 1_000_000);
        if (swappedCount > 0)
        {
            rep.HasSwappedXY = true;
            rep.Issues.Add($"احتمال جابه‌جا وارد شدن X و Y در {swappedCount} نقطه (در ایران مقدار Y شمالی معمولاً ۷ رقمی و بزرگ‌تر از ۲٬۵۰۰٬۰۰۰ است).");
        }

        // ۲. نقاط تکراری یا بسیار نزدیک (کمتر از ۵ سانتی‌متر)
        int dupCount = 0;
        for (int i = 0; i < feature.Points.Count; i++)
        {
            for (int j = i + 1; j < feature.Points.Count; j++)
            {
                double dx = feature.Points[i].Easting - feature.Points[j].Easting;
                double dy = feature.Points[i].Northing - feature.Points[j].Northing;
                if (Math.Sqrt(dx * dx + dy * dy) < 0.05) dupCount++;
            }
        }
        if (dupCount > 0)
        {
            rep.HasDuplicates = true;
            rep.Issues.Add($"وجود {dupCount} جفت نقطه تکراری یا با فاصله کمتر از ۵ سانتی‌متر.");
        }

        // ۳. خودتقاطعی (پروانه‌ای شدن اضلاع چندضلعی)
        if (feature.IsClosedPolygon && feature.Points.Count >= 4)
        {
            int n = feature.Points.Count;
            bool crosses = false;
            for (int i = 0; i < n && !crosses; i++)
            {
                var a1 = new WorldPoint(feature.Points[i].Easting, feature.Points[i].Northing);
                var a2 = new WorldPoint(feature.Points[(i + 1) % n].Easting, feature.Points[(i + 1) % n].Northing);
                for (int j = i + 2; j < n; j++)
                {
                    if (i == 0 && j == n - 1) continue;
                    var b1 = new WorldPoint(feature.Points[j].Easting, feature.Points[j].Northing);
                    var b2 = new WorldPoint(feature.Points[(j + 1) % n].Easting, feature.Points[(j + 1) % n].Northing);
                    if (SegmentsProperlyIntersect(a1, a2, b1, b2))
                    {
                        crosses = true;
                        break;
                    }
                }
            }
            if (crosses)
            {
                rep.HasSelfIntersection = true;
                rep.Issues.Add("اضلاع محدوده یکدیگر را قطع کرده‌اند (پروانه‌ای شدن چندضلعی به دلیل ترتیب اشتباه نقاط).");
            }
        }

        // ۴. خروج از محدوده نقشه DWG بارگذاری‌شده
        if (cadModel != null && (cadModel.MaxX > cadModel.MinX && cadModel.MaxY > cadModel.MinY))
        {
            double pad = 5000.0;
            int outside = feature.Points.Count(p =>
                p.Easting < cadModel.MinX - pad || p.Easting > cadModel.MaxX + pad ||
                p.Northing < cadModel.MinY - pad || p.Northing > cadModel.MaxY + pad);
            if (outside > 0)
            {
                rep.IsOutsideCadBounds = true;
                rep.Issues.Add($"{outside} نقطه بیش از ۵ کیلومتر خارج از محدوده نقشه DWG فعلی قرار دارد (زون UTM یا مختصات را بررسی کنید).");
            }
        }

        return rep;
    }

    public static bool AutoFixGeometry(SurveyFeature feature)
    {
        bool changed = false;
        // ۱. اصلاح جابه‌جایی X و Y
        foreach (var p in feature.Points)
        {
            if (p.Easting > 2_000_000 && p.Northing < 1_000_000)
            {
                (p.Easting, p.Northing) = (p.Northing, p.Easting);
                var geo = CoordinateConverter.UtmToLatLon(p.Easting, p.Northing, p.UtmZone, p.IsNorthernHemisphere);
                p.Latitude = geo.Latitude; p.Longitude = geo.Longitude;
                changed = true;
            }
        }

        // ۲. حذف نقاط تکراری
        for (int i = feature.Points.Count - 1; i >= 1; i--)
        {
            bool isDup = false;
            for (int j = 0; j < i; j++)
            {
                double dx = feature.Points[i].Easting - feature.Points[j].Easting;
                double dy = feature.Points[i].Northing - feature.Points[j].Northing;
                if (Math.Sqrt(dx * dx + dy * dy) < 0.05) { isDup = true; break; }
            }
            if (isDup) { feature.Points.RemoveAt(i); changed = true; }
        }

        // ۳. مرتب‌سازی ساعتگرد نقاط حول مرکز ثقل جهت رفع خودتقاطعی
        if (feature.IsClosedPolygon && feature.Points.Count >= 4)
        {
            double cx = feature.Points.Average(p => p.Easting);
            double cy = feature.Points.Average(p => p.Northing);
            var sorted = feature.Points
                .OrderByDescending(p => Math.Atan2(p.Northing - cy, p.Easting - cx))
                .ToList();
            feature.Points.Clear();
            foreach (var sp in sorted) feature.Points.Add(sp);
            changed = true;
        }

        if (changed)
        {
            GeometryCalculator.ReindexAndRelabel(feature.Points);
            feature.Metrics = GeometryCalculator.CalculateMetrics(feature.Points, feature.IsClosedPolygon);
            feature.UpdateBounds();
        }
        return changed;
    }

    private static bool SegmentsProperlyIntersect(WorldPoint a, WorldPoint b, WorldPoint c, WorldPoint d)
    {
        double o1 = Cross(a, b, c), o2 = Cross(a, b, d);
        double o3 = Cross(c, d, a), o4 = Cross(c, d, b);
        return (o1 * o2 < -1e-6) && (o3 * o4 < -1e-6);
    }

    private static double Cross(WorldPoint a, WorldPoint b, WorldPoint c)
        => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    #endregion

}
