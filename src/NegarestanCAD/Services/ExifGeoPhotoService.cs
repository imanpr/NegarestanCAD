using System.IO;
using System.Windows.Media.Imaging;

namespace NegarestanCAD.Services;

public sealed record GeoPhotoInfo(
    string FilePath,
    string FileName,
    double Latitude,
    double Longitude,
    string? DateTaken);

/// <summary>
/// استخراج خودکار مختصات GPS از متادیتای EXIF عکس‌های میدانی گرفته‌شده با موبایل/دوربین
/// جهت جانمایی مستقیم پین روی نقشه
/// </summary>
public static class ExifGeoPhotoService
{
    public static GeoPhotoInfo? TryReadGpsFromImage(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) return null;
        try
        {
            using var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.Default);
            if (decoder.Frames.Count == 0) return null;
            if (decoder.Frames[0].Metadata is not BitmapMetadata meta) return null;

            double? lat = ReadGpsCoordinate(meta, "/app1/ifd/gps/subifd:{ulong=2}", "/app1/ifd/gps/subifd:{ulong=1}");
            double? lon = ReadGpsCoordinate(meta, "/app1/ifd/gps/subifd:{ulong=4}", "/app1/ifd/gps/subifd:{ulong=3}");

            if (!lat.HasValue || !lon.HasValue) return null;
            if (Math.Abs(lat.Value) < 1e-6 && Math.Abs(lon.Value) < 1e-6) return null;

            string? dateTaken = null;
            try { dateTaken = meta.DateTaken; } catch { }

            return new GeoPhotoInfo(imagePath, Path.GetFileName(imagePath), lat.Value, lon.Value, dateTaken);
        }
        catch
        {
            return null;
        }
    }

    private static double? ReadGpsCoordinate(BitmapMetadata meta, string coordQuery, string refQuery)
    {
        try
        {
            if (!meta.ContainsQuery(coordQuery)) return null;
            var val = meta.GetQuery(coordQuery);
            if (val is not ulong[] rationals || rationals.Length < 3) return null;

            double deg = RationalToDouble(rationals[0]);
            double min = RationalToDouble(rationals[1]);
            double sec = RationalToDouble(rationals[2]);
            double dec = deg + min / 60.0 + sec / 3600.0;

            if (meta.ContainsQuery(refQuery))
            {
                string? refStr = meta.GetQuery(refQuery)?.ToString()?.Trim().ToUpperInvariant();
                if (refStr is "S" or "W") dec = -dec;
            }
            return dec;
        }
        catch
        {
            return null;
        }
    }

    private static double RationalToDouble(ulong rational)
    {
        uint num = (uint)(rational & 0xFFFFFFFF);
        uint den = (uint)(rational >> 32);
        return den == 0 ? 0 : (double)num / den;
    }
}
