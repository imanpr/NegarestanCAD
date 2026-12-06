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
        var closedFeatures = features
            .Where(f => f.IsVisible && f.IsClosedPolygon && f.Points.Count >= 3 && !f.Metrics.HasSelfIntersection)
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

}
