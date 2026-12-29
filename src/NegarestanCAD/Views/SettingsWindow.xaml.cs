using System.Windows.Controls;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;

    public bool StartupCadPathChanged { get; private set; }
    private readonly string _initialCadPath;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        _initialCadPath = settings.DefaultStartupCadPath ?? string.Empty;

        for (int z = 1; z <= 60; z++)
            CmbDefaultZone.Items.Add(z);

        LoadToUi();
    }

    private void LoadToUi()
    {
        TxtOrgName.Text = _settings.DefaultOrganizationName;
        TxtLicense.Text = _settings.DefaultLicenseNumber;
        TxtLogoPath.Text = _settings.DefaultLogoPath;
        UpdateLogoPreview(_settings.DefaultLogoPath);

        TxtSigTitle1.Text = string.IsNullOrWhiteSpace(_settings.DefaultSignatureTitle1) ? "نقشه‌بردار / کارشناس فنی" : _settings.DefaultSignatureTitle1;
        TxtSigName1.Text = _settings.DefaultSignatureName1 ?? string.Empty;
        TxtSigTitle2.Text = string.IsNullOrWhiteSpace(_settings.DefaultSignatureTitle2) ? "مسئول واحد شهرسازی" : _settings.DefaultSignatureTitle2;
        TxtSigName2.Text = _settings.DefaultSignatureName2 ?? string.Empty;
        TxtSigTitle3.Text = string.IsNullOrWhiteSpace(_settings.DefaultSignatureTitle3) ? "شهردار / مدیر مجموعه" : _settings.DefaultSignatureTitle3;
        TxtSigName3.Text = _settings.DefaultSignatureName3 ?? string.Empty;

        SelectComboByTag(CmbReportFont, string.IsNullOrWhiteSpace(_settings.DefaultReportFont) ? "B Nazanin" : _settings.DefaultReportFont, 0);
        SelectComboByTag(CmbLogoSize, (_settings.DefaultReportLogoWidthMm is 18 or 24 or 32 ? _settings.DefaultReportLogoWidthMm : 24).ToString(CultureInfo.InvariantCulture), 1);
        SelectComboByTag(CmbLogoPosition, string.IsNullOrWhiteSpace(_settings.DefaultReportLogoPosition) ? "Right" : _settings.DefaultReportLogoPosition, 0);

        TxtStartupCadPath.Text = _settings.DefaultStartupCadPath;
        CmbCanvasTheme.SelectedIndex = _settings.IsDarkCanvas ? 0 : 1;

        CmbViewMode.SelectedIndex = _settings.DefaultViewMode switch
        {
            WorkspaceViewMode.SplitBoth => 0,
            WorkspaceViewMode.CadOnly => 1,
            WorkspaceViewMode.SatelliteOnly => 2,
            _ => 0
        };

        CmbSatProvider.Items.Clear();
        int selSat = 0, sIdx = 0;
        foreach (SatelliteMapProvider p in Enum.GetValues(typeof(SatelliteMapProvider)))
        {
            CmbSatProvider.Items.Add(new ComboBoxItem { Content = SatelliteTileService.GetProviderDisplayName(p), Tag = p });
            if (p == _settings.DefaultSatelliteProvider) selSat = sIdx;
            sIdx++;
        }
        CmbSatProvider.SelectedIndex = selSat;

        CmbDefaultZone.SelectedItem = Math.Clamp(_settings.DefaultUtmZone, 1, 60);
        TxtDefaultLat.Text = _settings.DefaultMapLatitude.ToString("F7", CultureInfo.InvariantCulture);
        TxtDefaultLon.Text = _settings.DefaultMapLongitude.ToString("F7", CultureInfo.InvariantCulture);
        TxtDefaultZoom.Text = _settings.DefaultMapZoom.ToString("F1", CultureInfo.InvariantCulture);

        CmbAutoSaveInterval.SelectedIndex = _settings.AutoSaveIntervalMinutes switch
        {
            <= 0 => 0,
            <= 2 => 1,
            <= 5 => 2,
            _ => 3
        };

        CmbCoordDecimals.SelectedIndex = _settings.CoordinateDecimals switch
        {
            2 => 0,
            4 => 2,
            _ => 1
        };

        ChkAutoOverlap.IsChecked = _settings.EnableAutoOverlapDetection;
        ChkDefaultExportAll.IsChecked = _settings.DefaultExportAllVisible;
        ChkAutoSaveVersion.IsChecked = _settings.AutoSaveVersionOnEdit;
        ChkAutoFillMeta.IsChecked = _settings.AutoFillFeatureMetadataOnExport;
        TxtVisionApiKey.Text = _settings.VisionApiKey;
        string savedProv = string.IsNullOrWhiteSpace(_settings.AiProvider) ? "OpenRouter" : _settings.AiProvider;
        for (int i = 0; i < CmbAiProvider.Items.Count; i++)
        {
            if (CmbAiProvider.Items[i] is ComboBoxItem cbi && string.Equals(cbi.Tag as string, savedProv, StringComparison.OrdinalIgnoreCase))
            {
                CmbAiProvider.SelectedIndex = i;
                break;
            }
        }
        if (CmbAiProvider.SelectedIndex < 0) CmbAiProvider.SelectedIndex = 0;
        TxtAiBaseUrl.Text = string.IsNullOrWhiteSpace(_settings.AiBaseUrl) ? GeminiAiService.GetDefaultBaseUrl(savedProv) : _settings.AiBaseUrl;
        TxtAiModelName.Text = string.IsNullOrWhiteSpace(_settings.AiModelName) ? GeminiAiService.GetDefaultModel(savedProv) : _settings.AiModelName;

        RefreshCacheSizeText();
    }

    private static void SelectComboByTag(ComboBox combo, string tag, int fallbackIndex)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem cbi && string.Equals(cbi.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        combo.SelectedIndex = Math.Clamp(fallbackIndex, 0, Math.Max(0, combo.Items.Count - 1));
    }

    private void UpdateLogoPreview(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                ImgLogoPreview.Source = bmp;
                return;
            }
            catch { }
        }
        ImgLogoPreview.Source = null;
    }

    private void RefreshCacheSizeText()
    {
        double mb = SatelliteTileService.GetDiskCacheSizeBytes() / (1024.0 * 1024.0);
        TxtCacheInfo.Text = $"حجم کش تصاویر ماهواره‌ای روی دیسک: {mb:F2} MB";
    }

    private void BtnBrowseLogo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "انتخاب لوگوی پیش‌فرض سازمان",
            Filter = "تصاویر (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg"
        };
        if (dlg.ShowDialog() == true)
        {
            TxtLogoPath.Text = dlg.FileName;
            UpdateLogoPreview(dlg.FileName);
        }
    }

    private void BtnClearLogo_Click(object sender, RoutedEventArgs e)
    {
        TxtLogoPath.Text = string.Empty;
        UpdateLogoPreview(null);
    }

    private void BtnBrowseCad_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "انتخاب فایل نقشه DWG / DXF پیش‌فرض در شروع برنامه",
            Filter = "فایل‌های نقشه اتوکد (*.dwg;*.dxf)|*.dwg;*.dxf"
        };
        if (dlg.ShowDialog() == true)
            TxtStartupCadPath.Text = dlg.FileName;
    }

    private void BtnClearCad_Click(object sender, RoutedEventArgs e)
    {
        TxtStartupCadPath.Text = string.Empty;
    }

    private void BtnClearCache_Click(object sender, RoutedEventArgs e)
    {
        SatelliteTileService.ClearCache();
        RefreshCacheSizeText();
        AppDialog.Show("کش تصاویر ماهواره‌ای پاک‌سازی شد.", "پاک‌سازی کش", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        _settings.DefaultOrganizationName = TxtOrgName.Text.Trim();
        _settings.DefaultLicenseNumber = TxtLicense.Text.Trim();
        _settings.DefaultLogoPath = TxtLogoPath.Text.Trim();
        _settings.DefaultSignatureTitle1 = TxtSigTitle1.Text.Trim();
        _settings.DefaultSignatureName1 = TxtSigName1.Text.Trim();
        _settings.DefaultSignatureTitle2 = TxtSigTitle2.Text.Trim();
        _settings.DefaultSignatureName2 = TxtSigName2.Text.Trim();
        _settings.DefaultSignatureTitle3 = TxtSigTitle3.Text.Trim();
        _settings.DefaultSignatureName3 = TxtSigName3.Text.Trim();
        _settings.DefaultReportFont = (CmbReportFont.SelectedItem as ComboBoxItem)?.Tag as string ?? "B Nazanin";
        if (int.TryParse((CmbLogoSize.SelectedItem as ComboBoxItem)?.Tag as string, out int logoMm))
            _settings.DefaultReportLogoWidthMm = logoMm;
        _settings.DefaultReportLogoPosition = (CmbLogoPosition.SelectedItem as ComboBoxItem)?.Tag as string ?? "Right";
        _settings.DefaultStartupCadPath = TxtStartupCadPath.Text.Trim();
        _settings.IsDarkCanvas = CmbCanvasTheme.SelectedIndex != 1;

        _settings.DefaultViewMode = CmbViewMode.SelectedIndex switch
        {
            1 => WorkspaceViewMode.CadOnly,
            2 => WorkspaceViewMode.SatelliteOnly,
            _ => WorkspaceViewMode.SplitBoth
        };

        if (CmbSatProvider.SelectedItem is ComboBoxItem satCbi && satCbi.Tag is SatelliteMapProvider sp)
            _settings.DefaultSatelliteProvider = sp;

        if (CmbDefaultZone.SelectedItem is int z)
            _settings.DefaultUtmZone = z;

        if (double.TryParse(PersianTextHelper.ToEnglishDigits(TxtDefaultLat.Text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) && lat is >= -85 and <= 85)
            _settings.DefaultMapLatitude = lat;
        if (double.TryParse(PersianTextHelper.ToEnglishDigits(TxtDefaultLon.Text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon) && lon is >= -180 and <= 180)
            _settings.DefaultMapLongitude = lon;
        if (double.TryParse(PersianTextHelper.ToEnglishDigits(TxtDefaultZoom.Text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out double zm))
            _settings.DefaultMapZoom = Math.Clamp(zm, 3.0, 20.0);

        _settings.AutoSaveIntervalMinutes = CmbAutoSaveInterval.SelectedIndex switch
        {
            0 => 0,
            1 => 2,
            2 => 5,
            _ => 10
        };

        _settings.CoordinateDecimals = CmbCoordDecimals.SelectedIndex switch
        {
            0 => 2,
            2 => 4,
            _ => 3
        };

        _settings.EnableAutoOverlapDetection = ChkAutoOverlap.IsChecked == true;
        _settings.DefaultExportAllVisible = ChkDefaultExportAll.IsChecked == true;
        _settings.AutoSaveVersionOnEdit = ChkAutoSaveVersion.IsChecked == true;
        _settings.AutoFillFeatureMetadataOnExport = ChkAutoFillMeta.IsChecked == true;
        _settings.VisionApiKey = TxtVisionApiKey.Text.Trim();
        _settings.AiProvider = (CmbAiProvider.SelectedItem as ComboBoxItem)?.Tag as string ?? "OpenRouter";
        _settings.AiBaseUrl = TxtAiBaseUrl.Text.Trim();
        _settings.AiModelName = TxtAiModelName.Text.Trim();
        GeminiAiService.Configure(_settings);

        StartupCadPathChanged = !string.Equals(_initialCadPath, _settings.DefaultStartupCadPath, StringComparison.OrdinalIgnoreCase);

        SettingsService.Save(_settings);
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void CmbAiProvider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (CmbAiProvider.SelectedItem is ComboBoxItem cbi && cbi.Tag is string prov)
        {
            TxtAiBaseUrl.Text = GeminiAiService.GetDefaultBaseUrl(prov);
            TxtAiModelName.Text = GeminiAiService.GetDefaultModel(prov);
        }
    }

    private async void BtnTestAiConnection_Click(object sender, RoutedEventArgs e)
    {
        BtnTestAiConnection.IsEnabled = false;
        BtnTestAiConnection.Content = "در حال تست...";
        try
        {
            string prov = (CmbAiProvider.SelectedItem as ComboBoxItem)?.Tag as string ?? "OpenRouter";
            var (ok, msg) = await GeminiAiService.TestConnectionAsync(prov, TxtAiBaseUrl.Text, TxtAiModelName.Text, TxtVisionApiKey.Text);
            AppDialog.Show(msg, ok ? "اتصال موفق" : "نتیجه تست اتصال", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            BtnTestAiConnection.IsEnabled = true;
            BtnTestAiConnection.Content = "⚡ تست اتصال";
        }
    }

}
