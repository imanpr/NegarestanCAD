using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// سرویس تحلیل هوشمند تداخل ملک با معبر / مرز کاربری در نقشه DWG
/// و برش هندسی دقیق چندضلعی به دو بخش «بلامانع» و «واقع در معبر (کسری اصلاحی)»
/// </summary>
public static class StreetEncroachmentService
{
    public class EncroachmentAnalysisResult
    {
        public bool HasEncroachment { get; set; }
        public string DetectedSourceDescription { get; set; } = string.Empty;
        public double GrossAreaSqMeters { get; set; }
        public double ClearAreaSqMeters { get; set; }
        public double EncroachmentAreaSqMeters { get; set; }
        public double EncroachmentPercent => GrossAreaSqMeters > 0.01 ? (EncroachmentAreaSqMeters / GrossAreaSqMeters) * 100.0 : 0.0;
        public List<WorldPoint> ClearPolygon { get; set; } = new();
        public List<WorldPoint> EncroachmentPolygon { get; set; } = new();
        public string SummaryMessage { get; set; } = string.Empty;
    }

    public static EncroachmentAnalysisResult AnalyzeAndSplit(
        SurveyFeature feature,
        CadRenderModel? cadModel,
        string? specificLayerName = null)
    {
        var result = new EncroachmentAnalysisResult();
        if (feature.Points.Count < 3)
        {
            result.SummaryMessage = "محدوده انتخاب‌شده حداقل باید ۳ نقطه (چندضلعی بسته) داشته باشد.";
            return result;
        }

        var poly = feature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        // اطمینان از جهت پادساعتگرد برای یکنواختی
        if (SignedArea(poly) < 0) poly.Reverse();
        result.GrossAreaSqMeters = Math.Abs(SignedArea(poly));

        if (cadModel == null)
        {
            result.SummaryMessage = "هیچ نقشه DWG برای بررسی خط معبر بارگذاری نشده است.";
            result.ClearPolygon = poly;
            result.ClearAreaSqMeters = result.GrossAreaSqMeters;
            return result;
        }

        double minX = poly.Min(p => p.X), maxX = poly.Max(p => p.X);
        double minY = poly.Min(p => p.Y), maxY = poly.Max(p => p.Y);
        var visibleLayers = cadModel.Layers.Where(l => l.IsVisible).Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        bool filterBySpecificLayer = !string.IsNullOrWhiteSpace(specificLayerName) && specificLayerName != "__AUTO__";

        // اولویت ۱: جستجوی خطوط برِ معبر در لایه انتخابی کاربر یا لایه‌های معبر (khat mabar / mabar / road / street / marz)
        List<(List<WorldPoint> Chain, string Layer, List<WorldPoint>? ReferenceInsideLoop, double Priority)> candidates = new();

        foreach (var pl in cadModel.Polylines)
        {
            if (pl.Points.Count < 2) continue;
            if (pl.MaxX < minX || pl.MinX > maxX || pl.MaxY < minY || pl.MinY > maxY) continue;
            if (filterBySpecificLayer)
            {
                if (!string.Equals(pl.LayerName, specificLayerName, StringComparison.OrdinalIgnoreCase)) continue;
            }
            else if (!visibleLayers.Contains(pl.LayerName)) continue;

            double prio = ScoreLayerAsStreetEdge(pl.LayerName);
            if (!filterBySpecificLayer && prio <= 0 && !pl.IsClosed) continue;

            var chain = pl.Points.ToList();
            if (pl.IsClosed && chain.Count >= 3)
                chain.Add(chain[0]);

            candidates.Add((chain, pl.LayerName, pl.IsClosed && pl.Points.Count >= 3 ? pl.Points : null, prio > 0 ? prio : 1.0));
        }

        // اولویت ۲: اگر حالت خودکار است، مرز هاشورهای پر (مثل محدوده کاربری زرد/سبز زیر ملک) را هم بررسی کن
        if (!filterBySpecificLayer)
        {
            foreach (var h in cadModel.Hatches)
            {
                if (!visibleLayers.Contains(h.LayerName) || h.Loops.Count == 0) continue;
                if (h.MaxX < minX || h.MinX > maxX || h.MaxY < minY || h.MinY > maxY) continue;
                foreach (var loop in h.Loops)
                {
                    if (loop.Count < 3) continue;
                    double lArea = Math.Abs(SignedArea(loop));
                    if (lArea < 20.0) continue; // حذف هاشورهای تزئینی بسیار ریز
                    var chain = loop.ToList();
                    chain.Add(loop[0]);
                    candidates.Add((chain, $"{h.LayerName} (مرز کاربری)", loop, 2.5));
                }
            }
        }

        // یافتن بهترین خط برش که چندضلعی ملک را به دو بخش معنادار تقسیم کند
        (List<WorldPoint> P1, List<WorldPoint> P2, string Layer, List<WorldPoint>? RefLoop, double Score)? bestSplit = null;

        foreach (var cand in candidates.OrderByDescending(c => c.Priority))
        {
            var split = TrySplitPolygonByChain(poly, cand.Chain);
            if (split == null) continue;

            double a1 = Math.Abs(SignedArea(split.Value.PolyA));
            double a2 = Math.Abs(SignedArea(split.Value.PolyB));
            double minA = Math.Min(a1, a2);
            double maxA = Math.Max(a1, a2);
            if (minA < 0.25 || maxA < 0.25) continue; // صرف‌نظر از خطاهای میلی‌متری لبه
            if (Math.Abs((a1 + a2) - result.GrossAreaSqMeters) > result.GrossAreaSqMeters * 0.08) continue;

            double score = cand.Priority * 100.0 + Math.Min(minA / result.GrossAreaSqMeters, 0.45) * 50.0;
            if (bestSplit == null || score > bestSplit.Value.Score)
                bestSplit = (split.Value.PolyA, split.Value.PolyB, cand.Layer, cand.ReferenceInsideLoop, score);
        }

        if (bestSplit == null)
        {
            result.HasEncroachment = false;
            result.ClearPolygon = poly;
            result.ClearAreaSqMeters = result.GrossAreaSqMeters;
            result.EncroachmentAreaSqMeters = 0;
            result.SummaryMessage = "هیچ خط برِ معبر یا مرز تداخلی از داخل محدوده عبور نکرد. کل عرصه بلامانع تشخیص داده شد.";
            return result;
        }

        var polyA = bestSplit.Value.P1;
        var polyB = bestSplit.Value.P2;
        double areaA = Math.Abs(SignedArea(polyA));
        double areaB = Math.Abs(SignedArea(polyB));

        // تشخیص اینکه کدام بخش «بلامانع (داخل کاربری)» و کدام بخش «در معبر» است
        bool aIsClear;
        if (bestSplit.Value.RefLoop != null)
        {
            var cA = Centroid(polyA);
            var cB = Centroid(polyB);
            bool inA = PointInLoop(cA.X, cA.Y, bestSplit.Value.RefLoop);
            bool inB = PointInLoop(cB.X, cB.Y, bestSplit.Value.RefLoop);
            if (inA && !inB) aIsClear = true;
            else if (inB && !inA) aIsClear = false;
            else aIsClear = areaA >= areaB;
        }
        else
        {
            aIsClear = areaA >= areaB;
        }

        result.HasEncroachment = true;
        result.DetectedSourceDescription = $"لایه مرجع: {bestSplit.Value.Layer}";
        result.ClearPolygon = aIsClear ? polyA : polyB;
        result.EncroachmentPolygon = aIsClear ? polyB : polyA;
        result.ClearAreaSqMeters = Math.Abs(SignedArea(result.ClearPolygon));
        result.EncroachmentAreaSqMeters = Math.Abs(SignedArea(result.EncroachmentPolygon));
        result.SummaryMessage =
            $"تداخل با معبر شناسایی شد ({result.DetectedSourceDescription}). " +
            $"مقدار {result.EncroachmentAreaSqMeters:N2} مترمربع ({result.EncroachmentPercent:N1}٪) در مسیر معبر/اصلاحی قرار دارد و " +
            $"{result.ClearAreaSqMeters:N2} مترمربع بلامانع باقی می‌ماند.";
        return result;
    }

