using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ClosedXML.Excel;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// سرویس ذخیره اتمی و ضدقطعی‌برق فایل پروژه (.cadproj با .tmp و .bak)، نسخه پشتیبان خودکار،
/// و خروجی/ورودی تکی و چندمحدوده‌ای Excel (.xlsx)، CSV/TXT و KML/KMZ با پشتیبانی از مشخصات کامل مالکین
/// </summary>
public static class ProjectIoService
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    #region فایل پروژه اختصاصی (.cadproj) با ذخیره اتمی و بازیابی خودکار از .bak

    /// <summary>ذخیره اتمی ضد خرابی در قطعی برق: نوشتن در .tmp ← ساخت .bak ← جایگزینی ایمن</summary>
    public static void SaveProject(string filePath, ProjectDocument project)
    {
        project.FormatVersion = "1.7";
        project.SavedAtUtc = DateTime.UtcNow;

        // در پروژه‌های بالای ۱۰۰ محدوده برای سرعت و حجم کمتر از JSON فشرده استفاده می‌شود
        var opts = (project.Features?.Count ?? 0) >= 100 ? CompactJsonOptions : PrettyJsonOptions;
        string json = JsonSerializer.Serialize(project, opts);

        string dir = Path.GetDirectoryName(filePath) ?? AppContext.BaseDirectory;
        Directory.CreateDirectory(dir);

        string tempPath = filePath + ".tmp";
        string bakPath = filePath + ".bak";

        using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
        using (var writer = new StreamWriter(fs, Encoding.UTF8))
        {
            writer.Write(json);
            writer.Flush();
            fs.Flush(flushToDisk: true);
        }

        if (File.Exists(filePath))
        {
            try { File.Copy(filePath, bakPath, overwrite: true); } catch { }
            File.Replace(tempPath, filePath, bakPath, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(tempPath, filePath, overwrite: true);
        }
    }

    public static void SaveAutoBackup(ProjectDocument project)
    {
        try
        {
            string backupDir = Path.Combine(SettingsService.AppDataDirectory, "AutoBackup");
            Directory.CreateDirectory(backupDir);
            string backupPath = Path.Combine(backupDir, "LastAutoBackup.cadproj");
            SaveProject(backupPath, project);
        }
        catch { }
    }

    public static ProjectDocument LoadProject(string filePath)
    {
        try
        {
            return LoadProjectInternal(filePath);
        }
        catch
        {
            // بازیابی خودکار از فایل پشتیبان .bak در صورت آسیب دیدن فایل اصلی بر اثر قطعی برق
            string bakPath = filePath + ".bak";
            if (File.Exists(bakPath))
                return LoadProjectInternal(bakPath);
            throw;
        }
    }

    private static ProjectDocument LoadProjectInternal(string filePath)
    {
        string json = File.ReadAllText(filePath, Encoding.UTF8);
        var doc = JsonSerializer.Deserialize<ProjectDocument>(json, PrettyJsonOptions)
                  ?? throw new InvalidDataException("ساختار فایل پروژه نامعتبر است.");

        doc.Dimensions ??= new List<CadDimensionItem>();
        doc.Pins ??= new List<MapAnnotationPin>();
        doc.GeoreferencedOverlays ??= new List<GeoreferencedImageOverlay>();

        if (doc.Features != null && doc.Features.Count > 0)
        {
            for (int i = 0; i < doc.Features.Count; i++)
            {
                var f = doc.Features[i];
                if (string.IsNullOrWhiteSpace(f.Id)) f.Id = Guid.NewGuid().ToString("N");
                if (string.IsNullOrWhiteSpace(f.Name)) f.Name = $"محدوده {i + 1}";
                if (string.IsNullOrWhiteSpace(f.ColorHex)) f.ColorHex = SurveyFeature.PickPaletteColor(i);
                f.Points ??= new ObservableCollection<SurveyPoint>();
                GeometryCalculator.ReindexAndRelabel(f.Points);
                f.UpdateBounds();
            }
        }
        else
        {
            doc.Points ??= new List<SurveyPoint>();
            GeometryCalculator.ReindexAndRelabel(doc.Points);
            string owner = !string.IsNullOrWhiteSpace(doc.PrintSettings?.OwnerName)
                ? doc.PrintSettings.OwnerName
                : "محدوده 1";
            var legacyFeature = new SurveyFeature
            {
                Name = owner,
                OwnerName = owner,
                ParcelNumber = doc.PrintSettings?.ParcelNumber ?? string.Empty,
                Address = doc.PrintSettings?.LocationAddress ?? string.Empty,
                Notes = doc.PrintSettings?.Notes ?? string.Empty,
                ColorHex = SurveyFeature.PickPaletteColor(0),
                IsVisible = true,
                IsClosedPolygon = doc.IsClosedPolygon,
                Points = new ObservableCollection<SurveyPoint>(doc.Points)
            };
            legacyFeature.UpdateBounds();
            doc.Features = new List<SurveyFeature> { legacyFeature };
            doc.ActiveFeatureId = legacyFeature.Id;
        }

        return doc;
    }

    #endregion

    #region CSV / TXT (تکی و چندمحدوده‌ای با مشخصات کامل)

    public static void ExportCsvFeatures(string filePath, IReadOnlyList<SurveyFeature> features)
    {
        var sb = new StringBuilder();
        sb.AppendLine("FeatureName,OwnerName,Phone,ParcelNumber,LandUse,Address,IsClosed,Label,Easting_X,Northing_Y,Zone,Hemisphere,Latitude,Longitude,Description");

        foreach (var feat in features)
        {
            foreach (var p in feat.Points)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "\"{0}\",\"{1}\",\"{2}\",\"{3}\",\"{4}\",\"{5}\",{6},{7},{8:F4},{9:F4},{10},{11},{12:F8},{13:F8},\"{14}\"",
                    EscCsv(feat.Name), EscCsv(feat.EffectiveOwnerName), EscCsv(feat.PhoneNumber),
                    EscCsv(feat.ParcelNumber), EscCsv(feat.LandUse), EscCsv(feat.Address),
                    feat.IsClosedPolygon ? "1" : "0",
                    p.Label, p.Easting, p.Northing, p.UtmZone, p.IsNorthernHemisphere ? "N" : "S",
                    p.Latitude, p.Longitude, EscCsv(p.Description)));
            }
        }

        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string EscCsv(string? s) => (s ?? string.Empty).Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ");

    #endregion

    #region Excel (.xlsx) با ClosedXML (تکی و چندمحدوده‌ای با مشخصات کامل)

    public static void ExportExcelFeatures(
        string filePath,
        IReadOnlyList<SurveyFeature> features,
        PrintSettings printInfo,
        bool useGroundMeasurements)
    {
        using var wb = new XLWorkbook();

        // شیت ۱: خلاصه محدوده‌ها و مشخصات مالکین
        var wsOverview = wb.Worksheets.Add("خلاصه محدوده‌ها");
        wsOverview.RightToLeft = true;

        string[] ovHeaders = { "ردیف", "نام محدوده", "نام مالک", "شماره تماس", "پلاک ثبتی", "کاربری", "نشانی", "نوع", "تعداد نقاط", "مساحت (m²)", "محیط/طول (m)", "توضیحات" };
        for (int c = 0; c < ovHeaders.Length; c++) wsOverview.Cell(1, c + 1).Value = ovHeaders[c];
        StyleHeader(wsOverview.Range(1, 1, 1, ovHeaders.Length));

        for (int i = 0; i < features.Count; i++)
        {
            var f = features[i];
            int r = i + 2;
            double area = useGroundMeasurements ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters;
            double perim = useGroundMeasurements ? f.Metrics.GroundPerimeterMeters : f.Metrics.PlanarPerimeterMeters;
            wsOverview.Cell(r, 1).Value = i + 1;
            wsOverview.Cell(r, 2).Value = f.Name;
            wsOverview.Cell(r, 3).Value = f.EffectiveOwnerName;
            wsOverview.Cell(r, 4).Value = f.PhoneNumber;
            wsOverview.Cell(r, 5).Value = f.ParcelNumber;
            wsOverview.Cell(r, 6).Value = f.LandUse;
            wsOverview.Cell(r, 7).Value = f.Address;
            wsOverview.Cell(r, 8).Value = f.TypeBadge;
            wsOverview.Cell(r, 9).Value = f.Points.Count;
            wsOverview.Cell(r, 10).Value = f.Metrics.IsPolygonClosed ? Math.Round(area, 2) : 0;
            wsOverview.Cell(r, 11).Value = Math.Round(perim, 2);
            wsOverview.Cell(r, 12).Value = f.Notes;
        }
        wsOverview.Columns().AdjustToContents();

        // شیت ۲: مختصات تمام نقاط (قابل ایمپورت مستقیم مجدد با مشخصات کامل)
        var wsPts = wb.Worksheets.Add("مختصات نقاط");
        wsPts.RightToLeft = true;

        string[] ptHeaders = { "نام محدوده", "نام مالک", "شماره تماس", "پلاک ثبتی", "کاربری", "نشانی", "گوشه", "X (Easting - m)", "Y (Northing - m)", "زون UTM", "عرض جغرافیایی (Lat)", "طول جغرافیایی (Lon)", "توضیحات" };
        for (int c = 0; c < ptHeaders.Length; c++) wsPts.Cell(1, c + 1).Value = ptHeaders[c];
        StyleHeader(wsPts.Range(1, 1, 1, ptHeaders.Length));

        int row = 2;
        foreach (var f in features)
        {
            foreach (var p in f.Points)
            {
                wsPts.Cell(row, 1).Value = f.Name;
                wsPts.Cell(row, 2).Value = f.EffectiveOwnerName;
                wsPts.Cell(row, 3).Value = f.PhoneNumber;
                wsPts.Cell(row, 4).Value = f.ParcelNumber;
                wsPts.Cell(row, 5).Value = f.LandUse;
                wsPts.Cell(row, 6).Value = f.Address;
                wsPts.Cell(row, 7).Value = p.Label;
                wsPts.Cell(row, 8).Value = Math.Round(p.Easting, 4);
                wsPts.Cell(row, 9).Value = Math.Round(p.Northing, 4);
                wsPts.Cell(row, 10).Value = p.ZoneDisplay;
                wsPts.Cell(row, 11).Value = Math.Round(p.Latitude, 8);
                wsPts.Cell(row, 12).Value = Math.Round(p.Longitude, 8);
                wsPts.Cell(row, 13).Value = p.Description;
                row++;
            }
        }
        wsPts.Columns().AdjustToContents();

        // شیت ۳: جدول اضلاع
        var wsEdges = wb.Worksheets.Add("اضلاع و آزیموت");
        wsEdges.RightToLeft = true;
        string[] eHeaders = { "نام محدوده", "ضلع", "طول واقعی زمین (m)", "طول مسطح UTM (m)", "آزیموت (درجه)" };
        for (int c = 0; c < eHeaders.Length; c++) wsEdges.Cell(1, c + 1).Value = eHeaders[c];
        StyleHeader(wsEdges.Range(1, 1, 1, eHeaders.Length));

        int eRow = 2;
        foreach (var f in features)
        {
            foreach (var e in f.Metrics.Edges)
            {
                wsEdges.Cell(eRow, 1).Value = f.Name;
                wsEdges.Cell(eRow, 2).Value = e.EdgeName;
                wsEdges.Cell(eRow, 3).Value = Math.Round(e.GroundLengthMeters, 3);
                wsEdges.Cell(eRow, 4).Value = Math.Round(e.PlanarLengthMeters, 3);
                wsEdges.Cell(eRow, 5).Value = Math.Round(e.AzimuthDegrees, 2);
                eRow++;
            }
        }
        wsEdges.Columns().AdjustToContents();

        wb.SaveAs(filePath);
    }

    private static void StyleHeader(IXLRange range)
    {
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
        range.Style.Font.FontColor = XLColor.White;
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
    }

    #endregion

    #region ایمپورت جامع با پشتیبانی از پیش‌نمایش (Excel / CSV / TXT / KML / KMZ / CADPROJ)

    public static List<SurveyFeature> ParseImportFile(string filePath, int defaultZone, bool defaultNorthern)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".cadproj" => LoadProject(filePath).Features,
            ".xlsx" => ParseExcelFeatures(filePath, defaultZone, defaultNorthern),
            ".kml" or ".kmz" => ParseKmlOrKmzFeatures(filePath, defaultZone),
            ".geojson" or ".json" => GisExchangeService.ImportGeoJson(filePath, defaultZone, defaultNorthern),
            ".shp" => GisExchangeService.ImportShapefile(filePath, defaultZone, defaultNorthern),
            ".gpx" => ParseGpxFeatures(filePath, defaultZone),
            ".gsi" => ParseLeicaGsiFeatures(filePath, defaultZone, defaultNorthern),
            _ => ParseCsvOrTxtFeatures(filePath, defaultZone, defaultNorthern)
        };
    }

    private static List<SurveyFeature> ParseExcelFeatures(string filePath, int defaultZone, bool defaultNorthern)
    {
        var featureMap = new Dictionary<string, SurveyFeature>(StringComparer.OrdinalIgnoreCase);
        using var wb = new XLWorkbook(filePath);

        // اگر شیت "مختصات نقاط" وجود دارد از آن بخوان، در غیر این صورت شیت اول
        var ws = wb.Worksheets.FirstOrDefault(w => w.Name.Contains("مختصات")) ?? wb.Worksheet(1);
        var rows = ws.RangeUsed()?.RowsUsed()?.ToList();
        if (rows == null || rows.Count == 0) return new List<SurveyFeature>();

        string h1 = rows[0].Cell(1).GetString().Trim();
        bool isRichFormat = h1.Contains("محدوده") || h1.Contains("Feature", StringComparison.OrdinalIgnoreCase);

        if (isRichFormat)
        {
            foreach (var r in rows.Skip(1))
            {
                string fName = r.Cell(1).GetString().Trim();
                if (string.IsNullOrWhiteSpace(fName)) fName = "محدوده ایمپورت‌شده";

                string xStr = PersianTextHelper.ToEnglishDigits(r.Cell(8).GetString().Trim());
                string yStr = PersianTextHelper.ToEnglishDigits(r.Cell(9).GetString().Trim());
                if (!double.TryParse(xStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double v1) ||
                    !double.TryParse(yStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double v2))
                    continue;

                if (!featureMap.TryGetValue(fName, out var feat))
                {
                    feat = new SurveyFeature
                    {
                        Name = fName,
                        OwnerName = r.Cell(2).GetString().Trim(),
                        PhoneNumber = r.Cell(3).GetString().Trim(),
                        ParcelNumber = r.Cell(4).GetString().Trim(),
                        LandUse = r.Cell(5).GetString().Trim(),
                        Address = r.Cell(6).GetString().Trim(),
                        ColorHex = SurveyFeature.PickPaletteColor(featureMap.Count),
                        IsClosedPolygon = true
                    };
                    featureMap[fName] = feat;
                }

                ParseZoneString(r.Cell(10).GetString().Trim(), defaultZone, defaultNorthern, out int z, out bool isN);
                var pt = CreatePointFromAutoDetect(v1, v2, z, isN, r.Cell(7).GetString().Trim());
                pt.Description = r.Cell(13).GetString().Trim();
                feat.Points.Add(pt);
            }
        }
        else
        {
            // فرمت ساده یا قدیمی اکسل
            var feat = new SurveyFeature
            {
                Name = Path.GetFileNameWithoutExtension(filePath),
                ColorHex = SurveyFeature.PickPaletteColor(0),
                IsClosedPolygon = true
            };
            foreach (var r in rows.Skip(1))
            {
                string c1 = PersianTextHelper.ToEnglishDigits(r.Cell(1).GetString().Trim());
                string c2 = PersianTextHelper.ToEnglishDigits(r.Cell(2).GetString().Trim());
                string c3 = PersianTextHelper.ToEnglishDigits(r.Cell(3).GetString().Trim());

                double v1, v2;
                string? label = null;
                int zCol = 4;
                if (double.TryParse(c2, NumberStyles.Float, CultureInfo.InvariantCulture, out v1) &&
                    double.TryParse(c3, NumberStyles.Float, CultureInfo.InvariantCulture, out v2))
                    label = c1;
                else if (double.TryParse(c1, NumberStyles.Float, CultureInfo.InvariantCulture, out v1) &&
                         double.TryParse(c2, NumberStyles.Float, CultureInfo.InvariantCulture, out v2))
                    zCol = 3;
                else continue;

                ParseZoneString(r.Cell(zCol).GetString().Trim(), defaultZone, defaultNorthern, out int z, out bool isN);
                feat.Points.Add(CreatePointFromAutoDetect(v1, v2, z, isN, label));
            }
            if (feat.Points.Count > 0) featureMap[feat.Name] = feat;
        }

        var result = featureMap.Values.Where(f => f.Points.Count > 0).ToList();
        foreach (var f in result)
        {
            GeometryCalculator.ReindexAndRelabel(f.Points);
            f.Metrics = GeometryCalculator.CalculateMetrics(f.Points, f.IsClosedPolygon);
            f.UpdateBounds();
        }
        return result;
    }

    private static List<SurveyFeature> ParseCsvOrTxtFeatures(string filePath, int defaultZone, bool defaultNorthern)
    {
        var lines = File.ReadAllLines(filePath, Encoding.UTF8);
        if (lines.Length == 0) return new List<SurveyFeature>();

        var featureMap = new Dictionary<string, SurveyFeature>(StringComparer.OrdinalIgnoreCase);
        bool isRich = lines[0].StartsWith("FeatureName,", StringComparison.OrdinalIgnoreCase);

        if (isRich)
        {
            foreach (string raw in lines.Skip(1))
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var cols = SplitCsvLine(raw);
                if (cols.Count < 10) continue;

                string fName = string.IsNullOrWhiteSpace(cols[0]) ? "محدوده 1" : cols[0].Trim();
                if (!double.TryParse(PersianTextHelper.ToEnglishDigits(cols[8]), NumberStyles.Float, CultureInfo.InvariantCulture, out double v1) ||
                    !double.TryParse(PersianTextHelper.ToEnglishDigits(cols[9]), NumberStyles.Float, CultureInfo.InvariantCulture, out double v2))
                    continue;

                if (!featureMap.TryGetValue(fName, out var feat))
                {
                    feat = new SurveyFeature
                    {
                        Name = fName,
                        OwnerName = cols[1].Trim(),
                        PhoneNumber = cols[2].Trim(),
                        ParcelNumber = cols[3].Trim(),
                        LandUse = cols[4].Trim(),
                        Address = cols[5].Trim(),
                        IsClosedPolygon = cols[6].Trim() != "0",
                        ColorHex = SurveyFeature.PickPaletteColor(featureMap.Count)
                    };
                    featureMap[fName] = feat;
                }

                int z = cols.Count > 10 && int.TryParse(cols[10], out int pz) && pz is >= 1 and <= 60 ? pz : defaultZone;
                bool isN = !(cols.Count > 11 && cols[11].Equals("S", StringComparison.OrdinalIgnoreCase));
                var pt = CreatePointFromAutoDetect(v1, v2, z, isN, cols[7].Trim());
                if (cols.Count > 14) pt.Description = cols[14].Trim();
                feat.Points.Add(pt);
            }
        }
        else
        {
            var feat = new SurveyFeature
            {
                Name = Path.GetFileNameWithoutExtension(filePath),
                ColorHex = SurveyFeature.PickPaletteColor(0),
                IsClosedPolygon = true
            };

            foreach (string rawLine in lines)
            {
                string line = PersianTextHelper.ToEnglishDigits(rawLine.Trim());
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
                var parts = line.Split(new[] { ',', ';', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                if (parts[0].Contains("Label", StringComparison.OrdinalIgnoreCase) ||
                    parts[0].Contains("Easting", StringComparison.OrdinalIgnoreCase) ||
                    parts[0].Contains("نقطه", StringComparison.OrdinalIgnoreCase)) continue;

                int idx = 0;
                string? customLabel = null;
                if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                {
                    customLabel = parts[0].Trim('"');
                    idx = 1;
                }
                if (parts.Length < idx + 2) continue;
                if (!double.TryParse(parts[idx], NumberStyles.Float, CultureInfo.InvariantCulture, out double v1)) continue;
                if (!double.TryParse(parts[idx + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double v2)) continue;

                int zone = defaultZone;
                bool isNorth = defaultNorthern;
                if (parts.Length > idx + 2 && int.TryParse(parts[idx + 2], out int parsedZone) && parsedZone is >= 1 and <= 60) zone = parsedZone;
                if (parts.Length > idx + 3 && parts[idx + 3].Equals("S", StringComparison.OrdinalIgnoreCase)) isNorth = false;
                feat.Points.Add(CreatePointFromAutoDetect(v1, v2, zone, isNorth, customLabel));
            }
            if (feat.Points.Count > 0) featureMap[feat.Name] = feat;
        }

        var result = featureMap.Values.Where(f => f.Points.Count > 0).ToList();
        foreach (var f in result)
        {
            GeometryCalculator.ReindexAndRelabel(f.Points);
            f.Metrics = GeometryCalculator.CalculateMetrics(f.Points, f.IsClosedPolygon);
            f.UpdateBounds();
        }
        return result;
    }

    private static List<SurveyFeature> ParseKmlOrKmzFeatures(string filePath, int defaultZone)
    {
        string kmlXml;
        if (Path.GetExtension(filePath).Equals(".kmz", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(filePath);
            var kmlEntry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".kml", StringComparison.OrdinalIgnoreCase))
                           ?? throw new InvalidDataException("فایل KML درون KMZ یافت نشد.");
            using var sr = new StreamReader(kmlEntry.Open(), Encoding.UTF8);
            kmlXml = sr.ReadToEnd();
        }
        else
        {
            kmlXml = File.ReadAllText(filePath, Encoding.UTF8);
        }

        var doc = XDocument.Parse(kmlXml);
        var features = new List<SurveyFeature>();

        foreach (var pm in doc.Descendants().Where(e => e.Name.LocalName == "Placemark"))
        {
            string name = pm.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value?.Trim() ?? $"محدوده {features.Count + 1}";
            string desc = pm.Elements().FirstOrDefault(e => e.Name.LocalName == "description")?.Value?.Trim() ?? string.Empty;

            var polyCoords = pm.Descendants().FirstOrDefault(e => e.Name.LocalName == "Polygon")
                ?.Descendants().FirstOrDefault(e => e.Name.LocalName == "coordinates")?.Value;
            var lineCoords = pm.Descendants().FirstOrDefault(e => e.Name.LocalName == "LineString")
                ?.Descendants().FirstOrDefault(e => e.Name.LocalName == "coordinates")?.Value;

            bool isClosed = !string.IsNullOrWhiteSpace(polyCoords);
            string? rawCoords = isClosed ? polyCoords : lineCoords;
            if (string.IsNullOrWhiteSpace(rawCoords)) continue;

            var tokens = rawCoords.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var feat = new SurveyFeature
            {
                Name = name,
                Notes = desc,
                IsClosedPolygon = isClosed,
                ColorHex = SurveyFeature.PickPaletteColor(features.Count)
            };

            foreach (var tok in tokens)
            {
                var p = tok.Split(',');
                if (p.Length < 2) continue;
                if (double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double lon) &&
                    double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double lat))
                {
                    var utm = CoordinateConverter.LatLonToUtm(lat, lon, defaultZone);
                    feat.Points.Add(new SurveyPoint
                    {
                        Latitude = lat, Longitude = lon,
                        Easting = utm.Easting, Northing = utm.Northing,
                        UtmZone = utm.Zone, IsNorthernHemisphere = utm.IsNorthern
                    });
                }
            }

            if (isClosed && feat.Points.Count > 2)
            {
                var first = feat.Points[0];
                var last = feat.Points[^1];
                if (Math.Abs(first.Easting - last.Easting) < 1e-2 && Math.Abs(first.Northing - last.Northing) < 1e-2)
                    feat.Points.RemoveAt(feat.Points.Count - 1);
            }

            if (feat.Points.Count >= 2)
            {
                GeometryCalculator.ReindexAndRelabel(feat.Points);
                feat.Metrics = GeometryCalculator.CalculateMetrics(feat.Points, feat.IsClosedPolygon);
                feat.UpdateBounds();
                features.Add(feat);
            }
        }

        return features;
    }

    private static List<string> SplitCsvLine(string line)
    {
        var result = new List<string>();
        var cur = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                else if (c == '"') inQuotes = false;
                else cur.Append(c);
            }
            else
            {
                if (c == '"') inQuotes = true;
                else if (c == ',') { result.Add(cur.ToString()); cur.Clear(); }
                else cur.Append(c);
            }
        }
        result.Add(cur.ToString());
        return result;
    }

    private static void ParseZoneString(string zoneStr, int defaultZone, bool defaultNorthern, out int zone, out bool isNorth)
    {
        zone = defaultZone;
        isNorth = defaultNorthern;
        if (string.IsNullOrWhiteSpace(zoneStr)) return;
        if (zoneStr.EndsWith("S", StringComparison.OrdinalIgnoreCase)) isNorth = false;
        string numPart = new string(zoneStr.Where(char.IsDigit).ToArray());
        if (int.TryParse(numPart, out int z) && z is >= 1 and <= 60) zone = z;
    }

    #endregion

    #region Google Earth KML / KMZ (تکی و چندمحدوده‌ای با مشخصات کامل مالک)

    public static void ExportFeaturesKmlOrKmz(
        string filePath,
        IReadOnlyList<SurveyFeature> features,
        string projectTitle,
        bool useGroundMeasurements,
        int activeZone,
        bool activeNorthern)
    {
        string kmlContent = BuildMultiFeatureKmlString(features, projectTitle, useGroundMeasurements, activeZone, activeNorthern);
        string ext = Path.GetExtension(filePath).ToLowerInvariant();

        if (ext == ".kmz")
        {
            if (File.Exists(filePath)) File.Delete(filePath);
            using var zip = ZipFile.Open(filePath, ZipArchiveMode.Create);
            var entry = zip.CreateEntry("doc.kml", CompressionLevel.Optimal);
            using var stream = entry.Open();
            using var writer = new StreamWriter(stream, Encoding.UTF8);
            writer.Write(kmlContent);
        }
        else
        {
            File.WriteAllText(filePath, kmlContent, Encoding.UTF8);
        }
    }

    private static string HexToKmlColor(string hex, byte alpha)
    {
        try
        {
            string h = (hex ?? "#38BDF8").TrimStart('#');
            if (h.Length == 6)
            {
                byte r = Convert.ToByte(h[..2], 16);
                byte g = Convert.ToByte(h.Substring(2, 2), 16);
                byte b = Convert.ToByte(h.Substring(4, 2), 16);
                return $"{alpha:x2}{b:x2}{g:x2}{r:x2}";
            }
        }
        catch { }
        return $"{alpha:x2}f8bd38";
    }

    private static string BuildMultiFeatureKmlString(
        IReadOnlyList<SurveyFeature> features,
        string projectTitle,
        bool useGroundMeasurements,
        int activeZone,
        bool activeNorthern)
    {
        XNamespace ns = "http://www.opengis.net/kml/2.2";
        var docElem = new XElement(ns + "Document",
            new XElement(ns + "name", string.IsNullOrWhiteSpace(projectTitle) ? "NegarestanCAD Project" : projectTitle));

        var list = features.Where(f => f.Points.Count > 0).ToList();
        for (int i = 0; i < list.Count; i++)
        {
            var feat = list[i];
            string styleId = $"featStyle_{i}";
            docElem.Add(new XElement(ns + "Style", new XAttribute("id", styleId),
                new XElement(ns + "LineStyle",
                    new XElement(ns + "color", HexToKmlColor(feat.ColorHex, 0xFF)),
                    new XElement(ns + "width", "3")),
                new XElement(ns + "PolyStyle",
                    new XElement(ns + "color", HexToKmlColor(feat.ColorHex, 0x55)))));

            var descLines = new List<string> { $"مالک: {feat.EffectiveOwnerName}" };
            if (!string.IsNullOrWhiteSpace(feat.ParcelNumber)) descLines.Add($"پلاک ثبتی: {feat.ParcelNumber}");
            if (!string.IsNullOrWhiteSpace(feat.LandUse)) descLines.Add($"کاربری: {feat.LandUse}");
            if (!string.IsNullOrWhiteSpace(feat.PhoneNumber)) descLines.Add($"تماس: {feat.PhoneNumber}");
            if (!string.IsNullOrWhiteSpace(feat.Address)) descLines.Add($"نشانی: {feat.Address}");
            if (!string.IsNullOrWhiteSpace(feat.Notes)) descLines.Add($"توضیحات: {feat.Notes}");
            string fullDesc = string.Join("\n", descLines);

            var folder = new XElement(ns + "Folder", new XElement(ns + "name", feat.Name));

            foreach (var p in feat.Points)
            {
                folder.Add(new XElement(ns + "Placemark",
                    new XElement(ns + "name", $"{feat.Name} - {p.Label}"),
                    new XElement(ns + "description", $"UTM ({p.ZoneDisplay}): X={p.Easting:F3}, Y={p.Northing:F3}\nLat={p.Latitude:F7}, Lon={p.Longitude:F7}"),
                    new XElement(ns + "Point",
                        new XElement(ns + "coordinates",
                            string.Format(CultureInfo.InvariantCulture, "{0:F8},{1:F8},0", p.Longitude, p.Latitude)))));
            }

            if (feat.Metrics.IsPolygonClosed && feat.Points.Count >= 3)
            {
                double area = useGroundMeasurements ? feat.Metrics.GroundAreaSqMeters : feat.Metrics.PlanarAreaSqMeters;
                var coordList = feat.Points.Concat(new[] { feat.Points[0] })
                    .Select(p => string.Format(CultureInfo.InvariantCulture, "{0:F8},{1:F8},0", p.Longitude, p.Latitude));

                folder.Add(new XElement(ns + "Placemark",
                    new XElement(ns + "name", $"{feat.Name} — مساحت {area:N2} مترمربع"),
                    new XElement(ns + "description", fullDesc),
                    new XElement(ns + "styleUrl", $"#{styleId}"),
                    new XElement(ns + "Polygon",
                        new XElement(ns + "outerBoundaryIs",
                            new XElement(ns + "LinearRing",
                                new XElement(ns + "coordinates", string.Join(" ", coordList)))))));
            }
            else if (feat.Points.Count >= 2)
            {
                double len = useGroundMeasurements ? feat.Metrics.GroundPerimeterMeters : feat.Metrics.PlanarPerimeterMeters;
                var coordList = feat.Points
                    .Select(p => string.Format(CultureInfo.InvariantCulture, "{0:F8},{1:F8},0", p.Longitude, p.Latitude));

                folder.Add(new XElement(ns + "Placemark",
                    new XElement(ns + "name", $"{feat.Name} — طول مسیر {len:N2} متر"),
                    new XElement(ns + "description", fullDesc),
                    new XElement(ns + "styleUrl", $"#{styleId}"),
                    new XElement(ns + "LineString",
                        new XElement(ns + "coordinates", string.Join(" ", coordList)))));
            }

            if (feat.OffsetPolygon.Count >= 3)
            {
                var offCoords = feat.OffsetPolygon.Concat(new[] { feat.OffsetPolygon[0] })
                    .Select(wp =>
                    {
                        var g = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, activeZone, activeNorthern);
                        return string.Format(CultureInfo.InvariantCulture, "{0:F8},{1:F8},0", g.Longitude, g.Latitude);
                    });
                folder.Add(new XElement(ns + "Placemark",
                    new XElement(ns + "name", $"{feat.Name} — حریم/عقب‌نشینی ({feat.OffsetMeters:0.##}m)"),
                    new XElement(ns + "styleUrl", $"#{styleId}"),
                    new XElement(ns + "Polygon",
                        new XElement(ns + "outerBoundaryIs",
                            new XElement(ns + "LinearRing",
                                new XElement(ns + "coordinates", string.Join(" ", offCoords)))))));
            }

            docElem.Add(folder);
        }

        var kml = new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement(ns + "kml", docElem));
        return kml.ToString();
    }

    #endregion

    private static SurveyPoint CreatePointFromAutoDetect(double v1, double v2, int zone, bool isNorth, string? label)
    {
        if (Math.Abs(v1) <= 90.0 && Math.Abs(v2) <= 180.0 && (Math.Abs(v1) < 1000 && Math.Abs(v2) < 1000))
        {
            var utm = CoordinateConverter.LatLonToUtm(v1, v2, zone);
            return new SurveyPoint
            {
                Label = string.IsNullOrWhiteSpace(label) ? "A" : label,
                Latitude = v1, Longitude = v2,
                Easting = utm.Easting, Northing = utm.Northing,
                UtmZone = utm.Zone, IsNorthernHemisphere = utm.IsNorthern
            };
        }
        else
        {
            var geo = CoordinateConverter.UtmToLatLon(v1, v2, zone, isNorth);
            return new SurveyPoint
            {
                Label = string.IsNullOrWhiteSpace(label) ? "A" : label,
                Easting = v1, Northing = v2,
                Latitude = geo.Latitude, Longitude = geo.Longitude,
                UtmZone = zone, IsNorthernHemisphere = isNorth
            };
        }
    }

    /// <summary>خروجی اکسل مدیریتی گزارش آماری پروژه (جمع مساحت و تعداد قطعات به تفکیک کاربری و وضعیت پرونده)</summary>
    public static void ExportDashboardExcel(string filePath, IReadOnlyList<SurveyFeature> features, bool useGround)
    {
        using var wb = new XLWorkbook();

        var wsLu = wb.Worksheets.Add("آمار کاربری‌ها");
        wsLu.RightToLeft = true;
        wsLu.Cell(1, 1).Value = "عنوان کاربری";
        wsLu.Cell(1, 2).Value = "تعداد قطعات";
        wsLu.Cell(1, 3).Value = "مجموع مساحت (مترمربع)";
        wsLu.Cell(1, 4).Value = "مجموع مساحت (هکتار)";
        wsLu.Cell(1, 5).Value = "مساحت اصلاحی / تعریض (مترمربع)";
        wsLu.Range(1, 1, 1, 5).Style.Font.Bold = true;

        var byLu = features
            .GroupBy(f => string.IsNullOrWhiteSpace(f.LandUse) ? "نامشخص" : f.LandUse.Trim())
            .OrderByDescending(g => g.Sum(f => useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters))
            .ToList();

        int r = 2;
        foreach (var g in byLu)
        {
            double area = g.Sum(f => useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters);
            double reform = g.Sum(f => f.ReformAreaSqMeters);
            wsLu.Cell(r, 1).Value = g.Key;
            wsLu.Cell(r, 2).Value = g.Count();
            wsLu.Cell(r, 3).Value = Math.Round(area, 2);
            wsLu.Cell(r, 4).Value = Math.Round(area / 10000.0, 4);
            wsLu.Cell(r, 5).Value = Math.Round(reform, 2);
            r++;
        }
        wsLu.Columns().AdjustToContents();

        var wsSt = wb.Worksheets.Add("آمار وضعیت پرونده‌ها");
        wsSt.RightToLeft = true;
        wsSt.Cell(1, 1).Value = "وضعیت پرونده";
        wsSt.Cell(1, 2).Value = "تعداد";
        wsSt.Cell(1, 3).Value = "مجموع مساحت (مترمربع)";
        wsSt.Range(1, 1, 1, 3).Style.Font.Bold = true;

        var bySt = features
            .GroupBy(f => string.IsNullOrWhiteSpace(f.CaseStatus) ? "نامشخص" : f.CaseStatus.Trim())
            .OrderByDescending(g => g.Count())
            .ToList();

        r = 2;
        foreach (var g in bySt)
        {
            double area = g.Sum(f => useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters);
            wsSt.Cell(r, 1).Value = g.Key;
            wsSt.Cell(r, 2).Value = g.Count();
            wsSt.Cell(r, 3).Value = Math.Round(area, 2);
            r++;
        }
        wsSt.Columns().AdjustToContents();

        var wsGrp = wb.Worksheets.Add("آمار محله و بلوک");
        wsGrp.RightToLeft = true;
        wsGrp.Cell(1, 1).Value = "محله / گروه";
        wsGrp.Cell(1, 2).Value = "تعداد";
        wsGrp.Cell(1, 3).Value = "مجموع مساحت (مترمربع)";
        wsGrp.Range(1, 1, 1, 3).Style.Font.Bold = true;

        r = 2;
        foreach (var g in features.GroupBy(f => string.IsNullOrWhiteSpace(f.GroupName) ? "دسته‌بندی‌نشده" : f.GroupName.Trim()).OrderByDescending(x => x.Count()))
        {
            wsGrp.Cell(r, 1).Value = g.Key;
            wsGrp.Cell(r, 2).Value = g.Count();
            wsGrp.Cell(r, 3).Value = Math.Round(g.Sum(f => useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters), 2);
            r++;
        }
        wsGrp.Columns().AdjustToContents();

        wb.SaveAs(filePath);
    }


    #region بازیابی خودکار پس از قطعی برق / کرش (Crash Recovery v1.7.0)

    public static string AutoBackupFilePath =>
        Path.Combine(SettingsService.AppDataDirectory, "AutoBackup", "LastAutoBackup.cadproj");

    private static string SessionLockFilePath =>
        Path.Combine(SettingsService.AppDataDirectory, "AutoBackup", "session.active");

    public static void MarkSessionActive()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SessionLockFilePath)!);
            File.WriteAllText(SessionLockFilePath, DateTime.UtcNow.ToString("O"));
        }
        catch { }
    }

    public static void MarkSessionClosedCleanly()
    {
        try
        {
            if (File.Exists(SessionLockFilePath)) File.Delete(SessionLockFilePath);
        }
        catch { }
    }

    public static bool HasUnrecoveredCrashBackup()
    {
        try
        {
            return File.Exists(SessionLockFilePath) && File.Exists(AutoBackupFilePath);
        }
        catch { return false; }
    }

    #endregion

    #region ایمپورت GPX (GPS دستی/موبایل) و Leica GSI (دوربین توتال‌استیشن)

    private static List<SurveyFeature> ParseGpxFeatures(string filePath, int defaultZone)
    {
        var features = new List<SurveyFeature>();
        var doc = XDocument.Load(filePath);

        // 1. Tracks (<trk>) & Routes (<rte>)
        int idx = 0;
        foreach (var trk in doc.Descendants().Where(e => e.Name.LocalName is "trk" or "rte"))
        {
            string name = trk.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value?.Trim()
                          ?? $"مسیر GPX {++idx}";
            var pts = trk.Descendants().Where(e => e.Name.LocalName is "trkpt" or "rtept").ToList();
            if (pts.Count == 0) continue;

            var feat = new SurveyFeature
            {
                Name = name,
                IsClosedPolygon = pts.Count >= 3,
                ColorHex = SurveyFeature.PickPaletteColor(features.Count)
            };
            foreach (var pt in pts)
            {
                if (double.TryParse(pt.Attribute("lat")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) &&
                    double.TryParse(pt.Attribute("lon")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                {
                    var u = CoordinateConverter.LatLonToUtm(lat, lon, defaultZone);
                    feat.Points.Add(new SurveyPoint
                    {
                        Latitude = lat, Longitude = lon,
                        Easting = Math.Round(u.Easting, 3), Northing = Math.Round(u.Northing, 3),
                        UtmZone = u.Zone, IsNorthernHemisphere = u.IsNorthern
                    });
                }
            }
            if (feat.Points.Count > 0)
            {
                GeometryCalculator.ReindexAndRelabel(feat.Points);
                feat.Metrics = GeometryCalculator.CalculateMetrics(feat.Points, feat.IsClosedPolygon);
                feat.UpdateBounds();
                features.Add(feat);
            }
        }

        // 2. Waypoints (<wpt>)
        var wpts = doc.Descendants().Where(e => e.Name.LocalName == "wpt").ToList();
        if (wpts.Count > 0)
        {
            var feat = new SurveyFeature
            {
                Name = Path.GetFileNameWithoutExtension(filePath) + " (Waypoints)",
                IsClosedPolygon = wpts.Count >= 3,
                ColorHex = SurveyFeature.PickPaletteColor(features.Count)
            };
            foreach (var pt in wpts)
            {
                if (double.TryParse(pt.Attribute("lat")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) &&
                    double.TryParse(pt.Attribute("lon")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                {
                    var u = CoordinateConverter.LatLonToUtm(lat, lon, defaultZone);
                    string lbl = pt.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value?.Trim() ?? string.Empty;
                    feat.Points.Add(new SurveyPoint
                    {
                        Label = lbl, Latitude = lat, Longitude = lon,
                        Easting = Math.Round(u.Easting, 3), Northing = Math.Round(u.Northing, 3),
                        UtmZone = u.Zone, IsNorthernHemisphere = u.IsNorthern
                    });
                }
            }
            if (feat.Points.Count > 0)
            {
                GeometryCalculator.ReindexAndRelabel(feat.Points);
                feat.Metrics = GeometryCalculator.CalculateMetrics(feat.Points, feat.IsClosedPolygon);
                feat.UpdateBounds();
                features.Add(feat);
            }
        }

        return features;
    }

    private static List<SurveyFeature> ParseLeicaGsiFeatures(string filePath, int defaultZone, bool defaultNorthern)
    {
        var feat = new SurveyFeature
        {
            Name = Path.GetFileNameWithoutExtension(filePath) + " (TotalStation)",
            IsClosedPolygon = true,
            ColorHex = SurveyFeature.PickPaletteColor(0)
        };

        foreach (string line in File.ReadAllLines(filePath, Encoding.UTF8))
        {
            var tokens = line.Split(new[] { ' ', '	' }, StringSplitOptions.RemoveEmptyEntries);
            double? east = null, north = null;
            string? lbl = null;
            foreach (var tok in tokens)
            {
                string clean = tok.TrimStart('*');
                if (clean.StartsWith("11") && clean.Length > 7)
                    lbl = clean.Substring(7).TrimStart('0');
                else if (clean.StartsWith("81") && clean.Length > 7 &&
                         double.TryParse(clean.Substring(7), NumberStyles.Float, CultureInfo.InvariantCulture, out double eMm))
                    east = eMm / 1000.0;
                else if (clean.StartsWith("82") && clean.Length > 7 &&
                         double.TryParse(clean.Substring(7), NumberStyles.Float, CultureInfo.InvariantCulture, out double nMm))
                    north = nMm / 1000.0;
            }
            if (east.HasValue && north.HasValue)
            {
                var g = CoordinateConverter.UtmToLatLon(east.Value, north.Value, defaultZone, defaultNorthern);
                feat.Points.Add(new SurveyPoint
                {
                    Label = string.IsNullOrWhiteSpace(lbl) ? "P" : lbl,
                    Easting = Math.Round(east.Value, 3),
                    Northing = Math.Round(north.Value, 3),
                    Latitude = g.Latitude,
                    Longitude = g.Longitude,
                    UtmZone = defaultZone,
                    IsNorthernHemisphere = defaultNorthern
                });
            }
        }

        if (feat.Points.Count == 0) return new List<SurveyFeature>();
        GeometryCalculator.ReindexAndRelabel(feat.Points);
        feat.Metrics = GeometryCalculator.CalculateMetrics(feat.Points, feat.IsClosedPolygon);
        feat.UpdateBounds();
        return new List<SurveyFeature> { feat };
    }

    #endregion
}
