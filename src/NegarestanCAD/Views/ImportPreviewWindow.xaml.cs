using NegarestanCAD.Services;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using NegarestanCAD.Models;

namespace NegarestanCAD.Views;

public partial class ImportPreviewWindow : Window
{
    public sealed class ImportFeatureOption
    {
        public bool IsSelected { get; set; } = true;
        public SurveyFeature Feature { get; set; } = null!;
        public string DisplayTitle => string.IsNullOrWhiteSpace(Feature.ParcelNumber)
            ? Feature.Name
            : $"{Feature.Name} (پلاک {Feature.ParcelNumber})";
        public string DisplayMeta =>
            $"{Feature.Points.Count} نقطه | مالک: {Feature.EffectiveOwnerName} | {(Feature.Metrics.IsPolygonClosed ? $"مساحت {Feature.Metrics.GroundAreaSqMeters:N1} m²" : $"طول {Feature.Metrics.GroundPerimeterMeters:N1} m")}";
    }

    private readonly List<ImportFeatureOption> _options;

    public List<SurveyFeature> SelectedFeatures { get; private set; } = new();
    public bool ReplaceActiveFeature => RbReplaceActive.IsChecked == true;

    public ImportPreviewWindow(string filePath, List<SurveyFeature> parsedFeatures)
    {
        InitializeComponent();

        _options = parsedFeatures.Select(f => new ImportFeatureOption { IsSelected = true, Feature = f }).ToList();
        LstImportFeatures.ItemsSource = _options;
        if (_options.Count > 0) LstImportFeatures.SelectedIndex = 0;

        int totalPts = parsedFeatures.Sum(f => f.Points.Count);
        TxtSummary.Text = $"فایل: {Path.GetFileName(filePath)}  |  تعداد محدوده: {parsedFeatures.Count}  |  مجموع نقاط: {totalPts}";
    }

    private void LstImportFeatures_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LstImportFeatures.SelectedItem is ImportFeatureOption opt)
            LstPreviewPoints.ItemsSource = opt.Feature.Points;
    }

    private void BtnConfirm_Click(object sender, RoutedEventArgs e)
    {
        SelectedFeatures = _options.Where(o => o.IsSelected).Select(o => o.Feature).ToList();
        if (SelectedFeatures.Count == 0)
        {
            AppDialog.Show("حداقل یک محدوده را برای ایمپورت انتخاب کنید.", "هشدار", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
