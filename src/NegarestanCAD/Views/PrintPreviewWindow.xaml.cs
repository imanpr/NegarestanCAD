using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class PrintPreviewWindow : Window
{
    private readonly CadRenderModel? _cadModel;
    private readonly IReadOnlyList<SurveyFeature> _allFeatures;
    private readonly IReadOnlyList<FeatureOverlapInfo> _overlaps;
    private readonly IReadOnlyList<CadDimensionItem> _dimensions;
    private readonly IReadOnlyList<MapAnnotationPin> _pins;
    private readonly string? _initialActiveFeatureId;
    private readonly PrintSettings _settings;
    private readonly AppSettings? _appSettings;
    private readonly Action? _onSettingsUpdated;
    private readonly bool _persianDigits;
    private readonly int _activeZone;
    private readonly bool _activeNorthern;
    private readonly double _fallbackLat;
    private readonly double _fallbackLon;
    private bool _isInitializing = true;

    public PrintPreviewWindow(
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyFeature> allFeatures,
        string? activeFeatureId,
        IReadOnlyList<FeatureOverlapInfo> overlaps,
        PrintSettings settings,
        bool persianDigits,
        int activeZone = 41,
        bool activeNorthern = true,
        double fallbackLat = 25.135843248135032,
        double fallbackLon = 61.18867633933179,
        IReadOnlyList<CadDimensionItem>? dimensions = null,
        IReadOnlyList<MapAnnotationPin>? pins = null,
        AppSettings? appSettings = null,
        Action? onSettingsUpdated = null)
    {
        InitializeComponent();
        _appSettings = appSettings;
        _onSettingsUpdated = onSettingsUpdated;

        _cadModel = cadModel;
        _allFeatures = allFeatures;
        _initialActiveFeatureId = activeFeatureId;
        _overlaps = overlaps;
        _dimensions = dimensions ?? Array.Empty<CadDimensionItem>();
        _pins = pins ?? Array.Empty<MapAnnotationPin>();
        _settings = settings;
        _persianDigits = persianDigits;
        _activeZone = activeZone;
        _activeNorthern = activeNorthern;
        _fallbackLat = fallbackLat;
        _fallbackLon = fallbackLon;

        if (_cadModel == null && _settings.MapMode == PrintMapMode.CadOnly)
            _settings.MapMode = PrintMapMode.SatelliteOnly;

        PopulateFeatureScopeCombo();
        LoadSettingsToUi();
        _isInitializing = false;
        RefreshPreview();
    }

    private void PopulateFeatureScopeCombo()
    {
        CmbPrintFeatureScope.Items.Clear();
        int visibleCount = _allFeatures.Count(f => f.IsVisible && f.Points.Count > 0);
        CmbPrintFeatureScope.Items.Add(new ComboBoxItem
        {
            Content = $"همه محدوده‌های روشن ({visibleCount} مورد — مقایسه املاک)",
            Tag = "__ALL__"
        });

        int selectIdx = 0;
        for (int i = 0; i < _allFeatures.Count; i++)
        {
            var f = _allFeatures[i];
            CmbPrintFeatureScope.Items.Add(new ComboBoxItem
            {
                Content = $"فقط: {f.Name} ({f.Points.Count} نقطه)",
                Tag = f.Id
            });
            if (f.Id == _initialActiveFeatureId)
                selectIdx = i + 1;
        }

        if (_settings.PrintAllVisibleFeatures && visibleCount > 1)
            CmbPrintFeatureScope.SelectedIndex = 0;
        else
            CmbPrintFeatureScope.SelectedIndex = Math.Clamp(selectIdx, 0, CmbPrintFeatureScope.Items.Count - 1);
    }

    private void ApplyFeatureMetadataToCartouche(SurveyFeature? feat)
    {
        if (feat == null) return;
        TxtOwnerName.Text = feat.EffectiveOwnerName;
        TxtPhoneNumber.Text = feat.PhoneNumber;
        TxtParcelNumber.Text = feat.ParcelNumber;
        TxtLandUse.Text = feat.LandUse;
        TxtLocation.Text = feat.Address;
        TxtNotes.Text = feat.Notes;
    }

    private (IReadOnlyList<SurveyFeature> targetFeatures, IReadOnlyList<SurveyPoint> primaryPoints, PolygonMetrics primaryMetrics) ResolvePrintSelection()
    {
        string? tag = (CmbPrintFeatureScope.SelectedItem as ComboBoxItem)?.Tag as string;
        if (tag == "__ALL__")
        {
            _settings.PrintAllVisibleFeatures = true;
            var visible = _allFeatures.Where(f => f.IsVisible && f.Points.Count > 0).ToList();
            if (visible.Count == 0 && _allFeatures.Count > 0)
                visible.Add(_allFeatures[0]);
            var first = visible.FirstOrDefault();
            return (visible, first?.Points.ToList() ?? new List<SurveyPoint>(), first?.Metrics ?? new PolygonMetrics());
        }

        _settings.PrintAllVisibleFeatures = false;
        var chosen = _allFeatures.FirstOrDefault(f => f.Id == tag) ?? _allFeatures.FirstOrDefault();
        if (chosen == null)
            return (Array.Empty<SurveyFeature>(), Array.Empty<SurveyPoint>(), new PolygonMetrics());

        return (new[] { chosen }, chosen.Points.ToList(), chosen.Metrics);
    }

    private void CmbPrintFeatureScope_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;

        string? tag = (CmbPrintFeatureScope.SelectedItem as ComboBoxItem)?.Tag as string;
        if (tag != "__ALL__")
        {
            var chosen = _allFeatures.FirstOrDefault(f => f.Id == tag);
            if (chosen != null)
            {
                _isInitializing = true;
                ApplyFeatureMetadataToCartouche(chosen);
                _isInitializing = false;
            }
        }

        SaveUiToSettings();
        RefreshPreview();
    }

    private void LoadSettingsToUi()
    {
        CmbPaperSize.SelectedIndex = _settings.PaperSize == PaperSizeOption.A3 ? 1 : 0;
        CmbOrientation.SelectedIndex = _settings.Orientation == PaperOrientationOption.Portrait ? 1 : 0;

        CmbPrintMapMode.SelectedIndex = _settings.MapMode switch
        {
            PrintMapMode.BothSideBySide => 0,
            PrintMapMode.CadOnly => 1,
            PrintMapMode.SatelliteOnly => 2,
            _ => 0
        };

        CmbPrintSatProvider.Items.Clear();
        int selSat = 0, sIdx = 0;
        foreach (SatelliteMapProvider p in Enum.GetValues(typeof(SatelliteMapProvider)))
        {
            CmbPrintSatProvider.Items.Add(new ComboBoxItem { Content = SatelliteTileService.GetProviderDisplayName(p), Tag = p });
            if (p == _settings.SatelliteProvider) selSat = sIdx;
            sIdx++;
        }
        CmbPrintSatProvider.SelectedIndex = selSat;

        TxtProjectTitle.Text = _settings.ProjectTitle;

        // پر کردن خودکار مشخصات مالک، تماس، پلاک، کاربری، نشانی و توضیحات از محدوده انتخابی
        string? tag = (CmbPrintFeatureScope.SelectedItem as ComboBoxItem)?.Tag as string;
        var activeFeat = tag != "__ALL__"
            ? (_allFeatures.FirstOrDefault(f => f.Id == tag) ?? _allFeatures.FirstOrDefault())
            : null;

        if (activeFeat != null)
        {
            ApplyFeatureMetadataToCartouche(activeFeat);
        }
        else
        {
            TxtOwnerName.Text = _settings.OwnerName;
            TxtPhoneNumber.Text = _settings.PhoneNumber;
            TxtParcelNumber.Text = _settings.ParcelNumber;
            TxtLandUse.Text = _settings.LandUse;
            TxtLocation.Text = _settings.LocationAddress;
            TxtNotes.Text = _settings.Notes;
        }

        RefreshOrgSettingsSummary();
        TxtShamsiDate.Text = string.IsNullOrWhiteSpace(_settings.CustomDateShamsi)
            ? PersianTextHelper.GetTodayShamsi(_persianDigits)
            : _settings.CustomDateShamsi;
        TxtScaleOverride.Text = _settings.ScaleLabelOverride;

        ChkIncludeDwg.IsChecked = _settings.IncludeDwgUnderlay;
        ChkGrayscaleDwg.IsChecked = _settings.GrayscaleDwgUnderlay;
        ChkShowOwnerNames.IsChecked = _settings.ShowFeatureOwnerNames;
        ChkShowOffsets.IsChecked = _settings.ShowOffsetBuffers;
        ChkShowDimensions.IsChecked = _settings.ShowDimensions;
        ChkShowPins.IsChecked = _settings.ShowPins;
        ChkShowQrCode.IsChecked = _settings.ShowQrCode;
        ChkShowGeoJsonQrCode.IsChecked = _settings.ShowGeoJsonQrCode;
        ChkShowAttachmentsPage.IsChecked = _settings.ShowAttachmentsPage;
        SldPrintZoomOut.Value = Math.Clamp(_settings.PrintZoomOutFactor <= 0 ? 1.0 : _settings.PrintZoomOutFactor, 0.6, 6.0);
        UpdatePrintZoomLabel();
        ChkShowDistances.IsChecked = _settings.ShowEdgeDistances;
        ChkShowCoordTable.IsChecked = _settings.ShowCoordinatesTable;
        ChkShowEdgeTable.IsChecked = _settings.ShowEdgesTable;
        ChkShowParcelAnalysis.IsChecked = _settings.ShowParcelAnalysisInPrint;
        ChkFullWidthMap.IsChecked = _settings.FullWidthMapLayout;
        ChkShowVertexLabels.IsChecked = _settings.ShowVertexLabelsOnMap;
        ChkShowUtmOnMap.IsChecked = _settings.ShowUtmCoordsOnMap;
        SldPrintLabelScale.Value = Math.Clamp(_settings.PrintLabelScale <= 0 ? 0.85 : _settings.PrintLabelScale, 0.55, 1.30);
        SldPrintLabelOffset.Value = Math.Clamp(_settings.PrintLabelOffsetPx <= 0 ? 15.0 : _settings.PrintLabelOffsetPx, 6.0, 28.0);
        UpdatePrintLabelStyleHints();
        CmbWatermarkText.Text = _settings.WatermarkText ?? string.Empty;
        TxtTrackingCode.Text = _settings.TrackingCode ?? string.Empty;
        ChkShowSignatures.IsChecked = _settings.ShowSignatureBlock;

        SaveUiToSettings();
    }

    private void SaveUiToSettings()
    {
        _settings.PaperSize = CmbPaperSize.SelectedIndex == 1 ? PaperSizeOption.A3 : PaperSizeOption.A4;
        _settings.Orientation = CmbOrientation.SelectedIndex == 1 ? PaperOrientationOption.Portrait : PaperOrientationOption.Landscape;

        _settings.MapMode = CmbPrintMapMode.SelectedIndex switch
        {
            1 => PrintMapMode.CadOnly,
            2 => PrintMapMode.SatelliteOnly,
            _ => PrintMapMode.BothSideBySide
        };

        if (CmbPrintSatProvider.SelectedItem is ComboBoxItem satCbi && satCbi.Tag is SatelliteMapProvider sp)
            _settings.SatelliteProvider = sp;

        _settings.ProjectTitle = TxtProjectTitle.Text.Trim();
        _settings.OwnerName = TxtOwnerName.Text.Trim();
        _settings.PhoneNumber = TxtPhoneNumber.Text.Trim();
        _settings.ParcelNumber = TxtParcelNumber.Text.Trim();
        _settings.LandUse = TxtLandUse.Text.Trim();
        _settings.LocationAddress = TxtLocation.Text.Trim();

        _settings.CustomDateShamsi = TxtShamsiDate.Text.Trim();
        _settings.ScaleLabelOverride = TxtScaleOverride.Text.Trim();
        _settings.Notes = TxtNotes.Text.Trim();

        _settings.IncludeDwgUnderlay = ChkIncludeDwg.IsChecked == true;
        _settings.GrayscaleDwgUnderlay = ChkGrayscaleDwg.IsChecked == true;
        _settings.ShowFeatureOwnerNames = ChkShowOwnerNames.IsChecked == true;
        _settings.ShowOffsetBuffers = ChkShowOffsets.IsChecked == true;
        _settings.ShowDimensions = ChkShowDimensions.IsChecked == true;
        _settings.ShowPins = ChkShowPins.IsChecked == true;
        _settings.ShowQrCode = ChkShowQrCode.IsChecked == true;
        _settings.ShowGeoJsonQrCode = ChkShowGeoJsonQrCode.IsChecked == true;
        _settings.ShowSignatureBlock = ChkShowSignatures.IsChecked == true;
        _settings.ShowAttachmentsPage = ChkShowAttachmentsPage.IsChecked == true;
        _settings.PrintZoomOutFactor = Math.Clamp(SldPrintZoomOut.Value, 0.6, 6.0);
        _settings.ShowEdgeDistances = ChkShowDistances.IsChecked == true;
        _settings.ShowCoordinatesTable = ChkShowCoordTable.IsChecked == true;
        _settings.ShowEdgesTable = ChkShowEdgeTable.IsChecked == true;
        _settings.ShowParcelAnalysisInPrint = ChkShowParcelAnalysis.IsChecked == true;
        _settings.FullWidthMapLayout = ChkFullWidthMap.IsChecked == true;
        _settings.ShowVertexLabelsOnMap = ChkShowVertexLabels.IsChecked == true;
        _settings.ShowUtmCoordsOnMap = ChkShowUtmOnMap.IsChecked == true;
        _settings.PrintLabelScale = Math.Clamp(SldPrintLabelScale.Value, 0.55, 1.30);
        _settings.PrintLabelOffsetPx = Math.Clamp(SldPrintLabelOffset.Value, 6.0, 28.0);
        _settings.WatermarkText = CmbWatermarkText.Text?.Trim() ?? string.Empty;
        _settings.TrackingCode = TxtTrackingCode.Text?.Trim() ?? string.Empty;
    }

    private void AnySettingChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        SaveUiToSettings();
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        var (targetFeatures, primaryPoints, primaryMetrics) = ResolvePrintSelection();
        PreviewHost.Child = OfficialPrintService.BuildOfficialSheetVisual(
            _cadModel, primaryPoints, primaryMetrics, _settings, _persianDigits,
            _activeZone, _activeNorthern, _fallbackLat, _fallbackLon,
            targetFeatures, _overlaps, _dimensions, _pins);
    }

    private void RefreshOrgSettingsSummary()
    {
        string org = string.IsNullOrWhiteSpace(_settings.EngineerOrCompany) ? "تعریف‌نشده" : _settings.EngineerOrCompany;
        string lic = string.IsNullOrWhiteSpace(_settings.EngineerLicenseNumber) ? "" : $" | پروانه: {_settings.EngineerLicenseNumber}";
        string font = string.IsNullOrWhiteSpace(_settings.ReportFontName) ? "B Nazanin" : _settings.ReportFontName;
        TxtOrgSummary.Text = $"{org}{lic} (فونت: {font})";

        TxtLogoSummary.Text = !string.IsNullOrWhiteSpace(_settings.LogoPath) && File.Exists(_settings.LogoPath)
            ? $"لوگو: ✅ {Path.GetFileName(_settings.LogoPath)} ({_settings.ReportLogoWidthMm}mm)"
            : "لوگو: بدون لوگو (قابل تنظیم در بخش تنظیمات برنامه)";

        static string FmtSig(string? t, string? n, string fallback)
        {
            string title = string.IsNullOrWhiteSpace(t) ? fallback : t.Trim();
            return string.IsNullOrWhiteSpace(n) ? title : $"{title} ({n.Trim()})";
        }
        TxtSigSummary.Text = "امضاها: " + string.Join("  |  ",
            FmtSig(_settings.SignatureTitle1, _settings.SignatureName1, "نقشه‌بردار"),
            FmtSig(_settings.SignatureTitle2, _settings.SignatureName2, "شهرسازی"),
            FmtSig(_settings.SignatureTitle3, _settings.SignatureName3, "شهردار"));
    }

    private void BtnPrintNow_Click(object sender, RoutedEventArgs e)
    {
        SaveUiToSettings();
        var (targetFeatures, primaryPoints, primaryMetrics) = ResolvePrintSelection();
        try
        {
            bool printed = OfficialPrintService.PrintSheet(
                _cadModel, primaryPoints, primaryMetrics, _settings, _persianDigits,
                _activeZone, _activeNorthern, _fallbackLat, _fallbackLon,
                targetFeatures, _overlaps, _dimensions, _pins);
            if (printed)
                AppDialog.Show("سند رسمی با موفقیت به چاپگر ارسال شد.", "چاپ موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در فرآیند چاپ:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnExportPng_Click(object sender, RoutedEventArgs e)
    {
        SaveUiToSettings();
        var (targetFeatures, primaryPoints, primaryMetrics) = ResolvePrintSelection();
        var dlg = new SaveFileDialog
        {
            Title = "ذخیره تصویر رسمی 300 DPI",
            Filter = "تصویر PNG (*.png)|*.png",
            FileName = "OfficialSurveySheet.png"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            OfficialPrintService.ExportSheetToPng(
                dlg.FileName, _cadModel, primaryPoints, primaryMetrics, _settings, _persianDigits,
                _activeZone, _activeNorthern, _fallbackLat, _fallbackLon,
                targetFeatures, _overlaps, _dimensions, _pins);
            AppDialog.Show("تصویر باکیفیت 300 DPI با موفقیت ذخیره شد.", "ذخیره موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در ذخیره تصویر:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdatePrintZoomLabel()
    {
        if (TxtPrintZoomOut == null) return;
        double val = SldPrintZoomOut.Value;
        int pct = (int)Math.Round(val * 100.0);
        string hint = Math.Abs(val - 1.0) < 0.05 ? "(استاندارد)" : (val > 1.0 ? "(اطراف بیشتر)" : "(نمای نزدیک‌تر)");
        TxtPrintZoomOut.Text = $"{pct}% {hint}";
    }

    private void SldPrintZoomOut_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        UpdatePrintZoomLabel();
        SaveUiToSettings();
        RefreshPreview();
    }

    private void BtnPrintZoomOut_Click(object sender, RoutedEventArgs e)
        => SldPrintZoomOut.Value = Math.Min(6.0, SldPrintZoomOut.Value + 0.4);

    private void BtnPrintZoomIn_Click(object sender, RoutedEventArgs e)
        => SldPrintZoomOut.Value = Math.Max(0.6, SldPrintZoomOut.Value - 0.25);

    private void BtnPrintZoomReset_Click(object sender, RoutedEventArgs e)
        => SldPrintZoomOut.Value = 1.0;

    private void UpdatePrintLabelStyleHints()
    {
        if (TxtPrintLabelScale != null)
            TxtPrintLabelScale.Text = $"{(int)Math.Round(SldPrintLabelScale.Value * 100.0)}%";
        if (TxtPrintLabelOffset != null)
            TxtPrintLabelOffset.Text = $"{(int)Math.Round(SldPrintLabelOffset.Value)} px";
    }

    private void SldPrintLabelStyle_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        UpdatePrintLabelStyleHints();
        SaveUiToSettings();
        RefreshPreview();
    }

    private void CmbWatermark_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbWatermarkText.SelectedItem is ComboBoxItem cbi)
            CmbWatermarkText.Text = cbi.Content?.ToString() ?? string.Empty;
        SaveUiToSettings();
        RefreshPreview();
    }

    private void BtnGenTrackingCode_Click(object sender, RoutedEventArgs e)
    {
        string code = $"NC-{PersianTextHelper.GetTodayShamsiCompact()}-{Random.Shared.Next(1000, 9999)}";
        TxtTrackingCode.Text = code;
    }


    private void CmbPrintTemplatePreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        _isInitializing = true;
        switch (CmbPrintTemplatePreset.SelectedIndex)
        {
            case 1:
                TxtProjectTitle.Text = "نقشه UTM جهت استعلام اداره ثبت اسناد و املاک";
                break;
            case 2:
                TxtProjectTitle.Text = "نقشه تعیین حدود و ابعاد جهت صدور پروانه ساختمانی";
                break;
            case 3:
                TxtProjectTitle.Text = "گزارش کروکی و جانمایی کمیسیون ماده ۱۰۰";
                break;
            default:
                TxtProjectTitle.Text = "نقشه تفکیکی و تعیین محدوده UTM";
                break;
        }
        _isInitializing = false;
        SaveUiToSettings();
        RefreshPreview();
    }

    private void BtnExportWord_Click(object sender, RoutedEventArgs e)
    {
        SaveUiToSettings();
        var (features, _, _) = ResolvePrintSelection();
        var target = features.FirstOrDefault();
        if (target == null || target.Points.Count == 0)
        {
            AppDialog.Show("محدوده‌ای با نقاط معتبر برای گزارش Word انتخاب نشده است.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "Microsoft Word Document (*.docx)|*.docx",
            FileName = $"گزارش_رسمی_{target.EffectiveOwnerName}.docx"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            WordReportService.ExportOfficialWordReport(dlg.FileName, target, _settings, _settings.UseGroundArea, _persianDigits, _allFeatures, _cadModel);
            AppDialog.Show("گزارش رسمی Word (.docx) با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در ساخت فایل Word:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnExportExcel_Click(object sender, RoutedEventArgs e)
    {
        SaveUiToSettings();
        var (features, _, _) = ResolvePrintSelection();
        if (features.Count == 0)
        {
            AppDialog.Show("محدوده‌ای برای خروجی اکسل رسمی انتخاب نشده است.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "ذخیره گزارش رسمی قابل پرینت اکسل",
            Filter = "Microsoft Excel (*.xlsx)|*.xlsx",
            FileName = features.Count == 1 ? $"گزارش_رسمی_{features[0].EffectiveOwnerName}.xlsx" : "گزارش_رسمی_پلاک‌ها.xlsx"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            ProjectIoService.ExportExcelFeatures(dlg.FileName, features, _settings, _settings.UseGroundArea, _cadModel);
            AppDialog.Show("گزارش رسمی اکسل (.xlsx) با فرمول‌های محاسباتی زنده، سربرگ سازمانی و چیدمان قابل پرینت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در ساخت فایل اکسل:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnEditOrgSettings_Click(object sender, RoutedEventArgs e)
    {
        var appCfg = _appSettings ?? SettingsService.Load();
        var win = new SettingsWindow(appCfg) { Owner = this };
        if (win.ShowDialog() == true)
        {
            _settings.EngineerOrCompany = string.IsNullOrWhiteSpace(appCfg.DefaultOrganizationName) ? "شهرداری بریس" : appCfg.DefaultOrganizationName.Trim();
            _settings.EngineerLicenseNumber = appCfg.DefaultLicenseNumber?.Trim() ?? string.Empty;
            _settings.LogoPath = appCfg.DefaultLogoPath?.Trim() ?? string.Empty;
            _settings.SignatureTitle1 = string.IsNullOrWhiteSpace(appCfg.DefaultSignatureTitle1) ? "نقشه‌بردار / کارشناس فنی" : appCfg.DefaultSignatureTitle1.Trim();
            _settings.SignatureName1 = appCfg.DefaultSignatureName1?.Trim() ?? string.Empty;
            _settings.SignatureTitle2 = string.IsNullOrWhiteSpace(appCfg.DefaultSignatureTitle2) ? "مسئول واحد شهرسازی" : appCfg.DefaultSignatureTitle2.Trim();
            _settings.SignatureName2 = appCfg.DefaultSignatureName2?.Trim() ?? string.Empty;
            _settings.SignatureTitle3 = string.IsNullOrWhiteSpace(appCfg.DefaultSignatureTitle3) ? "شهردار / مدیر مجموعه" : appCfg.DefaultSignatureTitle3.Trim();
            _settings.SignatureName3 = appCfg.DefaultSignatureName3?.Trim() ?? string.Empty;
            _settings.ReportFontName = string.IsNullOrWhiteSpace(appCfg.DefaultReportFont) ? "B Nazanin" : appCfg.DefaultReportFont.Trim();
            _settings.ReportLogoWidthMm = appCfg.DefaultReportLogoWidthMm is >= 12 and <= 45 ? appCfg.DefaultReportLogoWidthMm : 24;
            _settings.ReportLogoPosition = string.IsNullOrWhiteSpace(appCfg.DefaultReportLogoPosition) ? "Right" : appCfg.DefaultReportLogoPosition.Trim();

            _onSettingsUpdated?.Invoke();
            RefreshOrgSettingsSummary();
            RefreshPreview();
        }
    }

    private void BtnExportCaseBundle_Click(object sender, RoutedEventArgs e)
    {
        SaveUiToSettings();
        var (features, primaryPoints, primaryMetrics) = ResolvePrintSelection();
        var target = features.FirstOrDefault();
        if (target == null || target.Points.Count == 0)
        {
            AppDialog.Show("محدوده‌ای با نقاط معتبر برای ساخت بسته تحویل پرونده انتخاب نشده است.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dlg = new OpenFolderDialog
        {
            Title = "انتخاب پوشه مقصد جهت ساخت پوشه بسته تحویل پرونده"
        };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;

        try
        {
            static string SafeName(string? raw, string fallback)
            {
                string s = string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();
                foreach (char ch in Path.GetInvalidFileNameChars())
                    s = s.Replace(ch, '_');
                return s;
            }

            string ownerPart = SafeName(target.EffectiveOwnerName, "ملک");
            string parcelPart = SafeName(string.IsNullOrWhiteSpace(target.ParcelNumber) ? target.Name : target.ParcelNumber, "پلاک");
            string folderName = $"{ownerPart}_{parcelPart}_{PersianTextHelper.GetTodayShamsiCompact()}";
            string bundleDir = Path.Combine(dlg.FolderName, folderName);
            Directory.CreateDirectory(bundleDir);

            string baseName = $"{ownerPart}_{parcelPart}";
            string dxfPath = Path.Combine(bundleDir, $"{baseName}.dxf");
            string docxPath = Path.Combine(bundleDir, $"{baseName}_گزارش_رسمی.docx");
            string xlsxPath = Path.Combine(bundleDir, $"{baseName}_جدول_رسمی.xlsx");
            string pngPath = Path.Combine(bundleDir, $"{baseName}_نقشه_300DPI.png");

            CadFileService.ExportFeaturesToDxf(dxfPath, features, _settings.UseGroundArea, _dimensions, _pins);
            WordReportService.ExportOfficialWordReport(docxPath, target, _settings, _settings.UseGroundArea, _persianDigits, _allFeatures, _cadModel);
            ProjectIoService.ExportExcelFeatures(xlsxPath, features, _settings, _settings.UseGroundArea, _cadModel);
            OfficialPrintService.ExportSheetToPng(
                pngPath, _cadModel, primaryPoints, primaryMetrics, _settings, _persianDigits,
                _activeZone, _activeNorthern, _fallbackLat, _fallbackLon,
                features, _overlaps, _dimensions, _pins);

            AppDialog.Show(
                $"بسته کامل تحویل پرونده با موفقیت در پوشه زیر ساخته شد:\n{bundleDir}\n\n• فایل اتوکد با زوم خودکار (.dxf)\n• گزارش رسمی قابل ویرایش (.docx)\n• جدول رسمی محاسباتی و قابل پرینت (.xlsx)\n• نقشه رسمی باکیفیت 300 DPI (.png)",
                "بسته تحویل پرونده آماده است",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در ساخت بسته تحویل پرونده:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
