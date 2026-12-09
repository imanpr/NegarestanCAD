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
        IReadOnlyList<MapAnnotationPin>? pins = null)
    {
        InitializeComponent();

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

        TxtEngineer.Text = _settings.EngineerOrCompany;
        TxtLicense.Text = _settings.EngineerLicenseNumber;
        TxtShamsiDate.Text = string.IsNullOrWhiteSpace(_settings.CustomDateShamsi)
            ? PersianTextHelper.GetTodayShamsi(_persianDigits)
            : _settings.CustomDateShamsi;
        TxtScaleOverride.Text = _settings.ScaleLabelOverride;
        TxtLogoFile.Text = string.IsNullOrWhiteSpace(_settings.LogoPath) ? "بدون لوگو" : Path.GetFileName(_settings.LogoPath);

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
        ChkShowSignatures.IsChecked = _settings.ShowSignatureBlock;
        TxtSig1.Text = _settings.SignatureTitle1 ?? "نقشه‌بردار / کارشناس فنی";
        TxtSig2.Text = _settings.SignatureTitle2 ?? "مسئول واحد شهرسازی";
        TxtSig3.Text = _settings.SignatureTitle3 ?? "شهردار / مدیر مجموعه";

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
        _settings.EngineerOrCompany = TxtEngineer.Text.Trim();
        _settings.EngineerLicenseNumber = TxtLicense.Text.Trim();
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
        _settings.SignatureTitle1 = TxtSig1.Text.Trim();
        _settings.SignatureTitle2 = TxtSig2.Text.Trim();
        _settings.SignatureTitle3 = TxtSig3.Text.Trim();
        _settings.ShowAttachmentsPage = ChkShowAttachmentsPage.IsChecked == true;
        _settings.PrintZoomOutFactor = Math.Clamp(SldPrintZoomOut.Value, 0.6, 6.0);
        _settings.ShowEdgeDistances = ChkShowDistances.IsChecked == true;
        _settings.ShowCoordinatesTable = ChkShowCoordTable.IsChecked == true;
        _settings.ShowEdgesTable = ChkShowEdgeTable.IsChecked == true;
        _settings.ShowParcelAnalysisInPrint = ChkShowParcelAnalysis.IsChecked == true;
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

    private void BtnBrowseLogo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "انتخاب تصویر لوگو",
            Filter = "تصاویر (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg"
        };
        if (dlg.ShowDialog() == true)
        {
            _settings.LogoPath = dlg.FileName;
            TxtLogoFile.Text = Path.GetFileName(dlg.FileName);
            RefreshPreview();
        }
    }

    private void BtnClearLogo_Click(object sender, RoutedEventArgs e)
    {
        _settings.LogoPath = string.Empty;
        TxtLogoFile.Text = "بدون لوگو";
        RefreshPreview();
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
                MessageBox.Show("سند رسمی با موفقیت به چاپگر ارسال شد.", "چاپ موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطا در فرآیند چاپ:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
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
            MessageBox.Show("تصویر باکیفیت 300 DPI با موفقیت ذخیره شد.", "ذخیره موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطا در ذخیره تصویر:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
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


    private void CmbPrintTemplatePreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        _isInitializing = true;
        switch (CmbPrintTemplatePreset.SelectedIndex)
        {
            case 1:
                TxtProjectTitle.Text = "نقشه UTM جهت استعلام اداره ثبت اسناد و املاک";
                TxtSig1.Text = "نقشه‌بردار دارای پروانه";
                TxtSig2.Text = "کارشناس واحد فنی و املاک";
                TxtSig3.Text = "شهردار";
                break;
            case 2:
                TxtProjectTitle.Text = "نقشه تعیین حدود و ابعاد جهت صدور پروانه ساختمانی";
                TxtSig1.Text = "مهندس نقشه‌بردار";
                TxtSig2.Text = "مسئول واحد شهرسازی";
                TxtSig3.Text = "معاون فنی / شهردار";
                break;
            case 3:
                TxtProjectTitle.Text = "گزارش کروکی و جانمایی کمیسیون ماده ۱۰۰";
                TxtSig1.Text = "بازرس کنترل ساختمان";
                TxtSig2.Text = "مسئول دبیرخانه ماده ۱۰۰";
                TxtSig3.Text = "شهردار";
                break;
            default:
                TxtProjectTitle.Text = "نقشه تفکیکی و تعیین محدوده UTM";
                TxtSig1.Text = "نقشه‌بردار / کارشناس فنی";
                TxtSig2.Text = "مسئول واحد شهرسازی";
                TxtSig3.Text = "شهردار / مدیر مجموعه";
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
            MessageBox.Show("محدوده‌ای با نقاط معتبر برای گزارش Word انتخاب نشده است.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            MessageBox.Show("گزارش رسمی Word (.docx) با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطا در ساخت فایل Word: {ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
