using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// تحلیل‌های هندسی پیشرفته: حریم‌گذاری و عقب‌نشینی خودکار (Offset / Buffer) و تشخیص دقیق همپوشانی (تداخل املاک)
/// </summary>
public static class GeometryAnalysisService
{
    #region حریم‌گذاری و عقب‌نشینی (Offset / Buffer)

    /// <summary>
    /// محاسبه مرز موازی (Offset) برای محدوده بسته (مثبت = حریم بیرونی، منفی = عقب‌نشینی داخلی)
    /// یا کریدور حریم برای مسیر باز (حریم دوطرفه به عرض |offsetMeters|)
    /// </summary>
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

        List<WorldPoint> resultLocal;
        if (feature.IsClosedPolygon && localPts.Count >= 3)
        {
            resultLocal = ComputeClosedPolygonOffset(localPts, feature.OffsetMeters);
        }
        else
        {
            resultLocal = ComputeOpenRouteBuffer(localPts, Math.Abs(feature.OffsetMeters));
        }

        if (resultLocal.Count < 3) return;

        feature.OffsetPolygon = resultLocal.Select(p => new WorldPoint(p.X + cx, p.Y + cy)).ToList();

        double offsetPlanarArea = Math.Abs(SignedArea(resultLocal));
        double k = feature.Metrics.AverageScaleFactor > 0.5 ? feature.Metrics.AverageScaleFactor : 1.0;
        double offsetGroundArea = offsetPlanarArea / (k * k);
        feature.OffsetAreaSqMeters = offsetGroundArea;

