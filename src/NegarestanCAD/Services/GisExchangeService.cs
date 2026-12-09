using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// سرویس استاندارد تبادل GIS برای خواندن و نوشتن فرمت‌های GeoJSON (.geojson/.json) و ESRI Shapefile (.shp + .dbf + .prj)
/// جهت ارتباط مستقیم با نرم‌افزارهای QGIS و ArcGIS بدون نیاز به کتابخانه خارجی
/// </summary>
public static class GisExchangeService
{
    #region GeoJSON Import / Export

    public static void ExportGeoJson(string filePath, IReadOnlyList<SurveyFeature> features, bool useGround)
    {
        var featureArray = new JsonArray();

        foreach (var feat in features)
        {
            if (feat.Points.Count == 0) continue;

            var props = new JsonObject
            {
                ["name"] = feat.Name,
                ["owner"] = feat.EffectiveOwnerName,
                ["phone"] = feat.PhoneNumber,
                ["parcel_no"] = feat.ParcelNumber,
                ["land_use"] = feat.LandUse,
                ["group"] = feat.GroupName,
                ["status"] = feat.CaseStatus,
                ["address"] = feat.Address,
                ["notes"] = feat.Notes,
                ["color"] = feat.ColorHex,
                ["area_m2"] = Math.Round(useGround ? feat.Metrics.GroundAreaSqMeters : feat.Metrics.PlanarAreaSqMeters, 2),
                ["perimeter_m"] = Math.Round(useGround ? feat.Metrics.GroundPerimeterMeters : feat.Metrics.PlanarPerimeterMeters, 2)
            };

            JsonObject geom;
            if (feat.Points.Count == 1)
            {
                geom = new JsonObject
                {
                    ["type"] = "Point",
                    ["coordinates"] = new JsonArray(Math.Round(feat.Points[0].Longitude, 7), Math.Round(feat.Points[0].Latitude, 7))
                };
            }
            else if (feat.IsClosedPolygon && feat.Points.Count >= 3)
            {
                var ring = new JsonArray();
                foreach (var p in feat.Points)
                    ring.Add(new JsonArray(Math.Round(p.Longitude, 7), Math.Round(p.Latitude, 7)));
                ring.Add(new JsonArray(Math.Round(feat.Points[0].Longitude, 7), Math.Round(feat.Points[0].Latitude, 7)));
                geom = new JsonObject
                {
                    ["type"] = "Polygon",
                    ["coordinates"] = new JsonArray(ring)
                };
            }
            else
            {
                var line = new JsonArray();
                foreach (var p in feat.Points)
                    line.Add(new JsonArray(Math.Round(p.Longitude, 7), Math.Round(p.Latitude, 7)));
                geom = new JsonObject
                {
                    ["type"] = "LineString",
                    ["coordinates"] = line
                };
            }

            featureArray.Add(new JsonObject
            {
                ["type"] = "Feature",
                ["properties"] = props,
                ["geometry"] = geom
            });
        }

        var root = new JsonObject
        {
            ["type"] = "FeatureCollection",
            ["name"] = "NegarestanCAD_Export",
            ["features"] = featureArray
        };

        File.WriteAllText(filePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
    }

    public static List<SurveyFeature> ImportGeoJson(string filePath, int utmZone, bool isNorthern)
    {
        string json = File.ReadAllText(filePath, Encoding.UTF8);
        return ImportGeoJsonFromString(json, utmZone, isNorthern);
    }

    public static List<SurveyFeature> ImportGeoJsonFromString(string json, int utmZone, bool isNorthern)
    {
        var result = new List<SurveyFeature>();
        var root = JsonNode.Parse(json)?.AsObject();
        if (root == null) return result;

        var featuresArr = root["features"] as JsonArray;
        if (featuresArr == null) return result;

        int idx = 0;
        foreach (var node in featuresArr)
        {
            if (node is not JsonObject fObj) continue;
            var geom = fObj["geometry"] as JsonObject;
            if (geom == null) continue;
            string gType = geom["type"]?.GetValue<string>() ?? string.Empty;
            var props = fObj["properties"] as JsonObject;

            var coordsList = ExtractGeoJsonCoordRings(gType, geom["coordinates"]);
            foreach (var (ring, isClosed) in coordsList)
            {
                if (ring.Count == 0) continue;
                var feat = new SurveyFeature
                {
                    Name = ReadProp(props, "name", "Name", "NAME", "title") ?? $"محدوده GeoJSON {++idx}",
                    OwnerName = ReadProp(props, "owner", "Owner", "OWNER", "malek") ?? string.Empty,
                    PhoneNumber = ReadProp(props, "phone", "Phone", "tel") ?? string.Empty,
                    ParcelNumber = ReadProp(props, "parcel_no", "parcel", "plak", "PARCEL") ?? string.Empty,
                    LandUse = ReadProp(props, "land_use", "landuse", "karbari", "LANDUSE") ?? string.Empty,
                    GroupName = ReadProp(props, "group", "mahalle", "block") ?? string.Empty,
                    CaseStatus = ReadProp(props, "status") ?? "نامشخص",
                    Address = ReadProp(props, "address", "Address") ?? string.Empty,
                    Notes = ReadProp(props, "notes", "description") ?? string.Empty,
                    ColorHex = ReadProp(props, "color") ?? SurveyFeature.PickPaletteColor(idx),
                    IsClosedPolygon = isClosed
                };

                int pNum = 1;
                foreach (var (lon, lat) in ring)
                {
                    var utm = CoordinateConverter.LatLonToUtm(lat, lon, utmZone);
                    feat.Points.Add(new SurveyPoint
                    {
                        OrderIndex = pNum++,
                        Label = $"P{pNum - 1}",
                        Easting = Math.Round(utm.Easting, 3),
                        Northing = Math.Round(utm.Northing, 3),
                        Latitude = lat,
                        Longitude = lon,
                        UtmZone = utmZone,
                        IsNorthernHemisphere = isNorthern
                    });
                }
                result.Add(feat);
            }
        }
        return result;
    }

    private static string? ReadProp(JsonObject? props, params string[] keys)
    {
        if (props == null) return null;
        foreach (var k in keys)
        {
            if (props.TryGetPropertyValue(k, out var val) && val != null)
            {
                string s = val.ToString().Trim();
                if (!string.IsNullOrEmpty(s)) return s;
            }
        }
        return null;
    }

    private static List<(List<(double lon, double lat)> pts, bool closed)> ExtractGeoJsonCoordRings(string gType, JsonNode? coords)
    {
        var list = new List<(List<(double, double)>, bool)>();
        if (coords is not JsonArray arr) return list;

        if (gType.Equals("Point", StringComparison.OrdinalIgnoreCase) && arr.Count >= 2)
        {
            list.Add((new List<(double, double)> { (arr[0]!.GetValue<double>(), arr[1]!.GetValue<double>()) }, false));
        }
        else if (gType.Equals("LineString", StringComparison.OrdinalIgnoreCase))
        {
            list.Add((ReadCoordArray(arr, trimClosing: false), false));
        }
        else if (gType.Equals("Polygon", StringComparison.OrdinalIgnoreCase) && arr.Count > 0 && arr[0] is JsonArray outer)
        {
            list.Add((ReadCoordArray(outer, trimClosing: true), true));
        }
        else if (gType.Equals("MultiPolygon", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var poly in arr)
                if (poly is JsonArray pArr && pArr.Count > 0 && pArr[0] is JsonArray outer2)
                    list.Add((ReadCoordArray(outer2, trimClosing: true), true));
        }
        else if (gType.Equals("MultiLineString", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var line in arr)
                if (line is JsonArray lArr)
                    list.Add((ReadCoordArray(lArr, trimClosing: false), false));
        }
        return list;
    }

    private static List<(double lon, double lat)> ReadCoordArray(JsonArray arr, bool trimClosing)
    {
        var pts = new List<(double lon, double lat)>();
        foreach (var item in arr)
        {
            if (item is JsonArray c && c.Count >= 2)
                pts.Add((c[0]!.GetValue<double>(), c[1]!.GetValue<double>()));
        }
        if (trimClosing && pts.Count > 3)
        {
            var f = pts[0]; var l = pts[^1];
            if (Math.Abs(f.lon - l.lon) < 1e-8 && Math.Abs(f.lat - l.lat) < 1e-8)
                pts.RemoveAt(pts.Count - 1);
        }
        return pts;
    }

    #endregion

    #region ESRI Shapefile (.shp + .shx + .dbf + .prj) Import / Export

    /// <summary>خروجی استاندارد ESRI Shapefile (مجموعه فایل‌های .shp, .shx, .dbf, .prj با سیستم مختصات WGS84)</summary>
    public static void ExportShapefile(string shpPath, IReadOnlyList<SurveyFeature> features, bool useGround)
    {
        var validPolys = features.Where(f => f.Points.Count >= 3).ToList();
        if (validPolys.Count == 0)
            throw new InvalidOperationException("حداقل یک محدوده با ۳ نقطه یا بیشتر برای خروجی Shapefile لازم است.");

        string basePath = Path.ChangeExtension(shpPath, null);
        string shxPath = basePath + ".shx";
        string dbfPath = basePath + ".dbf";
        string prjPath = basePath + ".prj";
        string cpgPath = basePath + ".cpg";

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

        var records = new List<byte[]>();
        foreach (var feat in validPolys)
        {
            var ring = feat.Points.Select(p => (x: p.Longitude, y: p.Latitude)).ToList();
            ring.Add(ring[0]); // بستن حلقه
            double rMinX = ring.Min(p => p.x), rMinY = ring.Min(p => p.y);
            double rMaxX = ring.Max(p => p.x), rMaxY = ring.Max(p => p.y);
            minX = Math.Min(minX, rMinX); minY = Math.Min(minY, rMinY);
            maxX = Math.Max(maxX, rMaxX); maxY = Math.Max(maxY, rMaxY);

            // Polygon record (ShapeType = 5)
            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms);
            bw.Write(5); // ShapeType Polygon
            bw.Write(rMinX); bw.Write(rMinY); bw.Write(rMaxX); bw.Write(rMaxY);
            bw.Write(1); // NumParts
            bw.Write(ring.Count); // NumPoints
            bw.Write(0); // Parts[0]
            foreach (var pt in ring) { bw.Write(pt.x); bw.Write(pt.y); }
            records.Add(ms.ToArray());
        }

        // 1. نوشتن .shp و .shx
        int shpWords = 50 + records.Sum(r => 4 + r.Length / 2);
        int shxWords = 50 + records.Count * 4;

        using (var fsShp = File.Create(shpPath))
        using (var fsShx = File.Create(shxPath))
        {
            WriteShpHeader(fsShp, shpWords, 5, minX, minY, maxX, maxY);
            WriteShpHeader(fsShx, shxWords, 5, minX, minY, maxX, maxY);

            int offsetWords = 50;
            for (int i = 0; i < records.Count; i++)
            {
                byte[] rec = records[i];
                int lenWords = rec.Length / 2;

                // SHP record header (Big Endian)
                WriteInt32BE(fsShp, i + 1);
                WriteInt32BE(fsShp, lenWords);
                fsShp.Write(rec, 0, rec.Length);

                // SHX entry (Big Endian)
                WriteInt32BE(fsShx, offsetWords);
                WriteInt32BE(fsShx, lenWords);
                offsetWords += 4 + lenWords;
            }
        }

        // 2. نوشتن .dbf (جدول صفات UTF-8)
        WriteDbfFile(dbfPath, validPolys, useGround);

        // 3. نوشتن .prj (WGS84) و .cpg (UTF-8 برای پشتیبانی فارسی در QGIS/ArcGIS)
        File.WriteAllText(prjPath,
            "GEOGCS[\"GCS_WGS_1984\",DATUM[\"D_WGS_1984\",SPHEROID[\"WGS_1984\",6378137.0,298.257223563]],PRIMEM[\"Greenwich\",0.0],UNIT[\"Degree\",0.0174532925199433]]",
            Encoding.ASCII);
        File.WriteAllText(cpgPath, "UTF-8", Encoding.ASCII);
    }

