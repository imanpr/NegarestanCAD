using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class ProjectDashboardWindow : Window
{
    private readonly IReadOnlyList<SurveyFeature> _features;
    private readonly bool _useGround;
    private readonly bool _fa;

    public ProjectDashboardWindow(IReadOnlyList<SurveyFeature> features, int overlapCount, bool useGround, bool persianDigits)
    {
        InitializeComponent();
        FontFamily = App.PersianFontFamily;
        _features = features;
        _useGround = useGround;
        _fa = persianDigits;

        BuildDashboard(overlapCount);
    }

    private void BuildDashboard(int overlapCount)
    {
        double totalArea = _features.Where(f => f.IsClosedPolygon).Sum(f => _useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters);
        double totalReform = _features.Sum(f => f.ReformAreaSqMeters);
        int visibleCount = _features.Count(f => f.IsVisible);

        TxtDashboardSubtitle.Text = $"مبنای محاسبه: {(_useGround ? "مساحت واقعی روی زمین (ضریب مقیاس UTM)" : "مساحت مسطح UTM")} | محدوده‌های روشن: {visibleCount} از {_features.Count}";
        TxtKpiCount.Text = PersianTextHelper.FormatNumber(_features.Count, 0, _fa);
        TxtKpiArea.Text = $"{PersianTextHelper.FormatNumber(totalArea, 1, _fa)} m²";
        TxtKpiHectares.Text = $"{PersianTextHelper.FormatPlainNumber(totalArea / 10000.0, 3, _fa)} هکتار";
        TxtKpiReform.Text = $"{PersianTextHelper.FormatNumber(totalReform, 1, _fa)} m²";
        TxtKpiOverlaps.Text = $"{PersianTextHelper.FormatNumber(overlapCount, 0, _fa)} مورد";

        var luRows = _features
            .GroupBy(f => string.IsNullOrWhiteSpace(f.LandUse) ? "کاربری ثبت‌نشده" : f.LandUse.Trim())
            .Select(g => (Label: g.Key, Count: g.Count(), Area: g.Sum(f => _useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters)))
            .OrderByDescending(x => x.Area)
            .ToList();
        PopulateBars(PnlLandUseBars, luRows, Color.FromRgb(14, 165, 233));

        var stRows = _features
            .GroupBy(f => string.IsNullOrWhiteSpace(f.CaseStatus) ? "نامشخص" : f.CaseStatus.Trim())
            .Select(g => (Label: g.Key, Count: g.Count(), Area: g.Sum(f => _useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters)))
            .OrderByDescending(x => x.Count)
            .ToList();
        PopulateBars(PnlStatusBars, stRows, Color.FromRgb(16, 185, 129));

        var grpRows = _features
            .GroupBy(f => string.IsNullOrWhiteSpace(f.GroupName) ? "دسته‌بندی‌نشده" : f.GroupName.Trim())
            .Select(g => (Label: g.Key, Count: g.Count(), Area: g.Sum(f => _useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters)))
            .OrderByDescending(x => x.Count)
            .ToList();
        PopulateBars(PnlGroupBars, grpRows, Color.FromRgb(245, 158, 11));
    }

    private void PopulateBars(StackPanel panel, List<(string Label, int Count, double Area)> rows, Color barColor)
    {
        panel.Children.Clear();
        double maxArea = Math.Max(1.0, rows.Max(r => r.Area));
        int maxCount = Math.Max(1, rows.Max(r => r.Count));

        foreach (var r in rows)
        {
            double pct = r.Area > 0 ? (r.Area / maxArea) : ((double)r.Count / maxCount);
            var rowGrid = new Grid { Margin = new Thickness(0, 3, 0, 5) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });

            var lbl = new TextBlock { Text = r.Label, FontSize = 11.2, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(lbl, 0);

            var track = new Border { Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)), CornerRadius = new CornerRadius(4), Height = 16, Margin = new Thickness(8, 0, 8, 0) };
            var fill = new Border
            {
                Background = new SolidColorBrush(barColor),
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = Math.Max(6, pct * 320.0)
            };
            track.Child = fill;
            Grid.SetColumn(track, 1);

            var val = new TextBlock
            {
                Text = $"{r.Count} قطعه  ({PersianTextHelper.FormatNumber(r.Area, 1, _fa)} m²)",
                FontSize = 10.8,
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Grid.SetColumn(val, 2);

            rowGrid.Children.Add(lbl);
            rowGrid.Children.Add(track);
            rowGrid.Children.Add(val);
            panel.Children.Add(rowGrid);
        }
    }

    private void BtnExportDashboardExcel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "ذخیره گزارش آماری مدیریتی در اکسل",
            Filter = "فایل اکسل (*.xlsx)|*.xlsx",
            FileName = $"NegarestanCAD_Dashboard_{DateTime.Now:yyyyMMdd}.xlsx"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            ProjectIoService.ExportDashboardExcel(dlg.FileName, _features, _useGround);
            MessageBox.Show($"گزارش اکسل مدیریتی با موفقیت ذخیره شد:\n{dlg.FileName}", "خروجی اکسل", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطا در ساخت فایل اکسل:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