    private static double ScoreLayerAsStreetEdge(string layerName)
    {
        if (string.IsNullOrWhiteSpace(layerName)) return 0;
        string l = layerName.ToLowerInvariant();
        if (l.Contains("khat") && l.Contains("mabar")) return 5.0;
        if (l.Contains("mabar") || l.Contains("street") || l.Contains("road") || l.Contains("gozar") || l.Contains("khiaban")) return 4.0;
        if (l.Contains("marz") || l.Contains("parcel") || l.Contains("karbari") || l.Contains("pishnahadi")) return 3.0;
        return 0;
    }

    private static (List<WorldPoint> PolyA, List<WorldPoint> PolyB)? TrySplitPolygonByChain(
        List<WorldPoint> poly, List<WorldPoint> chain)
    {
        // یافتن تمام نقاط تقاطع زنجیره خطی با اضلاع چندضلعی
        var hits = new List<(int ChainSegIdx, double ChainT, int PolyEdgeIdx, double PolyT, WorldPoint Pt)>();

        for (int ci = 0; ci < chain.Count - 1; ci++)
        {
            var c1 = chain[ci];
            var c2 = chain[ci + 1];
            for (int pi = 0; pi < poly.Count; pi++)
            {
                var p1 = poly[pi];
                var p2 = poly[(pi + 1) % poly.Count];
                if (TrySegmentIntersection(c1, c2, p1, p2, out double tC, out double tP, out WorldPoint ip))
                {
                    if (!hits.Any(h => Dist(h.Pt, ip) < 1e-3))
                        hits.Add((ci, tC, pi, tP, ip));
                }
            }
        }

        if (hits.Count < 2) return null;

        // مرتب‌سازی تقاطع‌ها در امتداد زنجیره خطی
        hits.Sort((a, b) =>
        {
            int cmp = a.ChainSegIdx.CompareTo(b.ChainSegIdx);
            return cmp != 0 ? cmp : a.ChainT.CompareTo(b.ChainT);
        });

        // یافتن بهترین جفت تقاطع متوالی که میانه آن واقعاً داخل چندضلعی باشد
        for (int hi = 0; hi < hits.Count - 1; hi++)
        {
            var hStart = hits[hi];
            var hEnd = hits[hi + 1];
            if (hStart.PolyEdgeIdx == hEnd.PolyEdgeIdx && Math.Abs(hStart.PolyT - hEnd.PolyT) < 1e-4)
                continue;

            var chord = new List<WorldPoint> { hStart.Pt };
            for (int k = hStart.ChainSegIdx + 1; k <= hEnd.ChainSegIdx; k++)
            {
                if (Dist(chord[^1], chain[k]) > 1e-3)
                    chord.Add(chain[k]);
            }
            if (Dist(chord[^1], hEnd.Pt) > 1e-3)
                chord.Add(hEnd.Pt);

            // بررسی اینکه وسط وتر واقعاً داخل چندضلعی ملک قرار دارد
            var testPt = chord.Count >= 3
                ? chord[chord.Count / 2]
                : new WorldPoint((hStart.Pt.X + hEnd.Pt.X) * 0.5, (hStart.Pt.Y + hEnd.Pt.Y) * 0.5);

            if (!PointInLoop(testPt.X, testPt.Y, poly))
                continue;

            // ساخت دو چندضلعی مجزا با تقسیم محیط چندضلعی در نقاط hStart و hEnd
            var polyA = BuildHalfPolygon(poly, hStart.PolyEdgeIdx, hStart.PolyT, hEnd.PolyEdgeIdx, hEnd.PolyT, chord, reverseChord: true);
            var polyB = BuildHalfPolygon(poly, hEnd.PolyEdgeIdx, hEnd.PolyT, hStart.PolyEdgeIdx, hStart.PolyT, chord, reverseChord: false);

            if (polyA.Count >= 3 && polyB.Count >= 3)
                return (polyA, polyB);
        }

        return null;
    }

