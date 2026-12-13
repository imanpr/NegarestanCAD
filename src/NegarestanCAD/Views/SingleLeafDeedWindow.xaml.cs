using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class SingleLeafDeedWindow : Window
{
    private readonly CadRenderModel? _cad;
    private readonly bool _isNorthern;
    private bool _isLoaded;

    public List<WorldPoint>? ResultPolygon { get; private set; }
    public string ResultOwnerName => string.IsNullOrWhiteSpace(TxtOwnerName.Text) ? "سند تک‌برگ" : TxtOwnerName.Text.Trim();
    public string ResultParcelNumber => TxtParcelNo.Text.Trim();
    public string ResultJamCode => TxtJamCode.Text.Trim();
    public int ResultUtmZone => int.TryParse(TxtZone.Text, out int z) && z >= 1 && z <= 60 ? z : 41;
    public string ResultNote { get; private set; } = string.Empty;

    public SingleLeafDeedWindow(CadRenderModel? cad, int defaultZone, bool isNorthern, double? initialX = null, double? initialY = null)
    {
        InitializeComponent();
        _cad = cad;
        _isNorthern = isNorthern;
        TxtZone.Text = defaultZone.ToString(CultureInfo.InvariantCulture);

        if (initialX.HasValue && initialY.HasValue && initialX.Value > 100000)
        {
            TxtCenterX.Text = initialX.Value.ToString("F3", CultureInfo.InvariantCulture);
            TxtCenterY.Text = initialY.Value.ToString("F3", CultureInfo.InvariantCulture);
            TxtJamCode.Text = JamDeedPlacementService.BuildJamCode(initialX.Value, initialY.Value, defaultZone);
            UpdateGeoPreview();
        }
        _isLoaded = true;
        UpdateHypotheticalPreview();
    }

    private void BtnParseJam_Click(object sender, RoutedEventArgs e)
    {
        if (!JamDeedPlacementService.TryParseJamCode(TxtJamCode.Text, out double x, out double y, out int zone, out string err))
        {
            AppDialog.Show(err, "کد جام نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        TxtCenterX.Text = x.ToString("F3", CultureInfo.InvariantCulture);
        TxtCenterY.Text = y.ToString("F3", CultureInfo.InvariantCulture);
        TxtZone.Text = zone.ToString(CultureInfo.InvariantCulture);
        UpdateGeoPreview();
        UpdateHypotheticalPreview();
        if (_cad != null) BtnSearchDwg_Click(sender, e);
    }

    private void BtnBuildJam_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetCenter(out double x, out double y, out int zone))
        {
            AppDialog.Show("ابتدا مقادیر معتبر X، Y و زون UTM را وارد کنید.", "ورودی ناقص", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        TxtJamCode.Text = JamDeedPlacementService.BuildJamCode(x, y, zone);
        UpdateGeoPreview();
    }

    private void UpdateGeoPreview()
    {
        if (!TryGetCenter(out double x, out double y, out int zone))
        {
            TxtGeoPreview.Text = string.Empty;
            return;
        }
        var (lat, lon) = CoordinateConverter.UtmToLatLon(x, y, zone, _isNorthern);
        TxtGeoPreview.Text = $"Lat/Lon: {lat:F6}, {lon:F6}   |   Zone {zone}{(_isNorthern ? "N" : "S")}";
    }

    private void PolygonType_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded) return;
        bool isPent = RbPentagon.IsChecked == true;
        PnlSide5.Visibility = isPent ? Visibility.Visible : Visibility.Collapsed;
        LblSide1.Text = isPent ? "ضلع اول (A→B):" : "ضلع شمال (A→B):";
        LblSide2.Text = isPent ? "ضلع دوم (B→C):" : "ضلع شرق (B→C):";
        LblSide3.Text = isPent ? "ضلع سوم (C→D):" : "ضلع جنوب (C→D):";
        LblSide4.Text = isPent ? "ضلع چهارم (D→E):" : "ضلع غرب (D→A):";
        UpdateHypotheticalPreview();
    }

    private void TransformControl_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isLoaded) return;
        TxtRotValue.Text = $"{SldRotation.Value:F1}°";
        UpdateHypotheticalPreview();
    }

    private void OffsetText_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_isLoaded) return;
        UpdateHypotheticalPreview();
    }

    private void BtnSearchDwg_Click(object sender, RoutedEventArgs e)
    {
        if (_cad == null)
        {
            AppDialog.Show("هیچ فایل DWG بارگذاری نشده است. می‌توانید از حالت ۲ (چندضلعی فرضی) استفاده کنید.", "فایل DWG موجود نیست", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!TryGetCenter(out double x, out double y, out _))
        {
            AppDialog.Show("ابتدا کد جام یا مختصات X و Y را وارد کنید.", "ورودی ناقص", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        double? deedArea = TryParseOptDouble(TxtDeedArea.Text);
        var sides = GetSideLengths();
        var matches = JamDeedPlacementService.FindMatchingDwgParcels(_cad, x, y, deedArea, sides, 30.0);
        LstDwgMatches.ItemsSource = matches;
        if (matches.Count > 0)
            LstDwgMatches.SelectedIndex = 0;
        else
            AppDialog.Show("در شعاع ۳۰ متری این نقطه، قطعه بسته‌ای در DWG پیدا نشد. از حالت ۲ (ساخت چندضلعی فرضی) استفاده کنید.", "نتیجه‌ای یافت نشد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnAutoAlign_Click(object sender, RoutedEventArgs e)
    {
        if (_cad == null || !TryGetCenter(out double x, out double y, out _))
        {
            AppDialog.Show("برای هم‌ترازسازی خودکار باید فایل DWG بارگذاری شده و نقطه UTM معتبر وارد شده باشد.", "اطلاع", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var ang = JamDeedPlacementService.DetectNearestDwgAzimuthDeg(_cad, x, y, 45.0);
        if (!ang.HasValue)
        {
            AppDialog.Show("خط معبر یا پلاکی در شعاع ۴۵ متری این نقطه در DWG یافت نشد.", "اطلاع", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SldRotation.Value = ang.Value;
        TxtRotValue.Text = $"{ang.Value:F1}°";
        UpdateHypotheticalPreview();
    }

    private void UpdateHypotheticalPreview()
    {
        if (!TryGetCenter(out double x, out double y, out _))
        {
            TxtHypoSummary.Text = "مختصات نقطه مرکزی را وارد کنید.";
            return;
        }
        var poly = BuildCurrentHypothetical(x, y);
        double area = Math.Abs(GeometryAnalysisService.SignedArea(poly));
        TxtHypoSummary.Text = $"پیش‌نمایش: {poly.Count} گوشه | مساحت محاسبه‌شده: {area:F2} m² | زاویه: {SldRotation.Value:F1}°";
    }

    private List<WorldPoint> BuildCurrentHypothetical(double x, double y)
    {
        var sides = GetSideLengths();
        double? deedArea = TryParseOptDouble(TxtDeedArea.Text);
        double rot = SldRotation.Value;
        double dx = TryParseOptDouble(TxtOffsetX.Text) ?? 0;
        double dy = TryParseOptDouble(TxtOffsetY.Text) ?? 0;

        if (RbPentagon.IsChecked == true)
            return JamDeedPlacementService.BuildHypotheticalPentagon(x, y, sides, rot, dx, dy);

        return JamDeedPlacementService.BuildHypotheticalQuad(
            x, y,
            sides.Count > 0 ? sides[0] : 14,
            sides.Count > 1 ? sides[1] : 28,
            sides.Count > 2 ? sides[2] : 14,
            sides.Count > 3 ? sides[3] : 28,
            deedArea, rot, dx, dy);
    }

    private void BtnApplyDwgMatch_Click(object sender, RoutedEventArgs e)
    {
        if (LstDwgMatches.SelectedItem is not DwgParcelMatchCandidate match)
        {
            AppDialog.Show("ابتدا یک قطعه از لیست نتایج DWG انتخاب کنید.", "انتخاب قطعه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ResultPolygon = match.Vertices;
        ResultNote = $"جانمایی سند تک‌برگ (تطبیق DWG لایه {match.SourceLayer} — تطابق {match.MatchScorePercent:F0}%) | کد جام: {TxtJamCode.Text.Trim()}";
        DialogResult = true;
        Close();
    }

    private void BtnApplyHypothetical_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetCenter(out double x, out double y, out _))
        {
            AppDialog.Show("ابتدا کد جام یا مختصات X و Y را وارد کنید.", "ورودی ناقص", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ResultPolygon = BuildCurrentHypothetical(x, y);
        ResultNote = $"جانمایی فرضی سند تک‌برگ (زاویه {SldRotation.Value:F1}°) | کد جام: {TxtJamCode.Text.Trim()}";
        DialogResult = true;
        Close();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private bool TryGetCenter(out double x, out double y, out int zone)
    {
        x = y = 0;
        zone = ResultUtmZone;
        return TryParseDouble(TxtCenterX.Text, out x) && TryParseDouble(TxtCenterY.Text, out y) && x > 100000 && y > 1000000;
    }

    private List<double> GetSideLengths()
    {
        var list = new List<double>();
        if (TryParseDouble(TxtSide1.Text, out double s1)) list.Add(s1);
        if (TryParseDouble(TxtSide2.Text, out double s2)) list.Add(s2);
        if (TryParseDouble(TxtSide3.Text, out double s3)) list.Add(s3);
        if (TryParseDouble(TxtSide4.Text, out double s4)) list.Add(s4);
        if (RbPentagon.IsChecked == true && TryParseDouble(TxtSide5.Text, out double s5)) list.Add(s5);
        return list;
    }

    private static bool TryParseDouble(string? s, out double val)
    {
        val = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        string clean = s.Trim()
            .Replace('۰', '0').Replace('۱', '1').Replace('۲', '2').Replace('۳', '3').Replace('۴', '4')
            .Replace('۵', '5').Replace('۶', '6').Replace('۷', '7').Replace('۸', '8').Replace('۹', '9')
            .Replace('/', '.').Replace('،', '.');
        return double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out val);
    }

    private static double? TryParseOptDouble(string? s)
        => TryParseDouble(s, out double v) ? v : null;
}
