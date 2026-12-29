using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

public sealed record Helmert2DParams(
    double ShiftX,
    double ShiftY,
    double Scale,
    double RotationDegrees,
    double PivotX,
    double PivotY,
    double ResidualMeters);

public sealed record DeedEdgeComparisonRow(
    string EdgeName,
    string Direction,
    double FieldLengthMeters,
    double? DeedLengthMeters,
    double? DeltaMeters,
    string StatusText);

public sealed record DeedComparisonResult(
    double FieldAreaSqMeters,
    double DeedAreaSqMeters,
    double AreaDeltaSqMeters,
    double AreaDeltaPercent,
    bool WithinTolerance,
    string VerdictText,
    List<DeedEdgeComparisonRow> Edges,
    string FormattedReport);

public sealed record LegalBoundarySide(
    string DirectionName,
    double TotalLengthMeters,
    double? EstimatedStreetWidthMeters,
    string NeighborDescription);

public sealed record LegalBoundariesReport(
    List<LegalBoundarySide> Sides,
    double? MaxDetectedStreetWidthMeters,
    string OfficialPersianText);

public sealed record RoadStationRow(
    int Index,
    string StationCode,
    double CumulativeMeters,
    double Easting,
    double Northing,
    double Latitude,
    double Longitude,
    double AzimuthDegrees);

public sealed record RoadStationingResult(
    double TotalLengthMeters,
    double RoadWidthMeters,
    double AsphaltAreaSqMeters,
    double DoubleCurbLengthMeters,
    List<RoadStationRow> Stations);

public enum ThematicColorMode
{
    DefaultManual,
    ByLandUse,
    ByCaseStatus
}

