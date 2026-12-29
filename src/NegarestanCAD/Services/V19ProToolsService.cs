using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClosedXML.Excel;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

public sealed record ChamferResult(List<SurveyPoint> Points, double DeductedAreaSqMeters, string Summary);

public sealed record Article101Result(
    double GrossAreaSqMeters,
    bool IsSubjectToArticle101,
    double PassageSharePercent,
    double ServiceSharePercent,
    double PassageShareSqMeters,
    double ServiceShareSqMeters,
    double TotalMunicipalShareSqMeters,
    double NetOwnerAreaSqMeters,
    string OfficialSummary);

public sealed record SetbackCheckResult(
    string ReferenceFeatureName,
    double MinDistanceMeters,
    double RequiredSetbackMeters,
    bool IsCompliant,
    double ClosestParcelX,
    double ClosestParcelY,
    double ClosestRefX,
    double ClosestRefY,
    string Summary);

public sealed record ExcavationEstimateResult(
    double AreaSqMeters,
    double PerimeterMeters,
    double DepthMeters,
    double InSituVolumeCubicMeters,
    double LooseVolumeCubicMeters,
    double RetainingWallAreaSqMeters,
    int EstimatedTruckTrips,
    string Summary);

public sealed record DuplicateParcelWarning(
    string FeatureAId,
    string FeatureAName,
    string FeatureBId,
    string FeatureBName,
    string Reason,
    double OverlapRatioPercent);

public sealed record FieldTourStop(int Order, string FeatureId, string Name, double Lat, double Lon, double LegDistanceMeters);

public sealed record FieldTourResult(List<FieldTourStop> Stops, double TotalDistanceMeters, string GoogleMapsMultiStopUrl, string Summary);

public sealed record SolarEdgeInfo(string EdgeLabel, double LengthMeters, double AzimuthDegrees, string FacingDirection, string SunExposureNote);

public sealed record SolarOrientationReport(List<SolarEdgeInfo> Edges, string DominantOrientation, string ArchitecturalAdvice);

public sealed record ArchiveSearchMatch(
    string ProjectFilePath,
    string ProjectFileName,
    string FeatureName,
    string OwnerName,
    string ParcelNumber,
    double AreaSqMeters,
    string SavedDateShamsi,
    double? DistanceMeters);

public sealed record TapeSurveyBuildResult(SurveyFeature? Feature, string Message);

public sealed record AutoSubdivisionResult(List<SurveyFeature> Lots, string Summary);

public static class V19ProToolsService
{
    // 1. برش پخ ۴۵ درجه نبش معابر (Corner Chamfer)
    public static ChamferResult ApplyCornerChamfer(SurveyFeature feature, int vertexIndex, double chamferLengthMeters)
    {
        if (feature.Points.Count < 3 || vertexIndex < 0 || vertexIndex >= feature.Points.Count || chamferLengthMeters <= 0.05)
            return new ChamferResult(new List<SurveyPoint>(), 0, "تعداد نقاط یا طول پخ معتبر نیست.");

        int n = feature.Points.Count;
        var prev = feature.Points[(vertexIndex - 1 + n) % n];
        var curr = feature.Points[vertexIndex];
        var next = feature.Points[(vertexIndex + 1) % n];

        double dx1 = prev.Easting - curr.Easting, dy1 = prev.Northing - curr.Northing;
        double len1 = Math.Sqrt(dx1 * dx1 + dy1 * dy1);
        double dx2 = next.Easting - curr.Easting, dy2 = next.Northing - curr.Northing;
        double len2 = Math.Sqrt(dx2 * dx2 + dy2 * dy2);

        if (len1 < chamferLengthMeters * 1.05 || len2 < chamferLengthMeters * 1.05)
            return new ChamferResult(new List<SurveyPoint>(), 0,
                $"طول پخ ({chamferLengthMeters:0.##} متر) نباید از طول اضلاع مجاور ({len1:0.##} و {len2:0.##} متر) بیشتر باشد.");

        double c1x = curr.Easting + (dx1 / len1) * chamferLengthMeters;
        double c1y = curr.Northing + (dy1 / len1) * chamferLengthMeters;
        double c2x = curr.Easting + (dx2 / len2) * chamferLengthMeters;
        double c2y = curr.Northing + (dy2 / len2) * chamferLengthMeters;

        // مساحت مثلث کسرشده بر اثر پخ
        double triArea = 0.5 * Math.Abs((c1x - curr.Easting) * (c2y - curr.Northing) - (c2x - curr.Easting) * (c1y - curr.Northing));
        double chamferEdgeLen = Math.Sqrt((c2x - c1x) * (c2x - c1x) + (c2y - c1y) * (c2y - c1y));

        var g1 = CoordinateConverter.UtmToLatLon(c1x, c1y, curr.UtmZone, curr.IsNorthernHemisphere);
        var g2 = CoordinateConverter.UtmToLatLon(c2x, c2y, curr.UtmZone, curr.IsNorthernHemisphere);

        var result = new List<SurveyPoint>();
        for (int i = 0; i < n; i++)
        {
            if (i == vertexIndex)
            {
                result.Add(new SurveyPoint
                {
                    Easting = c1x, Northing = c1y,
                    Latitude = g1.Latitude, Longitude = g1.Longitude,
                    UtmZone = curr.UtmZone, IsNorthernHemisphere = curr.IsNorthernHemisphere
                });
                result.Add(new SurveyPoint
                {
                    Easting = c2x, Northing = c2y,
                    Latitude = g2.Latitude, Longitude = g2.Longitude,
                    UtmZone = curr.UtmZone, IsNorthernHemisphere = curr.IsNorthernHemisphere
                });
            }
            else
            {
                var p = feature.Points[i];
                result.Add(new SurveyPoint
                {
                    Easting = p.Easting, Northing = p.Northing,
                    Latitude = p.Latitude, Longitude = p.Longitude,
                    UtmZone = p.UtmZone, IsNorthernHemisphere = p.IsNorthernHemisphere
                });
            }
        }
        GeometryCalculator.ReindexAndRelabel(result);
        string sum = $"پخ نبش به طول {chamferLengthMeters:0.##} متر در گوشه {curr.Label} اعمال شد.\nطول ضلع پخ: {chamferEdgeLen:0.00} متر | مساحت کسرشده (حق‌السهم پخ): {triArea:0.00} مترمربع";
        return new ChamferResult(result, triArea, sum);
    }

