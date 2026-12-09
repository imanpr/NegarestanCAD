using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class GeoreferenceWindow : Window
{
    private readonly SurveyFeature _activeFeature;
    private readonly ObservableCollection<GeoreferencedImageOverlay> _overlays;
    private readonly ObservableCollection<string> _gcpDisplay = new();
    private readonly List<GeoreferencedControlPoint> _gcps = new();

    private string _selectedImagePath = string.Empty;
    private int _imgPixelW;
    private int _imgPixelH;

    public List<GeoreferencedImageOverlay> UpdatedOverlays => _overlays.ToList();

    public GeoreferenceWindow(SurveyFeature activeFeature, IReadOnlyList<GeoreferencedImageOverlay> existingOverlays)
    {
        InitializeComponent();
        _activeFeature = activeFeature;
        _overlays = new ObservableCollection<GeoreferencedImageOverlay>(existingOverlays);
        LstOverlays.ItemsSource = _overlays;
        LstGcps.ItemsSource = _gcpDisplay;

        CmbPickActiveVertex.Items.Add("پرکردن از گوشه‌های ملک...");
        foreach (var pt in _activeFeature.Points)
            CmbPickActiveVertex.Items.Add($"{pt.Label}: {pt.Easting:F2}, {pt.Northing:F2}");
        CmbPickActiveVertex.SelectedIndex = 0;
    }

    private void BtnSelectImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "تصاویر نقشه (*.jpg;*.jpeg;*.png;*.bmp;*.tif)|*.jpg;*.jpeg;*.png;*.bmp;*.tif"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(dlg.FileName, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            _selectedImagePath = dlg.FileName;
            _imgPixelW = bmp.PixelWidth;
            _imgPixelH = bmp.PixelHeight;
            ImgPreview.Source = bmp;
            TxtImageHint.Visibility = Visibility.Collapsed;
            _gcps.Clear();
            _gcpDisplay.Clear();
            TxtRmsInfo.Text = $"تصویر بارگذاری شد ({_imgPixelW}×{_imgPixelH} پیکسل). روی نقاط مشخص کلیک کنید.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطا در باز کردن تصویر:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ImgPreview_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ImgPreview.Source == null || _imgPixelW <= 0 || _imgPixelH <= 0) return;
        Point pos = e.GetPosition(ImgPreview);
        double px = pos.X / ImgPreview.ActualWidth * _imgPixelW;
        double py = pos.Y / ImgPreview.ActualHeight * _imgPixelH;
        TxtPx.Text = px.ToString("F1", CultureInfo.InvariantCulture);
        TxtPy.Text = py.ToString("F1", CultureInfo.InvariantCulture);
    }

    private void CmbPickActiveVertex_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int idx = CmbPickActiveVertex.SelectedIndex - 1;
        if (idx >= 0 && idx < _activeFeature.Points.Count)
        {
            var pt = _activeFeature.Points[idx];
            TxtUtmX.Text = pt.Easting.ToString("F3", CultureInfo.InvariantCulture);
            TxtUtmY.Text = pt.Northing.ToString("F3", CultureInfo.InvariantCulture);
        }
    }

    private void BtnAddGcp_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(PersianTextHelper.ToEnglishDigits(TxtPx.Text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out double px) ||
            !double.TryParse(PersianTextHelper.ToEnglishDigits(TxtPy.Text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out double py) ||
            !double.TryParse(PersianTextHelper.ToEnglishDigits(TxtUtmX.Text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out double ux) ||
            !double.TryParse(PersianTextHelper.ToEnglishDigits(TxtUtmY.Text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out double uy))
        {
            MessageBox.Show("مقادیر پیکسل و مختصات UTM هر دو باید عدد معتبر باشند.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var gcp = new GeoreferencedControlPoint
        {
            Label = $"GCP{_gcps.Count + 1}",
            PixelX = px, PixelY = py, Easting = ux, Northing = uy
        };
        _gcps.Add(gcp);
        _gcpDisplay.Add($"{gcp.Label}: ({px:F0},{py:F0}) → X={ux:F2}, Y={uy:F2}");
    }

    private void BtnApplyOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedImagePath) || _gcps.Count < 3)
        {
            MessageBox.Show("ابتدا تصویر را انتخاب کرده و حداقل ۳ نقطه کنترل (GCP) ثبت کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var ov = new GeoreferencedImageOverlay
        {
            Name = Path.GetFileNameWithoutExtension(_selectedImagePath),
            ImagePath = _selectedImagePath,
            Opacity = SldOpacity.Value,
            IsVisible = true,
            ImagePixelWidth = _imgPixelW,
            ImagePixelHeight = _imgPixelH,
            ControlPoints = _gcps.ToList()
        };

        if (!GeoreferenceService.ComputeAffineTransform(ov))
        {
            MessageBox.Show("نقاط کنترل هم‌خط هستند یا امکان محاسبه تبدیل آفین وجود ندارد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _overlays.Add(ov);
        TxtRmsInfo.Text = $"لایه با خطای RMS برابر {ov.RmsErrorMeters:F2} متر اضافه شد.";
        DialogResult = true;
        Close();
    }

    private void BtnDeleteOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (LstOverlays.SelectedItem is GeoreferencedImageOverlay ov)
        {
            _overlays.Remove(ov);
            DialogResult = true;
        }
    }
}