/// <summary>
/// سرویس جامع مهندسی، شهرسازی، کالیبراسیون DWG و تبادل شهریار نسخه 1.9.0
/// </summary>
public static class V19EngineeringService
{
    private static readonly Regex StreetLayerRegex = new(
        @"(^|[\s_\-\.])(mabar|maabar|street|road|alley|avenue|blvd|khiaban|kooche|koche|gozar|tariz|eslahi|asl|rd|st|ave|معبر|خیابان|کوچه|گذر|تعریض|اصلاحی|شارع)($|[\s_\-\.0-9])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    #region 1. کالیبراسیون ۲ نقطه‌ای / Helmert 2D برای رفع شیفت DWG روی ماهواره

    public static Helmert2DParams ComputeHelmert2D(
        WorldPoint dwg1, WorldPoint sat1,
        WorldPoint? dwg2 = null, WorldPoint? sat2 = null,
        bool allowScale = false)
    {
        if (!dwg2.HasValue || !sat2.HasValue)
        {
            return new Helmert2DParams(
                sat1.X - dwg1.X,
                sat1.Y - dwg1.Y,
                1.0,
                0.0,
                dwg1.X,
                dwg1.Y,
                0.0);
        }

        double dxD = dwg2.Value.X - dwg1.X;
        double dyD = dwg2.Value.Y - dwg1.Y;
        double dxS = sat2.Value.X - sat1.X;
        double dyS = sat2.Value.Y - sat1.Y;

        double lenD = Math.Sqrt(dxD * dxD + dyD * dyD);
        double lenS = Math.Sqrt(dxS * dxS + dyS * dyS);
        if (lenD < 1e-4 || lenS < 1e-4)
        {
            return new Helmert2DParams(sat1.X - dwg1.X, sat1.Y - dwg1.Y, 1.0, 0.0, dwg1.X, dwg1.Y, 0.0);
        }

        double angD = Math.Atan2(dyD, dxD);
        double angS = Math.Atan2(dyS, dxS);
        double rotRad = angS - angD;
        while (rotRad > Math.PI) rotRad -= 2 * Math.PI;
        while (rotRad < -Math.PI) rotRad += 2 * Math.PI;

        double scale = allowScale ? Math.Clamp(lenS / lenD, 0.85, 1.15) : 1.0;

        // بررسی خطای باقیمانده روی نقطه دوم
        var transformed2 = TransformWorldPoint(dwg2.Value, new Helmert2DParams(
            sat1.X - dwg1.X, sat1.Y - dwg1.Y, scale, rotRad * 180.0 / Math.PI, dwg1.X, dwg1.Y, 0));
        double residual = Math.Sqrt(Math.Pow(transformed2.X - sat2.Value.X, 2) + Math.Pow(transformed2.Y - sat2.Value.Y, 2));

        return new Helmert2DParams(
            sat1.X - dwg1.X,
            sat1.Y - dwg1.Y,
            scale,
            rotRad * 180.0 / Math.PI,
            dwg1.X,
            dwg1.Y,
            residual);
    }

    public static WorldPoint TransformWorldPoint(WorldPoint pt, Helmert2DParams p)
    {
        double rad = p.RotationDegrees * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        double lx = pt.X - p.PivotX;
        double ly = pt.Y - p.PivotY;
        double rx = (lx * cos - ly * sin) * p.Scale;
        double ry = (lx * sin + ly * cos) * p.Scale;
        return new WorldPoint(p.PivotX + rx + p.ShiftX, p.PivotY + ry + p.ShiftY);
    }

    public static Helmert2DParams InvertHelmert2D(Helmert2DParams p)
    {
        double invScale = Math.Abs(p.Scale) > 1e-9 ? 1.0 / p.Scale : 1.0;
        double newPivotX = p.PivotX + p.ShiftX;
        double newPivotY = p.PivotY + p.ShiftY;
        return new Helmert2DParams(
            -p.ShiftX,
            -p.ShiftY,
            invScale,
            -p.RotationDegrees,
            newPivotX,
            newPivotY,
            0.0);
    }

    public static void ApplyTransformToCadModel(CadRenderModel model, Helmert2DParams p)
    {
        if (model == null) return;

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

        void Expand(double x, double y)
        {
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }

        foreach (var pl in model.Polylines)
        {
            for (int i = 0; i < pl.Points.Count; i++)
            {
                var tp = TransformWorldPoint(pl.Points[i], p);
                pl.Points[i] = tp;
                Expand(tp.X, tp.Y);
            }
            pl.ComputeBounds();
        }

        foreach (var h in model.Hatches)
        {
            foreach (var loop in h.Loops)
            {
                for (int i = 0; i < loop.Count; i++)
                {
                    var tp = TransformWorldPoint(loop[i], p);
                    loop[i] = tp;
                    Expand(tp.X, tp.Y);
                }
            }
            h.ComputeBounds();
        }

        foreach (var c in model.Circles)
        {
            var tp = TransformWorldPoint(new WorldPoint(c.CenterX, c.CenterY), p);
            c.CenterX = tp.X;
            c.CenterY = tp.Y;
            c.Radius *= p.Scale;
            Expand(tp.X - c.Radius, tp.Y - c.Radius);
            Expand(tp.X + c.Radius, tp.Y + c.Radius);
        }

        foreach (var t in model.Texts)
        {
            var tp = TransformWorldPoint(new WorldPoint(t.X, t.Y), p);
            t.X = tp.X;
            t.Y = tp.Y;
            t.RotationDegrees += p.RotationDegrees;
            t.Height *= p.Scale;
            Expand(tp.X, tp.Y);
        }

        for (int i = 0; i < model.SnapPoints.Count; i++)
        {
            var s = model.SnapPoints[i];
            var tp = TransformWorldPoint(new WorldPoint(s.X, s.Y), p);
            model.SnapPoints[i] = new SnapCandidate(tp.X, tp.Y, s.Kind, s.LayerName);
        }

        if (minX < double.PositiveInfinity)
        {
            model.MinX = minX;
            model.MinY = minY;
            model.MaxX = maxX;
            model.MaxY = maxY;
            model.SpatialGrid = new CadSpatialGrid(model, minX, minY, maxX, maxY);
        }
    }

    #endregion

    #region 2. مقایسه سند با وضع موجود (ماده ۱۴۷ / کمیسیون ماده ۱۰۰)

    public static DeedComparisonResult CompareDeedWithField(
        SurveyFeature feature,
        double deedAreaSqMeters,
        IReadOnlyList<double>? deedEdgeLengths,
        bool useGround)
    {
        double fieldArea = useGround ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters;
        double delta = fieldArea - deedAreaSqMeters;
        double pct = deedAreaSqMeters > 1e-6 ? (delta / deedAreaSqMeters) * 100.0 : 0.0;
        bool ok = Math.Abs(pct) <= 5.0;

        string verdict = Math.Abs(delta) < 0.5
            ? "✅ مساحت وضع موجود کاملاً منطبق بر سند ثبتی است."
            : ok
                ? $"✅ اختلاف مساحت ({delta:+0.00;-0.00} مترمربع | {pct:+0.00;-0.00}%) در محدوده تلورانس مجاز ثبتی (۵٪) قرار دارد."
                : delta > 0
                    ? $"⚠️ وضع موجود دارای {delta:F2} مترمربع مازاد ({pct:F2}%) نسبت به سند است (نیازمند بررسی کمیسیون / تصرف)."
                    : $"⚠️ وضع موجود دارای {Math.Abs(delta):F2} مترمربع کسری ({Math.Abs(pct):F2}%) نسبت به سند است (احتمال عقب‌نشینی یا تعریض).";

        var rows = new List<DeedEdgeComparisonRow>();
        int n = feature.Points.Count;
        int edgeCount = feature.IsClosedPolygon ? n : Math.Max(0, n - 1);
        for (int i = 0; i < edgeCount; i++)
        {
            var a = feature.Points[i];
            var b = feature.Points[(i + 1) % n];
            double fLen = i < feature.Metrics.Edges.Count
                ? (useGround ? feature.Metrics.Edges[i].GroundLengthMeters : feature.Metrics.Edges[i].PlanarLengthMeters)
                : Math.Sqrt(Math.Pow(b.Easting - a.Easting, 2) + Math.Pow(b.Northing - a.Northing, 2));
            string dir = ClassifyEdgeDirection(a, b, feature.Metrics.CentroidX, feature.Metrics.CentroidY);
            double? dLen = (deedEdgeLengths != null && i < deedEdgeLengths.Count && deedEdgeLengths[i] > 0)
                ? deedEdgeLengths[i]
                : null;
            double? dEdge = dLen.HasValue ? fLen - dLen.Value : null;
            string st = !dEdge.HasValue
                ? "ثبت نشده در سند"
                : Math.Abs(dEdge.Value) <= 0.25
                    ? "منطبق"
                    : dEdge.Value > 0 ? $"مازاد +{dEdge.Value:F2}م" : $"کسری {dEdge.Value:F2}م";
            rows.Add(new DeedEdgeComparisonRow($"{a.Label} → {b.Label}", dir, Math.Round(fLen, 2), dLen, dEdge.HasValue ? Math.Round(dEdge.Value, 2) : null, st));
        }

        var sb = new StringBuilder();
        sb.AppendLine($"گزارش تطبیق سند با وضع موجود — {feature.EffectiveOwnerName}");
        if (!string.IsNullOrWhiteSpace(feature.ParcelNumber))
            sb.AppendLine($"پلاک ثبتی: {feature.ParcelNumber}");
        sb.AppendLine($"مساحت سند: {deedAreaSqMeters:N2} مترمربع | مساحت وضع موجود: {fieldArea:N2} مترمربع");
        sb.AppendLine($"اختلاف مساحت: {delta:+0.00;-0.00} مترمربع ({pct:+0.00;-0.00}%)");
        sb.AppendLine($"نتیجه بررسی: {verdict}");
        if (rows.Any(r => r.DeedLengthMeters.HasValue))
        {
            sb.AppendLine("مقایسه طول اضلاع:");
            foreach (var r in rows)
            {
                if (r.DeedLengthMeters.HasValue)
                    sb.AppendLine($"• ضلع {r.EdgeName} ({r.Direction}): وضع موجود {r.FieldLengthMeters:F2}م | سند {r.DeedLengthMeters:F2}م ({r.StatusText})");
            }
        }

        return new DeedComparisonResult(fieldArea, deedAreaSqMeters, delta, pct, ok, verdict, rows, sb.ToString().Trim());
    }

    #endregion

    #region 3. تولید خودکار حدود اربعه رسمی و تشخیص خودکار عرض گذر

    public static LegalBoundariesReport GenerateLegalBoundariesReport(
        SurveyFeature active,
        IReadOnlyList<SurveyFeature> allFeatures,
        CadRenderModel? cad,
        bool useGround)
    {
        var frontage = CadToolsService.AnalyzeParcelFrontage(active, cad);
        var sides = new List<LegalBoundarySide>();
        double? maxWidth = null;

        int n = active.Points.Count;
        int edgeCount = active.IsClosedPolygon ? n : Math.Max(0, n - 1);

        var groups = new Dictionary<string, List<(double len, double? width, string neighbor)>>(StringComparer.Ordinal)
        {
            ["شمال"] = new(),
            ["شرق"] = new(),
            ["جنوب"] = new(),
            ["غرب"] = new()
        };

        for (int i = 0; i < edgeCount; i++)
        {
            var a = active.Points[i];
            var b = active.Points[(i + 1) % n];
            double len = i < active.Metrics.Edges.Count
                ? (useGround ? active.Metrics.Edges[i].GroundLengthMeters : active.Metrics.Edges[i].PlanarLengthMeters)
                : Math.Sqrt(Math.Pow(b.Easting - a.Easting, 2) + Math.Pow(b.Northing - a.Northing, 2));

            string dir = ClassifyEdgeDirection(a, b, active.Metrics.CentroidX, active.Metrics.CentroidY);
            bool isStreet = i < frontage.Edges.Count && frontage.Edges[i].IsAdjacentToStreet;

            double? streetWidth = null;
            string neighbor = "ملک مجاور";

            if (isStreet)
            {
                streetWidth = EstimateStreetWidthAtEdge(a, b, active.Metrics.CentroidX, active.Metrics.CentroidY, cad);
                if (streetWidth.HasValue)
                {
                    if (!maxWidth.HasValue || streetWidth.Value > maxWidth.Value)
                        maxWidth = streetWidth.Value;
                    neighbor = $"معبر به عرض تقریبی {Math.Round(streetWidth.Value, 1):0.#} متر";
                }
                else
                {
                    neighbor = "معبر عمومی";
                }

                string? streetName = FindNearestDwgLabel(a, b, active.Metrics.CentroidX, active.Metrics.CentroidY, cad, 18.0);
                if (!string.IsNullOrWhiteSpace(streetName))
                    neighbor += $" ({streetName})";
            }
            else
            {
                string? adjParcel = FindAdjacentFeatureName(active, a, b, allFeatures);
                if (!string.IsNullOrWhiteSpace(adjParcel))
                    neighbor = $"پلاک/ملک «{adjParcel}»";
                else
                {
                    string? dwgNbr = FindNearestDwgLabel(a, b, active.Metrics.CentroidX, active.Metrics.CentroidY, cad, 12.0);
                    if (!string.IsNullOrWhiteSpace(dwgNbr))
                        neighbor = $"ملک مجاور ({dwgNbr})";
                }
            }

            if (!groups.ContainsKey(dir)) groups[dir] = new();
            groups[dir].Add((len, streetWidth, neighbor));
        }

        string[] order = { "شمال", "شرق", "جنوب", "غرب" };
        string[] adverbs = { "شمالاً", "شرقاً", "جنوباً", "غرباً" };
        var textParts = new List<string>();

        for (int k = 0; k < order.Length; k++)
        {
            var items = groups[order[k]];
            if (items.Count == 0) continue;
            double totalLen = items.Sum(x => x.len);
            double? sideW = items.Where(x => x.width.HasValue).Select(x => x.width).Max();
            string desc = string.Join(" و ", items.Select(x => x.neighbor).Distinct());
            sides.Add(new LegalBoundarySide(adverbs[k], Math.Round(totalLen, 2), sideW, desc));
            textParts.Add($"{adverbs[k]} به طول {totalLen:F2} متر محدود به {desc}");
        }

        string official = textParts.Count > 0
            ? $"حدود اربعه ملک «{active.EffectiveOwnerName}» (مساحت {(useGround ? active.Metrics.GroundAreaSqMeters : active.Metrics.PlanarAreaSqMeters):N2} مترمربع):\n" +
              string.Join("،\n", textParts) + "."
            : "اطلاعات کافی برای تولید حدود اربعه وجود ندارد.";

        return new LegalBoundariesReport(sides, maxWidth, official);
    }

    private static string ClassifyEdgeDirection(SurveyPoint a, SurveyPoint b, double cx, double cy)
    {
        double mx = (a.Easting + b.Easting) * 0.5;
        double my = (a.Northing + b.Northing) * 0.5;
        double dx = mx - cx;
        double dy = my - cy;
        if (Math.Abs(dy) >= Math.Abs(dx))
            return dy >= 0 ? "شمال" : "جنوب";
        return dx >= 0 ? "شرق" : "غرب";
    }

    /// <summary>تخمین عرض گذر با پرتاب پرتو عمود به بیرون ضلع و یافتن نزدیک‌ترین خط معبر مقابل در DWG</summary>
    private static double? EstimateStreetWidthAtEdge(SurveyPoint a, SurveyPoint b, double cx, double cy, CadRenderModel? cad)
    {
        if (cad == null || cad.Polylines.Count == 0) return null;

        double ex = b.Easting - a.Easting;
        double ey = b.Northing - a.Northing;
        double elen = Math.Sqrt(ex * ex + ey * ey);
        if (elen < 1e-4) return null;

        double mx = (a.Easting + b.Easting) * 0.5;
        double my = (a.Northing + b.Northing) * 0.5;

        // بردار نرمال رو به بیرون از مرکز پلاک
        double nx = -ey / elen;
        double ny = ex / elen;
        if (nx * (mx - cx) + ny * (my - cy) < 0)
        {
            nx = -nx;
            ny = -ny;
        }

        const double maxProbe = 45.0;
        double rx2 = mx + nx * maxProbe;
        double ry2 = my + ny * maxProbe;

        double qMinX = Math.Min(mx, rx2) - 2.0, qMaxX = Math.Max(mx, rx2) + 2.0;
        double qMinY = Math.Min(my, ry2) - 2.0, qMaxY = Math.Max(my, ry2) + 2.0;

        var indices = cad.SpatialGrid != null
            ? cad.SpatialGrid.QueryPolylines(qMinX, qMinY, qMaxX, qMaxY)
            : Enumerable.Range(0, Math.Min(cad.Polylines.Count, 8000)).ToList();

        double bestDist = double.MaxValue;
        foreach (int idx in indices)
        {
            var pl = cad.Polylines[idx];
            if (pl.Points.Count < 2) continue;
            bool isStreetLayer = StreetLayerRegex.IsMatch(pl.LayerName ?? string.Empty);

            int segCount = pl.IsClosed ? pl.Points.Count : pl.Points.Count - 1;
            for (int s = 0; s < segCount; s++)
            {
                var p1 = pl.Points[s];
                var p2 = pl.Points[(s + 1) % pl.Points.Count];
                if (RaySegmentIntersection(mx, my, nx, ny, p1.X, p1.Y, p2.X, p2.Y, out double t))
                {
                    // عرض گذر واقعی معمولاً بین 4 تا 45 متر است
                    if (t >= 3.5 && t <= maxProbe)
                    {
                        // اولویت با لایه‌های معبر
                        double candidate = isStreetLayer ? t : t + 0.01;
                        if (candidate < bestDist) bestDist = t;
                    }
                }
            }
        }

        return bestDist < double.MaxValue ? Math.Round(bestDist * 2.0) / 2.0 : null;
    }

    private static bool RaySegmentIntersection(
        double ox, double oy, double dx, double dy,
        double x1, double y1, double x2, double y2,
        out double t)
    {
        t = 0;
        double sx = x2 - x1;
        double sy = y2 - y1;
        double denom = dx * sy - dy * sx;
        if (Math.Abs(denom) < 1e-9) return false;
        double qpx = x1 - ox;
        double qpy = y1 - oy;
        double u = (qpx * dy - qpy * dx) / denom;
        if (u < 0 || u > 1) return false;
        double tt = (qpx * sy - qpy * sx) / denom;
        if (tt <= 0) return false;
        t = tt;
        return true;
    }

    private static string? FindAdjacentFeatureName(SurveyFeature active, SurveyPoint a, SurveyPoint b, IReadOnlyList<SurveyFeature> allFeatures)
    {
        double mx = (a.Easting + b.Easting) * 0.5;
        double my = (a.Northing + b.Northing) * 0.5;
        double bestDist = 3.0;
        string? bestName = null;

        foreach (var other in allFeatures)
        {
            if (ReferenceEquals(other, active) || other.Points.Count < 2) continue;
            int m = other.Points.Count;
            int cnt = other.IsClosedPolygon ? m : m - 1;
            for (int j = 0; j < cnt; j++)
            {
                var p1 = other.Points[j];
                var p2 = other.Points[(j + 1) % m];
                double d = PointToSegmentDistance(mx, my, p1.Easting, p1.Northing, p2.Easting, p2.Northing);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestName = other.EffectiveOwnerName;
                }
            }
        }
        return bestName;
    }

