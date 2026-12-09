using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

public class ArchiveSearchHit
{
    public string ProjectFilePath { get; set; } = string.Empty;
    public string ProjectFileName => Path.GetFileName(ProjectFilePath);
    public string FeatureTitle { get; set; } = string.Empty;
    public string OwnerName { get; set; } = string.Empty;
    public string ParcelNumber { get; set; } = string.Empty;
    public string GroupName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int PointsCount { get; set; }
    public string DisplayLine => $"[{ProjectFileName}] {FeatureTitle} — مالک: {OwnerName} | پلاک: {ParcelNumber} | محله: {GroupName}";
}

public class ProjectDiffItem
{
    public string ChangeType { get; set; } = string.Empty; // جدید / حذف‌شده / تغییریافته
    public string FeatureTitle { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
}

/// <summary>
/// سرویس بایگانی سراسری، مقایسه دو پروژه، گزارش اکسل مدیریتی چندشیتی، بسته‌بندی قابل انتقال (.ngpack) و خروجی پیاده‌سازی Stakeout
/// </summary>
public static class ArchiveAndExportService
{
    public static List<ArchiveSearchHit> SearchArchiveFolder(string folderPath, string query)
    {
        var hits = new List<ArchiveSearchHit>();
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return hits;
        string term = (query ?? string.Empty).Trim();

        foreach (var file in Directory.EnumerateFiles(folderPath, "*.cadproj", SearchOption.AllDirectories))
        {
            try
            {
                var doc = ProjectIoService.LoadProject(file);
                if (doc == null) continue;
                foreach (var f in doc.Features)
                {
                    string hay = $"{f.DisplayTitleWithDate} {f.OwnerName} {f.ParcelNumber} {f.GroupName} {f.PhoneNumber} {f.LandUse} {f.Address} {f.Notes}";
                    if (string.IsNullOrWhiteSpace(term) || hay.Contains(term, StringComparison.OrdinalIgnoreCase))
                    {
                        hits.Add(new ArchiveSearchHit
                        {
                            ProjectFilePath = file,
                            FeatureTitle = f.DisplayTitleWithDate,
                            OwnerName = f.EffectiveOwnerName,
                            ParcelNumber = f.ParcelNumber,
                            GroupName = f.GroupName,
                            Status = f.CaseStatus,
                            PointsCount = f.Points.Count
                        });
                    }
                }
            }
            catch { /* فایل خراب یا غیرقابل خواندن نادیده گرفته شود */ }
        }
        return hits;
    }

    public static List<ProjectDiffItem> CompareProjects(IReadOnlyList<SurveyFeature> currentFeatures, ProjectDocument baseline)
    {
        var diffs = new List<ProjectDiffItem>();
        var baseMap = baseline.Features.ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);
        var curMap = currentFeatures.ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var cur in currentFeatures)
        {
            if (!baseMap.TryGetValue(cur.Id, out var old))
            {
                diffs.Add(new ProjectDiffItem
                {
                    ChangeType = "➕ جدید",
                    FeatureTitle = cur.DisplayTitleWithDate,
                    Details = $"اضافه‌شده با {cur.Points.Count} نقطه (مساحت {cur.Metrics.GroundAreaSqMeters:N2} م²)"
                });
            }
            else
            {
                var oldM = GeometryCalculator.CalculateMetrics(old.Points, old.IsClosedPolygon);
                double dArea = cur.Metrics.GroundAreaSqMeters - oldM.GroundAreaSqMeters;
                bool ptsChanged = cur.Points.Count != old.Points.Count || Math.Abs(dArea) > 0.05;
                bool metaChanged = !string.Equals(cur.Name, old.Name, StringComparison.Ordinal) ||
                                   !string.Equals(cur.CaseStatus, old.CaseStatus, StringComparison.Ordinal);
                if (ptsChanged || metaChanged)
                {
                    diffs.Add(new ProjectDiffItem
                    {
                        ChangeType = "✏️ تغییریافته",
                        FeatureTitle = cur.DisplayTitleWithDate,
                        Details = $"نقاط: {old.Points.Count}→{cur.Points.Count} | اختلاف مساحت: {dArea:+0.00;-0.00;0.00} م² | وضعیت: {old.CaseStatus}→{cur.CaseStatus}"
                    });
                }
            }
        }

