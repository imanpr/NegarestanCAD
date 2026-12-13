using System.Globalization;
using System.Windows;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class ParcelOverlapAndFootprintWindow : Window
{
    private readonly SurveyFeature _activeFeature;
    private readonly IReadOnlyList<SurveyFeature> _allFeatures;
    private readonly CadRenderModel? _cad;
    private List<ParcelOverlapResult> _overlaps = new();
    private BuildingFootprintResult? _lastFootprint;
    private bool _isLoaded;

    // نتایج بازگشتی به MainWindow
    public List<List<WorldPoint>>? HighlightOverlapPolygons { get; private set; }
    public List<WorldPoint>? NewFeaturePolygonToAdd { get; private set; }
    public string? NewFeatureNameToAdd { get; private set; }
    public string? NewFeatureColorToAdd { get; private set; }
    public List<WorldPoint>? ReplaceActivePoints { get; private set; }

    public ParcelOverlapAndFootprintWindow(
        SurveyFeature activeFeature,
        IReadOnlyList<SurveyFeature> allFeatures,
        CadRenderModel? cad,
        int initialTabIndex = 0)
    {
        InitializeComponent();
        _activeFeature = activeFeature;
        _allFeatures = allFeatures;
        _cad = cad;

        TxtHeaderTitle.Text = $"تحلیل پیشرفته: {activeFeature.EffectiveOwnerName}";
        TxtHeaderStats.Text = $"مساحت: {activeFeature.Metrics.GroundAreaSqMeters:F2} m² | {activeFeature.Points.Count} گوشه";
        TxtTargetArea.Text = activeFeature.Metrics.GroundAreaSqMeters.ToString("F2", CultureInfo.InvariantCulture);

        if (activeFeature.AllowedOccupancyPercent > 0)
            TxtOccPercent.Text = activeFeature.AllowedOccupancyPercent.ToString("0.#", CultureInfo.InvariantCulture);
        if (activeFeature.AllowedFloors > 0)
            TxtFloors.Text = activeFeature.AllowedFloors.ToString(CultureInfo.InvariantCulture);

        // پر کردن لیست محدوده دوم برای تجمیع/تفریق
        var others = allFeatures.Where(f => f.Id != activeFeature.Id && f.IsClosedPolygon && f.Points.Count >= 3).ToList();
        CmbSecondFeature.ItemsSource = others;
        if (others.Count > 0) CmbSecondFeature.SelectedIndex = 0;

        // پر کردن نقاط مبنا و اضلاع
        CmbBasePoint.Items.Add("مرکز ثقل محدوده");
        foreach (var pt in activeFeature.Points)
            CmbBasePoint.Items.Add($"گوشه {pt.Label} ({pt.Easting:F1}, {pt.Northing:F1})");
        CmbBasePoint.SelectedIndex = 0;

        for (int i = 0; i < activeFeature.Points.Count; i++)
        {
            string a = activeFeature.Points[i].Label;
            string b = activeFeature.Points[(i + 1) % activeFeature.Points.Count].Label;
            CmbAdjustEdge.Items.Add($"ضلع {a} → {b}");
        }
        if (CmbAdjustEdge.Items.Count > 0) CmbAdjustEdge.SelectedIndex = 0;

        MainTabs.SelectedIndex = Math.Clamp(initialTabIndex, 0, 2);
        _isLoaded = true;

        RunOverlapCheck();
        RunFrontageAnalysis();
    }

    private void RunOverlapCheck()
    {
        _overlaps = CadToolsService.DetectParcelOverlaps(_activeFeature, _allFeatures);
        DgOverlaps.ItemsSource = _overlaps;
        TxtOverlapSummary.Text = _overlaps.Count == 0
            ? "✅ هیچ‌گونه تداخل یا معارضی با سایر پرونده‌های ثبت‌شده در پروژه یافت نشد."
            : $"⚠️ {_overlaps.Count} مورد همپوشانی/تعارض با سایر املاک شناسایی شد (مجموع مساحت تداخل: {_overlaps.Sum(o => o.OverlapAreaSqMeters):F2} m²).";
    }

    private void RunFrontageAnalysis()
    {
        var report = CadToolsService.AnalyzeParcelFrontage(_activeFeature, _cad);
        TxtFrontageSummary.Text = report.SummaryText;
        DgFrontage.ItemsSource = report.Edges;
    }

    private void BtnRefreshOverlap_Click(object sender, RoutedEventArgs e) => RunOverlapCheck();

    private void BtnHighlightOverlaps_Click(object sender, RoutedEventArgs e)
    {
        if (_overlaps.Count == 0)
        {
            AppDialog.Show("تداخلی برای نمایش روی نقشه وجود ندارد.", "اطلاع", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        HighlightOverlapPolygons = _overlaps.Where(o => o.OverlapPolygon.Count >= 3).Select(o => o.OverlapPolygon).ToList();
        DialogResult = true;
        Close();
    }

    private void BtnSaveOverlapParcel_Click(object sender, RoutedEventArgs e)
    {
        if (DgOverlaps.SelectedItem is not ParcelOverlapResult sel || sel.OverlapPolygon.Count < 3)
        {
            AppDialog.Show("ابتدا یک ردیف تداخل را از جدول انتخاب کنید.", "انتخاب تداخل", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        NewFeaturePolygonToAdd = sel.OverlapPolygon;
        NewFeatureNameToAdd = $"تعارض با {sel.OtherName}";
        NewFeatureColorToAdd = "#F43F5E";
        DialogResult = true;
        Close();
    }

    private void FootprintMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded) return;
        bool pct = RbFootprintPercent.IsChecked == true;
        PnlFootprintPercent.Visibility = pct ? Visibility.Visible : Visibility.Collapsed;
        PnlFootprintSetbacks.Visibility = pct ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BtnCalcFootprint_Click(object sender, RoutedEventArgs e)
    {
        bool pctMode = RbFootprintPercent.IsChecked == true;
        double occ = ParseD(TxtOccPercent.Text, 60);
        double extra = ParseD(TxtExtraDepth.Text, 2);
        int floors = Math.Max(1, (int)Math.Round(ParseD(TxtFloors.Text, 2)));
        bool fromNorth = CmbBuildSide.SelectedIndex == 0;

        _lastFootprint = CadToolsService.BuildBuildingFootprint(
            _activeFeature,
            pctMode, occ, extra, fromNorth,
            ParseD(TxtSetNorth.Text, 0),
            ParseD(TxtSetSouth.Text, 4),
            ParseD(TxtSetEast.Text, 0),
            ParseD(TxtSetWest.Text, 0),
            floors);

        TxtFootprintResult.Text = _lastFootprint.Summary;
    }

    private void BtnSaveFootprint_Click(object sender, RoutedEventArgs e)
    {
        if (_lastFootprint == null || _lastFootprint.FootprintPolygon.Count < 3)
            BtnCalcFootprint_Click(sender, e);

        if (_lastFootprint == null || _lastFootprint.FootprintPolygon.Count < 3)
        {
            AppDialog.Show("محدوده پاکات ساختمانی معتبر تولید نشد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        NewFeaturePolygonToAdd = _lastFootprint.FootprintPolygon;
        NewFeatureNameToAdd = $"پاکات ساختمانی ({_activeFeature.EffectiveOwnerName})";
        NewFeatureColorToAdd = "#F59E0B";
        DialogResult = true;
        Close();
    }

    private void BtnUnion_Click(object sender, RoutedEventArgs e)
    {
        if (CmbSecondFeature.SelectedItem is not SurveyFeature other)
        {
            AppDialog.Show("محدوده دومی برای تجمیع وجود ندارد.", "تجمیع", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var a = _activeFeature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        var b = other.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        var merged = CadToolsService.UnionPolygons(a, b);
        if (merged.Count < 3)
        {
            AppDialog.Show("تجمیع این دو محدوده امکان‌پذیر نشد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        NewFeaturePolygonToAdd = merged;
        NewFeatureNameToAdd = $"تجمیع {_activeFeature.Name} + {other.Name}";
        NewFeatureColorToAdd = "#10B981";
        DialogResult = true;
        Close();
    }

    private void BtnSubtract_Click(object sender, RoutedEventArgs e)
    {
        if (CmbSecondFeature.SelectedItem is not SurveyFeature other)
        {
            AppDialog.Show("محدوده دومی برای تفریق وجود ندارد.", "تفریق", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var a = _activeFeature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        var b = other.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        var diff = CadToolsService.SubtractPolygon(a, b);
        if (diff.Count < 3)
        {
            AppDialog.Show("تفریق این دو محدوده نتیجه معتبری نداشت.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        NewFeaturePolygonToAdd = diff;
        NewFeatureNameToAdd = $"باقیمانده پس از کسر {other.Name}";
        NewFeatureColorToAdd = "#A855F7";
        DialogResult = true;
        Close();
    }

    private void BtnApplyTransform_Click(object sender, RoutedEventArgs e)
    {
        double dx = ParseD(TxtMoveX.Text, 0);
        double dy = ParseD(TxtMoveY.Text, 0);
        double rot = ParseD(TxtRotateDeg.Text, 0);
        double scale = Math.Max(0.01, ParseD(TxtScaleFactor.Text, 1.0));

        var pts = _activeFeature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        WorldPoint basePt = CmbBasePoint.SelectedIndex <= 0
            ? new WorldPoint(_activeFeature.Metrics.CentroidX, _activeFeature.Metrics.CentroidY)
            : pts[Math.Clamp(CmbBasePoint.SelectedIndex - 1, 0, pts.Count - 1)];

        ReplaceActivePoints = CadToolsService.TransformPoints(pts, dx, dy, rot, scale, basePt);
        DialogResult = true;
        Close();
    }

    private void BtnAdjustExactArea_Click(object sender, RoutedEventArgs e)
    {
        double target = ParseD(TxtTargetArea.Text, 0);
        if (target < 1.0)
        {
            AppDialog.Show("لطفاً مساحت هدف معتبری وارد کنید.", "ورودی ناقص", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        int edgeIdx = Math.Max(0, CmbAdjustEdge.SelectedIndex);
        var pts = _activeFeature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        var (adjusted, shift, finalArea) = CadToolsService.AdjustEdgeToExactArea(pts, edgeIdx, target);

        var confirm = AppDialog.Show(
            $"ضلع انتخاب‌شده به میزان {shift:F3} متر جابه‌جا می‌شود تا مساحت دقیقاً به {finalArea:F2} مترمربع برسد.\nآیا اعمال شود؟",
            "تنظیم دقیق مساحت",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        ReplaceActivePoints = adjusted;
        DialogResult = true;
        Close();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private static double ParseD(string? s, double fallback)
    {
        if (string.IsNullOrWhiteSpace(s)) return fallback;
        string clean = s.Trim()
            .Replace('۰', '0').Replace('۱', '1').Replace('۲', '2').Replace('۳', '3').Replace('۴', '4')
            .Replace('۵', '5').Replace('۶', '6').Replace('۷', '7').Replace('۸', '8').Replace('۹', '9')
            .Replace('/', '.').Replace('،', '.');
        return double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;
    }
}
