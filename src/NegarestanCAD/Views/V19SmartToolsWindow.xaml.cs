using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class V19SmartToolsWindow : Window
{
    private readonly SurveyFeature _activeFeature;
    private readonly IReadOnlyList<SurveyFeature> _allFeatures;
    private readonly CadRenderModel? _cad;
    private readonly bool _useGround;
    private readonly int _utmZone;
    private readonly bool _isNorthern;
    private readonly (double MinX, double MinY, double MaxX, double MaxY)? _cadViewBounds;
    private readonly Action<Helmert2DParams>? _onApplyCalibration;
    private readonly Action? _onRevertCalibration;

    private LegalBoundariesReport? _lastLegalReport;
    private DeedComparisonResult? _lastDeedCompare;
    private RoadStationingResult? _lastStations;
    private string _currentNavUrl = string.Empty;

    public List<SurveyFeature> ExtractedBlockFeatures { get; } = new();
    public List<SurveyPoint>? RestoredVersionPoints { get; private set; }
    public bool FeatureNotesUpdated { get; private set; }
    public bool VersionsModified { get; private set; }

    public V19SmartToolsWindow(
        SurveyFeature activeFeature,
        IReadOnlyList<SurveyFeature> allFeatures,
        CadRenderModel? cad,
        bool useGround,
        int utmZone,
        bool isNorthern,
        int initialTabIndex = 0,
        (double MinX, double MinY, double MaxX, double MaxY)? cadViewBounds = null,
        Action<Helmert2DParams>? onApplyCalibration = null,
        Action? onRevertCalibration = null)
    {
        InitializeComponent();
        _activeFeature = activeFeature;
        _allFeatures = allFeatures;
        _cad = cad;
        _useGround = useGround;
        _utmZone = utmZone;
        _isNorthern = isNorthern;
        _cadViewBounds = cadViewBounds;
        _onApplyCalibration = onApplyCalibration;
        _onRevertCalibration = onRevertCalibration;

        if (initialTabIndex >= 0 && initialTabIndex < MainTabs.Items.Count)
            MainTabs.SelectedIndex = initialTabIndex;

        double area = _useGround ? _activeFeature.Metrics.GroundAreaSqMeters : _activeFeature.Metrics.PlanarAreaSqMeters;
        TxtHeaderTitle.Text = $"ابزارهای هوشمند ۱.۹.۰: {_activeFeature.EffectiveOwnerName}";
        TxtHeaderStats.Text = $"مساحت: {area:N2} m²  |  {_activeFeature.Points.Count} گوشه  |  UTM Zone {_utmZone}{(_isNorthern ? "N" : "S")}";

        // مقداردهی اولیه تب‌ها
        double encArea = _activeFeature.ManualStreetDeductionSqMeters > 0 ? _activeFeature.ManualStreetDeductionSqMeters : _activeFeature.ReformAreaSqMeters;
        TxtCompArea.Text = encArea > 0 ? encArea.ToString("F2", CultureInfo.InvariantCulture) : "0";
        TxtDeedArea.Text = area > 0 ? Math.Round(area, 2).ToString("F2", CultureInfo.InvariantCulture) : "";

        if (_activeFeature.Points.Count > 0)
        {
            TxtCalDwgX1.Text = _activeFeature.Points[0].Easting.ToString("F3", CultureInfo.InvariantCulture);
            TxtCalDwgY1.Text = _activeFeature.Points[0].Northing.ToString("F3", CultureInfo.InvariantCulture);
            TxtCalSatX1.Text = _activeFeature.Points[0].Easting.ToString("F3", CultureInfo.InvariantCulture);
            TxtCalSatY1.Text = _activeFeature.Points[0].Northing.ToString("F3", CultureInfo.InvariantCulture);
        }

        RefreshLegalBoundaries();
        RefreshVersionsGrid();
        RefreshQrAndShahryar();
    }

    #region تب ۱: حدود اربعه و خسارت تعریض

    private void RefreshLegalBoundaries()
    {
        if (_activeFeature.Points.Count < 2)
        {
            TxtDetectedStreetWidth.Text = "برای تولید حدود اربعه حداقل ۲ نقطه لازم است.";
            return;
        }
        _lastLegalReport = V19EngineeringService.GenerateLegalBoundariesReport(_activeFeature, _allFeatures, _cad, _useGround);
        DgLegalSides.ItemsSource = _lastLegalReport.Sides;
        TxtLegalOfficialText.Text = _lastLegalReport.OfficialPersianText;
        TxtDetectedStreetWidth.Text = _lastLegalReport.MaxDetectedStreetWidthMeters.HasValue
            ? $"✓ عرض گذر تشخیص‌داده‌شده از نقشه DWG: {_lastLegalReport.MaxDetectedStreetWidthMeters.Value:0.#} متر"
            : "ℹ عرض گذر از لایه DWG تشخیص داده نشد (در صورت نبود DWG، حدود بر اساس موقعیت جغرافیایی تنظیم شده است).";
    }

    private void BtnRefreshLegal_Click(object sender, RoutedEventArgs e) => RefreshLegalBoundaries();

    private void BtnCopyLegalText_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtLegalOfficialText.Text)) return;
        AppDialog.TryCopyToClipboard(TxtLegalOfficialText.Text);
        AppDialog.Show("متن رسمی حدود اربعه در کلیپ‌بورد کپی شد.", "کپی شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnSaveLegalToNotes_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtLegalOfficialText.Text)) return;
        _activeFeature.Notes = string.IsNullOrWhiteSpace(_activeFeature.Notes)
            ? TxtLegalOfficialText.Text.Trim()
            : _activeFeature.Notes.Trim() + Environment.NewLine + Environment.NewLine + TxtLegalOfficialText.Text.Trim();
        FeatureNotesUpdated = true;
        AppDialog.Show("متن حدود اربعه به توضیحات پرونده اضافه شد.", "ذخیره شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnCalcComp_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseDouble(TxtCompArea.Text, out double area) || area <= 0)
        {
            AppDialog.Show("مساحت واقع در معبر باید عددی بزرگ‌تر از صفر باشد.", "ورودی نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!TryParseDouble(TxtCompRate.Text, out double rate) || rate <= 0)
        {
            AppDialog.Show("نرخ کارشناسی هر مترمربع را به عدد وارد کنید.", "ورودی نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        TryParseDouble(TxtCompReplaceRate.Text, out double repRate);
        TxtCompResult.Text = V19EngineeringService.BuildCompensationSummary(_activeFeature, area, rate, repRate);
    }

    private void BtnCopyComp_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtCompResult.Text)) return;
        AppDialog.TryCopyToClipboard(TxtCompResult.Text);
        AppDialog.Show("متن برآورد خسارت تعریض در کلیپ‌بورد کپی شد.", "کپی شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    #endregion

    #region تب ۲: مقایسه سند با وضع موجود

    private void BtnCompareDeed_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseDouble(TxtDeedArea.Text, out double deedArea) || deedArea <= 0)
        {
            AppDialog.Show("لطفاً مساحت سند را به عدد معتبر وارد کنید.", "ورودی نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        List<double>? deedEdges = null;
        if (!string.IsNullOrWhiteSpace(TxtDeedEdges.Text))
        {
            deedEdges = new List<double>();
            var parts = TxtDeedEdges.Text.Split(new[] { ',', '،', ';', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in parts)
                deedEdges.Add(TryParseDouble(p, out double v) ? v : 0);
        }

        _lastDeedCompare = V19EngineeringService.CompareDeedWithField(_activeFeature, deedArea, deedEdges, _useGround);
        TxtDeedVerdict.Text = _lastDeedCompare.VerdictText;
        DgDeedCompare.ItemsSource = _lastDeedCompare.Edges;
    }

    private void BtnCopyDeedReport_Click(object sender, RoutedEventArgs e)
    {
        if (_lastDeedCompare == null) return;
        AppDialog.TryCopyToClipboard(_lastDeedCompare.FormattedReport);
        AppDialog.Show("گزارش تطبیق سند با وضع موجود کپی شد.", "کپی شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnSaveDeedToNotes_Click(object sender, RoutedEventArgs e)
    {
        if (_lastDeedCompare == null) return;
        _activeFeature.Notes = string.IsNullOrWhiteSpace(_activeFeature.Notes)
            ? _lastDeedCompare.FormattedReport
            : _activeFeature.Notes.Trim() + Environment.NewLine + Environment.NewLine + _lastDeedCompare.FormattedReport;
        FeatureNotesUpdated = true;
        AppDialog.Show("گزارش تطبیق سند در توضیحات پرونده ثبت شد.", "ثبت شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    #endregion

    #region تب ۳: ایستگاه‌گذاری و متره مسیر

    private void BtnGenerateStations_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFeature.Points.Count < 2)
        {
            AppDialog.Show("محدوده/مسیر فعال حداقل باید ۲ نقطه داشته باشد.", "کمبود نقاط", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!TryParseDouble(TxtStationInterval.Text, out double interval) || interval < 1) interval = 20;
        if (!TryParseDouble(TxtRoadWidth.Text, out double width) || width < 0) width = 12;

        _lastStations = V19EngineeringService.GenerateRoadStations(_activeFeature, interval, width, _utmZone, _isNorthern);
        DgStations.ItemsSource = _lastStations.Stations;
        TxtStationSummary.Text = $"✓ {_lastStations.Stations.Count} ایستگاه ایجاد شد  |  طول کل مسیر: {_lastStations.TotalLengthMeters:N2} متر  |  سطح آسفالت: {_lastStations.AsphaltAreaSqMeters:N2} م²  |  طول جدول دوطرفه: {_lastStations.DoubleCurbLengthMeters:N2} متر";
    }

    private void BtnExportStationsDxf_Click(object sender, RoutedEventArgs e)
    {
        if (_lastStations == null || _lastStations.Stations.Count == 0)
        {
            BtnGenerateStations_Click(sender, e);
            if (_lastStations == null || _lastStations.Stations.Count == 0) return;
        }
        var dlg = new SaveFileDialog
        {
            Title = "ذخیره خروجی DXF ایستگاه‌گذاری مسیر",
            Filter = "فایل اتوکد (*.dxf)|*.dxf",
            FileName = $"Stations_{_activeFeature.Name}.dxf"
        };
        if (dlg.ShowDialog() == true)
        {
            V19EngineeringService.ExportRoadStationsDxf(dlg.FileName, _activeFeature, _lastStations);
            AppDialog.Show("فایل DXF ایستگاه‌گذاری با زوم خودکار اتوکد ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnExportStationsCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_lastStations == null || _lastStations.Stations.Count == 0)
        {
            BtnGenerateStations_Click(sender, e);
            if (_lastStations == null || _lastStations.Stations.Count == 0) return;
        }
        var dlg = new SaveFileDialog
        {
            Title = "ذخیره جدول CSV ایستگاه‌های مسیر",
            Filter = "فایل CSV (*.csv)|*.csv",
            FileName = $"Stations_{_activeFeature.Name}.csv"
        };
        if (dlg.ShowDialog() == true)
        {
            V19EngineeringService.ExportRoadStationsCsv(dlg.FileName, _lastStations);
            AppDialog.Show("فایل CSV ایستگاه‌ها با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    #endregion

    #region تب ۴: کالیبراسیون DWG و استخراج گروهی بلوک

    private void BtnApplyCalibration_Click(object sender, RoutedEventArgs e)
    {
        if (_cad == null || !_cad.HasGeometry)
        {
            AppDialog.Show("ابتدا یک فایل DWG یا DXF را در برنامه باز کنید.", "نقشه DWG باز نیست", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!TryParseDouble(TxtCalDwgX1.Text, out double dx1) || !TryParseDouble(TxtCalDwgY1.Text, out double dy1) ||
            !TryParseDouble(TxtCalSatX1.Text, out double sx1) || !TryParseDouble(TxtCalSatY1.Text, out double sy1))
        {
            AppDialog.Show("لطفاً مختصات نقطه اول روی DWG و ماهواره را به‌درستی وارد کنید.", "ورودی ناقص", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        WorldPoint? dwg2 = null, sat2 = null;
        if (TryParseDouble(TxtCalDwgX2.Text, out double dx2) && TryParseDouble(TxtCalDwgY2.Text, out double dy2) &&
            TryParseDouble(TxtCalSatX2.Text, out double sx2) && TryParseDouble(TxtCalSatY2.Text, out double sy2))
        {
            dwg2 = new WorldPoint(dx2, dy2);
            sat2 = new WorldPoint(sx2, sy2);
        }

        var p = V19EngineeringService.ComputeHelmert2D(new WorldPoint(dx1, dy1), new WorldPoint(sx1, sy1), dwg2, sat2, ChkCalAllowScale.IsChecked == true);
        _onApplyCalibration?.Invoke(p);
        TxtCalStatus.Text = $"✓ کالیبراسیون اعمال شد: ΔX={p.ShiftX:+0.00;-0.00}م | ΔY={p.ShiftY:+0.00;-0.00}م | چرخش={p.RotationDegrees:0.000}° | مقیاس={p.Scale:F5} (خطای باقیمانده: {p.ResidualMeters:F3}م)";
    }

    private void BtnRevertCalibration_Click(object sender, RoutedEventArgs e)
    {
        _onRevertCalibration?.Invoke();
        TxtCalStatus.Text = "↩ نقشه DWG به مختصات اولیه پیش از کالیبراسیون بازگردانده شد.";
    }

    private void BtnExtractBlock_Click(object sender, RoutedEventArgs e)
    {
        if (_cad == null || !_cad.HasGeometry)
        {
            AppDialog.Show("ابتدا یک فایل DWG یا DXF باز کنید.", "نقشه DWG باز نیست", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!TryParseDouble(TxtBlockMinArea.Text, out double minA)) minA = 40;
        if (!TryParseDouble(TxtBlockMaxArea.Text, out double maxA)) maxA = 5000;
        if (!int.TryParse(PersianTextHelper.ToEnglishDigits(TxtBlockMaxCount.Text.Trim()), out int maxCnt)) maxCnt = 80;
        maxCnt = Math.Clamp(maxCnt, 1, 250);

        double bx0 = _cadViewBounds?.MinX ?? _cad.MinX;
        double by0 = _cadViewBounds?.MinY ?? _cad.MinY;
        double bx1 = _cadViewBounds?.MaxX ?? _cad.MaxX;
        double by1 = _cadViewBounds?.MaxY ?? _cad.MaxY;

        var found = V19EngineeringService.ExtractBlockParcelsFromDwg(_cad, bx0, by0, bx1, by1, minA, maxA, _utmZone, _isNorthern, maxCnt);
        if (found.Count == 0)
        {
            TxtBlockResult.Text = "هیچ پلاک بسته‌ای در کادر فعلی با این بازه مساحت یافت نشد. روی بلوک زوم کنید یا بازه مساحت را تغییر دهید.";
            return;
        }

        ExtractedBlockFeatures.Clear();
        ExtractedBlockFeatures.AddRange(found);
        TxtBlockResult.Text = $"✓ تعداد {found.Count} پلاک بسته از بلوک فعلی استخراج شد! با بستن پنجره به لیست محدوده‌ها اضافه می‌شوند.";
    }

    #endregion

    #region تب ۵: تاریخچه نسخه‌های ملک (Timeline)

    private void RefreshVersionsGrid()
    {
        DgVersions.ItemsSource = null;
        DgVersions.ItemsSource = _activeFeature.VersionHistory;
    }

    private void BtnSaveVersionSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFeature.Points.Count == 0)
        {
            AppDialog.Show("محدوده فعلی نقطه‌ای برای ثبت در تاریخچه ندارد.", "خالی", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string label = string.IsNullOrWhiteSpace(TxtVersionLabel.Text) ? $"نسخه {_activeFeature.VersionHistory.Count + 1}" : TxtVersionLabel.Text.Trim();
        double area = _useGround ? _activeFeature.Metrics.GroundAreaSqMeters : _activeFeature.Metrics.PlanarAreaSqMeters;

        var snap = new ParcelVersionSnapshot
        {
            TimestampShamsi = PersianTextHelper.GetTodayShamsi(),
            Label = label,
            AreaSqMeters = Math.Round(area, 2),
            PointCount = _activeFeature.Points.Count,
            Points = _activeFeature.Points.Select(p => new SurveyPoint
            {
                Label = p.Label,
                Easting = p.Easting,
                Northing = p.Northing,
                Latitude = p.Latitude,
                Longitude = p.Longitude,
                UtmZone = p.UtmZone,
                IsNorthernHemisphere = p.IsNorthernHemisphere,
                Description = p.Description
            }).ToList()
        };
        _activeFeature.VersionHistory.Insert(0, snap);
        VersionsModified = true;
        RefreshVersionsGrid();
    }

    private void BtnRestoreVersion_Click(object sender, RoutedEventArgs e)
    {
        if (DgVersions.SelectedItem is not ParcelVersionSnapshot snap || snap.Points.Count == 0)
        {
            AppDialog.Show("ابتدا یک نسخه را از جدول انتخاب کنید.", "انتخاب نسخه", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (AppDialog.Show($"آیا نقاط محدوده فعلی با نسخه «{snap.Label}» ({snap.PointCount} گوشه) جایگزین شود؟", "تأیید بازیابی", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        RestoredVersionPoints = snap.Points.Select(p => new SurveyPoint
        {
            Label = p.Label, Easting = p.Easting, Northing = p.Northing,
            Latitude = p.Latitude, Longitude = p.Longitude,
            UtmZone = p.UtmZone, IsNorthernHemisphere = p.IsNorthernHemisphere, Description = p.Description
        }).ToList();
        DialogResult = true;
        Close();
    }

    private void BtnDeleteVersion_Click(object sender, RoutedEventArgs e)
    {
        if (DgVersions.SelectedItem is not ParcelVersionSnapshot snap) return;
        _activeFeature.VersionHistory.Remove(snap);
        VersionsModified = true;
        RefreshVersionsGrid();
    }

    #endregion

    #region تب ۶: QR بازدید میدانی و تبادل شهریار

    private void RefreshQrAndShahryar()
    {
        if (_activeFeature.Points.Count == 0) return;

        var cGeo = CoordinateConverter.UtmToLatLon(_activeFeature.Metrics.CentroidX, _activeFeature.Metrics.CentroidY, _utmZone, _isNorthern);
        string latStr = cGeo.Latitude.ToString("F6", CultureInfo.InvariantCulture);
        string lonStr = cGeo.Longitude.ToString("F6", CultureInfo.InvariantCulture);

        int prov = CmbQrNavProvider?.SelectedIndex ?? 0;
        _currentNavUrl = prov switch
        {
            1 => $"https://nshn.ir/?lat={latStr}&lng={lonStr}",
            2 => $"https://balad.ir/location?latitude={latStr}&longitude={lonStr}",
            _ => $"https://maps.google.com/?q={latStr},{lonStr}"
        };

        ImgQrCode.Source = SimpleQrCodeGenerator.RenderToBitmap(_currentNavUrl, 7, 4);
        TxtQrCoords.Text = $"Lat: {latStr} | Lon: {lonStr}";
        TxtShahryarJson.Text = V19EngineeringService.BuildShahryarExchangeJson(_activeFeature, _allFeatures, _cad, _utmZone, _useGround);
    }

    private void CmbQrNavProvider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) RefreshQrAndShahryar();
    }

    private void BtnCopyNavLink_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentNavUrl)) return;
        AppDialog.TryCopyToClipboard(_currentNavUrl);
        AppDialog.Show($"لینک مسیریابی کپی شد:\n{_currentNavUrl}", "کپی شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnSaveQrPng_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentNavUrl)) return;
        var dlg = new SaveFileDialog
        {
            Title = "ذخیره تصویر QR Code مسیریابی",
            Filter = "تصویر PNG (*.png)|*.png",
            FileName = $"QR_{_activeFeature.Name}.png"
        };
        if (dlg.ShowDialog() == true)
        {
            SimpleQrCodeGenerator.SaveQrPng(dlg.FileName, _currentNavUrl, 9);
            AppDialog.Show("تصویر QR Code با موفقیت ذخیره شد.", "ذخیره شد", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnSaveShahryarJson_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtShahryarJson.Text)) return;
        var dlg = new SaveFileDialog
        {
            Title = "ذخیره بسته تبادل استاندارد سامانه شهریار",
            Filter = "فایل JSON (*.json)|*.json",
            FileName = $"Shahryar_{_activeFeature.Name}.json"
        };
        if (dlg.ShowDialog() == true)
        {
            File.WriteAllText(dlg.FileName, TxtShahryarJson.Text, new UTF8Encoding(false));
            AppDialog.Show("بسته JSON آماده ورود به سامانه شهریار ذخیره شد.", "ذخیره شد", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnCopyShahryarJson_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtShahryarJson.Text)) return;
        AppDialog.TryCopyToClipboard(TxtShahryarJson.Text);
        AppDialog.Show("بسته JSON شهریار در کلیپ‌بورد کپی شد.", "کپی شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    #endregion

    private static bool TryParseDouble(string? raw, out double value)
    {
        string s = PersianTextHelper.ToEnglishDigits((raw ?? string.Empty).Trim()).Replace(",", "").Replace("٬", "");
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = ExtractedBlockFeatures.Count > 0 || FeatureNotesUpdated || VersionsModified;
        Close();
    }
}
