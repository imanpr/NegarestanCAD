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

    private const string DefaultFont = "B Nazanin";

    public static void ExportOfficialWordReport(
        string docxPath,
        SurveyFeature feature,
        PrintSettings settings,
        bool useGround,
        bool persianDigits,
        IReadOnlyList<SurveyFeature>? allFeatures = null,
        CadRenderModel? cadModel = null)
    {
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
                        ? new[] { MakeImageParagraph(logoRelId, 1, 560000, 560000, "center") }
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

        // ۶. ردیف امضاها
        if (settings.ShowSignatureBlock)
        {
            var sigRows = new List<string[]>
            {
                new[]
                {
                    Fmt(string.IsNullOrWhiteSpace(settings.SignatureTitle1) ? "نقشه‌بردار / کارشناس فنی" : settings.SignatureTitle1),
                    Fmt(string.IsNullOrWhiteSpace(settings.SignatureTitle2) ? "مسئول واحد شهرسازی" : settings.SignatureTitle2),
                    Fmt(string.IsNullOrWhiteSpace(settings.SignatureTitle3) ? "شهردار / مدیر مجموعه" : settings.SignatureTitle3)
                },
                new[] { "نام، امضاء و مهر", "نام، امضاء و مهر", "نام، امضاء و مهر" }
            };
            body.Add(MakeTable(null, sigRows, compact: true));
        }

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
                new XAttribute(W + "ascii", DefaultFont),
                new XAttribute(W + "hAnsi", DefaultFont),
                new XAttribute(W + "cs", DefaultFont)),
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

    /// <summary>
    /// صدور فرم رسمی «دستور تهیه نقشه (دستور نقشه)» در قالب Word (.docx) راست‌به‌چپ
    /// </summary>
    public static void ExportDastoorNaghsheDocx(
        string filePath,
        SurveyFeature feature,
        PrintSettings settings, bool persianDigits,
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyFeature>? allFeatures = null)
    {
        bool persian = persianDigits;
        string Fmt(string s) => persian ? PersianTextHelper.ToPersianDigits(s) : s;
        string org = string.IsNullOrWhiteSpace(settings.EngineerOrCompany) ? "شهرداری بریس — واحد شهرسازی و معماری" : settings.EngineerOrCompany;
        string dateStr = PersianTextHelper.GetTodayShamsi(persian);

        var analysis = GeometryAnalysisService.AnalyzeParcelContext(feature, allFeatures ?? Array.Empty<SurveyFeature>(), cadModel);
        double gross = settings.UseGroundArea ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters;
        double ded = Math.Min(gross, feature.ReformAreaSqMeters);
        double net = Math.Max(0, gross - ded);
        double occPct = feature.AllowedOccupancyPercent > 0 ? feature.AllowedOccupancyPercent : 60.0;
        int floors = feature.AllowedFloors > 0 ? feature.AllowedFloors : 2;
        double maxFootprint = net * occPct / 100.0;
        double maxBuilt = maxFootprint * floors;

        var body = new XElement(W + "body");
        body.Add(MakeParagraph(Fmt(org), true, 28, "1E3A5F", "center", 40));
        body.Add(MakeParagraph("برگه رسمی دستور تهیه نقشه (دستور نقشه ساختمانی)", true, 26, "0F172A", "center", 60));
        body.Add(MakeParagraph(Fmt($"تاریخ صدور: {dateStr}   |   شماره پرونده: {(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "................" : feature.ParcelNumber)}"), false, 20, "475569", "center", 120));

        body.Add(MakeSectionHeader("۱. مشخصات مالک و ملک"));
        body.Add(MakeTable(null, new List<string[]>
        {
            new[] { "نام مالک / متقاضی:", Fmt(feature.EffectiveOwnerName), "پلاک ثبتی / قطعه:", Fmt(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "—" : feature.ParcelNumber) },
            new[] { "کد نوسازی / محله:", Fmt(string.IsNullOrWhiteSpace(feature.GroupName) ? "—" : feature.GroupName), "کاربری مصوب طرح:", Fmt(string.IsNullOrWhiteSpace(feature.LandUse) ? "مسکونی" : feature.LandUse) },
            new[] { "نشانی ملک:", Fmt(string.IsNullOrWhiteSpace(feature.Address) ? "—" : feature.Address), "وضعیت سند / مالکیت:", "☐ سند رسمی  ☐ مستثنیات/شورا  ☐ بنیاد مسکن" }
        }, compact: true));

        body.Add(MakeSectionHeader("۲. مساحت‌ها، اصلاحی معبر و ضوابط تراکم مجاز"));
        body.Add(MakeTable(
            new[] { "مساحت وضع موجود", "کسری اصلاحی معبر", "مساحت خالص بلامانع", "سطح اشغال مجاز", "تعداد طبقات مجاز", "حداکثر زیربنای کل" },
            new List<string[]>
            {
                new[] { Fmt($"{gross:N2} م²"), Fmt($"{ded:N2} م²"), Fmt($"{net:N2} م²"), Fmt($"{occPct:0.#}٪ ({maxFootprint:N1} م²)"), Fmt($"{floors} طبقه"), Fmt($"{maxBuilt:N1} م²") }
            }, compact: true));

        body.Add(MakeSectionHeader("۳. وضعیت معابر، حدود اربعه و تحلیل فنی"));
        string autoDesc = GeometryAnalysisService.BuildAutoParcelDescription(analysis, persian);
        if (!string.IsNullOrWhiteSpace(autoDesc))
        {
            foreach (var line in autoDesc.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                body.Add(MakeParagraph(line, false, 20, "0F172A", "right", 40));
        }
        if (!string.IsNullOrWhiteSpace(feature.Notes))
            body.Add(MakeParagraph(Fmt($"توضیحات تکمیلی: {feature.Notes}"), false, 20, "334155", "right", 60));

        body.Add(MakeSectionHeader("۴. ضوابط اجرایی و امضاهای رسمی"));
        body.Add(MakeParagraph("• رعایت کامل مقررات ملی ساختمان، ضوابط طرح تفصیلی/هادی، تأمین پارکینگ و نورگیر الزامی است.", false, 19, "334155", "right", 40));
        body.Add(MakeParagraph("• این دستور نقشه صرفاً جهت تهیه نقشه‌های معماری و سازه بوده و مجوز شروع عملیات ساختمانی محسوب نمی‌شود.", false, 19, "334155", "right", 100));
        body.Add(MakeTable(
            new[] { "کارشناس شهرسازی / نقشه‌بردار", "مسئول واحد شهرسازی", "شهردار" },
            new List<string[]> { new[] { "\n\nامضا و مهر", "\n\nامضا و مهر", "\n\nامضا و مهر" } },
            compact: false));

        SaveSimpleDocx(filePath, body);
    }

    /// <summary>
    /// صدور فرم رسمی «گزارش بازدید کارشناس و بر و کف» در قالب Word (.docx) راست‌به‌چپ
    /// </summary>
    public static void ExportInspectionFormDocx(
        string filePath,
        SurveyFeature feature,
        PrintSettings settings, bool persianDigits,
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyFeature>? allFeatures = null)
    {
        bool persian = persianDigits;
        string Fmt(string s) => persian ? PersianTextHelper.ToPersianDigits(s) : s;
        string org = string.IsNullOrWhiteSpace(settings.EngineerOrCompany) ? "شهرداری بریس — واحد شهرسازی و کنترل ساختمان" : settings.EngineerOrCompany;
        string dateStr = PersianTextHelper.GetTodayShamsi(persian);

        var analysis = GeometryAnalysisService.AnalyzeParcelContext(feature, allFeatures ?? Array.Empty<SurveyFeature>(), cadModel);
        double gross = settings.UseGroundArea ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters;
        double perim = settings.UseGroundArea ? feature.Metrics.GroundPerimeterMeters : feature.Metrics.PlanarPerimeterMeters;
        double ded = Math.Min(gross, feature.ReformAreaSqMeters);
        double net = Math.Max(0, gross - ded);

        var body = new XElement(W + "body");
        body.Add(MakeParagraph(Fmt(org), true, 28, "1E3A5F", "center", 40));
        body.Add(MakeParagraph("فرم گزارش بازدید کارشناس، وضع موجود و کنترل بر و کف", true, 26, "0F172A", "center", 60));
        body.Add(MakeParagraph(Fmt($"تاریخ بازدید: {dateStr}   |   شماره پرونده: {(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "................" : feature.ParcelNumber)}"), false, 20, "475569", "center", 120));

        body.Add(MakeSectionHeader("۱. اطلاعات مالک و مشخصات برداشت UTM"));
        body.Add(MakeTable(null, new List<string[]>
        {
            new[] { "مالک / متصرف:", Fmt(feature.EffectiveOwnerName), "شماره تماس:", Fmt(string.IsNullOrWhiteSpace(feature.PhoneNumber) ? "—" : feature.PhoneNumber) },
            new[] { "پلاک / قطعه:", Fmt(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "—" : feature.ParcelNumber), "کاربری طرح:", Fmt(string.IsNullOrWhiteSpace(feature.LandUse) ? "—" : feature.LandUse) },
            new[] { "مساحت برداشت‌شده:", Fmt($"{gross:N2} مترمربع"), "محیط کل:", Fmt($"{perim:N2} متر") },
            new[] { "کسری معبر / اصلاحی:", Fmt($"{ded:N2} مترمربع"), "مساحت بلامانع:", Fmt($"{net:N2} مترمربع") }
        }, compact: true));

        body.Add(MakeSectionHeader("۲. وضعیت فعلی عرصه و مدارک مالکیت (تکمیل در محل)"));
        body.Add(MakeParagraph("وضعیت فعلی زمین:   ☐ زمین بایر    ☐ دارای حصارکشی    ☐ دارای بنای قدیم    ☐ در حال احداث    ☐ خلاف ساختمانی (ماده ۱۰۰)", false, 20, "0F172A", "right", 50));
        body.Add(MakeParagraph("مدرک مالکیت:   ☐ سند رسمی شش‌دانگ    ☐ گواهی شورای شهر و تعهد محضری (مستثنیات)    ☐ قرارداد واگذاری بنیاد مسکن    ☐ قولنامه عادی", false, 20, "0F172A", "right", 70));

        body.Add(MakeSectionHeader("۳. تحلیل مکانی، حدود اربعه و سوابق بازدید"));
        string autoDesc = GeometryAnalysisService.BuildAutoParcelDescription(analysis, persian);
        if (!string.IsNullOrWhiteSpace(autoDesc))
        {
            foreach (var line in autoDesc.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                body.Add(MakeParagraph(line, false, 20, "0F172A", "right", 40));
        }
        if (feature.InspectionHistory.Count > 0)
        {
            var histRows = feature.InspectionHistory.Select(h => new[] { Fmt(h.DateShamsi), Fmt(h.Stage), Fmt(h.ViolationSummary), Fmt(h.Notes) }).ToList();
            body.Add(MakeTable(new[] { "تاریخ", "مرحله", "خلاصه وضعیت / تخلف", "توضیحات" }, histRows, compact: true));
        }

        body.Add(MakeSectionHeader("۴. نظریه کارشناس بازدیدکننده و تأیید نهایی"));
        body.Add(MakeParagraph("شرح مشاهدات میدانی و تذکرات فنی: ..................................................................................................................................................", false, 20, "334155", "right", 100));
        body.Add(MakeTable(
            new[] { "امضای مالک / متقاضی", "کارشناس بازدیدکننده", "مسئول واحد شهرسازی" },
            new List<string[]> { new[] { "\n\nامضا و اثر انگشت", "\n\nامضا و مهر", "\n\nامضا و مهر" } },
            compact: false));

        SaveSimpleDocx(filePath, body);
    }


    /// <summary>تولید فرم رسمی Word «پاسخ استعلام کاربری و وضعیت تعریض» (برای دفترخانه، ثبت اسناد، بنیاد مسکن و بانک)</summary>
    public static void ExportLandUseInquiryDocx(
        string filePath,
        SurveyFeature feature,
        PrintSettings settings, bool persianDigits,
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyFeature>? allFeatures = null,
        string? recipientTitle = null)
    {
        bool persian = persianDigits;
        string Fmt(string s) => persian ? PersianTextHelper.ToPersianDigits(s) : s;
        string org = string.IsNullOrWhiteSpace(settings.EngineerOrCompany) ? "شهرداری بریس — واحد شهرسازی و معماری" : settings.EngineerOrCompany;
        string dateStr = PersianTextHelper.GetTodayShamsi(persian);
        string to = string.IsNullOrWhiteSpace(recipientTitle) ? "ریاست محترم اداره ثبت اسناد و املاک / دفتر اسناد رسمی" : recipientTitle;

        var analysis = GeometryAnalysisService.AnalyzeParcelContext(feature, allFeatures ?? Array.Empty<SurveyFeature>(), cadModel);
        var frontage = CadToolsService.AnalyzeParcelFrontage(feature, cadModel);
        double gross = settings.UseGroundArea ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters;
        double ded = Math.Min(gross, feature.ReformAreaSqMeters);
        double net = Math.Max(0, gross - ded);
        int zone = feature.Points.FirstOrDefault()?.UtmZone ?? 41;
        string jam = feature.Points.Count > 0
            ? JamDeedPlacementService.BuildJamCode(feature.Metrics.CentroidX, feature.Metrics.CentroidY, zone)
            : "—";

        var body = new XElement(W + "body");
        body.Add(MakeParagraph("بسمه تعالی", true, 22, "0F172A", "center", 30));
        body.Add(MakeParagraph(Fmt(org), true, 28, "1E3A5F", "center", 40));
        body.Add(MakeParagraph("برگه رسمی پاسخ استعلام کاربری، ضوابط طرح و وضعیت تعریض ملک", true, 25, "0F172A", "center", 60));
        body.Add(MakeParagraph(Fmt($"تاریخ: {dateStr}   |   شماره نامه: ................   |   پیوست: نقشه UTM"), false, 20, "475569", "center", 100));

        body.Add(MakeParagraph($"مخاطب محترم: {to}", true, 22, "1E293B", "right", 60));
        body.Add(MakeParagraph(
            "با سلام و احترام؛ عطف به استعلام واصله و پس از بررسی نقشه UTM ارائه‌شده و تطبیق آن با نقشه‌های مصوب طرح هادی / تفصیلی و بازدید فنی، وضعیت ملک به شرح زیر اعلام می‌گردد:",
            false, 20, "334155", "right", 100));

        body.Add(MakeSectionHeader("۱. مشخصات هویتی و جغرافیایی ملک"));
        body.Add(MakeTable(null, new List<string[]>
        {
            new[] { "نام مالک / متقاضی", Fmt(string.IsNullOrWhiteSpace(feature.EffectiveOwnerName) ? "—" : feature.EffectiveOwnerName), "پلاک ثبتی / قطعه", Fmt(string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "—" : feature.ParcelNumber) },
            new[] { "کد جام (مرکز ملک)", Fmt(jam), "محله / نشانی", Fmt(string.IsNullOrWhiteSpace(feature.Address) ? (string.IsNullOrWhiteSpace(feature.GroupName) ? "—" : feature.GroupName) : feature.Address) },
            new[] { "کاربری در طرح مصوب", Fmt(string.IsNullOrWhiteSpace(feature.LandUse) ? "مسکونی (بر اساس نقشه طرح)" : feature.LandUse), "موقعیت و نوع قطعه", Fmt(frontage.ParcelType) },
            new[] { "مساحت کل (وضع موجود)", Fmt($"{gross:F2} مترمربع"), "مجموع طول بَرِ معبر", Fmt($"{frontage.TotalFrontageMeters:F2} متر") }
        }));

        body.Add(MakeSectionHeader("۲. وضعیت تعریض، اصلاحی معبر و مساحت باقیمانده"));
        string encStatus = ded > 0.05
            ? $"ملک دارای کسری اصلاحی / تعریض به میزان {ded:F2} مترمربع بوده و مساحت خالص بلامانع پس از رعایت بر اصلاحی برابر با {net:F2} مترمربع می‌باشد."
            : "بر اساس انطباق فعلی، ملک در مسیر تعریض معبر مصوب قرار ندارد و کل مساحت وضع موجود بلامانع است.";
        body.Add(MakeParagraph(Fmt(encStatus), true, 20, ded > 0.05 ? "B91C1C" : "047857", "right", 80));

        body.Add(MakeTable(
            new[] { "شرح", "مساحت کل (مترمربع)", "میزان در مسیر تعریض", "مساحت خالص باقیمانده" },
            new List<string[]>
            {
                new[] { "ارقام قطعی فنی", Fmt($"{gross:F2}"), Fmt($"{ded:F2}"), Fmt($"{net:F2}") }
            }));

        body.Add(MakeSectionHeader("۳. مختصات UTM گوشه‌های ملک"));
        var ptRows = feature.Points.Select((pt, idx) => new[]
        {
            Fmt((idx + 1).ToString()),
            pt.Label,
            Fmt(pt.Easting.ToString("F3")),
            Fmt(pt.Northing.ToString("F3")),
            $"{pt.UtmZone}{(pt.IsNorthernHemisphere ? "N" : "S")}"
        }).ToList();
        body.Add(MakeTable(new[] { "ردیف", "نقطه", "X (Easting)", "Y (Northing)", "زون" }, ptRows, compact: true));

        body.Add(MakeSectionHeader("۴. تذکرات و امضاهای رسمی"));
        body.Add(MakeParagraph(
            "• این پاسخ صرفاً از نظر ضوابط شهرسازی و کاربری مصوب معتبر بوده و هیچ‌گونه حقی در خصوص مالکیت ایجاد نمی‌نماید.\n• هرگونه عملیات ساختمانی منوط به اخذ پروانه ساختمانی و رعایت دقیق بر و کف مصوب شهرداری است.",
            false, 19, "475569", "right", 90));
        body.Add(MakeTable(
            new[] { "کارشناس شهرسازی / نقشه‌بردار", "مسئول واحد شهرسازی", "شهردار / مقام مجاز" },
            new List<string[]> { new[] { "\n\nامضا و مهر", "\n\nامضا و مهر", "\n\nامضا و مهر" } },
            compact: false));

        SaveSimpleDocx(filePath, body);
    }

    private static void SaveSimpleDocx(string filePath, XElement body)
    {
        body.Add(new XElement(W + "sectPr",
            new XElement(W + "pgSz", new XAttribute(W + "w", "11906"), new XAttribute(W + "h", "16838")),
            new XElement(W + "pgMar",
                new XAttribute(W + "top", "720"), new XAttribute(W + "right", "720"),
                new XAttribute(W + "bottom", "720"), new XAttribute(W + "left", "720")),
            new XElement(W + "bidi")));

        var docXml = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W), body));

        if (File.Exists(filePath)) File.Delete(filePath);
        using var zip = ZipFile.Open(filePath, ZipArchiveMode.Create);
        WriteEntry(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
        WriteEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
        WriteEntry(zip, "word/_rels/document.xml.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"/>");
        WriteEntry(zip, "word/document.xml", docXml.ToString(SaveOptions.DisableFormatting));
    }

}
