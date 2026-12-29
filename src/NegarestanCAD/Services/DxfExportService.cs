using System.Globalization;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// خروجی استاندارد شیت DXF (شمیم / نظام مهندسی) با لایه‌بندی استاندارد، جدول مختصات UTM،
/// شماره گوشه‌ها، طول اضلاع، مساحت، کد جام و یادداشت‌های فلش‌دار (Leader)
/// </summary>
public static class DxfExportService
{
    public static void ExportShamimSheetDxf(
        string filePath,
        SurveyFeature feature,
        bool useGroundDistances,
        int utmZone,
        IReadOnlyList<CadLeaderAnnotation>? leaders = null,
        IReadOnlyList<WorldPoint>? buildingFootprint = null)
    {
        if (feature == null || feature.Points.Count < 2)
            throw new InvalidOperationException("محدوده فعال حداقل ۲ نقطه ندارد.");

        var doc = new CadDocument();

        var layerBoundary = new Layer("PARCEL_BOUNDARY") { Color = new Color(4) };      // فیروزه‌ای
        var layerVertices = new Layer("PARCEL_VERTICES") { Color = new Color(2) };      // زرد
        var layerDims = new Layer("PARCEL_DIMENSIONS") { Color = new Color(3) };        // سبز
        var layerTable = new Layer("UTM_TABLE") { Color = new Color(7) };               // سفید/مشکی
        var layerNotes = new Layer("ANNOTATIONS") { Color = new Color(6) };             // سرخابی
        var layerFootprint = new Layer("BUILDING_FOOTPRINT") { Color = new Color(30) }; // نارنجی

        doc.Layers.Add(layerBoundary);
        doc.Layers.Add(layerVertices);
        doc.Layers.Add(layerDims);
        doc.Layers.Add(layerTable);
        doc.Layers.Add(layerNotes);
        doc.Layers.Add(layerFootprint);

        double minX = feature.Points.Min(p => p.Easting);
        double maxX = feature.Points.Max(p => p.Easting);
        double minY = feature.Points.Min(p => p.Northing);
        double maxY = feature.Points.Max(p => p.Northing);
        double span = Math.Max(10.0, Math.Max(maxX - minX, maxY - minY));
        double txtH = Math.Clamp(span * 0.022, 0.35, 8.0);

        // 1. مرز اصلی پلاک
        var poly = new LwPolyline
        {
            Layer = layerBoundary,
            IsClosed = feature.IsClosedPolygon
        };
        foreach (var pt in feature.Points)
            poly.Vertices.Add(new LwPolyline.Vertex(new XY(pt.Easting, pt.Northing)));
        doc.Entities.Add(poly);

        // 2. پاکات ساختمانی مجاز (در صورت وجود)
        if (buildingFootprint != null && buildingFootprint.Count >= 3)
        {
            var fpPoly = new LwPolyline { Layer = layerFootprint, IsClosed = true };
            foreach (var wp in buildingFootprint)
                fpPoly.Vertices.Add(new LwPolyline.Vertex(new XY(wp.X, wp.Y)));
            doc.Entities.Add(fpPoly);
        }

        // 3. رئوس و برچسب نقاط (A, B, C...)
        foreach (var pt in feature.Points)
        {
            doc.Entities.Add(new Point(new XYZ(pt.Easting, pt.Northing, 0)) { Layer = layerVertices });
            doc.Entities.Add(new Circle
            {
                Layer = layerVertices,
                Center = new XYZ(pt.Easting, pt.Northing, 0),
                Radius = txtH * 0.32
            });
            doc.Entities.Add(new TextEntity
            {
                Layer = layerVertices,
                Value = pt.Label,
                InsertPoint = new XYZ(pt.Easting + txtH * 0.45, pt.Northing + txtH * 0.45, 0),
                Height = txtH * 1.05
            });
        }

        // 4. طول اضلاع روی میانه هر ضلع
        int edgeCount = feature.IsClosedPolygon ? feature.Points.Count : feature.Points.Count - 1;
        for (int i = 0; i < edgeCount; i++)
        {
            var p1 = feature.Points[i];
            var p2 = feature.Points[(i + 1) % feature.Points.Count];
            double dist = i < feature.Metrics.Edges.Count
                ? (useGroundDistances ? feature.Metrics.Edges[i].GroundLengthMeters : feature.Metrics.Edges[i].PlanarLengthMeters)
                : Math.Sqrt(Math.Pow(p2.Easting - p1.Easting, 2) + Math.Pow(p2.Northing - p1.Northing, 2));

            double mx = (p1.Easting + p2.Easting) / 2.0;
            double my = (p1.Northing + p2.Northing) / 2.0;
            double ang = Math.Atan2(p2.Northing - p1.Northing, p2.Easting - p1.Easting);
            if (ang > Math.PI / 2) ang -= Math.PI;
            if (ang < -Math.PI / 2) ang += Math.PI;

            doc.Entities.Add(new TextEntity
            {
                Layer = layerDims,
                Value = $"{dist.ToString("F2", CultureInfo.InvariantCulture)} m",
                InsertPoint = new XYZ(mx, my, 0),
                Height = txtH * 0.85,
                Rotation = ang
            });
        }

        // 5. خلاصه مساحت و کد جام در مرکز پلاک
        double cx = (minX + maxX) / 2.0;
        double cy = (minY + maxY) / 2.0;
        double area = useGroundDistances ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters;
        string jamCode = JamDeedPlacementService.BuildJamCode(cx, cy, utmZone);

        doc.Entities.Add(new TextEntity
        {
            Layer = layerDims,
            Value = $"S = {area.ToString("F2", CultureInfo.InvariantCulture)} m2",
            InsertPoint = new XYZ(cx - txtH * 3.5, cy + txtH * 0.5, 0),
            Height = txtH * 1.15
        });
        doc.Entities.Add(new TextEntity
        {
            Layer = layerTable,
            Value = $"JAM: {jamCode}",
            InsertPoint = new XYZ(cx - txtH * 4.5, cy - txtH * 1.2, 0),
            Height = txtH * 0.72
        });

        // 6. جدول رسمی مختصات UTM در سمت راست نقشه (قابل خواندن در AutoCAD)
        double tblX = maxX + span * 0.25;
        double tblTopY = maxY;
        double rowH = txtH * 2.1;
        double col1W = txtH * 4.5;
        double col2W = txtH * 12.5;
        double col3W = txtH * 13.5;
        double totalW = col1W + col2W + col3W;
        int totalRows = feature.Points.Count + 2; // عنوان + سرستون + ردیف‌ها

        // کادر بیرونی جدول
        var frame = new LwPolyline { Layer = layerTable, IsClosed = true };
        frame.Vertices.Add(new LwPolyline.Vertex(new XY(tblX, tblTopY)));
        frame.Vertices.Add(new LwPolyline.Vertex(new XY(tblX + totalW, tblTopY)));
        frame.Vertices.Add(new LwPolyline.Vertex(new XY(tblX + totalW, tblTopY - totalRows * rowH)));
        frame.Vertices.Add(new LwPolyline.Vertex(new XY(tblX, tblTopY - totalRows * rowH)));
        doc.Entities.Add(frame);

        // خطوط افقی ردیف‌ها
        for (int r = 1; r < totalRows; r++)
        {
            double y = tblTopY - r * rowH;
            doc.Entities.Add(new Line(new XYZ(tblX, y, 0), new XYZ(tblX + totalW, y, 0)) { Layer = layerTable });
        }
        // خطوط عمودی ستون‌ها (از زیر سطر عنوان)
        double subTopY = tblTopY - rowH;
        double botY = tblTopY - totalRows * rowH;
        doc.Entities.Add(new Line(new XYZ(tblX + col1W, subTopY, 0), new XYZ(tblX + col1W, botY, 0)) { Layer = layerTable });
        doc.Entities.Add(new Line(new XYZ(tblX + col1W + col2W, subTopY, 0), new XYZ(tblX + col1W + col2W, botY, 0)) { Layer = layerTable });

        // متن عنوان جدول و سرستون‌ها
        doc.Entities.Add(new TextEntity
        {
            Layer = layerTable,
            Value = $"UTM WGS84 ZONE {utmZone}N - AREA: {area.ToString("F2", CultureInfo.InvariantCulture)} m2",
            InsertPoint = new XYZ(tblX + txtH * 0.5, tblTopY - rowH * 0.72, 0),
            Height = txtH * 0.78
        });
        doc.Entities.Add(new TextEntity { Layer = layerTable, Value = "PT", InsertPoint = new XYZ(tblX + txtH * 0.5, subTopY - rowH * 0.72, 0), Height = txtH * 0.78 });
        doc.Entities.Add(new TextEntity { Layer = layerTable, Value = "X (EASTING)", InsertPoint = new XYZ(tblX + col1W + txtH * 0.5, subTopY - rowH * 0.72, 0), Height = txtH * 0.78 });
        doc.Entities.Add(new TextEntity { Layer = layerTable, Value = "Y (NORTHING)", InsertPoint = new XYZ(tblX + col1W + col2W + txtH * 0.5, subTopY - rowH * 0.72, 0), Height = txtH * 0.78 });

        for (int i = 0; i < feature.Points.Count; i++)
        {
            var pt = feature.Points[i];
            double y = subTopY - (i + 1) * rowH - rowH * 0.72;
            doc.Entities.Add(new TextEntity { Layer = layerTable, Value = pt.Label, InsertPoint = new XYZ(tblX + txtH * 0.6, y, 0), Height = txtH * 0.75 });
            doc.Entities.Add(new TextEntity { Layer = layerTable, Value = pt.Easting.ToString("F3", CultureInfo.InvariantCulture), InsertPoint = new XYZ(tblX + col1W + txtH * 0.5, y, 0), Height = txtH * 0.75 });
            doc.Entities.Add(new TextEntity { Layer = layerTable, Value = pt.Northing.ToString("F3", CultureInfo.InvariantCulture), InsertPoint = new XYZ(tblX + col1W + col2W + txtH * 0.5, y, 0), Height = txtH * 0.75 });
        }

        // 7. یادداشت‌ها و فلش‌های راهنما (Leader / Callout)
        if (leaders != null)
        {
            foreach (var ld in leaders)
            {
                doc.Entities.Add(new Line(new XYZ(ld.TargetX, ld.TargetY, 0), new XYZ(ld.LabelX, ld.LabelY, 0)) { Layer = layerNotes });
                doc.Entities.Add(new Circle { Layer = layerNotes, Center = new XYZ(ld.TargetX, ld.TargetY, 0), Radius = txtH * 0.25 });
                doc.Entities.Add(new TextEntity
                {
                    Layer = layerNotes,
                    Value = ld.Text,
                    InsertPoint = new XYZ(ld.LabelX + txtH * 0.3, ld.LabelY + txtH * 0.2, 0),
                    Height = txtH * 0.85
                });
            }
        }

        double extMinX = minX, extMaxX = Math.Max(maxX, tblX + totalW);
        double extMinY = Math.Min(minY, botY), extMaxY = Math.Max(maxY, tblTopY);
        if (buildingFootprint != null)
        {
            foreach (var wp in buildingFootprint)
            {
                if (wp.X < extMinX) extMinX = wp.X;
                if (wp.X > extMaxX) extMaxX = wp.X;
                if (wp.Y < extMinY) extMinY = wp.Y;
                if (wp.Y > extMaxY) extMaxY = wp.Y;
            }
        }
        if (leaders != null)
        {
            foreach (var ld in leaders)
            {
                extMinX = Math.Min(extMinX, Math.Min(ld.TargetX, ld.LabelX));
                extMaxX = Math.Max(extMaxX, Math.Max(ld.TargetX, ld.LabelX));
                extMinY = Math.Min(extMinY, Math.Min(ld.TargetY, ld.LabelY));
                extMaxY = Math.Max(extMaxY, Math.Max(ld.TargetY, ld.LabelY));
            }
        }
        CadFileService.FitDocumentViewportToExtents(doc, extMinX - txtH * 2.0, extMinY - txtH * 2.0, extMaxX + txtH * 2.0, extMaxY + txtH * 2.0);

        DxfWriter.Write(filePath, doc, false);
    }
}
