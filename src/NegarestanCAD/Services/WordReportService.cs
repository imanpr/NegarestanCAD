using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// تولید مستقیم سند رسمی، کادربندی‌شده و راست‌چین Microsoft Word (.docx) با فونت پیش‌فرض B Nazanin
/// شامل لوگوی سازمان، کد QR موقعیت، کروکی جمع‌وجور نقشه، جداول فشرده، تحلیل معابر/حدود و امضاهای رسمی
/// </summary>
public static class WordReportService
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";

    [ThreadStatic]
    private static string? _activeFont;
    private static string ActiveFont => string.IsNullOrWhiteSpace(_activeFont) ? "B Nazanin" : _activeFont!;

    public static void ExportOfficialWordReport(
        string docxPath,
        SurveyFeature feature,
        PrintSettings settings,
        bool useGround,
        bool persianDigits,
        IReadOnlyList<SurveyFeature>? allFeatures = null,
        CadRenderModel? cadModel = null)
    {
        _activeFont = string.IsNullOrWhiteSpace(settings.ReportFontName) ? "B Nazanin" : settings.ReportFontName.Trim();
        if (File.Exists(docxPath)) File.Delete(docxPath);

        string Fmt(string s) => persianDigits ? PersianTextHelper.ToPersianDigits(s) : s;
        double area = useGround ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters;
        double perim = useGround ? feature.Metrics.GroundPerimeterMeters : feature.Metrics.PlanarPerimeterMeters;
        string shamsiDate = string.IsNullOrWhiteSpace(settings.CustomDateShamsi)
            ? PersianTextHelper.GetTodayShamsi(persianDigits)
            : settings.CustomDateShamsi;

        // آماده‌سازی تصاویر (لوگو، QR موقعیت، کروکی نقشه)
        var mediaImages = new List<(string relId, string fileName, string contentType, byte[] bytes)>();
        int nextImgId = 1;

        string? logoRelId = null;
        if (!string.IsNullOrWhiteSpace(settings.LogoPath) && File.Exists(settings.LogoPath))
        {
            try
            {
                byte[] logoBytes = File.ReadAllBytes(settings.LogoPath);
                string ext = Path.GetExtension(settings.LogoPath).ToLowerInvariant();
                if (ext is ".png" or ".jpg" or ".jpeg")
                {
                    string ct = ext == ".png" ? "image/png" : "image/jpeg";
                    string fileName = $"image{nextImgId}{(ext == ".png" ? ".png" : ".jpg")}";
                    logoRelId = $"rIdImg{nextImgId++}";
                    mediaImages.Add((logoRelId, fileName, ct, logoBytes));
                }
            }
            catch { /* صرف‌نظر در صورت خطای فایل لوگو */ }
        }

        string? qrRelId = null;
        if (settings.ShowQrCode && feature.Points.Count > 0)
        {
            double avgLat = feature.Points.Average(p => p.Latitude);
            double avgLon = feature.Points.Average(p => p.Longitude);
            string mapUrl = $"https://maps.google.com/?q={avgLat.ToString("F6", CultureInfo.InvariantCulture)},{avgLon.ToString("F6", CultureInfo.InvariantCulture)}";
            byte[]? qrBytes = QrCodeGeneratorService.RenderQrPngBytes(mapUrl, 180);
            if (qrBytes != null)
            {
                qrRelId = $"rIdImg{nextImgId++}";
                mediaImages.Add((qrRelId, $"image{nextImgId - 1}.png", "image/png", qrBytes));
            }
        }

        string? croquisRelId = null;
        byte[]? croquisBytes = RenderCompactCroquisPng(feature, cadModel, persianDigits);
        if (croquisBytes != null)
        {
            croquisRelId = $"rIdImg{nextImgId++}";
            mediaImages.Add((croquisRelId, $"image{nextImgId - 1}.png", "image/png", croquisBytes));
        }

        var body = new XElement(W + "body");

        // ۱. سربرگ رسمی سه‌ستونه (لوگو | عنوان سازمان و گزارش | کد QR موقعیت)
        string orgName = Fmt(string.IsNullOrWhiteSpace(settings.EngineerOrCompany) ? "شهرداری بریس" : settings.EngineerOrCompany);
        string titleText = Fmt(string.IsNullOrWhiteSpace(settings.ProjectTitle) ? "گزارش رسمی مشخصات ملک و مختصات UTM" : settings.ProjectTitle);
        string subText = Fmt($"تاریخ تهیه: {shamsiDate}  |  شماره پرونده/پلاک: {(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "—" : feature.ParcelNumber)}");

        var (logoCx, logoCy) = ComputeLogoEmu(settings.LogoPath, settings.ReportLogoWidthMm);
        var headerTable = new XElement(W + "tbl",
            new XElement(W + "tblPr",
                new XElement(W + "tblW", new XAttribute(W + "w", "5000"), new XAttribute(W + "type", "pct")),
                new XElement(W + "bidiVisual"),
                new XElement(W + "tblBorders",
                    MakeBorder("top", "1E3A5F", "10"), MakeBorder("bottom", "1E3A5F", "12"),
                    MakeBorder("left", "1E3A5F", "10"), MakeBorder("right", "1E3A5F", "10"))),
            new XElement(W + "tr",
                // ستون راست (در RTL اولین ستون): لوگو
                MakeRichCell(
                    logoRelId != null
                        ? new[] { MakeImageParagraph(logoRelId, 1, logoCx, logoCy, "center") }
                        : new[] { MakeParagraph(Fmt("لوگو"), false, 18, "94A3B8", "center", afterSpacing: 0) },
                    widthPct: 800, shadeHex: "F8FAFC", vAlign: "center"),
                // ستون وسط: عنوان
                MakeRichCell(
                    new XElement[]
                    {
                        MakeParagraph(orgName, true, 30, "0F172A", "center", afterSpacing: 30),
                        MakeParagraph(titleText, true, 24, "0369A1", "center", afterSpacing: 30),
                        MakeParagraph(subText, false, 18, "475569", "center", afterSpacing: 0)
                    },
                    widthPct: 3400, shadeHex: "F8FAFC", vAlign: "center"),
                // ستون چپ: کد QR
                MakeRichCell(
                    qrRelId != null
                        ? new XElement[]
                        {
                            MakeImageParagraph(qrRelId, 2, 540000, 540000, "center"),
                            MakeParagraph(Fmt("موقعیت ملک"), false, 14, "475569", "center", afterSpacing: 0)
                        }
                        : new XElement[] { MakeParagraph(Fmt("UTM"), true, 20, "0369A1", "center", afterSpacing: 0) },
                    widthPct: 800, shadeHex: "F8FAFC", vAlign: "center")));
        body.Add(headerTable);
        body.Add(MakeSpacer(80));

        // ۲. ردیف دو بخشی: مشخصات ثبتی ملک + کروکی جمع‌وجور نقشه
        body.Add(MakeSectionHeader("۱. مشخصات ثبتی ملک و کروکی موقعیت"));

        var metaRows = new List<string[]>
        {
            new[] { "مالک / متقاضی", Fmt(feature.EffectiveOwnerName), "پلاک / قطعه", Fmt(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "—" : feature.ParcelNumber) },
            new[] { "کاربری", Fmt(string.IsNullOrWhiteSpace(feature.LandUse) ? "—" : feature.LandUse), "محله / گروه", Fmt(string.IsNullOrWhiteSpace(feature.GroupName) ? "—" : feature.GroupName) },
            new[] { "مساحت کل", Fmt($"{area:N2} م² ({area / 10000.0:0.000} هکتار)"), "محیط کل", Fmt($"{perim:N2} متر") },
            new[] { "وضعیت پرونده", Fmt(feature.CaseStatus), "زون UTM", Fmt(feature.Points.FirstOrDefault()?.ZoneDisplay ?? "41N") },
            new[] { "نشانی", Fmt(string.IsNullOrWhiteSpace(feature.Address) ? (string.IsNullOrWhiteSpace(settings.LocationAddress) ? "—" : settings.LocationAddress) : feature.Address), "تلفن", Fmt(string.IsNullOrWhiteSpace(feature.PhoneNumber) ? "—" : feature.PhoneNumber) }
        };
        if (feature.ReformAreaSqMeters > 0.01)
        {
            metaRows.Add(new[]
            {
                "مساحت اصلاحی", Fmt($"{feature.ReformAreaSqMeters:N2} م²"),
                "مساحت خالص", Fmt($"{feature.NetRemainingAreaSqMeters:N2} م²")
            });
        }

        if (croquisRelId != null)
        {
            var splitTbl = new XElement(W + "tbl",
                new XElement(W + "tblPr",
                    new XElement(W + "tblW", new XAttribute(W + "w", "5000"), new XAttribute(W + "type", "pct")),
                    new XElement(W + "bidiVisual"),
                    new XElement(W + "tblBorders",
                        MakeBorder("top", "CBD5E1", "6"), MakeBorder("bottom", "CBD5E1", "6"),
                        MakeBorder("left", "CBD5E1", "6"), MakeBorder("right", "CBD5E1", "6"),
                        MakeBorder("insideV", "CBD5E1", "6"))),
                new XElement(W + "tr",
                    MakeRichCell(new XElement[] { MakeTable(null, metaRows, compact: true) }, widthPct: 3250, shadeHex: null, vAlign: "top"),
                    MakeRichCell(new XElement[]
                    {
                        MakeParagraph(Fmt("کروکی نقشه"), true, 19, "1E3A5F", "center", afterSpacing: 30),
                        MakeImageParagraph(croquisRelId, 3, 2150000, 1520000, "center"),
                        MakeParagraph(Fmt("جهت شمال ↑"), false, 15, "64748B", "center", afterSpacing: 0)
                    }, widthPct: 1750, shadeHex: "F8FAFC", vAlign: "center")));
            body.Add(splitTbl);
        }
        else
        {
            body.Add(MakeTable(null, metaRows, compact: true));
        }

        body.Add(MakeSpacer(80));

        // ۳. جدول فشرده مختصات گوشه‌ها
        body.Add(MakeSectionHeader("۲. جدول مختصات گوشه‌های ملک (UTM / WGS84)"));
        var ptRows = feature.Points.Select(p => new[]
        {
            Fmt(p.Label),
            Fmt(p.Easting.ToString("F3", CultureInfo.InvariantCulture)),
            Fmt(p.Northing.ToString("F3", CultureInfo.InvariantCulture)),
            Fmt(p.Latitude.ToString("F6", CultureInfo.InvariantCulture)),
            Fmt(p.Longitude.ToString("F6", CultureInfo.InvariantCulture))
        }).ToList();
        body.Add(MakeTable(new[] { "گوشه", "X (Easting)", "Y (Northing)", "عرض جغرافیایی", "طول جغرافیایی" }, ptRows, compact: true));
        body.Add(MakeSpacer(80));

        // ۴. جدول فشرده اضلاع و آزیموت
        if (feature.Metrics.Edges.Count > 0)
        {
            body.Add(MakeSectionHeader("۳. جدول ابعاد و طول اضلاع"));
            var edgeRows = feature.Metrics.Edges.Select(e => new[]
            {
                Fmt(e.EdgeName),
                Fmt($"{e.GroundLengthMeters:N2} م"),
                Fmt($"{e.PlanarLengthMeters:N2} م"),
                Fmt($"{e.AzimuthDegrees:F1}°")
            }).ToList();
            body.Add(MakeTable(new[] { "ضلع", "طول واقعی زمین", "طول مسطح", "آزیموت" }, edgeRows, compact: true));
            body.Add(MakeSpacer(80));
        }

        // ۵. تحلیل وضعیت ملک و دسترسی به معابر (یا باکس خالی رسمی در صورت نبود اطلاعات)
        body.Add(MakeSectionHeader("۴. تحلیل فنی ملک، وضعیت معبر/اصلاحی و توضیحات"));
        if (feature.ReformAreaSqMeters > 0.01)
        {
            double grossAreaW = settings.UseGroundArea ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters;
            double dedAreaW = Math.Min(grossAreaW, feature.ReformAreaSqMeters);
            double netAreaW = Math.Max(0, grossAreaW - dedAreaW);
            double dedPctW = grossAreaW > 0.01 ? (dedAreaW / grossAreaW) * 100.0 : 0.0;
            body.Add(MakeTable(
                new[] { "مساحت وضع موجود", "کسری اصلاحی معبر", "درصد کسری", "مساحت خالص بلامانع" },
                new List<string[]>
                {
                    new[] { Fmt($"{grossAreaW:N2} مترمربع"), Fmt($"{dedAreaW:N2} مترمربع"), Fmt($"{dedPctW:N1}٪"), Fmt($"{netAreaW:N2} مترمربع") }
                },
                compact: true));
        }
        var analysis = GeometryAnalysisService.AnalyzeParcelContext(
            feature,
            allFeatures ?? Array.Empty<SurveyFeature>(),
            cadModel);
        string autoDesc = settings.ShowParcelAnalysisInPrint ? GeometryAnalysisService.BuildAutoParcelDescription(analysis, persianDigits) : string.Empty;
        string manualNotes = !string.IsNullOrWhiteSpace(feature.Notes) ? feature.Notes : settings.Notes;

        var descParagraphs = new List<XElement>();
        if (!string.IsNullOrWhiteSpace(autoDesc))
        {
            foreach (var line in autoDesc.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                descParagraphs.Add(MakeParagraph(line, false, 20, "0F172A", "right", afterSpacing: 40));
        }
        if (!string.IsNullOrWhiteSpace(manualNotes))
        {
            descParagraphs.Add(MakeParagraph(Fmt(manualNotes), false, 20, "334155", "right", afterSpacing: 40));
        }
        if (descParagraphs.Count == 0)
        {
            // باکس خالی رسمی جهت درج توضیحات دستی توسط کارشناس
            descParagraphs.Add(MakeParagraph(" ", false, 20, "0F172A", "right", afterSpacing: 160));
            descParagraphs.Add(MakeParagraph(" ", false, 20, "0F172A", "right", afterSpacing: 160));
            descParagraphs.Add(MakeParagraph(" ", false, 20, "0F172A", "right", afterSpacing: 80));
        }

        var notesBox = new XElement(W + "tbl",
            new XElement(W + "tblPr",
                new XElement(W + "tblW", new XAttribute(W + "w", "5000"), new XAttribute(W + "type", "pct")),
                new XElement(W + "bidiVisual"),
                new XElement(W + "tblBorders",
                    MakeBorder("top", "94A3B8", "6"), MakeBorder("bottom", "94A3B8", "6"),
                    MakeBorder("left", "94A3B8", "6"), MakeBorder("right", "94A3B8", "6"))),
            new XElement(W + "tr",
                MakeRichCell(descParagraphs, widthPct: 5000, shadeHex: "FFFFFF", vAlign: "top")));
        body.Add(notesBox);
        body.Add(MakeSpacer(100));

        // ۶. ردیف امضاهای رسمی سفارشی
        if (settings.ShowSignatureBlock)
            body.Add(BuildCustomSignatureTable(settings, Fmt));

        // کادر رسمی دور صفحه (Page Border) و جهت راست‌به‌چپ صفحه
        body.Add(new XElement(W + "sectPr",
            new XElement(W + "pgSz", new XAttribute(W + "w", "11906"), new XAttribute(W + "h", "16838")),
            new XElement(W + "pgMar",
                new XAttribute(W + "top", "720"), new XAttribute(W + "right", "720"),
                new XAttribute(W + "bottom", "720"), new XAttribute(W + "left", "720")),
            new XElement(W + "pgBorders",
                new XAttribute(W + "offsetFrom", "page"),
                new XElement(W + "top", new XAttribute(W + "val", "double"), new XAttribute(W + "sz", "6"), new XAttribute(W + "space", "18"), new XAttribute(W + "color", "1E3A5F")),
                new XElement(W + "left", new XAttribute(W + "val", "double"), new XAttribute(W + "sz", "6"), new XAttribute(W + "space", "18"), new XAttribute(W + "color", "1E3A5F")),
                new XElement(W + "bottom", new XAttribute(W + "val", "double"), new XAttribute(W + "sz", "6"), new XAttribute(W + "space", "18"), new XAttribute(W + "color", "1E3A5F")),
                new XElement(W + "right", new XAttribute(W + "val", "double"), new XAttribute(W + "sz", "6"), new XAttribute(W + "space", "18"), new XAttribute(W + "color", "1E3A5F"))),
            new XElement(W + "bidi")));

        var docXml = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(W + "document",
                new XAttribute(XNamespace.Xmlns + "w", W),
                new XAttribute(XNamespace.Xmlns + "r", R),
                new XAttribute(XNamespace.Xmlns + "wp", Wp),
                new XAttribute(XNamespace.Xmlns + "a", A),
                new XAttribute(XNamespace.Xmlns + "pic", Pic),
                body));

        using var zip = ZipFile.Open(docxPath, ZipArchiveMode.Create);

        var ctElements = new List<string>
        {
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>",
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>",
            "<Default Extension=\"png\" ContentType=\"image/png\"/>",
            "<Default Extension=\"jpg\" ContentType=\"image/jpeg\"/>",
            "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>"
        };
        WriteEntry(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            string.Join("", ctElements) +
            "</Types>");

        WriteEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
            "</Relationships>");

        var docRels = new StringBuilder();
        docRels.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        docRels.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        foreach (var img in mediaImages)
        {
            docRels.Append($"<Relationship Id=\"{img.relId}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/{img.fileName}\"/>");
            var entry = zip.CreateEntry($"word/media/{img.fileName}", CompressionLevel.Optimal);
            using var s = entry.Open();
            s.Write(img.bytes, 0, img.bytes.Length);
        }
        docRels.Append("</Relationships>");
        WriteEntry(zip, "word/_rels/document.xml.rels", docRels.ToString());

        WriteEntry(zip, "word/document.xml", docXml.ToString(SaveOptions.DisableFormatting));
    }

    /// <summary>تولید تصویر کروکی جمع‌وجور نقشه برای درج در گزارش Word</summary>
    private static byte[]? RenderCompactCroquisPng(SurveyFeature feature, CadRenderModel? cadModel, bool persianDigits)
    {
        if (feature.Points.Count < 2) return null;
        try
        {
            const int w = 420;
            const int h = 296;
            feature.UpdateBounds();
            double minX = feature.MinX, maxX = feature.MaxX, minY = feature.MinY, maxY = feature.MaxY;
            double spanX = Math.Max(10.0, maxX - minX);
            double spanY = Math.Max(10.0, maxY - minY);
            double pad = Math.Max(spanX, spanY) * 0.25;
            minX -= pad; maxX += pad; minY -= pad; maxY += pad;
            double scale = Math.Min((w - 28) / (maxX - minX), (h - 28) / (maxY - minY));
            double offX = (w - (maxX - minX) * scale) * 0.5;
            double offY = (h - (maxY - minY) * scale) * 0.5;

            Point ToPx(double wx, double wy) => new(offX + (wx - minX) * scale, h - (offY + (wy - minY) * scale));

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(203, 213, 225)), 1), new Rect(0, 0, w, h));

                // خطوط زمینه DWG اطراف ملک
                if (cadModel != null && cadModel.Polylines.Count > 0)
                {
                    var dwgPen = new Pen(new SolidColorBrush(Color.FromArgb(95, 100, 116, 139)), 0.8);
                    dwgPen.Freeze();
                    foreach (var pl in cadModel.Polylines)
                    {
                        if (pl.MaxX < minX || pl.MinX > maxX || pl.MaxY < minY || pl.MinY > maxY || pl.Points.Count < 2)
                            continue;
                        for (int i = 0; i < pl.Points.Count - 1; i++)
                            dc.DrawLine(dwgPen, ToPx(pl.Points[i].X, pl.Points[i].Y), ToPx(pl.Points[i + 1].X, pl.Points[i + 1].Y));
                    }
                }

                // پلیگن اصلی ملک
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    var p0 = ToPx(feature.Points[0].Easting, feature.Points[0].Northing);
                    ctx.BeginFigure(p0, feature.IsClosedPolygon, feature.IsClosedPolygon);
                    for (int i = 1; i < feature.Points.Count; i++)
                        ctx.LineTo(ToPx(feature.Points[i].Easting, feature.Points[i].Northing), true, true);
                }
                geo.Freeze();

                var fillBrush = new SolidColorBrush(Color.FromArgb(45, 2, 132, 199));
                var strokePen = new Pen(new SolidColorBrush(Color.FromRgb(3, 105, 161)), 2.2);
                dc.DrawGeometry(fillBrush, strokePen, geo);

                // برچسب گوشه‌ها
                var tf = new Typeface("Tahoma");
                foreach (var pt in feature.Points)
                {
                    var px = ToPx(pt.Easting, pt.Northing);
                    dc.DrawEllipse(Brushes.White, strokePen, px, 3.5, 3.5);
                    string lbl = persianDigits ? PersianTextHelper.ToPersianDigits(pt.Label) : pt.Label;
                    var ft = new FormattedText(lbl, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 10, Brushes.Black, 1.0);
                    dc.DrawText(ft, new Point(px.X + 4, px.Y - 12));
                }

                // علامت شمال کوچک بالا راست
                var nPt = new Point(w - 22, 24);
                dc.DrawLine(new Pen(Brushes.DarkSlateGray, 1.8), new Point(nPt.X, nPt.Y + 12), new Point(nPt.X, nPt.Y - 10));
                var nft = new FormattedText("N", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 10, Brushes.DarkSlateGray, 1.0);
                dc.DrawText(nft, new Point(nPt.X - 4, nPt.Y - 23));
            }

            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static XElement MakeSectionHeader(string title) =>
        MakeParagraph(title, bold: true, fontSizeHalfPt: 22, colorHex: "1E3A5F", align: "right", afterSpacing: 50);

    private static XElement MakeSpacer(int afterSpacing) =>
        MakeParagraph(" ", bold: false, fontSizeHalfPt: 10, colorHex: "000000", align: "right", afterSpacing: afterSpacing);

    private static XElement MakeParagraph(string text, bool bold, int fontSizeHalfPt, string colorHex, string align, int afterSpacing = 50)
    {
        var rPr = new XElement(W + "rPr",
            new XElement(W + "rFonts",
                new XAttribute(W + "ascii", ActiveFont),
                new XAttribute(W + "hAnsi", ActiveFont),
                new XAttribute(W + "cs", ActiveFont)),
            new XElement(W + "color", new XAttribute(W + "val", colorHex)),
            new XElement(W + "sz", new XAttribute(W + "val", fontSizeHalfPt)),
            new XElement(W + "szCs", new XAttribute(W + "val", fontSizeHalfPt)),
            new XElement(W + "rtl"));
        if (bold)
        {
            rPr.Add(new XElement(W + "b"));
            rPr.Add(new XElement(W + "bCs"));
        }

        return new XElement(W + "p",
            new XElement(W + "pPr",
                new XElement(W + "bidi"),
                new XElement(W + "jc", new XAttribute(W + "val", align)),
                new XElement(W + "spacing", new XAttribute(W + "after", afterSpacing))),
            new XElement(W + "r", rPr, new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));
    }

    private static XElement MakeImageParagraph(string relId, int docPrId, long cxEmu, long cyEmu, string align)
    {
        return new XElement(W + "p",
            new XElement(W + "pPr",
                new XElement(W + "bidi"),
                new XElement(W + "jc", new XAttribute(W + "val", align)),
                new XElement(W + "spacing", new XAttribute(W + "after", "20"))),
            new XElement(W + "r",
                new XElement(W + "drawing",
                    new XElement(Wp + "inline",
                        new XAttribute("distT", "0"), new XAttribute("distB", "0"),
                        new XAttribute("distL", "0"), new XAttribute("distR", "0"),
                        new XElement(Wp + "extent", new XAttribute("cx", cxEmu), new XAttribute("cy", cyEmu)),
                        new XElement(Wp + "docPr", new XAttribute("id", docPrId), new XAttribute("name", $"Picture {docPrId}")),
                        new XElement(A + "graphic",
                            new XElement(A + "graphicData", new XAttribute("uri", "http://schemas.openxmlformats.org/drawingml/2006/picture"),
                                new XElement(Pic + "pic",
                                    new XElement(Pic + "nvPicPr",
                                        new XElement(Pic + "cNvPr", new XAttribute("id", docPrId), new XAttribute("name", $"Img{docPrId}")),
                                        new XElement(Pic + "cNvPicPr")),
                                    new XElement(Pic + "blipFill",
                                        new XElement(A + "blip", new XAttribute(R + "embed", relId)),
                                        new XElement(A + "stretch", new XElement(A + "fillRect"))),
                                    new XElement(Pic + "spPr",
                                        new XElement(A + "xfrm",
                                            new XElement(A + "off", new XAttribute("x", "0"), new XAttribute("y", "0")),
                                            new XElement(A + "ext", new XAttribute("cx", cxEmu), new XAttribute("cy", cyEmu))),
                                        new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))))))))));
    }

    private static XElement MakeTable(string[]? headers, List<string[]> rows, bool compact = false)
    {
        var tbl = new XElement(W + "tbl",
            new XElement(W + "tblPr",
                new XElement(W + "tblW", new XAttribute(W + "w", "5000"), new XAttribute(W + "type", "pct")),
                new XElement(W + "bidiVisual"),
                new XElement(W + "tblBorders",
                    MakeBorder("top", "94A3B8", "6"), MakeBorder("left", "94A3B8", "6"),
                    MakeBorder("bottom", "94A3B8", "6"), MakeBorder("right", "94A3B8", "6"),
                    MakeBorder("insideH", "CBD5E1", "4"), MakeBorder("insideV", "CBD5E1", "4"))));

        if (headers != null)
        {
            var tr = new XElement(W + "tr");
            foreach (var h in headers)
                tr.Add(MakeCell(h, isHeader: true, shadeHex: "1E3A5F", compact: compact));
            tbl.Add(tr);
        }

        for (int i = 0; i < rows.Count; i++)
        {
            var tr = new XElement(W + "tr");
            string? rowShade = (i % 2 == 1) ? "F8FAFC" : null;
            foreach (var cell in rows[i])
                tr.Add(MakeCell(cell, isHeader: false, shadeHex: rowShade, compact: compact));
            tbl.Add(tr);
        }
        return tbl;
    }

    private static XElement MakeCell(string text, bool isHeader, string? shadeHex, bool compact)
    {
        string padV = compact ? "40" : "75";
        string padH = compact ? "70" : "100";
        int sz = compact ? 18 : 20;

        var tcPr = new XElement(W + "tcPr",
            new XElement(W + "tcMar",
                new XElement(W + "top", new XAttribute(W + "w", padV), new XAttribute(W + "type", "dxa")),
                new XElement(W + "bottom", new XAttribute(W + "w", padV), new XAttribute(W + "type", "dxa")),
                new XElement(W + "left", new XAttribute(W + "w", padH), new XAttribute(W + "type", "dxa")),
                new XElement(W + "right", new XAttribute(W + "w", padH), new XAttribute(W + "type", "dxa"))));
        if (!string.IsNullOrWhiteSpace(shadeHex))
            tcPr.Add(new XElement(W + "shd", new XAttribute(W + "val", "clear"), new XAttribute(W + "fill", shadeHex)));

        return new XElement(W + "tc", tcPr,
            MakeParagraph(text, bold: isHeader, fontSizeHalfPt: sz, colorHex: isHeader ? "FFFFFF" : "0F172A", align: "center", afterSpacing: 0));
    }

    private static XElement MakeRichCell(IEnumerable<XElement> content, int widthPct, string? shadeHex, string vAlign)
    {
        var tcPr = new XElement(W + "tcPr",
            new XElement(W + "tcW", new XAttribute(W + "w", widthPct), new XAttribute(W + "type", "pct")),
            new XElement(W + "vAlign", new XAttribute(W + "val", vAlign)),
            new XElement(W + "tcMar",
                new XElement(W + "top", new XAttribute(W + "w", "60"), new XAttribute(W + "type", "dxa")),
                new XElement(W + "bottom", new XAttribute(W + "w", "60"), new XAttribute(W + "type", "dxa")),
                new XElement(W + "left", new XAttribute(W + "w", "80"), new XAttribute(W + "type", "dxa")),
                new XElement(W + "right", new XAttribute(W + "w", "80"), new XAttribute(W + "type", "dxa"))));
        if (!string.IsNullOrWhiteSpace(shadeHex))
            tcPr.Add(new XElement(W + "shd", new XAttribute(W + "val", "clear"), new XAttribute(W + "fill", shadeHex)));

        var tc = new XElement(W + "tc", tcPr);
        foreach (var el in content) tc.Add(el);
        return tc;
    }

    private static XElement MakeBorder(string name, string color = "94A3B8", string sz = "6") =>
        new(W + name, new XAttribute(W + "val", "single"), new XAttribute(W + "sz", sz), new XAttribute(W + "space", "0"), new XAttribute(W + "color", color));

    private static void WriteEntry(ZipArchive zip, string path, string content)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        sw.Write(content);
    }

    /// <summary>محاسبه ابعاد لوگوی سازمانی در واحد EMU با حفظ نسبت تصویر اصلی</summary>
    private static (long CxEmu, long CyEmu) ComputeLogoEmu(string? logoPath, int targetWidthMm)
    {
        int wMm = targetWidthMm is >= 12 and <= 45 ? targetWidthMm : 24;
        long cx = wMm * 36000L;
        long cy = cx;
        try
        {
            if (!string.IsNullOrWhiteSpace(logoPath) && File.Exists(logoPath))
            {
                var bytes = File.ReadAllBytes(logoPath);
                if (TryReadImageDimensions(bytes, out int pw, out int ph) && pw > 0 && ph > 0)
                {
                    double ratio = (double)ph / pw;
                    cy = (long)Math.Clamp(cx * ratio, 360000L, 1450000L);
                }
            }
        }
        catch { }
        return (cx, cy);
    }

    private static bool TryReadImageDimensions(byte[] data, out int width, out int height)
    {
        width = height = 0;
        if (data == null || data.Length < 24) return false;
        if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            width = (data[16] << 24) | (data[17] << 16) | (data[18] << 8) | data[19];
            height = (data[20] << 24) | (data[21] << 16) | (data[22] << 8) | data[23];
            return width > 0 && height > 0;
        }
        if (data[0] == 0xFF && data[1] == 0xD8)
        {
            int i = 2;
            while (i + 9 < data.Length)
            {
                if (data[i] != 0xFF) { i++; continue; }
                byte m = data[i + 1];
                if (m == 0xC0 || m == 0xC2)
                {
                    height = (data[i + 5] << 8) | data[i + 6];
                    width = (data[i + 7] << 8) | data[i + 8];
                    return width > 0 && height > 0;
                }
                int len = (data[i + 2] << 8) | data[i + 3];
                if (len < 2) break;
                i += 2 + len;
            }
        }
        return false;
    }

    /// <summary>آماده‌سازی لوگوی سازمانی و کد QR و تولید سربرگ رسمی قابل فرمت‌بندی برای تمام گزارش‌های Word</summary>
    private static XElement BuildFormalDocxHeader(
        SurveyFeature feature,
        PrintSettings settings,
        string reportTitle,
        string subtitle,
        Func<string, string> Fmt,
        List<(string relId, string fileName, byte[] bytes)> mediaImages)
    {
        string org = string.IsNullOrWhiteSpace(settings.EngineerOrCompany)
            ? "شهرداری بریس — واحد شهرسازی و معماری"
            : settings.EngineerOrCompany.Trim();
        string dateStr = string.IsNullOrWhiteSpace(settings.CustomDateShamsi)
            ? PersianTextHelper.GetTodayShamsi(true)
            : settings.CustomDateShamsi.Trim();
        string lic = string.IsNullOrWhiteSpace(settings.EngineerLicenseNumber)
            ? string.Empty
            : $"  |  شناسه / پروانه: {settings.EngineerLicenseNumber.Trim()}";

        string? logoRelId = null;
        if (!string.IsNullOrWhiteSpace(settings.LogoPath) && File.Exists(settings.LogoPath))
        {
            try
            {
                string ext = Path.GetExtension(settings.LogoPath).ToLowerInvariant();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg") ext = ".png";
                logoRelId = $"rId{mediaImages.Count + 10}";
                mediaImages.Add((logoRelId, $"logo{ext}", File.ReadAllBytes(settings.LogoPath)));
            }
            catch { logoRelId = null; }
        }

        string? qrRelId = null;
        if (settings.ShowQrCode && feature.Points.Count > 0)
        {
            try
            {
                double cLat = feature.Points.Average(p => p.Latitude);
                double cLon = feature.Points.Average(p => p.Longitude);
                string url = $"https://maps.google.com/?q={cLat.ToString("F6", CultureInfo.InvariantCulture)},{cLon.ToString("F6", CultureInfo.InvariantCulture)}";
                var qrBytes = QrCodeGeneratorService.RenderQrPngBytes(url, 160);
                if (qrBytes != null && qrBytes.Length > 0)
                {
                    qrRelId = $"rId{mediaImages.Count + 10}";
                    mediaImages.Add((qrRelId, "qr.png", qrBytes));
                }
            }
            catch { qrRelId = null; }
        }

        var (logoCx, logoCy) = ComputeLogoEmu(settings.LogoPath, settings.ReportLogoWidthMm);
        string pos = string.IsNullOrWhiteSpace(settings.ReportLogoPosition) ? "Right" : settings.ReportLogoPosition.Trim();

        var centerLines = new List<XElement>
        {
            MakeParagraph(Fmt(org), bold: true, fontSizeHalfPt: 26, colorHex: "0F172A", align: "center", afterSpacing: 20),
            MakeParagraph(Fmt(reportTitle), bold: true, fontSizeHalfPt: 22, colorHex: "1E3A5F", align: "center", afterSpacing: 20),
            MakeParagraph(Fmt($"{subtitle}  |  تاریخ صدور: {dateStr}{lic}"), bold: false, fontSizeHalfPt: 17, colorHex: "475569", align: "center", afterSpacing: 0)
        };

        if (string.Equals(pos, "Center", StringComparison.OrdinalIgnoreCase))
        {
            var stack = new List<XElement>();
            if (logoRelId != null)
                stack.Add(MakeImageParagraph(logoRelId, 1, logoCx, logoCy, "center"));
            stack.AddRange(centerLines);

            return new XElement(W + "tbl",
                new XElement(W + "tblPr",
                    new XElement(W + "tblW", new XAttribute(W + "w", "5000"), new XAttribute(W + "type", "pct")),
                    new XElement(W + "bidiVisual"),
                    new XElement(W + "tblBorders",
                        MakeBorder("top", "1E3A5F", "10"), MakeBorder("bottom", "1E3A5F", "10"),
                        MakeBorder("left", "CBD5E1", "4"), MakeBorder("right", "CBD5E1", "4"))),
                new XElement(W + "tr",
                    MakeRichCell(stack, widthPct: 5000, shadeHex: "F8FAFC", vAlign: "center")));
        }

        var logoCell = new List<XElement>();
        if (logoRelId != null)
            logoCell.Add(MakeImageParagraph(logoRelId, 1, logoCx, logoCy, "center"));
        else
            logoCell.Add(MakeParagraph(" ", false, 14, "64748B", "center", afterSpacing: 0));

        var qrCell = new List<XElement>();
        if (qrRelId != null)
        {
            qrCell.Add(MakeImageParagraph(qrRelId, 2, 680000, 680000, "center"));
            qrCell.Add(MakeParagraph(Fmt("مسیریابی ملک"), false, 13, "475569", "center", afterSpacing: 0));
        }
        else
        {
            qrCell.Add(MakeParagraph(Fmt($"تاریخ: {dateStr}"), false, 15, "475569", "center", afterSpacing: 0));
        }

        bool logoLeft = string.Equals(pos, "Left", StringComparison.OrdinalIgnoreCase);
        var firstCol = logoLeft ? qrCell : logoCell;
        var lastCol = logoLeft ? logoCell : qrCell;

        return new XElement(W + "tbl",
            new XElement(W + "tblPr",
                new XElement(W + "tblW", new XAttribute(W + "w", "5000"), new XAttribute(W + "type", "pct")),
                new XElement(W + "bidiVisual"),
                new XElement(W + "tblBorders",
                    MakeBorder("top", "1E3A5F", "10"), MakeBorder("bottom", "1E3A5F", "10"),
                    MakeBorder("left", "CBD5E1", "4"), MakeBorder("right", "CBD5E1", "4"))),
            new XElement(W + "tr",
                MakeRichCell(firstCol, widthPct: 950, shadeHex: "F8FAFC", vAlign: "center"),
                MakeRichCell(centerLines, widthPct: 3100, shadeHex: "F8FAFC", vAlign: "center"),
                MakeRichCell(lastCol, widthPct: 950, shadeHex: "F8FAFC", vAlign: "center")));
    }

    /// <summary>ساخت جدول رسمی امضاکنندگان سفارشی (عنوان سمت + نام امضاکننده + محل مهر و امضا)</summary>
    private static XElement BuildCustomSignatureTable(PrintSettings settings, Func<string, string> Fmt)
    {
        var signers = new (string Title, string Name)[]
        {
            (string.IsNullOrWhiteSpace(settings.SignatureTitle1) ? "نقشه‌بردار / کارشناس فنی" : settings.SignatureTitle1.Trim(), settings.SignatureName1?.Trim() ?? string.Empty),
            (string.IsNullOrWhiteSpace(settings.SignatureTitle2) ? "مسئول واحد شهرسازی" : settings.SignatureTitle2.Trim(), settings.SignatureName2?.Trim() ?? string.Empty),
            (string.IsNullOrWhiteSpace(settings.SignatureTitle3) ? "شهردار / مدیر مجموعه" : settings.SignatureTitle3.Trim(), settings.SignatureName3?.Trim() ?? string.Empty)
        }.Where(s => !string.IsNullOrWhiteSpace(s.Title) || !string.IsNullOrWhiteSpace(s.Name)).ToList();

        if (signers.Count == 0)
            signers.Add(("کارشناس فنی", string.Empty));

        int colW = 5000 / signers.Count;
        var rowTitles = new XElement(W + "tr");
        var rowSpaces = new XElement(W + "tr");

        foreach (var s in signers)
        {
            rowTitles.Add(MakeRichCell(
                new[] { MakeParagraph(Fmt(s.Title), bold: true, fontSizeHalfPt: 20, colorHex: "1E3A5F", align: "center", afterSpacing: 0) },
                widthPct: colW, shadeHex: "F1F5F9", vAlign: "center"));

            var spaceEls = new List<XElement>();
            if (!string.IsNullOrWhiteSpace(s.Name))
                spaceEls.Add(MakeParagraph(Fmt(s.Name), bold: true, fontSizeHalfPt: 19, colorHex: "0F172A", align: "center", afterSpacing: 160));
            else
                spaceEls.Add(MakeParagraph(" ", bold: false, fontSizeHalfPt: 18, colorHex: "0F172A", align: "center", afterSpacing: 220));
            spaceEls.Add(MakeParagraph(Fmt("مهر و امضاء"), bold: false, fontSizeHalfPt: 16, colorHex: "64748B", align: "center", afterSpacing: 20));

            rowSpaces.Add(MakeRichCell(spaceEls, widthPct: colW, shadeHex: "FFFFFF", vAlign: "center"));
        }

        return new XElement(W + "tbl",
            new XElement(W + "tblPr",
                new XElement(W + "tblW", new XAttribute(W + "w", "5000"), new XAttribute(W + "type", "pct")),
                new XElement(W + "bidiVisual"),
                new XElement(W + "tblBorders",
                    MakeBorder("top", "94A3B8", "6"), MakeBorder("left", "94A3B8", "6"),
                    MakeBorder("bottom", "94A3B8", "6"), MakeBorder("right", "94A3B8", "6"),
                    MakeBorder("insideH", "CBD5E1", "4"), MakeBorder("insideV", "CBD5E1", "4"))),
            rowTitles,
            rowSpaces);
    }

    /// <summary>استخراج خودکار حدود اربعه (شمال، جنوب، شرق، غرب) و عرض معبر برای درج در گزارش‌های رسمی</summary>
    private static (string North, string South, string East, string West, double StreetWidth) ResolveAutoLegalContext(
        SurveyFeature feature, CadRenderModel? cadModel, IReadOnlyList<SurveyFeature>? allFeatures, bool useGround = true)
    {
        var rep = V19EngineeringService.GenerateLegalBoundariesReport(feature, allFeatures ?? Array.Empty<SurveyFeature>(), cadModel, useGround);
        string SideDesc(string dir)
        {
            var s = rep.Sides.FirstOrDefault(x => x.DirectionName == dir);
            if (s == null || s.TotalLengthMeters <= 0.01) return "—";
            string wStr = s.EstimatedStreetWidthMeters.HasValue ? $" (عرض تقریبی {s.EstimatedStreetWidthMeters.Value:N1} متر)" : string.Empty;
            return $"به طول {s.TotalLengthMeters:N2} متر محدود به {s.NeighborDescription}{wStr}";
        }
        return (SideDesc("شمال"), SideDesc("جنوب"), SideDesc("شرق"), SideDesc("غرب"), rep.MaxDetectedStreetWidthMeters ?? 0.0);
    }

    /// <summary>
    /// ۱. صدور فرم رسمی «دستور تهیه نقشه (دستور نقشه)» در قالب Word (.docx) راست‌به‌چپ با لوگو، QR، حدود اربعه و امضاهای سفارشی
    /// </summary>
    public static void ExportDastoorNaghsheDocx(
        string filePath,
        SurveyFeature feature,
        PrintSettings settings, bool persianDigits,
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyFeature>? allFeatures = null)
    {
        _activeFont = string.IsNullOrWhiteSpace(settings.ReportFontName) ? "B Nazanin" : settings.ReportFontName.Trim();
        string Fmt(string s) => persianDigits ? PersianTextHelper.ToPersianDigits(s) : s;
        var mediaImages = new List<(string relId, string fileName, byte[] bytes)>();

        double area = settings.UseGroundArea ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters;
        double ded = Math.Min(area, feature.ReformAreaSqMeters);
        double net = Math.Max(0, area - ded);
        double dedPct = area > 0.01 ? (ded / area) * 100.0 : 0.0;
        var (north, south, east, west, streetW) = ResolveAutoLegalContext(feature, cadModel, allFeatures);
        var analysis = GeometryAnalysisService.AnalyzeParcelContext(feature, allFeatures ?? Array.Empty<SurveyFeature>(), cadModel);

        string landUse = string.IsNullOrWhiteSpace(feature.LandUse) ? "مسکونی (بر اساس طرح تفصیلی)" : feature.LandUse;
        int maxFloors = streetW >= 12 ? 4 : (streetW >= 8 ? 3 : 2);
        int occupancyPct = landUse.Contains("تجاری") ? 80 : 60;
        double maxBuildArea = net * (occupancyPct / 100.0) * maxFloors;

        var body = new XElement(W + "body");
        body.Add(BuildFormalDocxHeader(
            feature, settings,
            "برگه رسمی دستور تهیه نقشه (دستور نقشه معماری و شهرسازی)",
            $"شماره پرونده / پلاک: {(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? feature.Name : feature.ParcelNumber)}",
            Fmt, mediaImages));
        body.Add(MakeSpacer(70));

        body.Add(MakeSectionHeader(Fmt("۱. مشخصات ثبتی، مالکیتی و موقعیت ملک")));
        body.Add(MakeTable(null, new List<string[]>
        {
            new[] { Fmt("نام مالک / متقاضی"), Fmt(feature.EffectiveOwnerName), Fmt("شماره پلاک ثبتی"), Fmt(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "—" : feature.ParcelNumber) },
            new[] { Fmt("کد محدوده / نوسازی"), Fmt(feature.Name), Fmt("شماره تماس"), Fmt(string.IsNullOrWhiteSpace(feature.PhoneNumber) ? "—" : feature.PhoneNumber) },
            new[] { Fmt("کاربری مصوب"), Fmt(landUse), Fmt("عرض معبر مجاور"), Fmt(streetW > 0 ? $"{streetW:N1} متر" : "مطابق طرح تفصیلی") },
            new[] { Fmt("نشانی دقیق ملک"), Fmt(string.IsNullOrWhiteSpace(feature.Address) ? "—" : feature.Address), Fmt("محیط کل ملک"), Fmt($"{feature.Metrics.GroundPerimeterMeters:N2} متر") }
        }, compact: true));
        body.Add(MakeSpacer(60));

        body.Add(MakeSectionHeader(Fmt("۲. حدود اربعه و ابعاد ملک")));
        body.Add(MakeTable(new[] { Fmt("جهت"), Fmt("شرح حد و مجاورین") }, new List<string[]>
        {
            new[] { Fmt("شمالاً"), Fmt(north) },
            new[] { Fmt("جنوباً"), Fmt(south) },
            new[] { Fmt("شرقاً"), Fmt(east) },
            new[] { Fmt("غرباً"), Fmt(west) }
        }, compact: true));
        body.Add(MakeSpacer(60));

        body.Add(MakeSectionHeader(Fmt("۳. وضعیت مساحت، اصلاحی معبر و ضوابط ساختمانی")));
        body.Add(MakeTable(
            new[] { Fmt("مساحت وضع موجود"), Fmt("کسری اصلاحی معبر"), Fmt("درصد اصلاحی"), Fmt("مساحت خالص بلامانع") },
            new List<string[]>
            {
                new[] { Fmt($"{area:N2} مترمربع"), Fmt($"{ded:N2} مترمربع"), Fmt($"{dedPct:N1}٪"), Fmt($"{net:N2} مترمربع") }
            }, compact: true));
        body.Add(MakeSpacer(40));

        body.Add(MakeTable(
            new[] { Fmt("سطح اشغال مجاز"), Fmt("تعداد طبقات مجاز"), Fmt("حداکثر زیربنای کل تقریبی"), Fmt("الزام تامین پارکینگ") },
            new List<string[]>
            {
                new[] { Fmt($"{occupancyPct}٪"), Fmt($"{maxFloors} طبقه روی پیلوت / همکف"), Fmt($"{maxBuildArea:N1} مترمربع"), Fmt("مطابق ضوابط طرح تفصیلی و مبحث ۴") }
            }, compact: true));
        body.Add(MakeSpacer(60));

        if (feature.Points.Count > 0)
        {
            body.Add(MakeSectionHeader(Fmt("۴. خلاصه مختصات UTM گوشه‌های ملک")));
            var ptRows = feature.Points.Select(pt => new[]
            {
                Fmt(pt.Label),
                Fmt(pt.Easting.ToString("F3", CultureInfo.InvariantCulture)),
                Fmt(pt.Northing.ToString("F3", CultureInfo.InvariantCulture)),
                Fmt($"Zone {pt.UtmZone}{(pt.IsNorthernHemisphere ? "N" : "S")}")
            }).ToList();
            body.Add(MakeTable(new[] { Fmt("گوشه"), "X (Easting)", "Y (Northing)", Fmt("زون UTM") }, ptRows, compact: true));
            body.Add(MakeSpacer(60));
        }

        body.Add(MakeSectionHeader(Fmt("۵. شرایط، تعهدات و ملاحظات فنی")));
        body.Add(MakeParagraph(Fmt("• اعتبار این برگه صرفاً جهت تهیه نقشه‌های معماری و سازه توسط مهندسان طراح ذی‌صلاح بوده و به‌منزله مجوز شروع عملیات ساختمانی نمی‌باشد."), false, 19, "1E293B", "right", 35));
        body.Add(MakeParagraph(Fmt("• رعایت دقیق بر و کف، پخ معابر، عقب‌نشینی طرح تفصیلی و مقررات ملی ساختمان در طراحی الزامی است."), false, 19, "1E293B", "right", 35));
        string autoDesc = GeometryAnalysisService.BuildAutoParcelDescription(analysis, persianDigits);
        if (!string.IsNullOrWhiteSpace(autoDesc))
            body.Add(MakeParagraph(Fmt($"• تحلیل موقعیت: {autoDesc.Replace("\r\n", " — ").Replace("\n", " — ")}"), false, 18, "334155", "right", 35));
        if (!string.IsNullOrWhiteSpace(feature.Notes))
            body.Add(MakeParagraph(Fmt($"• توضیحات کارشناس: {feature.Notes}"), false, 19, "0F172A", "right", 45));
        body.Add(MakeSpacer(70));

        if (settings.ShowSignatureBlock)
            body.Add(BuildCustomSignatureTable(settings, Fmt));

        SaveDocxWithMedia(filePath, body, mediaImages);
    }

    /// <summary>
    /// ۲. صدور فرم رسمی «گزارش بازدید کارشناس و بر و کف» در قالب Word (.docx) راست‌به‌چپ با لوگو، QR، چک‌لیست میدانی و امضاهای سفارشی
    /// </summary>
    public static void ExportInspectionFormDocx(
        string filePath,
        SurveyFeature feature,
        PrintSettings settings, bool persianDigits,
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyFeature>? allFeatures = null)
    {
        _activeFont = string.IsNullOrWhiteSpace(settings.ReportFontName) ? "B Nazanin" : settings.ReportFontName.Trim();
        string Fmt(string s) => persianDigits ? PersianTextHelper.ToPersianDigits(s) : s;
        var mediaImages = new List<(string relId, string fileName, byte[] bytes)>();

        double area = settings.UseGroundArea ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters;
        var (north, south, east, west, streetW) = ResolveAutoLegalContext(feature, cadModel, allFeatures);
        var analysis = GeometryAnalysisService.AnalyzeParcelContext(feature, allFeatures ?? Array.Empty<SurveyFeature>(), cadModel);

        var body = new XElement(W + "body");
        body.Add(BuildFormalDocxHeader(
            feature, settings,
            "فرم رسمی گزارش بازدید میدانی کارشناس و تعیین بر و کف",
            $"کد محدوده: {feature.Name}  |  مالک: {feature.EffectiveOwnerName}",
            Fmt, mediaImages));
        body.Add(MakeSpacer(70));

        body.Add(MakeSectionHeader(Fmt("۱. اطلاعات پایه ملک و بازدید میدانی")));
        body.Add(MakeTable(null, new List<string[]>
        {
            new[] { Fmt("نام مالک / متقاضی"), Fmt(feature.EffectiveOwnerName), Fmt("شماره پلاک ثبتی"), Fmt(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "—" : feature.ParcelNumber) },
            new[] { Fmt("مساحت برداشت‌شده"), Fmt($"{area:N2} مترمربع"), Fmt("محیط کل"), Fmt($"{feature.Metrics.GroundPerimeterMeters:N2} متر") },
            new[] { Fmt("کاربری فعلی / مصوب"), Fmt(string.IsNullOrWhiteSpace(feature.LandUse) ? "—" : feature.LandUse), Fmt("عرض معبر برداشت‌شده"), Fmt(streetW > 0 ? $"{streetW:N1} متر" : "نیاز به برداشت میدانی") },
            new[] { Fmt("کسری اصلاحی معبر"), Fmt(feature.ReformAreaSqMeters > 0.01 ? $"{feature.ReformAreaSqMeters:N2} مترمربع" : "ندارد / صفر"), Fmt("نشانی"), Fmt(string.IsNullOrWhiteSpace(feature.Address) ? "—" : feature.Address) }
        }, compact: true));
        body.Add(MakeSpacer(60));

        body.Add(MakeSectionHeader(Fmt("۲. حدود اربعه و مجاورین")));
        body.Add(MakeTable(new[] { Fmt("جهت"), Fmt("وضعیت همجواری و حدود") }, new List<string[]>
        {
            new[] { Fmt("شمالاً"), Fmt(north) },
            new[] { Fmt("جنوباً"), Fmt(south) },
            new[] { Fmt("شرقاً"), Fmt(east) },
            new[] { Fmt("غرباً"), Fmt(west) }
        }, compact: true));
        body.Add(MakeSpacer(60));

        if (feature.Metrics.Edges.Count > 0)
        {
            body.Add(MakeSectionHeader(Fmt("۳. جدول ابعاد اضلاع و آزیموت")));
            var edgeRows = feature.Metrics.Edges.Select(e => new[]
            {
                Fmt(e.EdgeName),
                Fmt($"{e.GroundLengthMeters:N2} متر"),
                Fmt($"{e.PlanarLengthMeters:N2} متر"),
                Fmt($"{e.AzimuthDegrees:F1}°")
            }).ToList();
            body.Add(MakeTable(new[] { Fmt("ضلع"), Fmt("طول واقعی زمین"), Fmt("طول مسطح"), Fmt("آزیموت") }, edgeRows, compact: true));
            body.Add(MakeSpacer(60));
        }

        body.Add(MakeSectionHeader(Fmt("۴. چک‌لیست کنترل میدانی و بر و کف")));
        body.Add(MakeTable(new[] { Fmt("ردیف"), Fmt("موضوع بررسی میدانی"), Fmt("وضعیت / مشاهده کارشناس") }, new List<string[]>
        {
            new[] { Fmt("۱"), Fmt("وضعیت فعلی زمین (بایر / دیوارکشی / دارای بنا / تخریبی)"), Fmt("□ بایر   □ دیوارکشی   □ دارای بنا   □ سایر: ...............") },
            new[] { Fmt("۲"), Fmt("انطباق ابعاد وضع موجود با نقشه UTM و طرح تفصیلی"), Fmt("□ منطبق   □ دارای مغایرت به شرح زیر") },
            new[] { Fmt("۳"), Fmt("تداخل با طرح تعریض معبر و عقب‌نشینی"), Fmt(feature.ReformAreaSqMeters > 0.01 ? $"دارای {feature.ReformAreaSqMeters:N2} مترمربع اصلاحی" : "□ ندارد   □ دارد (به میزان ......... متر)") },
            new[] { Fmt("۴"), Fmt("وضعیت همجواری و نبود تعارض با پلاک‌های مجاور"), Fmt("□ بلامعارض   □ دارای تداخل / نیاز به بررسی ثبتی") },
            new[] { Fmt("۵"), Fmt("کد ارتفاعی کف تمام‌شده نسبت به آکس معبر مجاور"), Fmt("............. سانتی‌متر (بالاتر / پایین‌تر از معبر)") }
        }, compact: true));
        body.Add(MakeSpacer(60));

        body.Add(MakeSectionHeader(Fmt("۵. نظریه و گزارش تکمیلی کارشناس بازدیدکننده")));
        string autoDesc = GeometryAnalysisService.BuildAutoParcelDescription(analysis, persianDigits);
        string expertText = string.Join("\n", new[] { autoDesc, feature.Notes }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var expertParas = new List<XElement>();
        if (!string.IsNullOrWhiteSpace(expertText))
        {
            foreach (var line in expertText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                expertParas.Add(MakeParagraph(Fmt(line), false, 19, "0F172A", "right", 35));
        }
        else
        {
            expertParas.Add(MakeParagraph(" ", false, 19, "0F172A", "right", 140));
            expertParas.Add(MakeParagraph(" ", false, 19, "0F172A", "right", 140));
        }
        body.Add(new XElement(W + "tbl",
            new XElement(W + "tblPr",
                new XElement(W + "tblW", new XAttribute(W + "w", "5000"), new XAttribute(W + "type", "pct")),
                new XElement(W + "bidiVisual"),
                new XElement(W + "tblBorders",
                    MakeBorder("top", "94A3B8", "6"), MakeBorder("bottom", "94A3B8", "6"),
                    MakeBorder("left", "94A3B8", "6"), MakeBorder("right", "94A3B8", "6"))),
            new XElement(W + "tr", MakeRichCell(expertParas, 5000, "FFFFFF", "top"))));
        body.Add(MakeSpacer(70));

        if (settings.ShowSignatureBlock)
            body.Add(BuildCustomSignatureTable(settings, Fmt));

        SaveDocxWithMedia(filePath, body, mediaImages);
    }

    /// <summary>
    /// ۳. صدور فرم رسمی «پاسخ استعلام کاربری و وضعیت تعریض» در قالب Word (.docx) راست‌به‌چپ با لوگو، QR، جدول کسری اصلاحی و امضاهای سفارشی
    /// </summary>
    public static void ExportLandUseInquiryDocx(
        string filePath,
        SurveyFeature feature,
        PrintSettings settings, bool persianDigits,
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyFeature>? allFeatures = null)
    {
        _activeFont = string.IsNullOrWhiteSpace(settings.ReportFontName) ? "B Nazanin" : settings.ReportFontName.Trim();
        string Fmt(string s) => persianDigits ? PersianTextHelper.ToPersianDigits(s) : s;
        var mediaImages = new List<(string relId, string fileName, byte[] bytes)>();

        double gross = settings.UseGroundArea ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters;
        double ded = Math.Min(gross, feature.ReformAreaSqMeters);
        double net = Math.Max(0, gross - ded);
        double dedPct = gross > 0.01 ? (ded / gross) * 100.0 : 0.0;
        var (north, south, east, west, streetW) = ResolveAutoLegalContext(feature, cadModel, allFeatures);
        var analysis = GeometryAnalysisService.AnalyzeParcelContext(feature, allFeatures ?? Array.Empty<SurveyFeature>(), cadModel);

        string landUse = string.IsNullOrWhiteSpace(feature.LandUse) ? "مسکونی (بر اساس طرح تفصیلی مصوب)" : feature.LandUse;
        string statusText = ded > 0.01
            ? $"ملک دارای {ded:N2} مترمربع ({dedPct:N1}٪) قرارگیری در طرح تعریض / اصلاحی معبر بوده و مساحت خالص بلامانع پس از کسر اصلاحی برابر {net:N2} مترمربع می‌باشد."
            : $"ملک فاقد تداخل با طرح تعریض معبر بوده و کل مساحت {gross:N2} مترمربع بلامانع تشخیص داده شد.";

        var body = new XElement(W + "body");
        body.Add(BuildFormalDocxHeader(
            feature, settings,
            "پاسخ رسمی استعلام کاربری، وضعیت طرح تفصیلی و تعریض معبر",
            $"شماره پلاک / پرونده: {(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? feature.Name : feature.ParcelNumber)}",
            Fmt, mediaImages));
        body.Add(MakeSpacer(70));

        body.Add(MakeParagraph(Fmt("با سلام و احترام؛"), true, 21, "0F172A", "right", 40));
        body.Add(MakeParagraph(
            Fmt($"عطف به درخواست / استعلام واصله در خصوص ملک متعلق به جناب/سرکار «{feature.EffectiveOwnerName}» به شماره پلاک/کد «{(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? feature.Name : feature.ParcelNumber)}»، پس از انطباق نقشه UTM ارائه شده با نقشه‌های مصوب طرح تفصیلی و بازدید فنی، وضعیت کاربری و تعریض ملک به شرح جداول زیر اعلام می‌گردد:"),
            false, 20, "1E293B", "right", 70));

        body.Add(MakeSectionHeader(Fmt("۱. مشخصات ملک و کاربری مصوب طرح تفصیلی")));
        body.Add(MakeTable(null, new List<string[]>
        {
            new[] { Fmt("نام مالک / متقاضی"), Fmt(feature.EffectiveOwnerName), Fmt("شماره پلاک ثبتی"), Fmt(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "—" : feature.ParcelNumber) },
            new[] { Fmt("کاربری مصوب"), Fmt(landUse), Fmt("عرض معبر مجاور"), Fmt(streetW > 0 ? $"{streetW:N1} متر" : "مطابق طرح تفصیلی") },
            new[] { Fmt("کد محدوده / پرونده"), Fmt(feature.Name), Fmt("وضعیت پرونده"), Fmt(string.IsNullOrWhiteSpace(feature.CaseStatus) ? "در حال بررسی" : feature.CaseStatus) },
            new[] { Fmt("نشانی ملک"), Fmt(string.IsNullOrWhiteSpace(feature.Address) ? "—" : feature.Address), Fmt("محیط ملک"), Fmt($"{feature.Metrics.GroundPerimeterMeters:N2} متر") }
        }, compact: true));
        body.Add(MakeSpacer(60));

        body.Add(MakeSectionHeader(Fmt("۲. جدول وضعیت مساحت و میزان قرارگیری در طرح تعریض معبر")));
        body.Add(MakeTable(
            new[] { Fmt("مساحت کل وضع موجود"), Fmt("مساحت در مسیر تعریض (اصلاحی)"), Fmt("درصد کسری اصلاحی"), Fmt("مساحت خالص باقی‌مانده") },
            new List<string[]>
            {
                new[] { Fmt($"{gross:N2} مترمربع"), Fmt($"{ded:N2} مترمربع"), Fmt($"{dedPct:N1}٪"), Fmt($"{net:N2} مترمربع") }
            }, compact: true));
        body.Add(MakeSpacer(50));

        body.Add(MakeParagraph(Fmt($"نتیجه بررسی طرح تعریض: {statusText}"), true, 20, ded > 0.01 ? "B45309" : "047857", "right", 60));

        body.Add(MakeSectionHeader(Fmt("۳. حدود اربعه ملک بر اساس برداشت UTM")));
        body.Add(MakeTable(new[] { Fmt("جهت"), Fmt("شرح حد") }, new List<string[]>
        {
            new[] { Fmt("شمالاً"), Fmt(north) },
            new[] { Fmt("جنوباً"), Fmt(south) },
            new[] { Fmt("شرقاً"), Fmt(east) },
            new[] { Fmt("غرباً"), Fmt(west) }
        }, compact: true));
        body.Add(MakeSpacer(60));

        body.Add(MakeSectionHeader(Fmt("۴. ملاحظات حقوقی و فنی")));
        body.Add(MakeParagraph(Fmt("• این پاسخ استعلام صرفاً ناظر بر انطباق فنی نقشه UTM با کاربری طرح تفصیلی و خطوط تعریض معابر بوده و هیچ‌گونه حق مالکیتی ایجاد یا نفی نمی‌نماید."), false, 19, "1E293B", "right", 35));
        body.Add(MakeParagraph(Fmt("• هرگونه ساخت‌وساز، تفکیک یا تغییر کاربری منوط به طی مراحل قانونی، رعایت اصلاحی معبر و اخذ پروانه معتبر از شهرداری است."), false, 19, "1E293B", "right", 35));
        string autoDesc = GeometryAnalysisService.BuildAutoParcelDescription(analysis, persianDigits);
        if (!string.IsNullOrWhiteSpace(autoDesc))
            body.Add(MakeParagraph(Fmt($"• تحلیل فنی تکمیلی: {autoDesc.Replace("\r\n", " — ").Replace("\n", " — ")}"), false, 18, "334155", "right", 35));
        if (!string.IsNullOrWhiteSpace(feature.Notes))
            body.Add(MakeParagraph(Fmt($"• توضیحات تکمیلی: {feature.Notes}"), false, 19, "0F172A", "right", 45));
        body.Add(MakeSpacer(70));

        if (settings.ShowSignatureBlock)
            body.Add(BuildCustomSignatureTable(settings, Fmt));

        SaveDocxWithMedia(filePath, body, mediaImages);
    }

    private static void SaveDocxWithMedia(string filePath, XElement body, List<(string relId, string fileName, byte[] bytes)> mediaImages)
    {
        if (File.Exists(filePath)) File.Delete(filePath);

        body.Add(new XElement(W + "sectPr",
            new XElement(W + "pgSz", new XAttribute(W + "w", "11906"), new XAttribute(W + "h", "16838")),
            new XElement(W + "pgMar",
                new XAttribute(W + "top", "720"), new XAttribute(W + "right", "720"),
                new XAttribute(W + "bottom", "720"), new XAttribute(W + "left", "720")),
            new XElement(W + "pgBorders",
                new XAttribute(W + "offsetFrom", "page"),
                new XElement(W + "top", new XAttribute(W + "val", "double"), new XAttribute(W + "sz", "6"), new XAttribute(W + "space", "18"), new XAttribute(W + "color", "1E3A5F")),
                new XElement(W + "left", new XAttribute(W + "val", "double"), new XAttribute(W + "sz", "6"), new XAttribute(W + "space", "18"), new XAttribute(W + "color", "1E3A5F")),
                new XElement(W + "bottom", new XAttribute(W + "val", "double"), new XAttribute(W + "sz", "6"), new XAttribute(W + "space", "18"), new XAttribute(W + "color", "1E3A5F")),
                new XElement(W + "right", new XAttribute(W + "val", "double"), new XAttribute(W + "sz", "6"), new XAttribute(W + "space", "18"), new XAttribute(W + "color", "1E3A5F"))),
            new XElement(W + "bidi")));

        var docXml = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(W + "document",
                new XAttribute(XNamespace.Xmlns + "w", W),
                new XAttribute(XNamespace.Xmlns + "r", R),
                new XAttribute(XNamespace.Xmlns + "wp", Wp),
                new XAttribute(XNamespace.Xmlns + "a", A),
                new XAttribute(XNamespace.Xmlns + "pic", Pic),
                body));

        using var zip = ZipFile.Open(filePath, ZipArchiveMode.Create);
        WriteEntry(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Default Extension=\"png\" ContentType=\"image/png\"/>" +
            "<Default Extension=\"jpg\" ContentType=\"image/jpeg\"/>" +
            "<Default Extension=\"jpeg\" ContentType=\"image/jpeg\"/>" +
            "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
            "</Types>");
        WriteEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
            "</Relationships>");

        var docRels = new StringBuilder();
        docRels.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        docRels.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        foreach (var img in mediaImages)
        {
            docRels.Append($"<Relationship Id=\"{img.relId}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/{img.fileName}\"/>");
            var entry = zip.CreateEntry($"word/media/{img.fileName}", CompressionLevel.Optimal);
            using var s = entry.Open();
            s.Write(img.bytes, 0, img.bytes.Length);
        }
        docRels.Append("</Relationships>");
        WriteEntry(zip, "word/_rels/document.xml.rels", docRels.ToString());
        WriteEntry(zip, "word/document.xml", docXml.ToString(SaveOptions.DisableFormatting));
    }
}