    private static List<WorldPoint> BuildHalfPolygon(
        List<WorldPoint> poly,
        int startEdge, double startT,
        int endEdge, double endT,
        List<WorldPoint> chord,
        bool reverseChord)
    {
        var pts = new List<WorldPoint>();
        void AddUnique(WorldPoint p)
        {
            if (pts.Count == 0 || Dist(pts[^1], p) > 1e-3)
                pts.Add(p);
        }

        var startPt = reverseChord ? chord[0] : chord[^1];
        var endPt = reverseChord ? chord[^1] : chord[0];
        AddUnique(startPt);

        int n = poly.Count;
        if (startEdge == endEdge && startT < endT)
        {
            AddUnique(endPt);
        }
        else
        {
            int cur = (startEdge + 1) % n;
            int guard = 0;
            while (guard++ <= n + 2)
            {
                AddUnique(poly[cur]);
                if (cur == endEdge)
                {
                    AddUnique(endPt);
                    break;
                }
                cur = (cur + 1) % n;
            }
        }

        if (reverseChord)
        {
            for (int i = chord.Count - 2; i >= 1; i--)
                AddUnique(chord[i]);
        }
        else
        {
            for (int i = 1; i < chord.Count - 1; i++)
                AddUnique(chord[i]);
        }

        if (pts.Count > 1 && Dist(pts[0], pts[^1]) < 1e-3)
            pts.RemoveAt(pts.Count - 1);

        return pts;
    }