        if (feature.IsClosedPolygon && feature.Metrics.IsPolygonClosed)
        {
            feature.OffsetAreaDeltaSqMeters = Math.Abs(offsetGroundArea - feature.Metrics.GroundAreaSqMeters);
        }
        else
        {
            feature.OffsetAreaDeltaSqMeters = offsetGroundArea;
        }
    }

    private static List<WorldPoint> ComputeClosedPolygonOffset(List<WorldPoint> poly, double offset)
    {
        int n = poly.Count;
        if (n < 3) return new List<WorldPoint>();

        double signedArea = SignedArea(poly);
        if (Math.Abs(signedArea) < 1e-6) return new List<WorldPoint>();

        // برای پلیگون CCW بردار نرمال بیرونی (dy, -dx) و برای CW برابر (-dy, dx) است
        double orientSign = signedArea > 0 ? 1.0 : -1.0;

        var shiftedStart = new WorldPoint[n];
        var shiftedEnd = new WorldPoint[n];
        var normals = new WorldPoint[n];

        for (int i = 0; i < n; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % n];
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9)
            {
                normals[i] = new WorldPoint(0, 0);
                shiftedStart[i] = a;
                shiftedEnd[i] = b;
                continue;
            }

            double nx = (dy / len) * orientSign;
            double ny = (-dx / len) * orientSign;
            normals[i] = new WorldPoint(nx, ny);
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
                {
                    result.Add(inter);
                }
                else
                {
                    // محدودسازی گوشه خیلی تیز (Bevel)
                    result.Add(shiftedEnd[prev]);
                    result.Add(shiftedStart[i]);
                }
            }
            else
            {
                result.Add(shiftedStart[i]);
            }
        }

        // اگر عقب‌نشینی داخلی آنقدر بزرگ بود که پلیگون برعکس (منقلب) شد، نامعتبر است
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
            WorldPoint nLeft;
            if (i == 0)
            {
                nLeft = LeftUnitNormal(pts[0], pts[1]);
                leftSide.Add(new WorldPoint(pts[0].X + nLeft.X * halfWidth, pts[0].Y + nLeft.Y * halfWidth));
                rightSide.Add(new WorldPoint(pts[0].X - nLeft.X * halfWidth, pts[0].Y - nLeft.Y * halfWidth));
            }
            else if (i == n - 1)
            {
                nLeft = LeftUnitNormal(pts[n - 2], pts[n - 1]);
                leftSide.Add(new WorldPoint(pts[n - 1].X + nLeft.X * halfWidth, pts[n - 1].Y + nLeft.Y * halfWidth));
                rightSide.Add(new WorldPoint(pts[n - 1].X - nLeft.X * halfWidth, pts[n - 1].Y - nLeft.Y * halfWidth));
            }
            else
            {
                var n1 = LeftUnitNormal(pts[i - 1], pts[i]);
                var n2 = LeftUnitNormal(pts[i], pts[i + 1]);
                double bx = n1.X + n2.X;
                double by = n1.Y + n2.Y;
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
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        return len < 1e-9 ? new WorldPoint(0, 1) : new WorldPoint(-dy / len, dx / len);
    }

    private static bool TryLineIntersection(WorldPoint p1, WorldPoint p2, WorldPoint p3, WorldPoint p4, out WorldPoint inter)
    {
        double x1 = p1.X, y1 = p1.Y, x2 = p2.X, y2 = p2.Y;
        double x3 = p3.X, y3 = p3.Y, x4 = p4.X, y4 = p4.Y;
        double denom = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4);
        if (Math.Abs(denom) < 1e-9)
        {
            inter = p3;
            return false;
        }
        double a = x1 * y2 - y1 * x2;
        double b = x3 * y4 - y3 * x4;
        inter = new WorldPoint(
            (a * (x3 - x4) - (x1 - x2) * b) / denom,
            (a * (y3 - y4) - (y1 - y2) * b) / denom);
        return true;
    }

    #endregion

    #region تشخیص دقیق همپوشانی (تداخل املاک — محدوده‌های محدب و مقعر)

    public static List<FeatureOverlapInfo> DetectAllOverlaps(IReadOnlyList<SurveyFeature> features, bool useGroundArea = true)
    {
        var results = new List<FeatureOverlapInfo>();
        var closedFeatures = features
            .Where(f => f.IsVisible && f.IsClosedPolygon && f.Points.Count >= 3 && !f.Metrics.HasSelfIntersection)
            .ToList();

        for (int i = 0; i < closedFeatures.Count; i++)
        {
            for (int j = i + 1; j < closedFeatures.Count; j++)
            {
                var fa = closedFeatures[i];
                var fb = closedFeatures[j];
                var overlap = ComputePairOverlap(fa, fb, useGroundArea);
                if (overlap != null && overlap.OverlapAreaSqMeters >= 0.05)
                {
                    results.Add(overlap);
                }
            }
        }

        return results;
    }

    private static FeatureOverlapInfo? ComputePairOverlap(SurveyFeature fa, SurveyFeature fb, bool useGroundArea)
    {
        // بررسی سریع کادر محاط (AABB)
        double aMinX = fa.Points.Min(p => p.Easting), aMaxX = fa.Points.Max(p => p.Easting);
        double aMinY = fa.Points.Min(p => p.Northing), aMaxY = fa.Points.Max(p => p.Northing);
        double bMinX = fb.Points.Min(p => p.Easting), bMaxX = fb.Points.Max(p => p.Easting);
        double bMinY = fb.Points.Min(p => p.Northing), bMaxY = fb.Points.Max(p => p.Northing);

        if (aMaxX <= bMinX || bMaxX <= aMinX || aMaxY <= bMinY || bMaxY <= aMinY)
            return null;

        // انتقال به مختصات محلی برای حفظ دقت کامل عددی
        double ox = (aMinX + aMaxX) * 0.5;
        double oy = (aMinY + aMaxY) * 0.5;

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
                double tcx = clipped.Average(p => p.X);
                double tcy = clipped.Average(p => p.Y);
                weightedCx += tcx * area;
                weightedCy += tcy * area;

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
            FeatureAName = fa.Name,
            FeatureBId = fb.Id,
            FeatureBName = fb.Name,
            OverlapAreaSqMeters = finalArea,
            CentroidX = (weightedCx / totalPlanarArea) + ox,
            CentroidY = (weightedCy / totalPlanarArea) + oy,
            OverlapPolygons = overlapPolys
        };
    }

    private static List<WorldPoint> EnsureCcw(List<WorldPoint> pts)
    {
        if (SignedArea(pts) < 0)
            pts.Reverse();
        return pts;
    }

    private static List<List<WorldPoint>> TriangulateEarClipping(List<WorldPoint> poly)
    {
        var result = new List<List<WorldPoint>>();
        if (poly.Count < 3) return result;
        if (poly.Count == 3)
        {
            result.Add(new List<WorldPoint>(poly));
            return result;
        }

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

                if (Cross2D(prev, curr, next) <= 1e-9)
                    continue;

                bool containsOther = false;
                for (int j = 0; j < n; j++)
                {
                    if (j == i || j == (i - 1 + n) % n || j == (i + 1) % n) continue;
                    if (PointInTriangle(verts[j], prev, curr, next))
                    {
                        containsOther = true;
                        break;
                    }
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

        if (verts.Count == 3)
            result.Add(verts);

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
                    if (!sInside && TryLineIntersection(s, e, cp1, cp2, out var inter))
                        output.Add(inter);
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

    private static bool PointInTriangle(WorldPoint p, WorldPoint a, WorldPoint b, WorldPoint c)
    {
        double c1 = Cross2D(a, b, p);
        double c2 = Cross2D(b, c, p);
        double c3 = Cross2D(c, a, p);
        return c1 >= -1e-9 && c2 >= -1e-9 && c3 >= -1e-9;
    }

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
}