    private static string? FindNearestDwgLabel(SurveyPoint a, SurveyPoint b, double cx, double cy, CadRenderModel? cad, double maxDist)
    {
        if (cad == null || cad.Texts.Count == 0) return null;
        double ex = b.Easting - a.Easting, ey = b.Northing - a.Northing;
        double elen = Math.Sqrt(ex * ex + ey * ey);
        if (elen < 1e-4) return null;
        double mx = (a.Easting + b.Easting) * 0.5;
        double my = (a.Northing + b.Northing) * 0.5;
        double nx = -ey / elen, ny = ex / elen;
        if (nx * (mx - cx) + ny * (my - cy) < 0) { nx = -nx; ny = -ny; }

        double probeX = mx + nx * (maxDist * 0.45);
        double probeY = my + ny * (maxDist * 0.45);
        double bestD = maxDist;
        string? bestTxt = null;

        foreach (var t in cad.Texts)
        {
            string val = (t.CleanedText ?? t.RawText ?? string.Empty).Trim();
            if (val.Length < 2 || val.Length > 40) continue;
            double d = Math.Sqrt(Math.Pow(t.X - probeX, 2) + Math.Pow(t.Y - probeY, 2));
            if (d < bestD)
            {
                bestD = d;
                bestTxt = val;
            }
        }
        return bestTxt;
    }

