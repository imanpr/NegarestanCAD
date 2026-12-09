using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// سرویس محاسبه تبدیل آفین ۲بعدی (حداقل مربعات) برای ژئورفرنس نقشه‌های اسکن‌شده و عکس‌های هوایی قدیمی
/// با ۳ نقطه کنترل یا بیشتر و محاسبه خطای RMS به متر
/// </summary>
public static class GeoreferenceService
{
    public static bool ComputeAffineTransform(GeoreferencedImageOverlay overlay)
    {
        if (overlay.ControlPoints == null || overlay.ControlPoints.Count < 3)
            return false;

        int n = overlay.ControlPoints.Count;
        // حل دستگاه نرمال A^T * A * x = A^T * b برای E = a*px + b*py + c و N = d*px + e*py + f
        double[,] ata = new double[3, 3];
        double[] atbE = new double[3];
        double[] atbN = new double[3];

        for (int i = 0; i < n; i++)
        {
            var g = overlay.ControlPoints[i];
            double[] row = { g.PixelX, g.PixelY, 1.0 };
            for (int r = 0; r < 3; r++)
            {
                atbE[r] += row[r] * g.Easting;
                atbN[r] += row[r] * g.Northing;
                for (int c = 0; c < 3; c++)
                    ata[r, c] += row[r] * row[c];
            }
        }

        if (!Solve3x3(ata, atbE, out var solE) || !Solve3x3(ata, atbN, out var solN))
            return false;

        overlay.AffineA = solE[0];
        overlay.AffineB = solE[1];
        overlay.AffineC = solE[2];
        overlay.AffineD = solN[0];
        overlay.AffineE = solN[1];
        overlay.AffineF = solN[2];

        // محاسبه خطای RMS به متر
        double sumSq = 0;
        foreach (var g in overlay.ControlPoints)
        {
            var (pe, pn) = PixelToUtm(overlay, g.PixelX, g.PixelY);
            double de = pe - g.Easting;
            double dn = pn - g.Northing;
            sumSq += de * de + dn * dn;
        }
        overlay.RmsErrorMeters = Math.Sqrt(sumSq / n);
        return true;
    }

    public static (double Easting, double Northing) PixelToUtm(GeoreferencedImageOverlay ov, double px, double py)
        => (ov.AffineA * px + ov.AffineB * py + ov.AffineC,
            ov.AffineD * px + ov.AffineE * py + ov.AffineF);

    private static bool Solve3x3(double[,] m, double[] b, out double[] x)
    {
        x = new double[3];
        double[,] a = new double[3, 4];
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++) a[r, c] = m[r, c];
            a[r, 3] = b[r];
        }

        for (int col = 0; col < 3; col++)
        {
            int pivot = col;
            double maxVal = Math.Abs(a[col, col]);
            for (int r = col + 1; r < 3; r++)
            {
                if (Math.Abs(a[r, col]) > maxVal) { maxVal = Math.Abs(a[r, col]); pivot = r; }
            }
            if (maxVal < 1e-12) return false;

            if (pivot != col)
            {
                for (int c = col; c < 4; c++)
                    (a[col, c], a[pivot, c]) = (a[pivot, c], a[col, c]);
            }

            double div = a[col, col];
            for (int c = col; c < 4; c++) a[col, c] /= div;

            for (int r = 0; r < 3; r++)
            {
                if (r == col) continue;
                double factor = a[r, col];
                for (int c = col; c < 4; c++) a[r, c] -= factor * a[col, c];
            }
        }

        x[0] = a[0, 3];
        x[1] = a[1, 3];
        x[2] = a[2, 3];
        return true;
    }
}