    // 2. خروجی کروکی تمیز تک‌پلاک (PNG شفاف یا سفید + SVG برداری)
    public static void ExportCleanCroquisPng(string filePath, SurveyFeature feature, bool transparentBackground, bool useGroundArea, bool persianDigits)
    {
        const int w = 1200, h = 900;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (!transparentBackground)
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));

            if (feature.Points.Count >= 2)
            {
                double minX = feature.Points.Min(p => p.Easting);
                double maxX = feature.Points.Max(p => p.Easting);
                double minY = feature.Points.Min(p => p.Northing);
                double maxY = feature.Points.Max(p => p.Northing);
                double spanX = Math.Max(1.0, maxX - minX);
                double spanY = Math.Max(1.0, maxY - minY);
                double pad = 110;
                double scale = Math.Min((w - pad * 2) / spanX, (h - pad * 2 - 40) / spanY);
                double cx = (minX + maxX) * 0.5, cy = (minY + maxY) * 0.5;
                Point W2S(double x, double y) => new(w * 0.5 + (x - cx) * scale, h * 0.52 - (y - cy) * scale);

                var sPts = feature.Points.Select(p => W2S(p.Easting, p.Northing)).ToList();
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(sPts[0], feature.Metrics.IsPolygonClosed, feature.Metrics.IsPolygonClosed);
                    ctx.PolyLineTo(sPts.Skip(1).ToList(), true, true);
                }
                geo.Freeze();

                var strokeColor = Color.FromRgb(15, 23, 42);
                dc.DrawGeometry(
                    feature.Metrics.IsPolygonClosed ? new SolidColorBrush(Color.FromArgb(35, 14, 165, 233)) : null,
                    new Pen(new SolidColorBrush(strokeColor), 3.0), geo);

                var tf = new Typeface(App.PersianFontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                var tfReg = new Typeface(App.PersianFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

                // اضلاع
                foreach (var edge in feature.Metrics.Edges)
                {
                    Point mp = W2S(edge.MidX, edge.MidY);
                    double len = useGroundArea ? edge.GroundLengthMeters : edge.PlanarLengthMeters;
                    string txt = $"{PersianTextHelper.FormatNumber(len, 2, persianDigits)} m";
                    var ft = new FormattedText(txt, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tfReg, 15, Brushes.Black, 1.0);
                    var r = new Rect(mp.X - ft.Width * 0.5 - 6, mp.Y - ft.Height * 0.5 - 3, ft.Width + 12, ft.Height + 6);
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)), new Pen(new SolidColorBrush(Color.FromRgb(148, 163, 184)), 1.0), r, 4, 4);
                    dc.DrawText(ft, new Point(r.X + 6, r.Y + 3));
                }

                // گوشه‌ها
                Point center = W2S(feature.Metrics.CentroidX, feature.Metrics.CentroidY);
                for (int i = 0; i < feature.Points.Count; i++)
                {
                    Point sp = sPts[i];
                    dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(2, 132, 199)), new Pen(Brushes.White, 2.0), sp, 6, 6);
                    var dir = new Vector(sp.X - center.X, sp.Y - center.Y);
                    if (dir.Length < 1e-3) dir = new Vector(0.7, -0.7);
                    dir.Normalize();
                    Point lp = new(sp.X + dir.X * 22, sp.Y + dir.Y * 22);
                    var ft = new FormattedText(feature.Points[i].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 16, Brushes.White, 1.0);
                    var r = new Rect(lp.X - ft.Width * 0.5 - 6, lp.Y - ft.Height * 0.5 - 3, ft.Width + 12, ft.Height + 6);
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(15, 23, 42)), null, r, 4, 4);
                    dc.DrawText(ft, new Point(r.X + 6, r.Y + 3));
                }

                // عنوان و مساحت در مرکز
                double val = feature.Metrics.IsPolygonClosed
                    ? (useGroundArea ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters)
                    : (useGroundArea ? feature.Metrics.GroundPerimeterMeters : feature.Metrics.PlanarPerimeterMeters);
                string unit = feature.Metrics.IsPolygonClosed ? "m²" : "m";
                string titleTxt = $"{feature.EffectiveOwnerName} | {PersianTextHelper.FormatNumber(val, 2, persianDigits)} {unit}";
                var ftTitle = new FormattedText(titleTxt, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 18, Brushes.White, 1.0);
                var tr = new Rect(center.X - ftTitle.Width * 0.5 - 12, center.Y - ftTitle.Height * 0.5 - 6, ftTitle.Width + 24, ftTitle.Height + 12);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(30, 58, 95)), null, tr, 6, 6);
                dc.DrawText(ftTitle, new Point(tr.X + 12, tr.Y + 6));

                // فلش شمال بالا چپ
                var northPts = new[] { new Point(52, 32), new Point(40, 68), new Point(52, 58), new Point(64, 68) };
                var nGeo = new StreamGeometry();
                using (var ctx = nGeo.Open())
                {
                    ctx.BeginFigure(northPts[0], true, true);
                    ctx.PolyLineTo(northPts.Skip(1).ToList(), true, true);
                }
                nGeo.Freeze();
                dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(15, 23, 42)), null, nGeo);
                var ftN = new FormattedText("N", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 15, Brushes.Black, 1.0);
                dc.DrawText(ftN, new Point(52 - ftN.Width * 0.5, 72));
            }
        }

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(filePath);
        enc.Save(fs);
    }

    public static void ExportCleanCroquisSvg(string filePath, SurveyFeature feature, bool useGroundArea)
    {
        const double w = 1000, h = 760;
        var sb = new StringBuilder();
        sb.AppendLine($@"<svg xmlns=""http://www.w3.org/2000/svg"" width=""{w}"" height=""{h}"" viewBox=""0 0 {w} {h}"" font-family=""Tahoma, Arial, sans-serif"">");
        if (feature.Points.Count >= 2)
        {
            double minX = feature.Points.Min(p => p.Easting);
            double maxX = feature.Points.Max(p => p.Easting);
            double minY = feature.Points.Min(p => p.Northing);
            double maxY = feature.Points.Max(p => p.Northing);
            double spanX = Math.Max(1.0, maxX - minX);
            double spanY = Math.Max(1.0, maxY - minY);
            double pad = 95;
            double scale = Math.Min((w - pad * 2) / spanX, (h - pad * 2) / spanY);
            double cx = (minX + maxX) * 0.5, cy = (minY + maxY) * 0.5;
            (double sx, double sy) W2S(double x, double y) => (w * 0.5 + (x - cx) * scale, h * 0.5 - (y - cy) * scale);

            var ptsStr = string.Join(" ", feature.Points.Select(p =>
            {
                var (sx, sy) = W2S(p.Easting, p.Northing);
                return $"{sx.ToString("0.##", CultureInfo.InvariantCulture)},{sy.ToString("0.##", CultureInfo.InvariantCulture)}";
            }));

            string tag = feature.Metrics.IsPolygonClosed ? "polygon" : "polyline";
            string fill = feature.Metrics.IsPolygonClosed ? "rgba(14,165,233,0.14)" : "none";
            sb.AppendLine($@"  <{tag} points=""{ptsStr}"" fill=""{fill}"" stroke=""#0F172A"" stroke-width=""2.5"" />");

            foreach (var edge in feature.Metrics.Edges)
            {
                var (mx, my) = W2S(edge.MidX, edge.MidY);
                double len = useGroundArea ? edge.GroundLengthMeters : edge.PlanarLengthMeters;
                sb.AppendLine($@"  <text x=""{mx.ToString("0.##", CultureInfo.InvariantCulture)}"" y=""{my.ToString("0.##", CultureInfo.InvariantCulture)}"" font-size=""13"" font-weight=""bold"" fill=""#0F172A"" text-anchor=""middle"">{len.ToString("0.00", CultureInfo.InvariantCulture)} m</text>");
            }

            for (int i = 0; i < feature.Points.Count; i++)
            {
                var (sx, sy) = W2S(feature.Points[i].Easting, feature.Points[i].Northing);
                sb.AppendLine($@"  <circle cx=""{sx.ToString("0.##", CultureInfo.InvariantCulture)}"" cy=""{sy.ToString("0.##", CultureInfo.InvariantCulture)}"" r=""4.5"" fill=""#0284C7"" stroke=""#FFFFFF"" stroke-width=""1.5"" />");
                sb.AppendLine($@"  <text x=""{(sx + 10).ToString("0.##", CultureInfo.InvariantCulture)}"" y=""{(sy - 8).ToString("0.##", CultureInfo.InvariantCulture)}"" font-size=""14"" font-weight=""bold"" fill=""#0F172A"">{System.Security.SecurityElement.Escape(feature.Points[i].Label)}</text>");
            }

            var (ccx, ccy) = W2S(feature.Metrics.CentroidX, feature.Metrics.CentroidY);
            double val = feature.Metrics.IsPolygonClosed
                ? (useGroundArea ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters)
                : (useGroundArea ? feature.Metrics.GroundPerimeterMeters : feature.Metrics.PlanarPerimeterMeters);
            string label = $"{feature.EffectiveOwnerName} ({val:N2} {(feature.Metrics.IsPolygonClosed ? "m²" : "m")})";
            sb.AppendLine($@"  <text x=""{ccx.ToString("0.##", CultureInfo.InvariantCulture)}"" y=""{ccy.ToString("0.##", CultureInfo.InvariantCulture)}"" font-size=""15"" font-weight=""bold"" fill=""#1E3A5F"" text-anchor=""middle"">{System.Security.SecurityElement.Escape(label)}</text>");
        }
        sb.AppendLine("</svg>");
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
    }

    // 4. تبدیل خودکار کدبرداری توتال‌استیشن به عوارض خطی/چندضلعی (Code-to-Line)
    public static List<SurveyFeature> ImportCodeToLineFile(string filePath, int utmZone, bool isNorthern, bool closePolygonsAutomatically)
    {
        var grouped = new Dictionary<string, List<SurveyPoint>>(StringComparer.OrdinalIgnoreCase);
        var palette = new[] { "#38BDF8", "#10B981", "#F59E0B", "#EC4899", "#A855F7", "#EF4444", "#14B8A6" };

        foreach (var rawLine in File.ReadLines(filePath))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
            var parts = line.Split(new[] { ',', ';', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) continue;

            // پشتیبانی از فرمت‌های: P,E,N,Z,Code | P,E,N,Code | E,N,Z,Code | E,N,Code
            double e = 0, n = 0, z = 0;
            string code = "General";
            string ptName = "";

            if (parts.Length >= 5 && PersianTextHelper.TryParseFlexibleDouble(parts[1], out e) && PersianTextHelper.TryParseFlexibleDouble(parts[2], out n))
            {
                ptName = parts[0];
                PersianTextHelper.TryParseFlexibleDouble(parts[3], out z);
                code = parts[4];
            }
            else if (parts.Length == 4 && PersianTextHelper.TryParseFlexibleDouble(parts[1], out e) && PersianTextHelper.TryParseFlexibleDouble(parts[2], out n))
            {
                ptName = parts[0];
                code = parts[3];
            }
            else if (parts.Length >= 3 && PersianTextHelper.TryParseFlexibleDouble(parts[0], out e) && PersianTextHelper.TryParseFlexibleDouble(parts[1], out n))
            {
                code = parts.Length >= 4 && !PersianTextHelper.TryParseFlexibleDouble(parts[3], out _) ? parts[3] : parts[2];
                if (parts.Length >= 4 && PersianTextHelper.TryParseFlexibleDouble(parts[2], out double zv)) z = zv;
            }
            else continue;

            if (e < 100000 || n < 100000) continue;
            var g = CoordinateConverter.UtmToLatLon(e, n, utmZone, isNorthern);
            if (!grouped.TryGetValue(code, out var list))
            {
                list = new List<SurveyPoint>();
                grouped[code] = list;
            }
            list.Add(new SurveyPoint
            {
                Label = string.IsNullOrWhiteSpace(ptName) ? $"P{list.Count + 1}" : ptName,
                Easting = e, Northing = n,
                Latitude = g.Latitude, Longitude = g.Longitude,
                UtmZone = utmZone, IsNorthernHemisphere = isNorthern
            });
        }

        var features = new List<SurveyFeature>();
        int idx = 0;
        foreach (var kv in grouped)
        {
            if (kv.Value.Count < 2) continue;
            GeometryCalculator.ReindexAndRelabel(kv.Value);
            bool isClosed = closePolygonsAutomatically && kv.Value.Count >= 3 &&
                !kv.Key.Contains("RD", StringComparison.OrdinalIgnoreCase) &&
                !kv.Key.Contains("ROAD", StringComparison.OrdinalIgnoreCase) &&
                !kv.Key.Contains("LINE", StringComparison.OrdinalIgnoreCase);

            var f = new SurveyFeature
            {
                Name = $"کد {kv.Key} ({kv.Value.Count} نقطه)",
                GroupName = "برداشت توتال‌استیشن",
                ColorHex = palette[idx % palette.Length],
                IsClosedPolygon = isClosed,
                Points = new ObservableCollection<SurveyPoint>(kv.Value),
                Notes = $"استخراج‌شده با Code-to-Line از فایل {Path.GetFileName(filePath)} (کد: {kv.Key})"
            };
            f.Metrics = GeometryCalculator.CalculateMetrics(f.Points, f.IsClosedPolygon);
            features.Add(f);
            idx++;
        }
        return features;
    }

    // 5. جدول اکسل تجمیعی تعریض محور (Corridor Batch Encroachment Excel)
    public static int ExportCorridorEncroachmentExcel(string filePath, IReadOnlyList<SurveyFeature> features, PrintSettings settings, bool useGroundArea)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("جدول تعریض محور");
        ws.RightToLeft = true;
        string fontName = string.IsNullOrWhiteSpace(settings.ReportFontName) ? "B Nazanin" : settings.ReportFontName;
        ws.Style.Font.FontName = fontName;
        ws.Style.Font.FontSize = 11;

        string org = string.IsNullOrWhiteSpace(settings.EngineerOrCompany) ? "شهرداری بریس" : settings.EngineerOrCompany;
        ws.Range("A1:I1").Merge().Value = $"{org} — جدول تجمیعی تعریض و کسری اصلاحی املاک محور";
        ws.Range("A1:I1").Style.Font.SetBold().Font.SetFontSize(14).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Range("A1:I1").Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
        ws.Range("A1:I1").Style.Font.FontColor = XLColor.White;
        ws.Row(1).Height = 30;

        ws.Range("A2:I2").Merge().Value = $"تاریخ گزارش: {PersianTextHelper.GetTodayShamsi(true)} | تعداد کل املاک: {features.Count}";
        ws.Range("A2:I2").Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Range("A2:I2").Style.Fill.BackgroundColor = XLColor.FromHtml("#E2E8F0");

        string[] headers = { "ردیف", "نام مالک / محدوده", "شماره پلاک", "کاربری", "مساحت وضع موجود (m²)", "کسری اصلاحی معبر (m²)", "مساحت خالص بلامانع (m²)", "درصد تعریض", "توضیحات" };
        for (int c = 0; c < headers.Length; c++)
        {
            var cell = ws.Cell(4, c + 1);
            cell.Value = headers[c];
            cell.Style.Font.SetBold().Font.SetFontColor(XLColor.White);
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F172A");
            cell.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        }

        int row = 5;
        int idx = 1;
        foreach (var f in features)
        {
            double gross = useGroundArea ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters;
            double ded = f.ReformAreaSqMeters > 0.01 ? f.ReformAreaSqMeters : f.ManualStreetDeductionSqMeters;
            ws.Cell(row, 1).Value = idx++;
            ws.Cell(row, 2).Value = f.EffectiveOwnerName;
            ws.Cell(row, 3).Value = f.ParcelNumber;
            ws.Cell(row, 4).Value = f.LandUse;
            ws.Cell(row, 5).Value = Math.Round(gross, 2);
            ws.Cell(row, 6).Value = Math.Round(ded, 2);
            ws.Cell(row, 7).FormulaA1 = $"=MAX(0,E{row}-F{row})";
            ws.Cell(row, 8).FormulaA1 = $"=IF(E{row}>0,F{row}/E{row},0)";
            ws.Cell(row, 8).Style.NumberFormat.Format = "0.0%";
            ws.Cell(row, 9).Value = f.Notes;
            row++;
        }

        int lastDataRow = Math.Max(5, row - 1);
        ws.Cell(row, 1).Value = "جمع کل";
        ws.Range(row, 1, row, 4).Merge();
        ws.Cell(row, 5).FormulaA1 = $"=SUM(E5:E{lastDataRow})";
        ws.Cell(row, 6).FormulaA1 = $"=SUM(F5:F{lastDataRow})";
        ws.Cell(row, 7).FormulaA1 = $"=SUM(G5:G{lastDataRow})";
        ws.Cell(row, 8).FormulaA1 = $"=IF(E{row}>0,F{row}/E{row},0)";
        ws.Cell(row, 8).Style.NumberFormat.Format = "0.0%";
        ws.Range(row, 1, row, 9).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#DBEAFE"));

        ws.Range(4, 1, row, 9).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        ws.Range(4, 1, row, 9).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        ws.Columns().AdjustToContents();
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.FitToPages(1, 0);
        wb.SaveAs(filePath);
        return features.Count;
    }

    // 6. ماشین‌حساب تفکیک ماده ۱۰۱ قانون شهرداری‌ها
    public static Article101Result CalculateArticle101(double grossAreaSqMeters, double passagePercent, double servicePercent)
    {
        bool subject = grossAreaSqMeters > 500.0;
        double pPct = subject ? Math.Clamp(passagePercent, 0, 25.0) : 0.0;
        double sPct = subject ? Math.Clamp(servicePercent, 0, 25.0) : 0.0;
        double pArea = grossAreaSqMeters * (pPct / 100.0);
        double afterPassage = Math.Max(0, grossAreaSqMeters - pArea);
        // مطابق اصلاحیه ماده ۱۰۱: سهم خدمات تا ۲۵٪ از باقیمانده پس از کسر شوارع (یا کل بسته به مصوبه، اینجا روش دقیق قانونی)
        double sArea = afterPassage * (sPct / 100.0);
        double totalMuni = pArea + sArea;
        double netOwner = Math.Max(0, grossAreaSqMeters - totalMuni);

        string summary = !subject
            ? $"مساحت ملک ({grossAreaSqMeters:N2} مترمربع) کمتر یا مساوی ۵۰۰ مترمربع بوده و مشمول کسر قدرالسهم تفکیک ماده ۱۰۱ قانون شهرداری‌ها نیست."
            : $"محاسبه قدرالسهم تفکیک مطابق قانون اصلاح ماده ۱۰۱ قانون شهرداری‌ها:\n" +
              $"• مساحت کل وضع موجود: {grossAreaSqMeters:N2} مترمربع\n" +
              $"• سهم شوارع و معابر ({pPct:0.##}٪): {pArea:N2} مترمربع\n" +
              $"• سهم سرانه فضای عمومی و خدماتی ({sPct:0.##}٪ از باقیمانده): {sArea:N2} مترمربع\n" +
              $"• مجموع قدرالسهم شهرداری: {totalMuni:N2} مترمربع ({(grossAreaSqMeters > 0 ? totalMuni / grossAreaSqMeters * 100 : 0):0.0}٪)\n" +
              $"• مساحت خالص قابل واگذاری به مالک: {netOwner:N2} مترمربع";

        return new Article101Result(grossAreaSqMeters, subject, pPct, sPct, pArea, sArea, totalMuni, netOwner, summary);
    }

    // 9. کنترل حریم قانونی / حداقل فاصله تا مرز مرجع (دریا، رودخانه، دکل، بزرگراه)
    public static SetbackCheckResult ComputeMinimumDistanceToReference(SurveyFeature parcel, SurveyFeature reference, double requiredSetbackMeters)
    {
        double minDist = double.MaxValue;
        double bestPx = 0, bestPy = 0, bestRx = 0, bestRy = 0;

        static (double dist, double qx, double qy) PointToSegment(double px, double py, double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay;
            double len2 = dx * dx + dy * dy;
            double t = len2 < 1e-12 ? 0 : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / len2, 0, 1);
            double qx = ax + t * dx, qy = ay + t * dy;
            return (Math.Sqrt((px - qx) * (px - qx) + (py - qy) * (py - qy)), qx, qy);
        }

        int rCount = reference.Points.Count;
        int rSegs = reference.IsClosedPolygon && rCount >= 3 ? rCount : Math.Max(0, rCount - 1);

        foreach (var p in parcel.Points)
        {
            if (rSegs == 0 && rCount == 1)
            {
                var r = reference.Points[0];
                double d = Math.Sqrt((p.Easting - r.Easting) * (p.Easting - r.Easting) + (p.Northing - r.Northing) * (p.Northing - r.Northing));
                if (d < minDist) { minDist = d; bestPx = p.Easting; bestPy = p.Northing; bestRx = r.Easting; bestRy = r.Northing; }
            }
            for (int j = 0; j < rSegs; j++)
            {
                var a = reference.Points[j];
                var b = reference.Points[(j + 1) % rCount];
                var (d, qx, qy) = PointToSegment(p.Easting, p.Northing, a.Easting, a.Northing, b.Easting, b.Northing);
                if (d < minDist) { minDist = d; bestPx = p.Easting; bestPy = p.Northing; bestRx = qx; bestRy = qy; }
            }
        }

        if (minDist == double.MaxValue) minDist = 0;
        bool ok = minDist >= requiredSetbackMeters;
        string status = ok
            ? $"✅ مجاز (خارج از حریم {requiredSetbackMeters:0.##} متری — فاصله اضافه: {minDist - requiredSetbackMeters:0.00} متر)"
            : $"⚠️ تداخل با حریم قانونی! ({requiredSetbackMeters - minDist:0.00} متر داخل حریم {requiredSetbackMeters:0.##} متری قرار دارد)";

        string sum = $"مرجع مقایسه: «{reference.Name}»\nحداقل فاصله ملک تا مرز مرجع: {minDist:0.00} متر\nحریم قانونی الزامی: {requiredSetbackMeters:0.00} متر\nنتیجه کنترل: {status}";
        return new SetbackCheckResult(reference.Name, minDist, requiredSetbackMeters, ok, bestPx, bestPy, bestRx, bestRy, sum);
    }

    // 10. برآورد حجم خاکبرداری و سازه نگهبان (Excavation Estimator)
    public static ExcavationEstimateResult EstimateExcavation(double areaSqMeters, double perimeterMeters, double depthMeters, double swellFactor = 1.25, double truckCapacityCubicMeters = 12.0)
    {
        double inSitu = Math.Max(0, areaSqMeters * depthMeters);
        double loose = inSitu * Math.Max(1.0, swellFactor);
        double wallArea = Math.Max(0, perimeterMeters * depthMeters);
        int trucks = truckCapacityCubicMeters > 0.1 ? (int)Math.Ceiling(loose / truckCapacityCubicMeters) : 0;

        string sum = $"برآورد عملیات گودبرداری و خاکبرداری:\n" +
                     $"• مساحت سطح گود: {areaSqMeters:N2} مترمربع | محیط گود: {perimeterMeters:N2} متر\n" +
                     $"• عمق گودبرداری: {depthMeters:0.00} متر\n" +
                     $"• حجم خاکبرداری برجا (In-Situ): {inSitu:N2} مترمکعب\n" +
                     $"• حجم خاک حمل‌شده با ضریب تورم ({swellFactor:0.00}): {loose:N2} مترمکعب\n" +
                     $"• سطح دیواره سازه نگهبان: {wallArea:N2} مترمربع\n" +
                     $"• تعداد تقریبی سرویس کامیون ({truckCapacityCubicMeters:0.#} م³): {trucks:N0} سرویس";

        return new ExcavationEstimateResult(areaSqMeters, perimeterMeters, depthMeters, inSitu, loose, wallArea, trucks, sum);
    }

    // 11. پیست هوشمند مختصات از متن شلوغ واتساپ/ایتا/پیامک
    public static List<SurveyPoint> ParseMessyRawCoordinates(string rawText, int utmZone, bool isNorthern)
    {
        var result = new List<SurveyPoint>();
        if (string.IsNullOrWhiteSpace(rawText)) return result;

        // تبدیل ارقام فارسی/عربی به انگلیسی و پاکسازی جداکننده‌ها
        string norm = PersianTextHelper.ToEnglishDigits(rawText).Replace('،', ',').Replace('٫', '.');
        var numMatches = Regex.Matches(norm, @"-?\d+(?:\.\d+)?");
        var nums = new List<double>();
        foreach (Match m in numMatches)
        {
            if (double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            {
                // فیلتر کردن شماره‌های نامرتبط مثل سال ۱۴۰۴ یا شماره پلاک کوتاه، فقط مختصات معتبر UTM یا Lat/Lon
                bool isUtm = v >= 100000 && v <= 9999999;
                bool isLatLon = v >= 20 && v <= 70;
                if (isUtm || isLatLon) nums.Add(v);
            }
        }

        for (int i = 0; i + 1 < nums.Count;)
        {
            double a = nums[i], b = nums[i + 1];
            // جفت UTM
            if (a >= 100000 && b >= 100000)
            {
                double e = a, n = b;
                if (a > 1000000 && b < 1000000) { e = b; n = a; } // اصلاح خودکار جابجایی X و Y
                var g = CoordinateConverter.UtmToLatLon(e, n, utmZone, isNorthern);
                result.Add(new SurveyPoint { Easting = e, Northing = n, Latitude = g.Latitude, Longitude = g.Longitude, UtmZone = utmZone, IsNorthernHemisphere = isNorthern });
                i += 2;
            }
            // جفت Lat/Lon (ایران: عرض ۲۵ تا ۴۰، طول ۴۴ تا ۶۴)
            else if (a >= 20 && a <= 70 && b >= 20 && b <= 70)
            {
                double lat = a, lon = b;
                if (a > 42 && b < 42) { lat = b; lon = a; }
                var u = CoordinateConverter.LatLonToUtm(lat, lon, utmZone);
                result.Add(new SurveyPoint { Easting = u.Easting, Northing = u.Northing, Latitude = lat, Longitude = lon, UtmZone = u.Zone, IsNorthernHemisphere = u.IsNorthern });
                i += 2;
            }
            else
            {
                i++;
            }
        }

        GeometryCalculator.ReindexAndRelabel(result);
        return result;
    }

    // 12. استانداردسازی گوشه‌ها: ساعتگرد با شروع از شمال‌غربی (NW)
    public static List<SurveyPoint> StandardizeVerticesClockwiseNW(IReadOnlyList<SurveyPoint> source, bool useNumericPrefixP)
    {
        if (source.Count < 2) return source.ToList();
        var list = source.Select(p => new SurveyPoint
        {
            Easting = p.Easting, Northing = p.Northing,
            Latitude = p.Latitude, Longitude = p.Longitude,
            UtmZone = p.UtmZone, IsNorthernHemisphere = p.IsNorthernHemisphere
        }).ToList();

        // محاسبه مساحت علامت‌دار (در UTM: منفی = ساعتگرد، مثبت = پادساعتگرد)
        if (list.Count >= 3)
        {
            double signed2 = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var p1 = list[i];
                var p2 = list[(i + 1) % list.Count];
                signed2 += (p1.Easting * p2.Northing) - (p2.Easting * p1.Northing);
            }
            if (signed2 > 0) list.Reverse(); // تبدیل به ساعتگرد
        }

        // یافتن گوشه شمال‌غربی (بیشترین Y و کمترین X)
        double minX = list.Min(p => p.Easting), maxX = list.Max(p => p.Easting);
        double minY = list.Min(p => p.Northing), maxY = list.Max(p => p.Northing);
        double spanX = Math.Max(1.0, maxX - minX), spanY = Math.Max(1.0, maxY - minY);

        int nwIdx = 0;
        double bestScore = double.MaxValue;
        for (int i = 0; i < list.Count; i++)
        {
            double nx = (list[i].Easting - minX) / spanX;      // نزدیک به 0 بهتر (غرب)
            double ny = (maxY - list[i].Northing) / spanY;     // نزدیک به 0 بهتر (شمال)
            double score = nx + ny;
            if (score < bestScore) { bestScore = score; nwIdx = i; }
        }

        var rotated = new List<SurveyPoint>(list.Count);
        for (int i = 0; i < list.Count; i++)
            rotated.Add(list[(nwIdx + i) % list.Count]);

        GeometryCalculator.ReindexAndRelabel(rotated);
        if (useNumericPrefixP)
        {
            for (int i = 0; i < rotated.Count; i++)
                rotated[i].Label = $"P{i + 1}";
        }
        return rotated;
    }

    // 13. تشخیص پلاک‌های تکراری یا همپوشانی بالای ۸۰٪
    public static List<DuplicateParcelWarning> DetectDuplicateParcels(IReadOnlyList<SurveyFeature> features)
    {
        var warnings = new List<DuplicateParcelWarning>();
        var overlaps = GeometryAnalysisService.DetectAllOverlaps(features);
        foreach (var ov in overlaps)
        {
            var fA = features.FirstOrDefault(f => f.Id == ov.FeatureAId);
            var fB = features.FirstOrDefault(f => f.Id == ov.FeatureBId);
            if (fA == null || fB == null) continue;
            double minArea = Math.Min(fA.Metrics.PlanarAreaSqMeters, fB.Metrics.PlanarAreaSqMeters);
            if (minArea > 0.1)
            {
                double ratio = (ov.OverlapAreaSqMeters / minArea) * 100.0;
                if (ratio >= 80.0)
                    warnings.Add(new DuplicateParcelWarning(fA.Id, fA.Name, fB.Id, fB.Name, $"همپوشانی شدید هندسی ({ratio:0.0}٪)", ratio));
            }
        }

        for (int i = 0; i < features.Count; i++)
        {
            string pA = features[i].ParcelNumber?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(pA)) continue;
            for (int j = i + 1; j < features.Count; j++)
            {
                string pB = features[j].ParcelNumber?.Trim() ?? "";
                if (string.Equals(pA, pB, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add(new DuplicateParcelWarning(features[i].Id, features[i].Name, features[j].Id, features[j].Name, $"شماره پلاک ثبتی تکراری ({pA})", 100.0));
                }
            }
        }
        return warnings;
    }

    // 14. بانک جملات آماده کارشناسی و اداری
    public static IReadOnlyList<(string Title, string Body)> GetDefaultAdminSnippets() => new[]
    {
        ("بلامانع بودن و تطابق با طرح هادی/تفصیلی", "ملک مورد استعلام با کاربری مصوب طرح مطابقت داشته و از نظر این واحد با رعایت بر و کف اعلامی بلامانع است."),
        ("الزام رعایت تعریض معبر", "بخش مشمول تعریض معبر به مساحت قیدشده از مساحت کل کسر گردیده و صدور هرگونه مجوز منوط به واگذاری رایگان و اصلاح سند است."),
        ("مشمولیت تفکیک ماده ۱۰۱", "با توجه به مساحت بیش از ۵۰۰ مترمربع، هرگونه افراز و تفکیک ملک منوط به پرداخت قدرالسهم شوارع و خدمات مطابق اصلاحیه ماده ۱۰۱ قانون شهرداری‌ها می‌باشد."),
        ("کنترل حریم ۶۰ متری دریا / ساحل", "فاصله ملک تا خط داغ آب و حریم ۶۰ متری دریا کنترل گردید و هرگونه احداث بنا در محدوده حریم قانونی ممنوع است."),
        ("ارجاع به کمیسیون ماده ۱۰۰", "به دلیل احداث بنای مازاد بر پروانه / بدون مجوز، پرونده جهت اتخاذ تصمیم قانونی به کمیسیون ماده ۱۰۰ شهرداری ارجاع می‌گردد."),
        ("عدم تداخل با املاک مجاور", "محدوده برداشت‌شده با مختصات UTM پس از انطباق روی نقشه پایه کنترل گردید و هیچ‌گونه تداخل یا معارضه‌ای با پلاک‌های مجاور مشاهده نشد.")
    };

    // 15. بهینه‌ساز مسیر بازدید میدانی (Field Tour Optimizer + Google Maps Multi-Stop URL)
    public static FieldTourResult OptimizeFieldTour(IReadOnlyList<SurveyFeature> features, SurveyFeature? startFeature, int utmZone, bool isNorthern)
    {
        var valid = features.Where(f => f.IsVisible && f.Points.Count > 0).ToList();
        if (valid.Count == 0)
            return new FieldTourResult(new List<FieldTourStop>(), 0, "", "هیچ محدوده فعالی برای مسیریابی وجود ندارد.");

        var remaining = new List<SurveyFeature>(valid);
        var ordered = new List<SurveyFeature>();
        var current = startFeature != null && remaining.Contains(startFeature) ? startFeature : remaining[0];
        ordered.Add(current);
        remaining.Remove(current);

        double totalDist = 0;
        var stops = new List<FieldTourStop>();
        var g0 = CoordinateConverter.UtmToLatLon(current.Metrics.CentroidX, current.Metrics.CentroidY, utmZone, isNorthern);
        stops.Add(new FieldTourStop(1, current.Id, current.EffectiveOwnerName, g0.Latitude, g0.Longitude, 0));

        while (remaining.Count > 0)
        {
            SurveyFeature bestNext = remaining[0];
            double bestD = double.MaxValue;
            foreach (var cand in remaining)
            {
                double dx = cand.Metrics.CentroidX - current.Metrics.CentroidX;
                double dy = cand.Metrics.CentroidY - current.Metrics.CentroidY;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d < bestD) { bestD = d; bestNext = cand; }
            }
            totalDist += bestD;
            var g = CoordinateConverter.UtmToLatLon(bestNext.Metrics.CentroidX, bestNext.Metrics.CentroidY, utmZone, isNorthern);
            stops.Add(new FieldTourStop(stops.Count + 1, bestNext.Id, bestNext.EffectiveOwnerName, g.Latitude, g.Longitude, bestD));
            ordered.Add(bestNext);
            remaining.Remove(bestNext);
            current = bestNext;
        }

        string url = "https://www.google.com/maps/dir/" + string.Join("/", stops.Select(s =>
            $"{s.Lat.ToString("0.000000", CultureInfo.InvariantCulture)},{s.Lon.ToString("0.000000", CultureInfo.InvariantCulture)}"));

        string summary = $"مسیر بهینه بازدید از {stops.Count} پلاک (مجموع مسافت مستقیم: {(totalDist >= 1000 ? $"{totalDist / 1000.0:0.00} کیلومتر" : $"{totalDist:0} متر")}) آماده شد.";
        return new FieldTourResult(stops, totalDist, url, summary);
    }

    // 16. تحلیل جهت‌گیری خورشید و اقلیم (Solar & Orientation Advisor)
    public static SolarOrientationReport AnalyzeSolarOrientation(SurveyFeature feature)
    {
        var edges = new List<SolarEdgeInfo>();
        if (feature.Points.Count < 2 || feature.Metrics.Edges.Count == 0)
            return new SolarOrientationReport(edges, "نامشخص", "نقاط کافی برای تحلیل جهت‌گیری وجود ندارد.");

        static string DirName(double deg)
        {
            deg = ((deg % 360) + 360) % 360;
            return deg switch
            {
                >= 337.5 or < 22.5 => "شمالی (N)",
                >= 22.5 and < 67.5 => "شمال‌شرقی (NE)",
                >= 67.5 and < 112.5 => "شرقی (E)",
                >= 112.5 and < 157.5 => "جنوب‌شرقی (SE)",
                >= 157.5 and < 202.5 => "جنوبی (S)",
                >= 202.5 and < 247.5 => "جنوب‌غربی (SW)",
                >= 247.5 and < 292.5 => "غربی (W)",
                _ => "شمال‌غربی (NW)"
            };
        }

        static string SunNote(double outwardDeg)
        {
            outwardDeg = ((outwardDeg % 360) + 360) % 360;
            if (outwardDeg is >= 150 and <= 210) return "تابش مستقیم و کنترل‌پذیر جنوبی (بهترین نورگیری با سایه‌بان افقی)";
            if (outwardDeg is >= 240 and <= 300) return "تابش تند و گرم بعدازظهر غربی (نیازمند سایه‌بان عمودی و پنجره محدود)";
            if (outwardDeg is >= 60 and <= 120) return "نور ملایم صبحگاهی شرقی (مناسب اتاق‌ها و فضاهای خدماتی)";
            return "نور غیرمستقیم و خنک شمالی (مناسب تهویه و کاهش بار سرمایشی)";
        }

        double maxLen = 0;
        string domDir = "شمالی-جنوبی";
        for (int i = 0; i < feature.Metrics.Edges.Count; i++)
        {
            var e = feature.Metrics.Edges[i];
            // عمود بیرونی ضلع نسبت به مرکز
            double vx = e.MidX - feature.Metrics.CentroidX;
            double vy = e.MidY - feature.Metrics.CentroidY;
            double outwardAz = (Math.Atan2(vx, vy) * 180.0 / Math.PI + 360.0) % 360.0;
            string dir = DirName(outwardAz);
            edges.Add(new SolarEdgeInfo(e.EdgeName, e.GroundLengthMeters, outwardAz, dir, SunNote(outwardAz)));
            if (e.GroundLengthMeters > maxLen) { maxLen = e.GroundLengthMeters; domDir = dir; }
        }

        string advice = $"کشیدگی اصلی ملک رو به جهت «{domDir}» است. توصیه اقلیمی: بازشوهای اصلی در جبهه شمالی/جنوبی با سایه‌بان افقی جانمایی شده و در جبهه غربی از سایه‌بان عمودی یا عایق حرارتی برای کاهش بار سرمایشی تابستان استفاده شود.";
        return new SolarOrientationReport(edges, domDir, advice);
    }

    // 18. خروجی کارت خلاصه مدیریتی پروژه (Executive Summary Card PNG برای شهردار / شورا)
    public static void ExportExecutiveSummaryCardPng(string filePath, IReadOnlyList<SurveyFeature> features, PrintSettings settings, bool useGroundArea)
    {
        const int w = 1280, h = 760;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            // پس‌زمینه تیره مدرن مطابق تم نرم‌افزار
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(15, 23, 42)), null, new Rect(0, 0, w, h));
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(30, 41, 59)), new Pen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), 1.5), new Rect(28, 28, w - 56, h - 56), 16, 16);

            var tfBold = new Typeface(App.PersianFontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var tfReg = new Typeface(App.PersianFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            string org = string.IsNullOrWhiteSpace(settings.EngineerOrCompany) ? "شهرداری بریس" : settings.EngineerOrCompany;
            var ftHeader = new FormattedText($"گزارش خلاصه مدیریتی پروژه — {org}", CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfBold, 24, Brushes.White, 1.0);
            dc.DrawText(ftHeader, new Point(w - 56, 52));

            var ftDate = new FormattedText($"تاریخ: {PersianTextHelper.GetTodayShamsi(true)}  |  نگارستان کد v1.9.0", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tfReg, 14, new SolidColorBrush(Color.FromRgb(148, 163, 184)), 1.0);
            dc.DrawText(ftDate, new Point(56, 60));

            double totalGross = features.Sum(f => useGroundArea ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters);
            double totalDed = features.Sum(f => f.ReformAreaSqMeters > 0.01 ? f.ReformAreaSqMeters : f.ManualStreetDeductionSqMeters);
            double totalNet = Math.Max(0, totalGross - totalDed);

            (string Label, string Val, Color Accent)[] kpis =
            {
                ("تعداد کل پلاک‌ها", PersianTextHelper.ToPersianDigits($"{features.Count}"), Color.FromRgb(56, 189, 248)),
                ("مساحت کل وضع موجود", $"{PersianTextHelper.FormatNumber(totalGross, 1, true)} م²", Color.FromRgb(16, 185, 129)),
                ("مجموع کسری اصلاحی معابر", $"{PersianTextHelper.FormatNumber(totalDed, 1, true)} م²", Color.FromRgb(245, 158, 11)),
                ("مساحت خالص بلامانع", $"{PersianTextHelper.FormatNumber(totalNet, 1, true)} م²", Color.FromRgb(168, 85, 247))
            };

            double cardW = (w - 112 - 36) / 4.0;
            for (int i = 0; i < 4; i++)
            {
                double x = 56 + i * (cardW + 12);
                var rect = new Rect(x, 118, cardW, 110);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(15, 23, 42)), new Pen(new SolidColorBrush(kpis[i].Accent), 1.5), rect, 10, 10);
                var ftL = new FormattedText(kpis[i].Label, CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfReg, 13, new SolidColorBrush(Color.FromRgb(148, 163, 184)), 1.0);
                dc.DrawText(ftL, new Point(rect.Right - 14, rect.Top + 16));
                var ftV = new FormattedText(kpis[i].Val, CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfBold, 22, new SolidColorBrush(kpis[i].Accent), 1.0);
                dc.DrawText(ftV, new Point(rect.Right - 14, rect.Top + 52));
            }

            // نمودار میله‌ای تفکیک کاربری‌ها
            var ftSec = new FormattedText("تفکیک مساحت بر اساس کاربری اراضی:", CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfBold, 17, new SolidColorBrush(Color.FromRgb(56, 189, 248)), 1.0);
            dc.DrawText(ftSec, new Point(w - 56, 260));

            var byUse = features
                .GroupBy(f => string.IsNullOrWhiteSpace(f.LandUse) ? "نامشخص" : f.LandUse.Trim())
                .Select(g => new { Use = g.Key, Count = g.Count(), Area = g.Sum(f => useGroundArea ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters) })
                .OrderByDescending(x => x.Area)
                .Take(7)
                .ToList();

            double maxUseArea = Math.Max(1.0, byUse.FirstOrDefault()?.Area ?? 1.0);
            Color[] barColors = { Color.FromRgb(56, 189, 248), Color.FromRgb(16, 185, 129), Color.FromRgb(245, 158, 11), Color.FromRgb(236, 72, 153), Color.FromRgb(168, 85, 247), Color.FromRgb(20, 184, 166), Color.FromRgb(248, 113, 113) };

            double yBar = 305;
            for (int i = 0; i < byUse.Count; i++)
            {
                var item = byUse[i];
                double ratio = item.Area / maxUseArea;
                double barMaxW = 760;
                double barW = Math.Max(16, barMaxW * ratio);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(15, 23, 42)), null, new Rect(180, yBar, barMaxW, 34), 6, 6);
                dc.DrawRoundedRectangle(new SolidColorBrush(barColors[i % barColors.Length]), null, new Rect(180 + (barMaxW - barW), yBar, barW, 34), 6, 6);

                var ftName = new FormattedText($"{item.Use} ({PersianTextHelper.ToPersianDigits(item.Count.ToString())} پلاک)", CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfBold, 14, Brushes.White, 1.0);
                dc.DrawText(ftName, new Point(w - 60, yBar + 6));

                var ftVal = new FormattedText($"{PersianTextHelper.FormatNumber(item.Area, 1, true)} م²", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tfReg, 13, new SolidColorBrush(Color.FromRgb(226, 232, 240)), 1.0);
                dc.DrawText(ftVal, new Point(56, yBar + 7));
                yBar += 48;
            }
        }

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(filePath);
        enc.Save(fs);
    }

    // 19. جستجوی سراسری در آرشیو کل پروژه‌های ذخیره‌شده (.cadproj)
    public static List<ArchiveSearchMatch> SearchProjectsArchive(
        string folderPath,
        string? textQuery,
        double? searchUtmX,
        double? searchUtmY,
        double radiusMeters = 50.0)
    {
        var matches = new List<ArchiveSearchMatch>();
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return matches;

        string q = (textQuery ?? string.Empty).Trim();
        bool hasText = !string.IsNullOrEmpty(q);
        bool hasCoord = searchUtmX.HasValue && searchUtmY.HasValue && searchUtmX.Value > 100000 && searchUtmY.Value > 100000;
        if (!hasText && !hasCoord) return matches;

        foreach (var file in Directory.EnumerateFiles(folderPath, "*.cadproj", SearchOption.AllDirectories))
        {
            try
            {
                var doc = ProjectIoService.LoadProject(file);
                if (doc?.Features == null) continue;
                string fname = Path.GetFileName(file);
                foreach (var f in doc.Features)
                {
                    if (f.Points == null || f.Points.Count == 0) continue;
                    var m = GeometryCalculator.CalculateMetrics(f.Points, f.IsClosedPolygon);

                    bool textHit = !hasText ||
                        (f.Name?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (f.OwnerName?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (f.ParcelNumber?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (f.PhoneNumber?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (f.LandUse?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (f.GroupName?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (f.Address?.Contains(q, StringComparison.OrdinalIgnoreCase) == true);

                    double? dist = null;
                    bool coordHit = !hasCoord;
                    if (hasCoord)
                    {
                        double dx = m.CentroidX - searchUtmX!.Value;
                        double dy = m.CentroidY - searchUtmY!.Value;
                        double d = Math.Sqrt(dx * dx + dy * dy);
                        // حداقل فاصله تا گوشه‌ها هم بررسی می‌شود
                        foreach (var pt in f.Points)
                        {
                            double pd = Math.Sqrt((pt.Easting - searchUtmX.Value) * (pt.Easting - searchUtmX.Value) +
                                                  (pt.Northing - searchUtmY.Value) * (pt.Northing - searchUtmY.Value));
                            if (pd < d) d = pd;
                        }
                        dist = d;
                        coordHit = d <= Math.Max(1.0, radiusMeters);
                    }

                    if (textHit && coordHit)
                    {
                        matches.Add(new ArchiveSearchMatch(
                            file, fname, f.Name ?? "بدون نام", f.EffectiveOwnerName,
                            f.ParcelNumber ?? "", m.GroundAreaSqMeters,
                            f.CreatedAtShamsi ?? "", dist));
                    }
                }
            }
            catch
            {
                // فایل خراب یا غیرقابل خواندن را نادیده می‌گیریم
            }
        }

        return matches
            .OrderBy(x => x.DistanceMeters ?? double.MaxValue)
            .ThenBy(x => x.ProjectFileName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    // 20. ترسیم دقیق ملک از روی متراژ دستی و قطر (Tape / Laser Survey)
    public static TapeSurveyBuildResult BuildPolygonFromTapeSurvey(
        double sideA, double sideB, double sideC, double sideD, double diagAC,
        double originX, double originY, double rotationDeg,
        int utmZone, bool isNorthern, bool isTriangleOnly, string featureName)
    {
        if (sideA <= 0.1 || sideB <= 0.1 || sideC <= 0.1)
            return new TapeSurveyBuildResult(null, "طول اضلاع باید بزرگ‌تر از ۰.۱ متر باشد.");

        var localPts = new List<(double x, double y)>();
        if (isTriangleOnly)
        {
            // مثلث ABC با اضلاع a=AB, b=BC, c=CA
            if (sideA + sideB <= sideC || sideA + sideC <= sideB || sideB + sideC <= sideA)
                return new TapeSurveyBuildResult(null, "اضلاع واردشده نامساوی مثلث را برقرار نمی‌کنند (امکان تشکیل مثلث وجود ندارد).");

            double cosA = Math.Clamp((sideA * sideA + sideC * sideC - sideB * sideB) / (2.0 * sideA * sideC), -1.0, 1.0);
            double sinA = Math.Sqrt(Math.Max(0, 1.0 - cosA * cosA));
            localPts.Add((0, 0));
            localPts.Add((sideA, 0));
            localPts.Add((sideC * cosA, sideC * sinA));
        }
        else
        {
            if (sideD <= 0.1)
                return new TapeSurveyBuildResult(null, "در حالت چهارضلعی، طول ضلع چهارم (D) الزامی است.");

            double diag = diagAC;
            if (diag <= 0.1)
                diag = Math.Sqrt(sideA * sideA + sideB * sideB); // فرض زاویه ۹۰ درجه بین A و B

            // مثلث اول: A(0,0), B(sideA,0), C با اضلاع AB=sideA, BC=sideB, AC=diag
            if (sideA + sideB <= diag || sideA + diag <= sideB || sideB + diag <= sideA)
                return new TapeSurveyBuildResult(null, "قطر AC با اضلاع A و B سازگار نیست (نامساوی مثلث برقرار نیست).");

            // مثلث دوم: A, C, D با اضلاع AC=diag, CD=sideC, DA=sideD
            if (diag + sideC <= sideD || diag + sideD <= sideC || sideC + sideD <= diag)
                return new TapeSurveyBuildResult(null, "قطر AC با اضلاع C و D سازگار نیست (نامساوی مثلث برقرار نیست).");

            double cosCAB = Math.Clamp((sideA * sideA + diag * diag - sideB * sideB) / (2.0 * sideA * diag), -1.0, 1.0);
            double sinCAB = Math.Sqrt(Math.Max(0, 1.0 - cosCAB * cosCAB));
            double cx = diag * cosCAB;
            double cy = diag * sinCAB;

            // زاویه بردار AC
            double angAC = Math.Atan2(cy, cx);
            double cosCAD = Math.Clamp((diag * diag + sideD * sideD - sideC * sideC) / (2.0 * diag * sideD), -1.0, 1.0);
            double angCAD = Math.Acos(cosCAD);
            double angAD = angAC + angCAD; // سمت مقابل B نسبت به قطر AC
            double dx = sideD * Math.Cos(angAD);
            double dy = sideD * Math.Sin(angAD);

            localPts.Add((0, 0));
            localPts.Add((sideA, 0));
            localPts.Add((cx, cy));
            localPts.Add((dx, dy));
        }

        double rad = rotationDeg * Math.PI / 180.0;
        double cosR = Math.Cos(rad), sinR = Math.Sin(rad);
        var pts = new ObservableCollection<SurveyPoint>();
        foreach (var (lx, ly) in localPts)
        {
            double wx = originX + lx * cosR - ly * sinR;
            double wy = originY + lx * sinR + ly * cosR;
            var g = CoordinateConverter.UtmToLatLon(wx, wy, utmZone, isNorthern);
            pts.Add(new SurveyPoint
            {
                Easting = wx, Northing = wy,
                Latitude = g.Latitude, Longitude = g.Longitude,
                UtmZone = utmZone, IsNorthernHemisphere = isNorthern
            });
        }
        GeometryCalculator.ReindexAndRelabel(pts);

        var feat = new SurveyFeature
        {
            Name = string.IsNullOrWhiteSpace(featureName) ? "برداشت متراژ دستی" : featureName.Trim(),
            ColorHex = "#38BDF8",
            IsClosedPolygon = true,
            Points = pts,
            Notes = isTriangleOnly
                ? $"ساخته‌شده با متراژ دستی (سه‌ضلعی: {sideA:0.##} × {sideB:0.##} × {sideC:0.##} متر)"
                : $"ساخته‌شده با متراژ دستی (اضلاع: {sideA:0.##}, {sideB:0.##}, {sideC:0.##}, {sideD:0.##} | قطر AC: {(diagAC > 0.1 ? diagAC : Math.Sqrt(sideA * sideA + sideB * sideB)):0.##} متر)"
        };
        feat.Metrics = GeometryCalculator.CalculateMetrics(feat.Points, true);
        return new TapeSurveyBuildResult(feat, $"✅ شکل دقیق با مساحت {feat.Metrics.GroundAreaSqMeters:N2} مترمربع ساخته و به پروژه اضافه شد.");
    }

    // 21. تفکیک گروهی خودکار زمین به N قطعه مساوی (Auto Lot Subdivision)
    public static AutoSubdivisionResult SubdivideParcelIntoNLots(
        SurveyFeature parcel,
        int lotCount,
        int orientationMode, // 0=عمود بر ضلع اصلی, 1=موازی ضلع اصلی, 2=برش عمودی X, 3=برش افقی Y
        double internalGapMeters,
        int utmZone,
        bool isNorthern)
    {
        if (parcel.Points.Count < 3 || lotCount < 2 || lotCount > 50)
            return new AutoSubdivisionResult(new List<SurveyFeature>(), "تعداد قطعات باید بین ۲ تا ۵۰ باشد و محدوده حداقل ۳ نقطه داشته باشد.");

        var worldPoly = parcel.Points.Select(p => (X: p.Easting, Y: p.Northing)).ToList();
        double cx = worldPoly.Average(p => p.X);
        double cy = worldPoly.Average(p => p.Y);

        // تعیین زاویه ضلع اصلی پلاک
        double domAngle = 0;
        double maxLen = 0;
        for (int i = 0; i < worldPoly.Count; i++)
        {
            var a = worldPoly[i];
            var b = worldPoly[(i + 1) % worldPoly.Count];
            double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            if (len > maxLen) { maxLen = len; domAngle = Math.Atan2(b.Y - a.Y, b.X - a.X); }
        }

        double rotAngle = orientationMode switch
        {
            0 => domAngle,                  // برش در راستای X محلی (عمود بر ضلع اصلی)
            1 => domAngle + Math.PI * 0.5,  // برش موازی ضلع اصلی
            2 => 0.0,                       // برش شمالی-جنوبی (در راستای X)
            _ => Math.PI * 0.5              // برش شرقی-غربی (در راستای Y)
        };

        double cosA = Math.Cos(-rotAngle), sinA = Math.Sin(-rotAngle);
        double cosB = Math.Cos(rotAngle), sinB = Math.Sin(rotAngle);

        var localPoly = worldPoly.Select(p =>
        {
            double dx = p.X - cx, dy = p.Y - cy;
            return (X: dx * cosA - dy * sinA, Y: dx * sinA + dy * cosA);
        }).ToList();

        static double PolyArea(List<(double X, double Y)> poly)
        {
            if (poly.Count < 3) return 0;
            double s = 0;
            for (int i = 0; i < poly.Count; i++)
            {
                var p1 = poly[i];
                var p2 = poly[(i + 1) % poly.Count];
                s += p1.X * p2.Y - p2.X * p1.Y;
            }
            return Math.Abs(s) * 0.5;
        }

        static List<(double X, double Y)> ClipHalfPlaneX(List<(double X, double Y)> poly, double xCut, bool keepLeft)
        {
            var output = new List<(double X, double Y)>();
            if (poly.Count < 3) return output;
            bool Inside((double X, double Y) p) => keepLeft ? p.X <= xCut + 1e-9 : p.X >= xCut - 1e-9;

            var s = poly[^1];
            foreach (var e in poly)
            {
                bool eIn = Inside(e), sIn = Inside(s);
                if (eIn)
                {
                    if (!sIn && Math.Abs(e.X - s.X) > 1e-12)
                    {
                        double t = (xCut - s.X) / (e.X - s.X);
                        output.Add((xCut, s.Y + t * (e.Y - s.Y)));
                    }
                    output.Add(e);
                }
                else if (sIn && Math.Abs(e.X - s.X) > 1e-12)
                {
                    double t = (xCut - s.X) / (e.X - s.X);
                    output.Add((xCut, s.Y + t * (e.Y - s.Y)));
                }
                s = e;
            }
            return output;
        }

        double totalArea = PolyArea(localPoly);
        if (totalArea < 1.0)
            return new AutoSubdivisionResult(new List<SurveyFeature>(), "مساحت محدوده برای تفکیک کافی نیست.");

        double minX = localPoly.Min(p => p.X);
        double maxX = localPoly.Max(p => p.X);
        double targetSliceArea = totalArea / lotCount;

        // یافتن خطوط برش با جستجوی دودویی برای مساحت مساوی
        var cuts = new List<double> { minX };
        for (int k = 1; k < lotCount; k++)
        {
            double targetCum = targetSliceArea * k;
            double lo = cuts[^1], hi = maxX;
            for (int iter = 0; iter < 36; iter++)
            {
                double mid = (lo + hi) * 0.5;
                double aLeft = PolyArea(ClipHalfPlaneX(localPoly, mid, keepLeft: true));
                if (aLeft < targetCum) lo = mid; else hi = mid;
            }
            cuts.Add((lo + hi) * 0.5);
        }
        cuts.Add(maxX);

        var palette = new[] { "#38BDF8", "#10B981", "#F59E0B", "#A855F7", "#EC4899", "#14B8A6", "#6366F1", "#F97316" };
        var lots = new List<SurveyFeature>();
        double halfGap = Math.Max(0, internalGapMeters * 0.5);

        for (int i = 0; i < lotCount; i++)
        {
            double xL = cuts[i] + (i > 0 ? halfGap : 0);
            double xR = cuts[i + 1] - (i < lotCount - 1 ? halfGap : 0);
            if (xR <= xL + 0.05) continue;

            var slice = ClipHalfPlaneX(ClipHalfPlaneX(localPoly, xL, keepLeft: false), xR, keepLeft: true);
            if (slice.Count < 3 || PolyArea(slice) < 0.5) continue;

            var pts = new ObservableCollection<SurveyPoint>();
            foreach (var lp in slice)
            {
                double wx = cx + lp.X * cosB - lp.Y * sinB;
                double wy = cy + lp.X * sinB + lp.Y * cosB;
                var g = CoordinateConverter.UtmToLatLon(wx, wy, utmZone, isNorthern);
                pts.Add(new SurveyPoint
                {
                    Easting = wx, Northing = wy,
                    Latitude = g.Latitude, Longitude = g.Longitude,
                    UtmZone = utmZone, IsNorthernHemisphere = isNorthern
                });
            }
            GeometryCalculator.ReindexAndRelabel(pts);

            var lot = new SurveyFeature
            {
                Name = $"قطعه {i + 1} از {lotCount} — {parcel.EffectiveOwnerName}",
                OwnerName = parcel.OwnerName,
                LandUse = parcel.LandUse,
                GroupName = $"تفکیکی {parcel.EffectiveOwnerName}",
                ColorHex = palette[i % palette.Length],
                IsClosedPolygon = true,
                Points = pts,
                Notes = $"تفکیک خودکار از «{parcel.Name}» (قطعه {i + 1} از {lotCount})"
            };
            lot.Metrics = GeometryCalculator.CalculateMetrics(lot.Points, true);
            lots.Add(lot);
        }

        double avgArea = lots.Count > 0 ? lots.Average(l => l.Metrics.GroundAreaSqMeters) : 0;
        return new AutoSubdivisionResult(lots, $"✅ زمین به {lots.Count} قطعه منظم با میانگین مساحت {avgArea:N2} مترمربع تفکیک و شماره‌گذاری شد.");
    }

    // 22. خروجی برگه رسمی مقایسه «قبل و بعد» کنار هم (Before / After Print Sheet PNG)
    public static void ExportBeforeAfterSheetPng(
        string filePath,
        SurveyFeature beforeFeat,
        SurveyFeature afterFeat,
        PrintSettings settings,
        bool useGroundArea,
        bool persianDigits)
    {
        const int w = 1800, h = 1260;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(15, 23, 42)), 2.5), new Rect(28, 28, w - 56, h - 56));
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(100, 116, 139)), 1.0), new Rect(36, 36, w - 72, h - 72));

            var tfBold = new Typeface(App.PersianFontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var tfReg = new Typeface(App.PersianFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            // هدر
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(30, 58, 95)), null, new Rect(46, 46, w - 92, 82));
            string org = string.IsNullOrWhiteSpace(settings.EngineerOrCompany) ? "شهرداری بریس" : settings.EngineerOrCompany;
            var ftTitle = new FormattedText($"گزارش رسمی مقایسه وضع موجود و وضع اصلاحی / پیشنهادی — {org}", CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfBold, 24, Brushes.White, 1.0);
            dc.DrawText(ftTitle, new Point(w - 68, 66));

            string dt = string.IsNullOrWhiteSpace(settings.CustomDateShamsi) ? PersianTextHelper.GetTodayShamsi(persianDigits) : settings.CustomDateShamsi;
            var ftDate = new FormattedText($"تاریخ: {dt}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tfReg, 15, new SolidColorBrush(Color.FromRgb(226, 232, 240)), 1.0);
            dc.DrawText(ftDate, new Point(68, 74));

            // دو پنل نقشه کنار هم (راست: وضع موجود / چپ: وضع اصلاحی)
            var rightBox = new Rect(w * 0.5 + 14, 148, w * 0.5 - 64, 720);
            var leftBox = new Rect(50, 148, w * 0.5 - 64, 720);

            void DrawParcelPanel(Rect box, SurveyFeature f, string panelTitle, Color accent)
            {
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(248, 250, 252)), new Pen(new SolidColorBrush(accent), 2.0), box, 8, 8);
                dc.DrawRoundedRectangle(new SolidColorBrush(accent), null, new Rect(box.X, box.Y, box.Width, 42), 6, 6);
                var ftP = new FormattedText(panelTitle, CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfBold, 17, Brushes.White, 1.0);
                dc.DrawText(ftP, new Point(box.Right - 16, box.Y + 8));

                if (f.Points.Count < 2) return;
                double minX = f.Points.Min(p => p.Easting), maxX = f.Points.Max(p => p.Easting);
                double minY = f.Points.Min(p => p.Northing), maxY = f.Points.Max(p => p.Northing);
                double spanX = Math.Max(1.0, maxX - minX), spanY = Math.Max(1.0, maxY - minY);
                double pad = 80;
                double scale = Math.Min((box.Width - pad * 2) / spanX, (box.Height - 42 - pad * 2) / spanY);
                double cx = (minX + maxX) * 0.5, cy = (minY + maxY) * 0.5;
                Point W2S(double x, double y) => new(box.X + box.Width * 0.5 + (x - cx) * scale, box.Y + 42 + (box.Height - 42) * 0.5 - (y - cy) * scale);

                var sPts = f.Points.Select(p => W2S(p.Easting, p.Northing)).ToList();
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(sPts[0], f.Metrics.IsPolygonClosed, f.Metrics.IsPolygonClosed);
                    ctx.PolyLineTo(sPts.Skip(1).ToList(), true, true);
                }
                geo.Freeze();
                dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B)), new Pen(new SolidColorBrush(accent), 3.0), geo);

                foreach (var edge in f.Metrics.Edges)
                {
                    Point mp = W2S(edge.MidX, edge.MidY);
                    double len = useGroundArea ? edge.GroundLengthMeters : edge.PlanarLengthMeters;
                    var ftE = new FormattedText($"{PersianTextHelper.FormatNumber(len, 2, persianDigits)} m", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tfReg, 13, Brushes.Black, 1.0);
                    var er = new Rect(mp.X - ftE.Width * 0.5 - 4, mp.Y - ftE.Height * 0.5 - 2, ftE.Width + 8, ftE.Height + 4);
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), new Pen(Brushes.Gray, 0.7), er, 3, 3);
                    dc.DrawText(ftE, new Point(er.X + 4, er.Y + 2));
                }

                for (int i = 0; i < f.Points.Count; i++)
                {
                    dc.DrawEllipse(new SolidColorBrush(accent), new Pen(Brushes.White, 1.5), sPts[i], 5, 5);
                    var ftL = new FormattedText(f.Points[i].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tfBold, 13, Brushes.White, 1.0);
                    var lr = new Rect(sPts[i].X + 8, sPts[i].Y - 18, ftL.Width + 8, ftL.Height + 2);
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(15, 23, 42)), null, lr, 3, 3);
                    dc.DrawText(ftL, new Point(lr.X + 4, lr.Y + 1));
                }

                double area = useGroundArea ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters;
                Point cp = W2S(f.Metrics.CentroidX, f.Metrics.CentroidY);
                var ftA = new FormattedText($"{PersianTextHelper.FormatNumber(area, 2, persianDigits)} m²", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tfBold, 17, Brushes.White, 1.0);
                var ar = new Rect(cp.X - ftA.Width * 0.5 - 10, cp.Y - ftA.Height * 0.5 - 5, ftA.Width + 20, ftA.Height + 10);
                dc.DrawRoundedRectangle(new SolidColorBrush(accent), null, ar, 6, 6);
                dc.DrawText(ftA, new Point(ar.X + 10, ar.Y + 5));
            }

            DrawParcelPanel(rightBox, beforeFeat, $"وضع موجود (قبل): {beforeFeat.EffectiveOwnerName}", Color.FromRgb(30, 64, 175));
            DrawParcelPanel(leftBox, afterFeat, $"وضع اصلاحی / پیشنهادی (بعد): {afterFeat.EffectiveOwnerName}", Color.FromRgb(5, 150, 105));

            // جدول مقایسه عددی پایین برگه
            double areaB = useGroundArea ? beforeFeat.Metrics.GroundAreaSqMeters : beforeFeat.Metrics.PlanarAreaSqMeters;
            double areaA = useGroundArea ? afterFeat.Metrics.GroundAreaSqMeters : afterFeat.Metrics.PlanarAreaSqMeters;
            double deltaA = areaA - areaB;
            double pctA = areaB > 0.01 ? (deltaA / areaB) * 100.0 : 0;
            double perimB = useGroundArea ? beforeFeat.Metrics.GroundPerimeterMeters : beforeFeat.Metrics.PlanarPerimeterMeters;
            double perimA = useGroundArea ? afterFeat.Metrics.GroundPerimeterMeters : afterFeat.Metrics.PlanarPerimeterMeters;

            var tblRect = new Rect(50, 892, w - 100, 170);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(241, 245, 249)), new Pen(new SolidColorBrush(Color.FromRgb(148, 163, 184)), 1.2), tblRect, 8, 8);

            string Fmt(double v) => PersianTextHelper.FormatNumber(v, 2, persianDigits);
            string[] cols = { "مساحت وضع موجود (قبل)", "مساحت وضع اصلاحی (بعد)", "اختلاف مساحت (ΔS)", "درصد تغییر", "محیط قبل / بعد" };
            string[] vals =
            {
                $"{Fmt(areaB)} م²",
                $"{Fmt(areaA)} م²",
                $"{(deltaA >= 0 ? "+" : "")}{Fmt(deltaA)} م²",
                $"{(pctA >= 0 ? "+" : "")}{Fmt(pctA)}٪",
                $"{Fmt(perimB)} م  ←  {Fmt(perimA)} م"
            };
            double cw = tblRect.Width / cols.Length;
            for (int i = 0; i < cols.Length; i++)
            {
                double x = tblRect.Right - (i + 1) * cw;
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(30, 58, 95)), new Pen(Brushes.White, 1), new Rect(x, tblRect.Y, cw, 46));
                var fh = new FormattedText(cols[i], CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfBold, 14, Brushes.White, 1.0);
                dc.DrawText(fh, new Point(x + cw - 12, tblRect.Y + 12));

                var fv = new FormattedText(vals[i], CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfBold, 17,
                    i == 2 ? (deltaA < 0 ? new SolidColorBrush(Color.FromRgb(185, 28, 28)) : new SolidColorBrush(Color.FromRgb(5, 150, 105))) : Brushes.Black, 1.0);
                dc.DrawText(fv, new Point(x + cw - 12, tblRect.Y + 82));
            }

            // امضاها
            var sigY = 1090.0;
            string[] sigs =
            {
                string.IsNullOrWhiteSpace(settings.SignatureTitle1) ? "نقشه‌بردار / کارشناس فنی" : settings.SignatureTitle1,
                string.IsNullOrWhiteSpace(settings.SignatureTitle2) ? "مسئول واحد شهرسازی" : settings.SignatureTitle2,
                string.IsNullOrWhiteSpace(settings.SignatureTitle3) ? "شهردار / مدیر مجموعه" : settings.SignatureTitle3
            };
            double sw = (w - 100) / 3.0;
            for (int i = 0; i < 3; i++)
            {
                double x = 50 + i * sw;
                var ftSig = new FormattedText(sigs[2 - i], CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfBold, 14, new SolidColorBrush(Color.FromRgb(30, 41, 59)), 1.0);
                dc.DrawText(ftSig, new Point(x + sw - 30, sigY));
                var fm = new FormattedText("مهر و امضا", CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfReg, 12, Brushes.Gray, 1.0);
                dc.DrawText(fm, new Point(x + sw - 50, sigY + 42));
            }

            // واترمارک و کد رهگیری در صورت تنظیم
            if (!string.IsNullOrWhiteSpace(settings.WatermarkText))
            {
                dc.PushTransform(new RotateTransform(-30, w * 0.5, h * 0.5));
                var fwm = new FormattedText(settings.WatermarkText.Trim(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tfBold, 74, new SolidColorBrush(Color.FromArgb(26, 15, 23, 42)), 1.0);
                dc.DrawText(fwm, new Point(w * 0.5 - fwm.Width * 0.5, h * 0.5 - fwm.Height * 0.5));
                dc.Pop();
            }
            if (!string.IsNullOrWhiteSpace(settings.TrackingCode))
            {
                var ftTrk = new FormattedText($"کد رهگیری: {settings.TrackingCode.Trim()}", CultureInfo.InvariantCulture, FlowDirection.RightToLeft, tfBold, 12, new SolidColorBrush(Color.FromRgb(30, 58, 95)), 1.0);
                dc.DrawText(ftTrk, new Point(w - 50, h - 24));
            }
        }

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(filePath);
        enc.Save(fs);
    }
}