        foreach (var old in baseline.Features)
        {
            if (!curMap.ContainsKey(old.Id))
            {
                diffs.Add(new ProjectDiffItem
                {
                    ChangeType = "🗑️ حذف‌شده",
                    FeatureTitle = old.DisplayTitleWithDate,
                    Details = $"در نسخه فعلی حذف شده است ({old.Points.Count} نقطه)"
                });
            }
        }
        return diffs;
    }

    public static void ExportExecutiveExcel(string xlsxPath, IReadOnlyList<SurveyFeature> features, bool useGround)
    {
        using var wb = new XLWorkbook();
        wb.RightToLeft = true;

        // شیت ۱: داشبورد آماری به تفکیک محله و کاربری
        var wsSum = wb.Worksheets.Add("داشبورد آماری");
        wsSum.RightToLeft = true;
        wsSum.Cell(1, 1).Value = "گزارش مدیریتی پروژه — نگارستان کَد نسخه ۱.۷.۰";
        wsSum.Range(1, 1, 1, 5).Merge().Style.Font.SetBold(true).Font.SetFontSize(14).Fill.SetBackgroundColor(XLColor.FromHtml("#1E3A5F")).Font.SetFontColor(XLColor.White);

        wsSum.Cell(3, 1).Value = "شاخص"; wsSum.Cell(3, 2).Value = "مقدار";
        wsSum.Range(3, 1, 3, 2).Style.Font.SetBold(true).Fill.SetBackgroundColor(XLColor.FromHtml("#E2E8F0"));
        double totalArea = features.Sum(f => useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters);
        double totalReform = features.Sum(f => f.ReformAreaSqMeters);
        wsSum.Cell(4, 1).Value = "تعداد کل محدوده‌ها"; wsSum.Cell(4, 2).Value = features.Count;
        wsSum.Cell(5, 1).Value = "مجموع مساحت (مترمربع)"; wsSum.Cell(5, 2).Value = Math.Round(totalArea, 2);
        wsSum.Cell(6, 1).Value = "مجموع مساحت در مسیر اصلاحی (مترمربع)"; wsSum.Cell(6, 2).Value = Math.Round(totalReform, 2);
        wsSum.Cell(7, 1).Value = "تعداد پلاک‌های قفل‌شده"; wsSum.Cell(7, 2).Value = features.Count(f => f.IsLocked);

        wsSum.Cell(9, 1).Value = "محله / گروه";
        wsSum.Cell(9, 2).Value = "تعداد پلاک";
        wsSum.Cell(9, 3).Value = "مجموع مساحت (م²)";
        wsSum.Range(9, 1, 9, 3).Style.Font.SetBold(true).Fill.SetBackgroundColor(XLColor.FromHtml("#1E3A5F")).Font.SetFontColor(XLColor.White);
        int r = 10;
        foreach (var grp in features.GroupBy(f => string.IsNullOrWhiteSpace(f.GroupName) ? "بدون گروه" : f.GroupName))
        {
            wsSum.Cell(r, 1).Value = grp.Key;
            wsSum.Cell(r, 2).Value = grp.Count();
            wsSum.Cell(r, 3).Value = Math.Round(grp.Sum(f => useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters), 2);
            r++;
        }
        wsSum.Columns().AdjustToContents();

        // شیت ۲: لیست کامل املاک با تاریخ شمسی و لینک گوگل‌مپ
        var wsList = wb.Worksheets.Add("لیست کامل املاک");
        wsList.RightToLeft = true;
        string[] headers = { "تاریخ ثبت", "عنوان محدوده", "مالک", "پلاک ثبتی", "محله", "کاربری", "وضعیت پرونده", "مساحت (م²)", "اصلاحی (م²)", "محیط (م)", "لینک گوگل‌مپ" };
        for (int c = 0; c < headers.Length; c++)
            wsList.Cell(1, c + 1).Value = headers[c];
        wsList.Range(1, 1, 1, headers.Length).Style.Font.SetBold(true).Fill.SetBackgroundColor(XLColor.FromHtml("#1E3A5F")).Font.SetFontColor(XLColor.White);

        int row = 2;
        foreach (var f in features.OrderByDescending(x => x.CreatedAtUtc))
        {
            double a = useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters;
            double p = useGround ? f.Metrics.GroundPerimeterMeters : f.Metrics.PlanarPerimeterMeters;
            wsList.Cell(row, 1).Value = f.CreatedAtShamsi;
            wsList.Cell(row, 2).Value = f.Name;
            wsList.Cell(row, 3).Value = f.EffectiveOwnerName;
            wsList.Cell(row, 4).Value = f.ParcelNumber;
            wsList.Cell(row, 5).Value = f.GroupName;
            wsList.Cell(row, 6).Value = f.LandUse;
            wsList.Cell(row, 7).Value = f.CaseStatus;
            wsList.Cell(row, 8).Value = Math.Round(a, 2);
            wsList.Cell(row, 9).Value = Math.Round(f.ReformAreaSqMeters, 2);
            wsList.Cell(row, 10).Value = Math.Round(p, 2);
            if (f.Points.Count > 0)
            {
                double lat = f.Points.Average(pt => pt.Latitude);
                double lon = f.Points.Average(pt => pt.Longitude);
                string url = $"https://maps.google.com/?q={lat.ToString("F6", CultureInfo.InvariantCulture)},{lon.ToString("F6", CultureInfo.InvariantCulture)}";
                wsList.Cell(row, 11).Value = "مشاهده در نقشه";
                wsList.Cell(row, 11).SetHyperlink(new XLHyperlink(url));
            }
            row++;
        }
        wsList.Columns().AdjustToContents();

        // شیت ۳: جدول کل نقاط UTM
        var wsPts = wb.Worksheets.Add("مختصات UTM");
        wsPts.RightToLeft = true;
        string[] ptHeaders = { "محدوده", "گوشه", "X (Easting)", "Y (Northing)", "Lat", "Lon", "زون" };
        for (int c = 0; c < ptHeaders.Length; c++)
            wsPts.Cell(1, c + 1).Value = ptHeaders[c];
        wsPts.Range(1, 1, 1, ptHeaders.Length).Style.Font.SetBold(true).Fill.SetBackgroundColor(XLColor.FromHtml("#1E3A5F")).Font.SetFontColor(XLColor.White);

        int pr = 2;
        foreach (var f in features)
        {
            foreach (var pt in f.Points)
            {
                wsPts.Cell(pr, 1).Value = f.DisplayTitleWithDate;
                wsPts.Cell(pr, 2).Value = pt.Label;
                wsPts.Cell(pr, 3).Value = Math.Round(pt.Easting, 3);
                wsPts.Cell(pr, 4).Value = Math.Round(pt.Northing, 3);
                wsPts.Cell(pr, 5).Value = Math.Round(pt.Latitude, 6);
                wsPts.Cell(pr, 6).Value = Math.Round(pt.Longitude, 6);
                wsPts.Cell(pr, 7).Value = pt.ZoneDisplay;
                pr++;
            }
        }
        wsPts.Columns().AdjustToContents();

        wb.SaveAs(xlsxPath);
    }

    public static void CreatePortablePack(string packPath, ProjectDocument doc, PrintSettings printSettings)
    {
        if (File.Exists(packPath)) File.Delete(packPath);
        using var zip = ZipFile.Open(packPath, ZipArchiveMode.Create);

        var cloned = JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(doc)) ?? new ProjectDocument();
        var addedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void PackAsset(string? srcPath, Action<string> updatePath)
        {
            if (string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath)) return;
            string name = Path.GetFileName(srcPath);
            string rel = $"assets/{name}";
            if (addedFiles.Add(rel))
                zip.CreateEntryFromFile(srcPath, rel, CompressionLevel.Optimal);
            updatePath(rel);
        }

        foreach (var f in cloned.Features)
        {
            foreach (var att in f.Attachments)
                PackAsset(att.FilePath, rel => att.FilePath = rel);
            foreach (var rec in f.InspectionHistory)
                PackAsset(rec.PhotoPath, rel => rec.PhotoPath = rel);
        }
        foreach (var ov in cloned.GeoreferencedOverlays)
            PackAsset(ov.ImagePath, rel => ov.ImagePath = rel);
        PackAsset(printSettings.LogoPath, _ => { });

        string projJson = JsonSerializer.Serialize(cloned, new JsonSerializerOptions { WriteIndented = true });
        var entry = zip.CreateEntry("project.cadproj", CompressionLevel.Optimal);
        using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        sw.Write(projJson);
    }

    public static string? ExtractPortablePack(string packPath, string extractDir)
    {
        Directory.CreateDirectory(extractDir);
        ZipFile.ExtractToDirectory(packPath, extractDir, overwriteFiles: true);
        string projFile = Path.Combine(extractDir, "project.cadproj");
        if (!File.Exists(projFile)) return null;

        var doc = ProjectIoService.LoadProject(projFile);
        if (doc != null)
        {
            string Resolve(string p) => !string.IsNullOrWhiteSpace(p) && !Path.IsPathRooted(p)
                ? Path.Combine(extractDir, p.Replace('/', Path.DirectorySeparatorChar))
                : p;

            foreach (var f in doc.Features)
            {
                foreach (var att in f.Attachments) att.FilePath = Resolve(att.FilePath);
                foreach (var rec in f.InspectionHistory) rec.PhotoPath = Resolve(rec.PhotoPath);
            }
            foreach (var ov in doc.GeoreferencedOverlays)
                ov.ImagePath = Resolve(ov.ImagePath);

            ProjectIoService.SaveProject(projFile, doc);
        }
        return projFile;
    }

    public static void ExportStakeoutFile(string filePath, SurveyFeature feature, bool leicaGsiFormat)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        if (leicaGsiFormat)
        {
            int idx = 1;
            foreach (var pt in feature.Points)
            {
                long eMm = (long)Math.Round(pt.Easting * 1000.0);
                long nMm = (long)Math.Round(pt.Northing * 1000.0);
                string ptId = $"P{idx:000}".PadLeft(8, '0');
                sb.AppendLine($"11{idx:0000}+{ptId} 81..00+{eMm:00000000} 82..00+{nMm:00000000} 83..00+00000000");
                idx++;
            }
        }
        else
        {
            sb.AppendLine("Point,Easting,Northing,Elevation,Code");
            int idx = 1;
            foreach (var pt in feature.Points)
            {
                string code = string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "CORNER" : $"P{feature.ParcelNumber}";
                sb.AppendLine($"{pt.Label},{pt.Easting.ToString("F3", inv)},{pt.Northing.ToString("F3", inv)},0.000,{code}_{idx}");
                idx++;
            }
        }
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(false));
    }
}