    private static double PointToSegmentDistance(double px, double py, double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-12) return Math.Sqrt((px - x1) * (px - x1) + (py - y1) * (py - y1));
        double t = Math.Clamp(((px - x1) * dx + (py - y1) * dy) / lenSq, 0.0, 1.0);
        double projX = x1 + t * dx, projY = y1 + t * dy;
        return Math.Sqrt((px - projX) * (px - projX) + (py - projY) * (py - projY));
    }

    #endregion

    #region 4. برآورد ریالی خسارت تعریض و معوض

    public static string BuildCompensationSummary(
        SurveyFeature feature,
        double encroachmentAreaSqM,
        double ratePerSqMToman,
        double replacementRatePerSqMToman)
    {
        double totalToman = encroachmentAreaSqM * ratePerSqMToman;
        double totalRial = totalToman * 10.0;
        double equivSqM = replacementRatePerSqMToman > 0 ? totalToman / replacementRatePerSqMToman : 0;

        var sb = new StringBuilder();
        sb.AppendLine($"برآورد اولیه خسارت تعریض و زمین معوض — {feature.EffectiveOwnerName}");
        if (!string.IsNullOrWhiteSpace(feature.ParcelNumber))
            sb.AppendLine($"پلاک ثبتی: {feature.ParcelNumber}");
        sb.AppendLine($"مساحت واقع در مسیر تعریض / معبر: {encroachmentAreaSqM:N2} مترمربع");
        sb.AppendLine($"نرخ کارشناسی هر مترمربع: {ratePerSqMToman:N0} تومان");
        sb.AppendLine($"مبلغ کل برآورد خسارت: {totalToman:N0} تومان ({totalRial:N0} ریال)");
        if (equivSqM > 0)
            sb.AppendLine($"معادل زمین معوض (با نرخ {replacementRatePerSqMToman:N0} تومان/م²): {equivSqM:N2} مترمربع");
        sb.AppendLine($"تاریخ تنظیم: {PersianTextHelper.GetTodayShamsi()}");
        return sb.ToString().Trim();
    }

    #endregion

    #region 5. ایستگاه‌گذاری و متره مسیرهای عمرانی (Road Stationing 0+000)

    public static RoadStationingResult GenerateRoadStations(
        SurveyFeature route,
        double intervalMeters,
        double roadWidthMeters,
        int utmZone,
        bool isNorthern)
    {
        var stations = new List<RoadStationRow>();
        if (route == null || route.Points.Count < 2)
            return new RoadStationingResult(0, roadWidthMeters, 0, 0, stations);

        intervalMeters = Math.Clamp(intervalMeters, 1.0, 5000.0);
        roadWidthMeters = Math.Max(0, roadWidthMeters);

        var pts = route.Points.ToList();
        if (route.IsClosedPolygon && pts.Count >= 3)
            pts.Add(pts[0]);

        double totalLen = 0;
        double nextStationDist = 0;
        int stIdx = 1;

        for (int i = 0; i < pts.Count - 1; i++)
        {
            var p1 = pts[i];
            var p2 = pts[i + 1];
            double dx = p2.Easting - p1.Easting;
            double dy = p2.Northing - p1.Northing;
            double segLen = Math.Sqrt(dx * dx + dy * dy);
            if (segLen < 1e-6) continue;

            double az = (Math.Atan2(dx, dy) * 180.0 / Math.PI + 360.0) % 360.0;

            while (nextStationDist <= totalLen + segLen + 1e-6)
            {
                double localDist = Math.Clamp(nextStationDist - totalLen, 0, segLen);
                double frac = localDist / segLen;
                double x = p1.Easting + dx * frac;
                double y = p1.Northing + dy * frac;
                var geo = CoordinateConverter.UtmToLatLon(x, y, utmZone, isNorthern);
                stations.Add(new RoadStationRow(
                    stIdx++,
                    FormatChainage(nextStationDist),
                    Math.Round(nextStationDist, 2),
                    Math.Round(x, 3),
                    Math.Round(y, 3),
                    Math.Round(geo.Latitude, 6),
                    Math.Round(geo.Longitude, 6),
                    Math.Round(az, 1)));
                nextStationDist += intervalMeters;
            }
            totalLen += segLen;
        }

        // افزودن ایستگاه پایانی مسیر اگر دقیقاً روی مضرب نبود
        var last = pts[^1];
        if (stations.Count == 0 || Math.Abs(stations[^1].CumulativeMeters - totalLen) > 0.2)
        {
            var prev = pts[^2];
            double az = (Math.Atan2(last.Easting - prev.Easting, last.Northing - prev.Northing) * 180.0 / Math.PI + 360.0) % 360.0;
            var geo = CoordinateConverter.UtmToLatLon(last.Easting, last.Northing, utmZone, isNorthern);
            stations.Add(new RoadStationRow(
                stIdx,
                FormatChainage(totalLen),
                Math.Round(totalLen, 2),
                Math.Round(last.Easting, 3),
                Math.Round(last.Northing, 3),
                Math.Round(geo.Latitude, 6),
                Math.Round(geo.Longitude, 6),
                Math.Round(az, 1)));
        }

        return new RoadStationingResult(
            Math.Round(totalLen, 2),
            roadWidthMeters,
            Math.Round(totalLen * roadWidthMeters, 2),
            Math.Round(totalLen * 2.0, 2),
            stations);
    }

    public static string FormatChainage(double meters)
    {
        int km = (int)(meters / 1000.0);
        double rem = meters - km * 1000.0;
        return $"{km}+{rem:000.##}";
    }

    public static void ExportRoadStationsDxf(string filePath, SurveyFeature route, RoadStationingResult result)
    {
        var doc = new CadDocument();
        var layerAxis = new Layer("ROAD_AXIS") { Color = new Color(1) };
        var layerTicks = new Layer("ROAD_STATIONS") { Color = new Color(3) };
        var layerText = new Layer("STATION_LABELS") { Color = new Color(2) };
        doc.Layers.Add(layerAxis);
        doc.Layers.Add(layerTicks);
        doc.Layers.Add(layerText);

        var pl = new LwPolyline { Layer = layerAxis, IsClosed = route.IsClosedPolygon };
        foreach (var pt in route.Points)
            pl.Vertices.Add(new LwPolyline.Vertex(new XY(pt.Easting, pt.Northing)));
        doc.Entities.Add(pl);

        double tickHalf = Math.Max(2.0, result.RoadWidthMeters * 0.55);
        double txtH = Math.Clamp(result.TotalLengthMeters * 0.012, 0.8, 6.0);

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Exp(double x, double y) { if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y; }
        foreach (var pt in route.Points) Exp(pt.Easting, pt.Northing);

        foreach (var st in result.Stations)
        {
            double rad = st.AzimuthDegrees * Math.PI / 180.0;
            // بردار عمود بر آزیموت مسیر
            double px = Math.Cos(rad);
            double py = -Math.Sin(rad);
            double x1 = st.Easting - px * tickHalf, y1 = st.Northing - py * tickHalf;
            double x2 = st.Easting + px * tickHalf, y2 = st.Northing + py * tickHalf;
            doc.Entities.Add(new Line(new XYZ(x1, y1, 0), new XYZ(x2, y2, 0)) { Layer = layerTicks });
            doc.Entities.Add(new TextEntity
            {
                Layer = layerText,
                Value = st.StationCode,
                InsertPoint = new XYZ(x2 + px * txtH * 0.4, y2 + py * txtH * 0.4, 0),
                Height = txtH
            });
            Exp(x1, y1);
            Exp(x2, y2);
        }

        if (minX < double.MaxValue)
            CadFileService.FitDocumentViewportToExtents(doc, minX - txtH * 3, minY - txtH * 3, maxX + txtH * 3, maxY + txtH * 3);

        DxfWriter.Write(filePath, doc, binary: false);
    }

    public static void ExportRoadStationsCsv(string filePath, RoadStationingResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Index,Station,CumulativeMeters,Easting,Northing,Latitude,Longitude,AzimuthDeg");
        foreach (var st in result.Stations)
        {
            sb.AppendLine(string.Join(",",
                st.Index,
                st.StationCode,
                st.CumulativeMeters.ToString("F2", CultureInfo.InvariantCulture),
                st.Easting.ToString("F3", CultureInfo.InvariantCulture),
                st.Northing.ToString("F3", CultureInfo.InvariantCulture),
                st.Latitude.ToString("F6", CultureInfo.InvariantCulture),
                st.Longitude.ToString("F6", CultureInfo.InvariantCulture),
                st.AzimuthDegrees.ToString("F1", CultureInfo.InvariantCulture)));
        }
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
    }

    #endregion

    #region 6. استخراج گروهی پلاک‌های یک بلوک از DWG (Batch Parcel Extraction)

    public static List<SurveyFeature> ExtractBlockParcelsFromDwg(
        CadRenderModel cad,
        double minX, double minY, double maxX, double maxY,
        double minAreaSqM, double maxAreaSqM,
        int utmZone, bool isNorthern,
        int maxParcels = 120)
    {
        var results = new List<SurveyFeature>();
        if (cad == null || cad.Polylines.Count == 0) return results;

        var candidateIndices = cad.SpatialGrid != null
            ? cad.SpatialGrid.QueryPolylines(minX, minY, maxX, maxY)
            : Enumerable.Range(0, cad.Polylines.Count).ToList();

        var usedCentroids = new List<WorldPoint>();

        foreach (int idx in candidateIndices)
        {
            if (results.Count >= maxParcels) break;
            var pl = cad.Polylines[idx];
            if (pl.Points.Count < 3) continue;

            bool closed = pl.IsClosed;
            if (!closed && pl.Points.Count >= 4)
            {
                var first = pl.Points[0];
                var last = pl.Points[^1];
                if (Math.Sqrt(Math.Pow(first.X - last.X, 2) + Math.Pow(first.Y - last.Y, 2)) < 0.15)
                    closed = true;
            }
            if (!closed) continue;

            // بررسی قرارگیری مرکز در کادر انتخابی
            double cx = (pl.MinX + pl.MaxX) * 0.5;
            double cy = (pl.MinY + pl.MaxY) * 0.5;
            if (cx < minX || cx > maxX || cy < minY || cy > maxY) continue;

            var cleaned = new List<WorldPoint>();
            foreach (var p in pl.Points)
            {
                if (cleaned.Count == 0 || Math.Abs(cleaned[^1].X - p.X) > 1e-3 || Math.Abs(cleaned[^1].Y - p.Y) > 1e-3)
                    cleaned.Add(p);
            }
            if (cleaned.Count > 2 && Math.Abs(cleaned[0].X - cleaned[^1].X) < 1e-2 && Math.Abs(cleaned[0].Y - cleaned[^1].Y) < 1e-2)
                cleaned.RemoveAt(cleaned.Count - 1);
            if (cleaned.Count < 3) continue;

            double area = Math.Abs(ComputeSignedArea(cleaned));
            if (area < minAreaSqM || area > maxAreaSqM) continue;

            // جلوگیری از استخراج تکراری قطعات هم‌مرکز
            if (usedCentroids.Any(c => Math.Abs(c.X - cx) < 0.8 && Math.Abs(c.Y - cy) < 0.8))
                continue;
            usedCentroids.Add(new WorldPoint(cx, cy));

            // یافتن متن داخل پلاک برای نام‌گذاری هوشمند
            string? insideLabel = null;
            foreach (var txt in cad.Texts)
            {
                if (txt.X < pl.MinX || txt.X > pl.MaxX || txt.Y < pl.MinY || txt.Y > pl.MaxY) continue;
                string v = (txt.CleanedText ?? txt.RawText ?? string.Empty).Trim();
                if (v.Length >= 1 && v.Length <= 35 && PointInPolygon(txt.X, txt.Y, cleaned))
                {
                    insideLabel = v;
                    break;
                }
            }

            string name = !string.IsNullOrWhiteSpace(insideLabel)
                ? $"قطعه {insideLabel}"
                : $"قطعه بلوک {results.Count + 1}";

            var feat = new SurveyFeature
            {
                Name = name,
                OwnerName = name,
                GroupName = "استخراج بلوکی DWG",
                ColorHex = SurveyFeature.PickPaletteColor(results.Count),
                IsVisible = true,
                IsClosedPolygon = true
            };
            foreach (var wp in cleaned)
            {
                var g = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, utmZone, isNorthern);
                feat.Points.Add(new SurveyPoint
                {
                    Easting = Math.Round(wp.X, 3),
                    Northing = Math.Round(wp.Y, 3),
                    Latitude = g.Latitude,
                    Longitude = g.Longitude,
                    UtmZone = utmZone,
                    IsNorthernHemisphere = isNorthern,
                    Description = $"استخراج بلوکی ({pl.LayerName})"
                });
            }
            GeometryCalculator.ReindexAndRelabel(feat.Points);
            feat.UpdateBounds();
            results.Add(feat);
        }

        return results;
    }

    private static double ComputeSignedArea(IReadOnlyList<WorldPoint> pts)
    {
        double a = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var p1 = pts[i];
            var p2 = pts[(i + 1) % pts.Count];
            a += p1.X * p2.Y - p2.X * p1.Y;
        }
        return a * 0.5;
    }

    private static bool PointInPolygon(double x, double y, IReadOnlyList<WorldPoint> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            if (((poly[i].Y > y) != (poly[j].Y > y)) &&
                (x < (poly[j].X - poly[i].X) * (y - poly[i].Y) / (poly[j].Y - poly[i].Y + 1e-12) + poly[i].X))
                inside = !inside;
        }
        return inside;
    }

    #endregion

    #region 7. رنگ‌بندی موضوعی هوشمند پلاک‌ها (Thematic Map)

    public static string GetThematicColor(SurveyFeature feature, ThematicColorMode mode)
    {
        if (mode == ThematicColorMode.ByLandUse)
        {
            string lu = (feature.LandUse ?? string.Empty).Trim();
            if (lu.Contains("مسکون")) return "#FACC15";       // زرد
            if (lu.Contains("تجار") || lu.Contains("مختلط")) return "#EF4444"; // قرمز
            if (lu.Contains("سبز") || lu.Contains("پارک") || lu.Contains("کشاورز")) return "#22C55E"; // سبز
            if (lu.Contains("آموزش") || lu.Contains("ادار") || lu.Contains("درمان") || lu.Contains("مذهب")) return "#3B82F6"; // آبی
            if (lu.Contains("صنعت") || lu.Contains("کارگاه")) return "#A855F7"; // بنفش
            if (lu.Contains("معبر") || lu.Contains("خیابان") || lu.Contains("تاسیسات")) return "#94A3B8"; // خاکستری
            return "#38BDF8";
        }
        if (mode == ThematicColorMode.ByCaseStatus)
        {
            string st = (feature.CaseStatus ?? string.Empty).Trim();
            if (st.Contains("تأیید") || st.Contains("تایید") || st.Contains("صادر") || st.Contains("مختومه")) return "#10B981"; // سبز
            if (st.Contains("تداخل") || st.Contains("معارض") || st.Contains("تخلف") || st.Contains("رد")) return "#EF4444"; // قرمز
            if (st.Contains("بازدید") || st.Contains("انتظار") || st.Contains("نقص")) return "#F59E0B"; // نارنجی
            if (st.Contains("بررسی") || st.Contains("جریان")) return "#0EA5E9"; // آبی
            return "#8B5CF6";
        }
        return feature.ColorHex;
    }

    #endregion

    #region 8. بسته تبادل استاندارد با سامانه شهریار (JSON Exchange)

    public static string BuildShahryarExchangeJson(
        SurveyFeature active,
        IReadOnlyList<SurveyFeature> allFeatures,
        CadRenderModel? cad,
        int utmZone,
        bool useGround)
    {
        double gross = useGround ? active.Metrics.GroundAreaSqMeters : active.Metrics.PlanarAreaSqMeters;
        double deduct = active.ManualStreetDeductionSqMeters > 0 ? active.ManualStreetDeductionSqMeters : active.ReformAreaSqMeters;
        double net = Math.Max(0, gross - deduct);
        var frontage = CadToolsService.AnalyzeParcelFrontage(active, cad);
        var legal = GenerateLegalBoundariesReport(active, allFeatures, cad, useGround);
        var cGeo = CoordinateConverter.UtmToLatLon(active.Metrics.CentroidX, active.Metrics.CentroidY, utmZone, true);
        string jam = JamDeedPlacementService.BuildJamCode(active.Metrics.CentroidX, active.Metrics.CentroidY, utmZone);

        var payload = new
        {
            schema = "negarestancad-shahryar-exchange/v1.9",
            exported_at_shamsi = PersianTextHelper.GetTodayShamsi(),
            municipality = "شهرداری بریس",
            parcel = new
            {
                id = active.Id,
                name = active.Name,
                owner_name = active.EffectiveOwnerName,
                parcel_number = active.ParcelNumber,
                phone = active.PhoneNumber,
                address = active.Address,
                group_name = active.GroupName,
                land_use = active.LandUse,
                case_status = active.CaseStatus,
                jam_code = jam,
                utm_zone = utmZone,
                gross_area_sqm = Math.Round(gross, 2),
                street_encroachment_sqm = Math.Round(deduct, 2),
                net_area_sqm = Math.Round(net, 2),
                perimeter_m = Math.Round(useGround ? active.Metrics.GroundPerimeterMeters : active.Metrics.PlanarPerimeterMeters, 2),
                frontage_type = frontage.ParcelType,
                total_frontage_m = Math.Round(frontage.TotalFrontageMeters, 2),
                estimated_street_width_m = legal.MaxDetectedStreetWidthMeters,
                legal_boundaries_text = legal.OfficialPersianText,
                centroid_utm = new { easting = Math.Round(active.Metrics.CentroidX, 3), northing = Math.Round(active.Metrics.CentroidY, 3) },
                centroid_latlon = new { latitude = Math.Round(cGeo.Latitude, 6), longitude = Math.Round(cGeo.Longitude, 6) },
                vertices = active.Points.Select(p => new
                {
                    label = p.Label,
                    easting = Math.Round(p.Easting, 3),
                    northing = Math.Round(p.Northing, 3),
                    latitude = Math.Round(p.Latitude, 6),
                    longitude = Math.Round(p.Longitude, 6)
                }).ToList()
            }
        };

        return JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    #endregion
}
