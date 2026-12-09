using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class ElevationProfileWindow : Window
{
    private readonly SurveyFeature _feature;
    private TerrainSlopeSummary? _summary;

    public ElevationProfileWindow(SurveyFeature feature)
    {
        InitializeComponent();
        _feature = feature;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e) => await LoadTerrainAsync();
    private async void BtnReload_Click(object sender, RoutedEventArgs e) => await LoadTerrainAsync();

    private async Task LoadTerrainAsync()
    {
        TxtSubHeader.Text = $"در حال استخراج ارتفاع DEM برای «{_feature.Name}» ({_feature.Points.Count} گوشه)...";
        try
        {
            _summary = await ElevationService.AnalyzeFeatureTerrainAsync(_feature);
            TxtMinMaxElev.Text = $"{_summary.MinElevationMeters:F1} تا {_summary.MaxElevationMeters:F1} m";
            TxtAvgSlope.Text = $"{_summary.AverageSlopePercent:F2}%";
            TxtMaxSlope.Text = $"{_summary.MaxSlopePercent:F2}%";
            TxtFlowDir.Text = _summary.FlowDirectionText;
            TxtSubHeader.Text = _summary.UsedOnlineDem
                ? $"داده‌های ارتفاعی SRTM/DEM برای «{_feature.Name}» با موفقیت دریافت شد."
                : "دسترسی به سرویس آنلاین DEM برقرار نشد (مقادیر پیش‌فرض ۰ نمایش داده شده است).";

            LstElevations.ItemsSource = _summary.Samples.Where(s => !string.IsNullOrWhiteSpace(s.Label)).ToList();
            DrawProfileChart();
        }
        catch (Exception ex)
        {
            TxtSubHeader.Text = $"خطا در تحلیل ارتفاع: {ex.Message}";
        }
    }

    private void ProfileCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawProfileChart();

    private void DrawProfileChart()
    {
        ProfileCanvas.Children.Clear();
        if (_summary == null || _summary.Samples.Count < 2) return;

        double w = ProfileCanvas.ActualWidth;
        double h = ProfileCanvas.ActualHeight;
        if (w < 60 || h < 60) return;

        double padL = 48, padR = 18, padT = 18, padB = 28;
        double cw = w - padL - padR;
        double ch = h - padT - padB;

        double maxDist = Math.Max(1.0, _summary.Samples.Max(s => s.DistanceFromStartMeters));
        double minZ = _summary.MinElevationMeters - 1.0;
        double maxZ = _summary.MaxElevationMeters + 1.0;
        if (maxZ - minZ < 2.0) maxZ = minZ + 2.0;

        // خطوط راهنمای افقی
        for (int i = 0; i <= 4; i++)
        {
            double t = i / 4.0;
            double y = padT + ch * (1.0 - t);
            double zVal = minZ + (maxZ - minZ) * t;

            ProfileCanvas.Children.Add(new Line
            {
                X1 = padL, X2 = padL + cw, Y1 = y, Y2 = y,
                Stroke = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                StrokeThickness = 1
            });

            var lbl = new TextBlock { Text = $"{zVal:F1}m", FontSize = 9.5, Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)) };
            Canvas.SetLeft(lbl, 4);
            Canvas.SetTop(lbl, y - 7);
            ProfileCanvas.Children.Add(lbl);
        }

        var linePts = new PointCollection();
        var fillPts = new PointCollection { new Point(padL, padT + ch) };

        foreach (var s in _summary.Samples)
        {
            double x = padL + (s.DistanceFromStartMeters / maxDist) * cw;
            double y = padT + (1.0 - (s.ElevationMeters - minZ) / (maxZ - minZ)) * ch;
            linePts.Add(new Point(x, y));
            fillPts.Add(new Point(x, y));
        }
        fillPts.Add(new Point(padL + cw, padT + ch));

        ProfileCanvas.Children.Add(new Polygon
        {
            Points = fillPts,
            Fill = new SolidColorBrush(Color.FromArgb(65, 14, 165, 233))
        });

        ProfileCanvas.Children.Add(new Polyline
        {
            Points = linePts,
            Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            StrokeThickness = 2.5
        });

        // نقاط گوشه و برچسب‌ها
        for (int i = 0; i < _summary.Samples.Count; i++)
        {
            var s = _summary.Samples[i];
            if (string.IsNullOrWhiteSpace(s.Label)) continue;
            var pt = linePts[i];
            var dot = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(Color.FromRgb(250, 204, 21)) };
            Canvas.SetLeft(dot, pt.X - 3.5);
            Canvas.SetTop(dot, pt.Y - 3.5);
            ProfileCanvas.Children.Add(dot);

            var tag = new TextBlock { Text = s.Label, FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
            Canvas.SetLeft(tag, pt.X - 6);
            Canvas.SetTop(tag, padT + ch + 5);
            ProfileCanvas.Children.Add(tag);
        }
    }
}