    private static bool TrySegmentIntersection(
        WorldPoint a1, WorldPoint a2, WorldPoint b1, WorldPoint b2,
        out double tA, out double tB, out WorldPoint ip)
    {
        tA = 0; tB = 0; ip = default;
        double dxA = a2.X - a1.X, dyA = a2.Y - a1.Y;
        double dxB = b2.X - b1.X, dyB = b2.Y - b1.Y;
        double denom = dxA * dyB - dyA * dxB;
        if (Math.Abs(denom) < 1e-9) return false;

        double dx = b1.X - a1.X, dy = b1.Y - a1.Y;
        tA = (dx * dyB - dy * dxB) / denom;
        tB = (dx * dyA - dy * dxA) / denom;
        if (tA >= -1e-6 && tA <= 1.0 + 1e-6 && tB >= -1e-6 && tB <= 1.0 + 1e-6)
        {
            tA = Math.Clamp(tA, 0, 1);
            tB = Math.Clamp(tB, 0, 1);
            ip = new WorldPoint(a1.X + tA * dxA, a1.Y + tA * dyA);
            return true;
        }
        return false;
    }

    private static double SignedArea(IReadOnlyList<WorldPoint> pts)
    {
        if (pts.Count < 3) return 0;
        double sum = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % pts.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum * 0.5;
    }

    private static WorldPoint Centroid(IReadOnlyList<WorldPoint> pts)
        => new(pts.Average(p => p.X), pts.Average(p => p.Y));

    private static double Dist(WorldPoint a, WorldPoint b)
        => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static bool PointInLoop(double x, double y, IReadOnlyList<WorldPoint> loop)
    {
        bool inside = false;
        int n = loop.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = loop[i].X, yi = loop[i].Y;
            double xj = loop[j].X, yj = loop[j].Y;
            if (((yi > y) != (yj > y)) && (x < (xj - xi) * (y - yi) / ((yj - yi) == 0 ? 1e-12 : (yj - yi)) + xi))
                inside = !inside;
        }
        return inside;
    }
}
