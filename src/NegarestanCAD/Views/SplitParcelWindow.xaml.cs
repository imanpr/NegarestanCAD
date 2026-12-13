using NegarestanCAD.Services;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using NegarestanCAD.Models;

namespace NegarestanCAD.Views;

public enum ParcelSplitMode
{
    EqualParts,
    TwoAxisGrid,
    CustomArea
}

public partial class SplitParcelWindow : Window
{
    private readonly double _totalArea;
    private bool _syncingAngle;

    public ParcelSplitMode SplitMode { get; private set; } = ParcelSplitMode.EqualParts;
    public int EqualPartsCount { get; private set; } = 2;
    public int GridRows { get; private set; } = 2;
    public int GridCols { get; private set; } = 2;
    public double TargetAreaSqMeters { get; private set; }
    public double CutAngleDegrees { get; private set; }

    public SplitParcelWindow(string featureName, double totalAreaSqMeters, IReadOnlyList<SurveyPoint>? points = null)
    {
        InitializeComponent();
        FontFamily = App.PersianFontFamily;
        _totalArea = totalAreaSqMeters;
        TargetAreaSqMeters = totalAreaSqMeters * 0.5;

        TxtParcelInfo.Text = $"محدوده: {featureName}  |  مساحت کل: {totalAreaSqMeters:N2} مترمربع";
        TxtTargetArea.Text = Math.Round(totalAreaSqMeters * 0.5, 2).ToString(CultureInfo.InvariantCulture);

        PopulateEdgeAlignOptions(points);
        UpdatePreviewSummary();
    }

