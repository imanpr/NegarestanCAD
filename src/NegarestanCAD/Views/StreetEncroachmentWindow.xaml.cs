using System.Windows;
using System.Windows.Controls;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public enum EncroachmentApplyMode
{
    None,
    ReportOnly,
    ExtractClearOnly,
    ExtractEncroachmentOnly,
    ExtractBothParts
}

public partial class StreetEncroachmentWindow : Window
{
    private readonly SurveyFeature _feature;
    private readonly CadRenderModel? _cadModel;
    private readonly int _utmZone;
    private readonly bool _isNorthern;
    private StreetEncroachmentService.EncroachmentAnalysisResult _result = new();

    public EncroachmentApplyMode SelectedApplyMode { get; private set; } = EncroachmentApplyMode.None;
    public StreetEncroachmentService.EncroachmentAnalysisResult AnalysisResult => _result;

    public StreetEncroachmentWindow(SurveyFeature feature, CadRenderModel? cadModel, int utmZone, bool isNorthern)
    {
        InitializeComponent();
        _feature = feature;
        _cadModel = cadModel;
        _utmZone = utmZone;
        _isNorthern = isNorthern;

        CmbReferenceLayer.Items.Add(new ComboBoxItem { Content = "تشخیص هوشمند خودکار (لایه‌های معبر و کاربری)", Tag = "__AUTO__" });
        if (_cadModel != null)
        {
            foreach (var l in _cadModel.Layers.Where(x => x.IsVisible).OrderBy(x => x.Name))
                CmbReferenceLayer.Items.Add(new ComboBoxItem { Content = l.Name, Tag = l.Name });
        }
        CmbReferenceLayer.SelectedIndex = 0;
        RunAnalysis();
    }

    private void RunAnalysis()
    {
        string? layerTag = (CmbReferenceLayer.SelectedItem as ComboBoxItem)?.Tag as string;
        _result = StreetEncroachmentService.AnalyzeAndSplit(_feature, _cadModel, layerTag);
        BindResultToUi();
    }

    private void BindResultToUi()
    {
        TxtSummary.Text = _result.SummaryMessage;
        TxtGrossArea.Text = $"{_result.GrossAreaSqMeters:N2} م²";
        TxtEncroachArea.Text = $"{_result.EncroachmentAreaSqMeters:N2} م²";
        TxtClearArea.Text = $"{_result.ClearAreaSqMeters:N2} م²";
        TxtPercent.Text = $"{_result.EncroachmentPercent:N1}٪";

        DgClearPoints.ItemsSource = ToSurveyPoints(_result.ClearPolygon);
        DgEncroachPoints.ItemsSource = ToSurveyPoints(_result.EncroachmentPolygon);
        BtnSwapHalves.IsEnabled = _result.HasEncroachment;
    }

    private List<SurveyPoint> ToSurveyPoints(List<WorldPoint> pts)
    {
        var list = new List<SurveyPoint>(pts.Count);
        foreach (var wp in pts)
        {
            var g = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, _utmZone, _isNorthern);
            list.Add(new SurveyPoint
            {
                Easting = Math.Round(wp.X, 3),
                Northing = Math.Round(wp.Y, 3),
                Latitude = g.Latitude,
                Longitude = g.Longitude,
                UtmZone = _utmZone,
                IsNorthernHemisphere = _isNorthern
            });
        }
        GeometryCalculator.ReindexAndRelabel(list);
        return list;
    }

    private void CmbReferenceLayer_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) RunAnalysis();
    }

    private void BtnReanalyze_Click(object sender, RoutedEventArgs e) => RunAnalysis();

    private void BtnSwapHalves_Click(object sender, RoutedEventArgs e)
    {
        if (!_result.HasEncroachment) return;
        (_result.ClearPolygon, _result.EncroachmentPolygon) = (_result.EncroachmentPolygon, _result.ClearPolygon);
        (_result.ClearAreaSqMeters, _result.EncroachmentAreaSqMeters) = (_result.EncroachmentAreaSqMeters, _result.ClearAreaSqMeters);
        _result.SummaryMessage =
            $"بخش‌ها جابجا شدند ({_result.DetectedSourceDescription}). " +
            $"مقدار {_result.EncroachmentAreaSqMeters:N2} مترمربع ({_result.EncroachmentPercent:N1}٪) در مسیر معبر و " +
            $"{_result.ClearAreaSqMeters:N2} مترمربع بلامانع محاسبه شد.";
        BindResultToUi();
    }

    private void BtnApply_Click(object sender, RoutedEventArgs e)
    {
        if (RbReportOnly.IsChecked == true) SelectedApplyMode = EncroachmentApplyMode.ReportOnly;
        else if (RbClearOnly.IsChecked == true) SelectedApplyMode = EncroachmentApplyMode.ExtractClearOnly;
        else if (RbEncroachOnly.IsChecked == true) SelectedApplyMode = EncroachmentApplyMode.ExtractEncroachmentOnly;
        else if (RbBothParts.IsChecked == true) SelectedApplyMode = EncroachmentApplyMode.ExtractBothParts;

        if (!_result.HasEncroachment && SelectedApplyMode != EncroachmentApplyMode.ReportOnly)
        {
            AppDialog.Show("تداخلی برای برش هندسی یافت نشد؛ می‌توانید لایه مرجع را تغییر دهید یا گزینه «فقط ثبت در گزارش ملک» را انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        DialogResult = true;
        Close();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        SelectedApplyMode = EncroachmentApplyMode.None;
        DialogResult = false;
        Close();
    }
}