    /// <summary>خواندن فایل ESRI Shapefile (.shp) با تشخیص خودکار مختصات جغرافیایی یا UTM</summary>
    public static List<SurveyFeature> ImportShapefile(string shpPath, int utmZone, bool isNorthern)
    {
        var result = new List<SurveyFeature>();
        byte[] bytes = File.ReadAllBytes(shpPath);
        if (bytes.Length < 100) return result;

        // خواندن جدول صفات (.dbf) و کدگذاری (.cpg) در صورت وجود کنار فایل .shp
        var dbfRows = ReadDbfAttributes(Path.ChangeExtension(shpPath, ".dbf"), Path.ChangeExtension(shpPath, ".cpg"));

        int pos = 100;
        int idx = 0;
        int recIdx = 0;
        while (pos + 8 <= bytes.Length)
        {
            int recLenWords = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos + 4, 4));
            pos += 8;
            int byteLen = recLenWords * 2;
            if (byteLen <= 0 || pos + byteLen > bytes.Length) break;

            int shapeType = BitConverter.ToInt32(bytes, pos);
            if (shapeType == 5 || shapeType == 3 || shapeType == 15 || shapeType == 13) // Polygon / Polyline (2D/Z)
            {
                int numParts = BitConverter.ToInt32(bytes, pos + 36);
                int numPoints = BitConverter.ToInt32(bytes, pos + 40);
                int partsOffset = pos + 44;
                int ptsOffset = partsOffset + numParts * 4;

                bool isClosed = shapeType == 5 || shapeType == 15;
                for (int p = 0; p < numParts; p++)
                {
                    int startIdx = BitConverter.ToInt32(bytes, partsOffset + p * 4);
                    int endIdx = (p + 1 < numParts) ? BitConverter.ToInt32(bytes, partsOffset + (p + 1) * 4) : numPoints;
                    if (endIdx <= startIdx || ptsOffset + endIdx * 16 > pos + byteLen) continue;

                    var rawPts = new List<(double x, double y)>();
                    for (int k = startIdx; k < endIdx; k++)
                    {
                        double x = BitConverter.ToDouble(bytes, ptsOffset + k * 16);
                        double y = BitConverter.ToDouble(bytes, ptsOffset + k * 16 + 8);
                        rawPts.Add((x, y));
                    }
                    if (isClosed && rawPts.Count > 3 &&
                        Math.Abs(rawPts[0].x - rawPts[^1].x) < 1e-7 &&
                        Math.Abs(rawPts[0].y - rawPts[^1].y) < 1e-7)
                    {
                        rawPts.RemoveAt(rawPts.Count - 1);
                    }

                    if (rawPts.Count == 0) continue;
                    bool looksGeo = Math.Abs(rawPts[0].x) <= 180.0 && Math.Abs(rawPts[0].y) <= 90.0;

                    var attrs = recIdx < dbfRows.Count ? dbfRows[recIdx] : null;
                    var feat = new SurveyFeature
                    {
                        Name = ReadDbfAttr(attrs, "NAME", "TITLE", "LABEL", "NAM") ?? $"قطعه SHP {++idx}",
                        OwnerName = ReadDbfAttr(attrs, "OWNER", "MALEK", "OWNERNAME") ?? string.Empty,
                        PhoneNumber = ReadDbfAttr(attrs, "PHONE", "TEL", "MOBILE") ?? string.Empty,
                        ParcelNumber = ReadDbfAttr(attrs, "PARCEL", "PARCEL_NO", "PLAK", "NOSAZI", "CODE") ?? string.Empty,
                        LandUse = ReadDbfAttr(attrs, "LANDUSE", "LAND_USE", "KARBARI", "USAGE") ?? string.Empty,
                        GroupName = ReadDbfAttr(attrs, "GROUP", "MAHALLE", "BLOCK", "ZONE_NAME") ?? string.Empty,
                        CaseStatus = ReadDbfAttr(attrs, "STATUS", "STATE") ?? "نامشخص",
                        Address = ReadDbfAttr(attrs, "ADDRESS", "ADDR", "LOCATION") ?? string.Empty,
                        Notes = ReadDbfAttr(attrs, "NOTES", "DESC", "REMARK") ?? string.Empty,
                        ColorHex = SurveyFeature.PickPaletteColor(idx + recIdx),
                        IsClosedPolygon = isClosed
                    };

                    int ptNum = 1;
                    foreach (var (x, y) in rawPts)
                    {
                        double e, n, lat, lon;
                        if (looksGeo)
                        {
                            lon = x; lat = y;
                            var u = CoordinateConverter.LatLonToUtm(lat, lon, utmZone);
                            e = Math.Round(u.Easting, 3); n = Math.Round(u.Northing, 3);
                        }
                        else
                        {
                            e = Math.Round(x, 3); n = Math.Round(y, 3);
                            var g = CoordinateConverter.UtmToLatLon(e, n, utmZone, isNorthern);
                            lat = g.Latitude; lon = g.Longitude;
                        }
                        feat.Points.Add(new SurveyPoint
                        {
                            OrderIndex = ptNum++, Label = $"P{ptNum - 1}",
                            Easting = e, Northing = n, Latitude = lat, Longitude = lon,
                            UtmZone = utmZone, IsNorthernHemisphere = isNorthern
                        });
                    }
                    result.Add(feat);
                }
            }
            pos += byteLen;
            recIdx++;
        }
        foreach (var f in result)
        {
            GeometryCalculator.ReindexAndRelabel(f.Points);
            f.Metrics = GeometryCalculator.CalculateMetrics(f.Points, f.IsClosedPolygon);
            f.UpdateBounds();
        }
        return result;
    }

    private static string? ReadDbfAttr(Dictionary<string, string>? attrs, params string[] keys)
    {
        if (attrs == null) return null;
        foreach (var k in keys)
        {
            if (attrs.TryGetValue(k, out var val) && !string.IsNullOrWhiteSpace(val))
                return val.Trim();
        }
        return null;
    }

    /// <summary>خواندن کامل جدول صفات فایل .dbf همراه با پشتیبانی فارسی (UTF-8 و Windows-1256)</summary>
    private static List<Dictionary<string, string>> ReadDbfAttributes(string dbfPath, string cpgPath)
    {
        var rows = new List<Dictionary<string, string>>();
        if (!File.Exists(dbfPath)) return rows;
        try
        {
            Encoding enc = Encoding.UTF8;
            if (File.Exists(cpgPath))
            {
                string cpg = File.ReadAllText(cpgPath).Trim().ToUpperInvariant();
                if (cpg.Contains("1256") || cpg.Contains("ARABIC") || cpg.Contains("FARSI"))
                    enc = Encoding.GetEncoding(1256);
            }

            byte[] data = File.ReadAllBytes(dbfPath);
            if (data.Length < 32) return rows;

            int numRecords = BitConverter.ToInt32(data, 4);
            short headerLen = BitConverter.ToInt16(data, 8);
            short recordLen = BitConverter.ToInt16(data, 10);
            if (numRecords <= 0 || headerLen < 33 || recordLen <= 1) return rows;

            var fields = new List<(string Name, int Length)>();
            int fPos = 32;
            while (fPos + 32 <= headerLen && data[fPos] != 0x0D)
            {
                string fName = Encoding.ASCII.GetString(data, fPos, 11).TrimEnd(' ', ' ');
                int fLen = data[fPos + 16];
                fields.Add((fName, fLen));
                fPos += 32;
            }

            int rPos = headerLen;
            for (int r = 0; r < numRecords && rPos + recordLen <= data.Length; r++)
            {
                byte flag = data[rPos];
                int cur = rPos + 1;
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (fName, fLen) in fields)
                {
                    if (cur + fLen <= data.Length)
                    {
                        string raw = enc.GetString(data, cur, fLen).Trim(' ', ' ');
                        if (raw.Contains('�') && enc == Encoding.UTF8)
                        {
                            try { raw = Encoding.GetEncoding(1256).GetString(data, cur, fLen).Trim(' ', ' '); } catch { }
                        }
                        dict[fName] = raw;
                    }
                    cur += fLen;
                }
                if (flag != 0x2A) rows.Add(dict); // نادیده گرفتن رکوردهای حذف‌شده
                rPos += recordLen;
            }
        }
        catch { }
        return rows;
    }

    private static void WriteShpHeader(Stream s, int fileLengthWords, int shapeType, double minX, double minY, double maxX, double maxY)
    {
        WriteInt32BE(s, 9994);
        for (int i = 0; i < 5; i++) WriteInt32BE(s, 0);
        WriteInt32BE(s, fileLengthWords);
        Span<byte> le = stackalloc byte[72];
        BinaryPrimitives.WriteInt32LittleEndian(le[0..4], 1000);
        BinaryPrimitives.WriteInt32LittleEndian(le[4..8], shapeType);
        BinaryPrimitives.WriteDoubleLittleEndian(le[8..16], minX);
        BinaryPrimitives.WriteDoubleLittleEndian(le[16..24], minY);
        BinaryPrimitives.WriteDoubleLittleEndian(le[24..32], maxX);
        BinaryPrimitives.WriteDoubleLittleEndian(le[32..40], maxY);
        s.Write(le);
    }

    private static void WriteInt32BE(Stream s, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, value);
        s.Write(buf);
    }

    private static void WriteDbfFile(string dbfPath, List<SurveyFeature> features, bool useGround)
    {
        var fields = new (string name, byte type, byte len, byte dec)[]
        {
            ("NAME", (byte)'C', 50, 0),
            ("OWNER", (byte)'C', 50, 0),
            ("PARCEL", (byte)'C', 25, 0),
            ("LANDUSE", (byte)'C', 35, 0),
            ("GROUP", (byte)'C', 30, 0),
            ("STATUS", (byte)'C', 30, 0),
            ("AREA_M2", (byte)'N', 14, 2)
        };

        int headerBytes = 32 + fields.Length * 32 + 1;
        int recordBytes = 1 + fields.Sum(f => f.len);

        using var fs = File.Create(dbfPath);
        using var bw = new BinaryWriter(fs);
        var now = DateTime.Now;
        bw.Write((byte)0x03);
        bw.Write((byte)(now.Year - 1900));
        bw.Write((byte)now.Month);
        bw.Write((byte)now.Day);
        bw.Write(features.Count);
        bw.Write((short)headerBytes);
        bw.Write((short)recordBytes);
        bw.Write(new byte[20]);

        foreach (var f in fields)
        {
            byte[] nameBuf = new byte[11];
            byte[] ascii = Encoding.ASCII.GetBytes(f.name);
            Array.Copy(ascii, nameBuf, Math.Min(10, ascii.Length));
            bw.Write(nameBuf);
            bw.Write(f.type);
            bw.Write(0);
            bw.Write(f.len);
            bw.Write(f.dec);
            bw.Write(new byte[14]);
        }
        bw.Write((byte)0x0D);

        foreach (var feat in features)
        {
            bw.Write((byte)0x20); // Active record
            WriteDbfStr(bw, feat.Name, 50);
            WriteDbfStr(bw, feat.EffectiveOwnerName, 50);
            WriteDbfStr(bw, feat.ParcelNumber, 25);
            WriteDbfStr(bw, feat.LandUse, 35);
            WriteDbfStr(bw, feat.GroupName, 30);
            WriteDbfStr(bw, feat.CaseStatus, 30);
            double area = useGround ? feat.Metrics.GroundAreaSqMeters : feat.Metrics.PlanarAreaSqMeters;
            string numStr = area.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture).PadLeft(14);
            WriteDbfStr(bw, numStr, 14);
        }
        bw.Write((byte)0x1A);
    }

    private static void WriteDbfStr(BinaryWriter bw, string value, int len)
    {
        byte[] buf = new byte[len];
        Array.Fill(buf, (byte)0x20);
        if (!string.IsNullOrEmpty(value))
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(value);
            Array.Copy(utf8, buf, Math.Min(len, utf8.Length));
        }
        bw.Write(buf);
    }

    #endregion
}