    private void PopulateEdgeAlignOptions(IReadOnlyList<SurveyPoint>? points)
    {
        CmbEdgeAlign.Items.Clear();
        CmbEdgeAlign.Items.Add(new ComboBoxItem { Content = "انتخاب دستی زاویه (اسلایدر پایین)", Tag = -1.0 });

        if (points != null && points.Count >= 3)
        {
            double longestLen = -1;
            int longestIdx = -1;
            var edgeItems = new List<(string label, double angle, double len)>();

            for (int i = 0; i < points.Count; i++)
            {
                var p1 = points[i];
                var p2 = points[(i + 1) % points.Count];
                double dx = p2.Easting - p1.Easting;
                double dy = p2.Northing - p1.Northing;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 0.5) continue;

                double edgeDeg = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                if (edgeDeg < 0) edgeDeg += 180.0;
                if (edgeDeg >= 180.0) edgeDeg -= 180.0;

                double parallelCutAngle = (edgeDeg + 90.0) % 180.0;
                double perpCutAngle = edgeDeg % 180.0;

                if (len > longestLen)
                {
                    longestLen = len;
                    longestIdx = edgeItems.Count;
                }
                edgeItems.Add(($"عمود بر ضلع {p1.Label}–{p2.Label} ({len:N1}m) — تقسیم در طول این ضلع", perpCutAngle, len));
                edgeItems.Add(($"هم‌راستا با ضلع {p1.Label}–{p2.Label} ({len:N1}m) — برش موازی ضلع", parallelCutAngle, len));
            }

            foreach (var item in edgeItems)
                CmbEdgeAlign.Items.Add(new ComboBoxItem { Content = item.label, Tag = item.angle });

            // پیش‌فرض هوشمند: عمود بر بلندترین ضلع ملک (تا ملک دقیقاً در راستای محور خودش افراز شود)
            if (longestIdx >= 0)
                CmbEdgeAlign.SelectedIndex = longestIdx + 1;
            else
                CmbEdgeAlign.SelectedIndex = 0;
        }
        else
        {
            CmbEdgeAlign.SelectedIndex = 0;
        }
    }

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (PnlEqualParts == null) return;
        PnlEqualParts.IsEnabled = RdoEqualParts.IsChecked == true;
        PnlGridSplit.IsEnabled = RdoGridSplit.IsChecked == true;
        PnlCustomArea.IsEnabled = RdoCustomArea.IsChecked == true;
        UpdatePreviewSummary();
    }

    private void BtnQuickParts_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string s)
        {
            RdoEqualParts.IsChecked = true;
            TxtPartsCount.Text = s;
            UpdatePreviewSummary();
        }
    }

    private void CmbEdgeAlign_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbEdgeAlign.SelectedItem is ComboBoxItem cbi && cbi.Tag is double ang && ang >= 0)
            SetAngle(ang);
    }

    private void BtnQuickAngle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && double.TryParse(b.Tag?.ToString(), CultureInfo.InvariantCulture, out double ang))
        {
            CmbEdgeAlign.SelectedIndex = 0;
            SetAngle(ang);
        }
    }

    private void SetAngle(double deg)
    {
        _syncingAngle = true;
        deg = ((deg % 180.0) + 180.0) % 180.0;
        SldAngle.Value = deg;
        TxtAngleDeg.Text = Math.Round(deg, 1).ToString(CultureInfo.InvariantCulture);
        _syncingAngle = false;
        UpdatePreviewSummary();
    }

    private void SldAngle_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingAngle || TxtAngleDeg == null) return;
        _syncingAngle = true;
        TxtAngleDeg.Text = Math.Round(SldAngle.Value, 1).ToString(CultureInfo.InvariantCulture);
        _syncingAngle = false;
        UpdatePreviewSummary();
    }

    private void TxtAngleDeg_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingAngle || SldAngle == null) return;
        if (double.TryParse(TxtAngleDeg.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double deg))
        {
            _syncingAngle = true;
            SldAngle.Value = Math.Clamp(deg, 0, 180);
            _syncingAngle = false;
        }
    }

    private void AnyParam_TextChanged(object sender, TextChangedEventArgs e) => UpdatePreviewSummary();

    private void UpdatePreviewSummary()
    {
        if (TxtPreviewSummary == null) return;
        if (RdoEqualParts.IsChecked == true)
        {
            int n = int.TryParse(TxtPartsCount.Text.Trim(), out int v) ? Math.Clamp(v, 2, 20) : 2;
            TxtPreviewSummary.Text = $"نتیجه: {n} قطعه مساوی، هر قطعه ≈ {_totalArea / n:N2} مترمربع (زاویه برش {SldAngle.Value:0.#}°)";
        }
        else if (RdoGridSplit.IsChecked == true)
        {
            int r = int.TryParse(TxtGridRows.Text.Trim(), out int rv) ? Math.Clamp(rv, 1, 8) : 2;
            int c = int.TryParse(TxtGridCols.Text.Trim(), out int cv) ? Math.Clamp(cv, 1, 8) : 2;
            int tot = r * c;
            TxtPreviewSummary.Text = $"نتیجه شطرنجی دو محوره: {r} × {c} = {tot} قطعه مساوی، هر قطعه ≈ {_totalArea / Math.Max(1, tot):N2} مترمربع (محور ۱: {SldAngle.Value:0.#}° | محور ۲: {(SldAngle.Value + 90) % 180:0.#}°)";
        }
        else
        {
            double a = double.TryParse(TxtTargetArea.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double av) ? av : _totalArea * 0.5;
            double rem = Math.Max(0, _totalArea - a);
            TxtPreviewSummary.Text = $"نتیجه: قطعه اول = {a:N2} m²  |  باقیمانده = {rem:N2} m² (زاویه برش {SldAngle.Value:0.#}°)";
        }
    }

    private void BtnSplit_Click(object sender, RoutedEventArgs e)
    {
        CutAngleDegrees = SldAngle.Value;

        if (RdoEqualParts.IsChecked == true)
        {
            if (!int.TryParse(TxtPartsCount.Text.Trim(), out int n) || n < 2 || n > 20)
            {
                AppDialog.Show("تعداد قطعات باید عددی بین ۲ تا ۲۰ باشد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SplitMode = ParcelSplitMode.EqualParts;
            EqualPartsCount = n;
        }
        else if (RdoGridSplit.IsChecked == true)
        {
            if (!int.TryParse(TxtGridRows.Text.Trim(), out int r) || r < 1 || r > 8 ||
                !int.TryParse(TxtGridCols.Text.Trim(), out int c) || c < 1 || c > 8 || (r * c < 2))
            {
                AppDialog.Show("تعداد ردیف و ستون باید بین ۱ تا ۸ و مجموع قطعات حداقل ۲ باشد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SplitMode = ParcelSplitMode.TwoAxisGrid;
            GridRows = r;
            GridCols = c;
        }
        else
        {
            if (!double.TryParse(TxtTargetArea.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double val)
                || val <= 0.5 || val >= _totalArea - 0.5)
            {
                AppDialog.Show($"مساحت باید عددی بین 1 تا {_totalArea - 1:N1} مترمربع باشد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SplitMode = ParcelSplitMode.CustomArea;
            TargetAreaSqMeters = val;
        }

        DialogResult = true;
        Close();
    }
}
