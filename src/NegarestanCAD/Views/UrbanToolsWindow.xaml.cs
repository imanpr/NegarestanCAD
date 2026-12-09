using System.Globalization;
using System.Windows;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class UrbanToolsWindow : Window
{
    public sealed class FeatureCheckItem
    {
        public SurveyFeature Feature { get; set; } = null!;
        public bool IsSelected { get; set; }
        public string DisplayTitle => $"{Feature.DisplayTitleWithDate} ({Feature.Metrics.GroundAreaSqMeters:N1} m²)";
    }

    private readonly IReadOnlyList<SurveyFeature> _allFeatures;
    private readonly SurveyFeature _activeFeature;
    private readonly AppSettings _settings;
    private readonly int _utmZone;
    private readonly bool _isNorthern;
    private readonly List<FeatureCheckItem> _mergeItems;
    private GeometryAnalysisService.EdgeSetbackResult? _lastSetbackResult;

    public List<SurveyFeature> NewFeaturesToAdd { get; } = new();
    public List<WorldPoint>? ReplaceActiveFeaturePoints { get; private set; }
    public bool DatumUpdated { get; private set; }

    public UrbanToolsWindow(
        IReadOnlyList<SurveyFeature> allFeatures,
        SurveyFeature activeFeature,
        AppSettings settings,
        int utmZone,
        bool isNorthern,
        double defaultStartX,
        double defaultStartY)
    {
        InitializeComponent();
        _allFeatures = allFeatures;
        _activeFeature = activeFeature;
        _settings = settings;
        _utmZone = utmZone;
        _isNorthern = isNorthern;

        // پر کردن لیست اضلاع محدوده فعال برای اصلاحی معبر
        for (int i = 0; i < _activeFeature.Points.Count; i++)
        {
            var a = _activeFeature.Points[i];
            var b = _activeFeature.Points[(i + 1) % _activeFeature.Points.Count];
            double len = Math.Sqrt((b.Easting - a.Easting) * (b.Easting - a.Easting) + (b.Northing - a.Northing) * (b.Northing - a.Northing));
            CmbSetbackEdge.Items.Add($"ضلع {a.Label} → {b.Label}  (طول {len:N2} متر)");
        }
        if (CmbSetbackEdge.Items.Count > 0) CmbSetbackEdge.SelectedIndex = 0;

        // تجمیع و کسر
        _mergeItems = _allFeatures.Where(f => f.IsClosedPolygon && f.Points.Count >= 3)
            .Select(f => new FeatureCheckItem { Feature = f, IsSelected = f.Id == _activeFeature.Id }).ToList();
        LstMergeFeatures.ItemsSource = _mergeItems;

        foreach (var f in _allFeatures.Where(f => f.IsClosedPolygon && f.Points.Count >= 3))
        {
            CmbSubA.Items.Add(f.Name);
            CmbSubB.Items.Add(f.Name);
        }
        if (CmbSubA.Items.Count > 0) CmbSubA.SelectedIndex = 0;
        if (CmbSubB.Items.Count > 1) CmbSubB.SelectedIndex = 1;

        // کروکی‌ساز
        TxtTravStartX.Text = defaultStartX.ToString("F3", CultureInfo.InvariantCulture);
        TxtTravStartY.Text = defaultStartY.ToString("F3", CultureInfo.InvariantCulture);

        // داتوم
        var ds = _settings.DatumShift ?? new DatumShiftSettings();
        CmbDatumPreset.SelectedIndex = ds.PresetName switch
        {
            var s when s.Contains("ITRF") || s.Contains("شمیم") => 1,
            var s when s.Contains("ED50") => 2,
            var s when s.Contains("سفارشی") => 3,
            _ => 0
        };
        TxtDx.Text = ds.DeltaX.ToString(CultureInfo.InvariantCulture);
        TxtDy.Text = ds.DeltaY.ToString(CultureInfo.InvariantCulture);
        TxtDz.Text = ds.DeltaZ.ToString(CultureInfo.InvariantCulture);
        TxtDe.Text = ds.DeltaEastingMeters.ToString(CultureInfo.InvariantCulture);
        TxtDn.Text = ds.DeltaNorthingMeters.ToString(CultureInfo.InvariantCulture);

        // تراکم، پَخ و حریم قانونی
        TxtDeductionArea.Text = _activeFeature.ReformAreaSqMeters.ToString("F2", CultureInfo.InvariantCulture);
        for (int i = 0; i < _activeFeature.Points.Count; i++)
            CmbChamferCorner.Items.Add($"گوشه {_activeFeature.Points[i].Label}");
        if (CmbChamferCorner.Items.Count > 0) CmbChamferCorner.SelectedIndex = 0;
        ChkIsProtectedZone.IsChecked = _activeFeature.IsProtectedZone;
        TxtProtectedRadius.Text = _activeFeature.ProtectedBufferMeters.ToString("0.##", CultureInfo.InvariantCulture);
        RefreshDensityAndAdjacency();
    }

    private void BtnCalcSetback_Click(object sender, RoutedEventArgs e)
    {
        if (CmbSetbackEdge.SelectedIndex < 0 || _activeFeature.Points.Count < 3)
        {
            MessageBox.Show("محدوده فعال باید حداقل ۳ نقطه داشته باشد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!double.TryParse(PersianTextHelper.ToEnglishDigits(TxtSetbackMeters.Text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out double meters) || meters <= 0)
        {
            MessageBox.Show("مقدار عقب‌نشینی باید عددی مثبت (به متر) باشد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _lastSetbackResult = GeometryAnalysisService.ComputeEdgeSetbackCut(_activeFeature.Points, CmbSetbackEdge.SelectedIndex, meters, _settings.UseGroundMeasurements);
        if (_lastSetbackResult == null)
        {
            TxtSetbackSummary.Text = "امکان اعمال این مقدار عقب‌نشینی روی ضلع انتخابی وجود ندارد (احتمالاً بزرگ‌تر از عمق زمین است).";
            BtnApplySetback.IsEnabled = false;
            return;
        }

        TxtSetbackSummary.Text =
            $"• مساحت قبل از اصلاحی: {_lastSetbackResult.BeforeAreaSqMeters:N2} مترمربع\n" +
            $"• مساحت در مسیر تعریض (اصلاحی): {_lastSetbackResult.CutAreaSqMeters:N2} مترمربع ({_lastSetbackResult.CutAreaSqMeters / _lastSetbackResult.BeforeAreaSqMeters * 100.0:F1}%)\n" +
            $"• مساحت خالص باقیمانده ملک: {_lastSetbackResult.RemainingAreaSqMeters:N2} مترمربع";
        BtnApplySetback.IsEnabled = true;
    }

    private void BtnApplySetback_Click(object sender, RoutedEventArgs e)
    {
        if (_lastSetbackResult == null) return;
        ReplaceActiveFeaturePoints = _lastSetbackResult.RemainingPolygon;
        if (ChkKeepReformStrip.IsChecked == true)
        {
            var strip = CreateFeatureFromWorldPoints($"{_activeFeature.Name} (اصلاحی معبر)", _lastSetbackResult.CutStripPolygon, "#EF4444");
            strip.CaseStatus = "در مسیر تعریض / اصلاحی";
            strip.LandUse = "معبر / اصلاحی";
            NewFeaturesToAdd.Add(strip);
        }
        DialogResult = true;
        Close();
    }

    private void BtnMergeParcels_Click(object sender, RoutedEventArgs e)
    {
        var chosen = _mergeItems.Where(i => i.IsSelected).Select(i => i.Feature).ToList();
        if (chosen.Count < 2)
        {
            MessageBox.Show("برای تجمیع حداقل ۲ محدوده را انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var mergedPts = GeometryAnalysisService.MergePolygons(chosen);
        if (mergedPts.Count < 3)
        {
            MessageBox.Show("تجمیع هندسی امکان‌پذیر نبود.", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        NewFeaturesToAdd.Add(CreateFeatureFromWorldPoints($"تجمیع ({chosen.Count} قطعه)", mergedPts, "#10B981"));
        DialogResult = true;
        Close();
    }

    private void BtnSubtractParcels_Click(object sender, RoutedEventArgs e)
    {
        var closed = _allFeatures.Where(f => f.IsClosedPolygon && f.Points.Count >= 3).ToList();
        if (CmbSubA.SelectedIndex < 0 || CmbSubB.SelectedIndex < 0 || CmbSubA.SelectedIndex == CmbSubB.SelectedIndex)
        {
            MessageBox.Show("دو محدوده متفاوت را برای عملیات تفاضل انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var fa = closed[CmbSubA.SelectedIndex];
        var fb = closed[CmbSubB.SelectedIndex];
        var diffPts = GeometryAnalysisService.SubtractPolygon(fa, fb);
        if (diffPts.Count < 3)
        {
            MessageBox.Show("نتیجه کسر قطعه معتبر نیست.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        NewFeaturesToAdd.Add(CreateFeatureFromWorldPoints($"{fa.Name} منهای {fb.Name}", diffPts, "#F59E0B"));
        DialogResult = true;
        Close();
    }

    private void BtnBuildTraverse_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(PersianTextHelper.ToEnglishDigits(TxtTravStartX.Text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out double sx) ||
            !double.TryParse(PersianTextHelper.ToEnglishDigits(TxtTravStartY.Text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out double sy))
        {
            MessageBox.Show("مختصات X و Y نقطه شروع را به‌درستی وارد کنید.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var legs = new List<GeometryAnalysisService.TraverseLeg>();
        foreach (string raw in TxtTraverseLegs.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = PersianTextHelper.ToEnglishDigits(raw.Trim());
            var parts = line.Split(new[] { ',', '،', ';', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double len) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double az))
            {
                legs.Add(new GeometryAnalysisService.TraverseLeg(len, az));
            }
        }

        if (legs.Count < 2)
        {
            MessageBox.Show("حداقل ۲ ضلع (طول و آزیموت) وارد کنید.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var res = GeometryAnalysisService.BuildTraversePolygon(sx, sy, legs);
        TxtTraverseInfo.Text = $"تعداد گوشه: {res.Points.Count} | خطای بستن پیمایش: {res.ClosureErrorMeters:F3} متر";
        string name = string.IsNullOrWhiteSpace(TxtTravName.Text) ? "کروکی پیمایش" : TxtTravName.Text.Trim();
        NewFeaturesToAdd.Add(CreateFeatureFromWorldPoints(name, res.Points, "#A855F7"));
        DialogResult = true;
        Close();
    }

    private DatumShiftSettings ReadDatumFromUi()
    {
        double ParseD(string s) => double.TryParse(PersianTextHelper.ToEnglishDigits(s.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
        return new DatumShiftSettings
        {
            PresetName = CmbDatumPreset.SelectedIndex switch
            {
                1 => "ITRF2014 / شمیم",
                2 => "ED50 (ایران)",
                3 => "سفارشی",
                _ => "WGS84"
            },
            DeltaX = ParseD(TxtDx.Text),
            DeltaY = ParseD(TxtDy.Text),
            DeltaZ = ParseD(TxtDz.Text),
            DeltaEastingMeters = ParseD(TxtDe.Text),
            DeltaNorthingMeters = ParseD(TxtDn.Text)
        };
    }

    private void BtnSaveDatum_Click(object sender, RoutedEventArgs e)
    {
        _settings.DatumShift = ReadDatumFromUi();
        SettingsService.Save(_settings);
        DatumUpdated = true;
        MessageBox.Show("تنظیمات تبدیل داتوم ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnApplyDatumForward_Click(object sender, RoutedEventArgs e) => ApplyDatumToActive(forward: true);
    private void BtnApplyDatumInverse_Click(object sender, RoutedEventArgs e) => ApplyDatumToActive(forward: false);

    private void ApplyDatumToActive(bool forward)
    {
        var shift = ReadDatumFromUi();
        _settings.DatumShift = shift;
        SettingsService.Save(_settings);
        var pts = new List<WorldPoint>();
        foreach (var p in _activeFeature.Points)
        {
            var u = forward
                ? CoordinateConverter.ApplyDatumShift(p.Easting, p.Northing, _utmZone, _isNorthern, shift)
                : CoordinateConverter.RemoveDatumShift(p.Easting, p.Northing, _utmZone, _isNorthern, shift);
            pts.Add(new WorldPoint(u.Easting, u.Northing));
        }
        ReplaceActiveFeaturePoints = pts;
        DatumUpdated = true;
        DialogResult = true;
        Close();
    }

    private SurveyFeature CreateFeatureFromWorldPoints(string name, List<WorldPoint> worldPts, string colorHex)
    {
        var f = new SurveyFeature
        {
            Name = name,
            OwnerName = name,
            ColorHex = colorHex,
            IsVisible = true,
            IsClosedPolygon = worldPts.Count >= 3
        };
        foreach (var wp in worldPts)
        {
            var g = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, _utmZone, _isNorthern);
            f.Points.Add(new SurveyPoint
            {
                Easting = Math.Round(wp.X, 3),
                Northing = Math.Round(wp.Y, 3),
                Latitude = g.Latitude,
                Longitude = g.Longitude,
                UtmZone = _utmZone,
                IsNorthernHemisphere = _isNorthern
            });
        }
        GeometryCalculator.ReindexAndRelabel(f.Points);
        f.Metrics = GeometryCalculator.CalculateMetrics(f.Points, f.IsClosedPolygon);
        f.UpdateBounds();
        return f;
    }

    private void DensityInput_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (IsLoaded && _activeFeature != null) RefreshDensityAndAdjacency();
    }

    private void RefreshDensityAndAdjacency()
    {
        if (_activeFeature == null || TxtDensityResult == null) return;
        double gross = _activeFeature.Metrics.GroundAreaSqMeters;
        double.TryParse(PersianTextHelper.ToEnglishDigits(TxtOccupancyPct.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double pct);
        int.TryParse(PersianTextHelper.ToEnglishDigits(TxtFloorsCount.Text), NumberStyles.Integer, CultureInfo.InvariantCulture, out int floors);
        double.TryParse(PersianTextHelper.ToEnglishDigits(TxtDeductionArea.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double deduct);

        pct = Math.Clamp(pct, 0, 100);
        floors = Math.Max(1, floors);
        double net = Math.Max(0, gross - Math.Max(0, deduct));
        double footprint = net * (pct / 100.0);
        double totalBuilt = footprint * floors;
        double openSpace = Math.Max(0, net - footprint);
        double farPct = net > 0 ? (totalBuilt / net) * 100.0 : 0;

        TxtDensityResult.Text =
            $"مساحت خالص مبنا: {net:N2} م²  |  سطح اشغال هر طبقه: {footprint:N2} م²\n" +
            $"زیربنای کل ({floors} طبقه): {totalBuilt:N2} م²  |  تراکم ساختمانی: {farPct:N1}%  |  فضای باز / حیاط: {openSpace:N2} م²";

        var ctx = GeometryAnalysisService.AnalyzeParcelContext(_activeFeature, _allFeatures, null);
        string desc = GeometryAnalysisService.BuildAutoParcelDescription(ctx, false);
        TxtAdjacencySummary.Text = string.IsNullOrWhiteSpace(desc)
            ? "پلاک هم‌جوار یا تداخل ثبت‌شده‌ای در مجاورت این محدوده یافت نشد (برای تحلیل عرض معابر، فایل DWG را هم‌زمان باز نگه دارید)."
            : desc;
    }

    private void BtnAppendDensityToNotes_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFeature == null) return;
        string summary = TxtDensityResult.Text.Replace("\n", " — ");
        _activeFeature.Notes = string.IsNullOrWhiteSpace(_activeFeature.Notes)
            ? summary
            : _activeFeature.Notes.Trim() + Environment.NewLine + summary;
        MessageBox.Show(this, "محاسبه سطح اشغال و تراکم به توضیحات ملک اضافه شد.", "انجام شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnApplyChamfer_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFeature.Points.Count < 3 || CmbChamferCorner.SelectedIndex < 0) return;
        if (!double.TryParse(PersianTextHelper.ToEnglishDigits(TxtChamferMeters.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double m) || m <= 0.05)
        {
            MessageBox.Show(this, "اندازه پَخ معتبر نیست.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var poly = _activeFeature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        var res = GeometryAnalysisService.ApplyCornerChamfer(poly, CmbChamferCorner.SelectedIndex, m);
        if (res == null)
        {
            MessageBox.Show(this, "اندازه پَخ از طول اضلاع مجاور بزرگ‌تر است.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ReplaceActiveFeaturePoints = res.ResultingPolygon;
        TxtChamferInfo.Text = $"پَخ {m:0.##} متری آماده شد | مساحت کسرشده بابت پَخ: {res.CutAreaSqMeters:N2} م² | مساحت خالص جدید: {res.RemainingAreaSqMeters:N2} م² | طول ضلع پَخ: {res.ChamferEdgeLengthMeters:N2} م";
        _activeFeature.Notes = (string.IsNullOrWhiteSpace(_activeFeature.Notes) ? "" : _activeFeature.Notes.Trim() + Environment.NewLine) +
            $"پَخ {m:0.##} متری اعمال شد (مساحت کسرشده: {res.CutAreaSqMeters:N2} م²).";
        DialogResult = true;
    }

    private void BtnSubdivideLots_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFeature.Points.Count < 3) return;
        if (!int.TryParse(PersianTextHelper.ToEnglishDigits(TxtSubdivideCount.Text), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) || count < 2)
        {
            MessageBox.Show(this, "تعداد قطعات باید حداقل ۲ باشد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        double.TryParse(PersianTextHelper.ToEnglishDigits(TxtSubdivideRoadWidth.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double roadW);
        bool horiz = CmbSubdivideDir.SelectedIndex == 1;
        var poly = _activeFeature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
        var res = GeometryAnalysisService.SubdividePolygonIntoLots(poly, count, roadW, horiz);
        if (res == null)
        {
            MessageBox.Show(this, "امکان تفکیک با این عرض گذر و تعداد قطعه وجود ندارد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        int idx = 1;
        foreach (var lot in res.Lots)
        {
            var nf = new SurveyFeature
            {
                Name = $"{_activeFeature.Name} - قطعه {idx}",
                OwnerName = _activeFeature.OwnerName,
                GroupName = _activeFeature.GroupName,
                LandUse = _activeFeature.LandUse,
                ColorHex = SurveyFeature.PickPaletteColor(_allFeatures.Count + NewFeaturesToAdd.Count),
                IsClosedPolygon = true,
                IsVisible = true
            };
            foreach (var wp in lot)
            {
                var g = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, _utmZone, _isNorthern);
                nf.Points.Add(new SurveyPoint { Easting = wp.X, Northing = wp.Y, Latitude = g.Latitude, Longitude = g.Longitude, UtmZone = _utmZone, IsNorthernHemisphere = _isNorthern });
            }
            GeometryCalculator.ReindexAndRelabel(nf.Points);
            NewFeaturesToAdd.Add(nf);
            idx++;
        }
        TxtSubdivideInfo.Text = $"تعداد {res.Lots.Count} قطعه جدید ایجاد شد (مساحت کل گذر داخلی: {res.TotalRoadAreaSqMeters:N2} م²).";
        DialogResult = true;
    }

    private void BtnSaveProtectedZone_Click(object sender, RoutedEventArgs e)
    {
        _activeFeature.IsProtectedZone = ChkIsProtectedZone.IsChecked == true;
        if (double.TryParse(PersianTextHelper.ToEnglishDigits(TxtProtectedRadius.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double r))
            _activeFeature.ProtectedBufferMeters = Math.Max(0, r);
        MessageBox.Show(this, "وضعیت حریم قانونی محدوده فعال ذخیره شد.", "ذخیره شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}