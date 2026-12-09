using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class GisServerWindow : Window
{
    private readonly AppSettings _settings;
    private readonly IReadOnlyList<SurveyFeature> _currentFeatures;
    private readonly int _utmZone;
    private readonly bool _isNorthern;
    private readonly (double minLat, double maxLat, double minLon, double maxLon) _visibleBounds;
    private readonly ObservableCollection<GisServerConnection> _connections;

    public List<SurveyFeature>? FetchedVectorFeatures { get; private set; }
    public List<SurveyFeature>? SyncedTeamFeatures { get; private set; }
    public BitmapImage? LoadedWmsOverlay { get; private set; }
    public (double minLat, double maxLat, double minLon, double maxLon) LoadedWmsBounds { get; private set; }
    public double LoadedWmsOpacity { get; private set; } = 0.72;
    public bool ClearWmsRequested { get; private set; }

    public GisServerWindow(
        AppSettings settings,
        IReadOnlyList<SurveyFeature> currentFeatures,
        int utmZone,
        bool isNorthern,
        (double minLat, double maxLat, double minLon, double maxLon) visibleBounds)
    {
        InitializeComponent();
        _settings = settings;
        _currentFeatures = currentFeatures;
        _utmZone = utmZone;
        _isNorthern = isNorthern;
        _visibleBounds = visibleBounds;

        _settings.GisServerConnections ??= new List<GisServerConnection>();
        _connections = new ObservableCollection<GisServerConnection>(_settings.GisServerConnections);
        LstServers.ItemsSource = _connections;
        TxtSharedDbPath.Text = _settings.SharedTeamDbPath ?? string.Empty;
    }

    private void SaveConnectionsBack()
    {
        _settings.GisServerConnections = _connections.ToList();
        _settings.SharedTeamDbPath = TxtSharedDbPath.Text.Trim();
        SettingsService.Save(_settings);
    }

    private void BtnAddServer_Click(object sender, RoutedEventArgs e)
    {
        string url = TxtSrvUrl.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            MessageBox.Show("لطفاً آدرس سرویس (URL) را وارد کنید.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var type = CmbSrvType.SelectedIndex switch
        {
            1 => GisServerType.Wfs,
            2 => GisServerType.ArcGisRest,
            _ => GisServerType.Wms
        };
        var conn = new GisServerConnection
        {
            Name = string.IsNullOrWhiteSpace(TxtSrvName.Text) ? $"سرور {type}" : TxtSrvName.Text.Trim(),
            ServerType = type,
            BaseUrl = url,
            LayerName = TxtSrvLayer.Text.Trim(),
            ApiKeyOrToken = TxtSrvToken.Text.Trim()
        };
        _connections.Add(conn);
        LstServers.SelectedItem = conn;
        SaveConnectionsBack();
        TxtStatus.Text = "اتصال با موفقیت ذخیره شد.";
    }

    private void BtnDeleteServer_Click(object sender, RoutedEventArgs e)
    {
        if (LstServers.SelectedItem is GisServerConnection conn)
        {
            _connections.Remove(conn);
            SaveConnectionsBack();
        }
    }

    private async void BtnLoadWms_Click(object sender, RoutedEventArgs e)
    {
        if (LstServers.SelectedItem is not GisServerConnection conn)
        {
            MessageBox.Show("یک سرور WMS از لیست انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            TxtStatus.Text = "در حال دریافت تصویر لایه WMS برای محدوده فعلی نقشه...";
            var bmp = await GisServerService.FetchWmsOverlayAsync(
                conn, _visibleBounds.minLon, _visibleBounds.minLat, _visibleBounds.maxLon, _visibleBounds.maxLat, 1024, 1024);
            if (bmp == null)
            {
                TxtStatus.Text = "پاسخ تصویری معتبری از سرور WMS دریافت نشد.";
                MessageBox.Show("تصویر معتبری از سرور WMS دریافت نشد. آدرس، نام لایه و دسترسی شبکه را بررسی کنید.", "خطای WMS", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            LoadedWmsOverlay = bmp;
            LoadedWmsBounds = _visibleBounds;
            LoadedWmsOpacity = conn.Opacity;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            TxtStatus.Text = ex.Message;
            MessageBox.Show($"خطا در اتصال WMS:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnFetchVector_Click(object sender, RoutedEventArgs e)
    {
        if (LstServers.SelectedItem is not GisServerConnection conn)
        {
            MessageBox.Show("یک سرور WFS یا ArcGIS REST از لیست انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            TxtStatus.Text = "در حال دریافت عوارض برداری از سرور GIS...";
            var features = await GisServerService.FetchVectorFeaturesAsync(conn, _utmZone, _isNorthern, _visibleBounds);
            if (features.Count == 0)
            {
                TxtStatus.Text = "عوارضی در محدوده فعلی نقشه یافت نشد.";
                MessageBox.Show("هیچ عارضه‌ای از سرور در محدوده دید فعلی برنگشت.", "اطلاع", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            FetchedVectorFeatures = features;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            TxtStatus.Text = ex.Message;
            MessageBox.Show($"خطا در دریافت عوارض برداری:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnClearWms_Click(object sender, RoutedEventArgs e)
    {
        ClearWmsRequested = true;
        DialogResult = true;
        Close();
    }

    private void BtnBrowseSharedDb_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "پایگاه داده تیمی نگارستان (*.ngdb)|*.ngdb",
            FileName = "CityParcels.ngdb",
            OverwritePrompt = false
        };
        if (dlg.ShowDialog() == true)
        {
            TxtSharedDbPath.Text = dlg.FileName;
            SaveConnectionsBack();
        }
    }

    private void BtnSyncSharedDb_Click(object sender, RoutedEventArgs e)
    {
        string path = TxtSharedDbPath.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            MessageBox.Show("ابتدا مسیر فایل پایگاه داده مشترک (.ngdb) را انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            SaveConnectionsBack();
            var (merged, added, pushed) = GisServerService.SyncSharedDatabase(path, _currentFeatures);
            SyncedTeamFeatures = merged;
            MessageBox.Show($"همگام‌سازی با موفقیت انجام شد.\n• دریافت از سرور تیمی: {added} محدوده جدید\n• ارسال به سرور تیمی: {pushed} محدوده جدید\n• مجموع کل: {merged.Count} محدوده",
                "همگام‌سازی تیمی", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطا در همگام‌سازی:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnExportPostGis_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "PostGIS SQL Script (*.sql)|*.sql",
            FileName = "NegarestanCAD_PostGIS.sql"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            string tbl = string.IsNullOrWhiteSpace(TxtPostGisTable.Text) ? "negarestan_parcels" : TxtPostGisTable.Text.Trim();
            GisServerService.ExportPostGisSql(dlg.FileName, _currentFeatures, tbl, _settings.UseGroundMeasurements);
            MessageBox.Show("فایل اسکریپت PostGIS با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطا در تولید اسکریپت SQL:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
