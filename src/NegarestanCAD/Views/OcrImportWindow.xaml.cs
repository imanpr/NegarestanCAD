using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class OcrImportWindow : Window
{
    private readonly int _utmZone;
    private readonly bool _isNorthern;
    private readonly string _visionApiKey;

    public ObservableCollection<OcrUtmPointItem> Points { get; } = new();
    public List<OcrUtmPointItem> ConfirmedPoints { get; private set; } = new();
    public string ConfirmedFeatureName => string.IsNullOrWhiteSpace(TxtFeatureName.Text) ? "محدوده استخراج‌شده" : TxtFeatureName.Text.Trim();

    public OcrImportWindow(int utmZone, bool isNorthern, string visionApiKey)
    {
        InitializeComponent();
        _utmZone = utmZone;
        _isNorthern = isNorthern;
        _visionApiKey = visionApiKey;
        DgPoints.ItemsSource = Points;
    }

    private async void BtnSelectFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "انتخاب تصویر یا PDF برگه نقشه UTM",
            Filter = "تصویر یا PDF نقشه|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf|همه فایل‌ها|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        BtnSelectFile.IsEnabled = false;
        TxtStatusInfo.Text = "در حال پردازش و استخراج خودکار نقاط UTM... لطفاً صبر کنید.";

        try
        {
            var res = await OcrUtmExtractorService.ExtractFromFileAsync(dlg.FileName, _visionApiKey);
            ApplyExtractionResult(res);
        }
        finally
        {
            BtnSelectFile.IsEnabled = true;
        }
    }

    private void BtnParseManual_Click(object sender, RoutedEventArgs e)
    {
        var res = OcrUtmExtractorService.ParseUtmFromText(TxtRawText.Text);
        res.MethodUsed = "پردازش متن دستی";
        ApplyExtractionResult(res);
    }

    private void ApplyExtractionResult(OcrUtmExtractionResult res)
    {
        TxtRawText.Text = res.RawExtractedText;
        if (!string.IsNullOrWhiteSpace(res.DetectedOwner))
            TxtFeatureName.Text = res.DetectedOwner;
        if (res.DeclaredAreaSqMeters.HasValue)
            TxtDeclaredArea.Text = res.DeclaredAreaSqMeters.Value.ToString("F2", CultureInfo.InvariantCulture);

        Points.Clear();
        foreach (var p in res.Points) Points.Add(p);

        if (!string.IsNullOrWhiteSpace(res.ErrorMessage))
            TxtStatusInfo.Text = $"[{res.MethodUsed}] {res.ErrorMessage}";
        else
            TxtStatusInfo.Text = $"[{res.MethodUsed}] تعداد {Points.Count} نقطه با موفقیت استخراج شد.";

        RefreshPreviewAndArea();
    }

    private void BtnAddRow_Click(object sender, RoutedEventArgs e)
    {
        Points.Add(new OcrUtmPointItem { Label = $"P{Points.Count + 1}", Easting = 0, Northing = 0 });
        RefreshPreviewAndArea();
    }

    private void BtnDeleteRow_Click(object sender, RoutedEventArgs e)
    {
        if (DgPoints.SelectedItem is OcrUtmPointItem item)
        {
            Points.Remove(item);
            RefreshPreviewAndArea();
        }
    }

    private void DgPoints_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        Dispatcher.BeginInvoke(RefreshPreviewAndArea);
    }

    private void PreviewCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RefreshPreviewAndArea();

    private void RefreshPreviewAndArea()
    {
        PreviewCanvas.Children.Clear();
        var valid = Points.Where(p => p.Easting > 1000 && p.Northing > 1000).ToList();
        if (valid.Count < 3)
        {
            TxtAreaComparison.Text = "مساحت محاسبه‌شده: حداقل ۳ نقطه معتبر لازم است.";
            TxtAreaComparison.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
            return;
        }

        double area = 0;
        for (int i = 0; i < valid.Count; i++)
        {
            var a = valid[i];
            var b = valid[(i + 1) % valid.Count];
            area += (a.Easting * b.Northing - b.Easting * a.Northing);
        }
        area = Math.Abs(area) * 0.5;

        string comp = $"مساحت محاسبه‌شده: {area:N2} مترمربع";
        if (double.TryParse(PersianTextHelper.ToEnglishDigits(TxtDeclaredArea.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double decl) && decl > 0)
        {
            double diff = Math.Abs(area - decl);
            comp += $"  |  مساحت برگه: {decl:N2} م²  |  اختلاف: {diff:N2} م²";
            TxtAreaComparison.Foreground = diff <= Math.Max(1.0, decl * 0.01)
                ? new SolidColorBrush(Color.FromRgb(52, 211, 153))
                : new SolidColorBrush(Color.FromRgb(248, 113, 113));
        }
        else
        {
            TxtAreaComparison.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
        }
        TxtAreaComparison.Text = comp;

        double w = PreviewCanvas.ActualWidth;
        double h = PreviewCanvas.ActualHeight;
        if (w < 20 || h < 20) return;

        double minX = valid.Min(p => p.Easting), maxX = valid.Max(p => p.Easting);
        double minY = valid.Min(p => p.Northing), maxY = valid.Max(p => p.Northing);
        double spanX = Math.Max(1.0, maxX - minX);
        double spanY = Math.Max(1.0, maxY - minY);
        double scale = Math.Min((w - 36) / spanX, (h - 36) / spanY);
        double ox = (w - spanX * scale) * 0.5;
        double oy = (h - spanY * scale) * 0.5;

        var poly = new Polygon
        {
            Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            StrokeThickness = 2,
            Fill = new SolidColorBrush(Color.FromArgb(45, 56, 189, 248))
        };

        foreach (var p in valid)
        {
            double sx = ox + (p.Easting - minX) * scale;
            double sy = h - (oy + (p.Northing - minY) * scale);
            poly.Points.Add(new Point(sx, sy));

            var dot = new Ellipse { Width = 7, Height = 7, Fill = Brushes.White, Stroke = Brushes.DeepSkyBlue, StrokeThickness = 1.5 };
            Canvas.SetLeft(dot, sx - 3.5);
            Canvas.SetTop(dot, sy - 3.5);
            PreviewCanvas.Children.Add(dot);

            var lbl = new TextBlock { Text = p.Label, Foreground = Brushes.LightGray, FontSize = 10 };
            Canvas.SetLeft(lbl, sx + 5);
            Canvas.SetTop(lbl, sy - 10);
            PreviewCanvas.Children.Add(lbl);
        }
        PreviewCanvas.Children.Insert(0, poly);
    }

    private void BtnCreateParcel_Click(object sender, RoutedEventArgs e)
    {
        var valid = Points.Where(p => p.Easting > 1000 && p.Northing > 1000).ToList();
        if (valid.Count < 3)
        {
            MessageBox.Show(this, "لطفاً حداقل ۳ نقطه UTM معتبر وارد یا استخراج کنید.", "نقاط ناکافی", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ConfirmedPoints = valid;
        DialogResult = true;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
