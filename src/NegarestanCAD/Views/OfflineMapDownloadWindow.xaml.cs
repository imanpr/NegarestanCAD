using System.Windows;
using System.Windows.Controls;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class OfflineMapDownloadWindow : Window
{
    private readonly SatelliteMapProvider _provider;
    private readonly double _minLat, _maxLat, _minLon, _maxLon;
    private CancellationTokenSource? _cts;
    private bool _isDownloading;

    public OfflineMapDownloadWindow(SatelliteMapProvider provider, double minLat, double maxLat, double minLon, double maxLon)
    {
        InitializeComponent();
        FontFamily = App.PersianFontFamily;
        _provider = provider;
        _minLat = minLat; _maxLat = maxLat; _minLon = minLon; _maxLon = maxLon;

        int maxAllowed = SatelliteTileService.GetMaxZoom(provider);
        TxtProviderInfo.Text = $"سرویس‌دهنده فعال: {SatelliteTileService.GetProviderDisplayName(provider)}";
        TxtBoundsInfo.Text = $"Lat: {minLat:F5}..{maxLat:F5} | Lon: {minLon:F5}..{maxLon:F5}";

        for (int z = 12; z <= maxAllowed; z++)
        {
            CmbMinZoom.Items.Add(z);
            CmbMaxZoom.Items.Add(z);
        }
        CmbMinZoom.SelectedItem = Math.Min(14, maxAllowed);
        CmbMaxZoom.SelectedItem = Math.Min(18, maxAllowed);
        UpdateEstimate();
    }

    private void ZoomRange_Changed(object sender, SelectionChangedEventArgs e) => UpdateEstimate();

    private void UpdateEstimate()
    {
        if (CmbMinZoom.SelectedItem is not int minZ || CmbMaxZoom.SelectedItem is not int maxZ) return;
        if (maxZ < minZ) maxZ = minZ;
        int count = SatelliteTileService.EstimateAreaTileCount(_minLat, _maxLat, _minLon, _maxLon, minZ, maxZ);
        double estMb = count * 0.025; // میانگین ۲۵ کیلوبایت برای هر تایل
        TxtEstimate.Text = $"تخمین کل کاشی‌ها: {count:N0} عدد  (حجم تقریبی: {estMb:N1} مگابایت)";
        if (count > 4000)
            TxtEstimate.Text += " — هشدار: محدوده بزرگ است، بهتر است زوم را کمی کمتر کنید.";
    }

    private async void BtnStartDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading) return;
        if (CmbMinZoom.SelectedItem is not int minZ || CmbMaxZoom.SelectedItem is not int maxZ) return;
        if (maxZ < minZ) maxZ = minZ;

        int est = SatelliteTileService.EstimateAreaTileCount(_minLat, _maxLat, _minLon, _maxLon, minZ, maxZ);
        if (est > 6000 && MessageBox.Show($"تعداد کاشی‌ها {est:N0} عدد است. ادامه می‌دهید؟", "تأیید دانلود حجیم",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _isDownloading = true;
        BtnStartDownload.IsEnabled = false;
        CmbMinZoom.IsEnabled = false;
        CmbMaxZoom.IsEnabled = false;
        _cts = new CancellationTokenSource();

        var prog = new Progress<(int done, int total, int downloaded, int skipped)>(p =>
        {
            PrgDownload.Maximum = Math.Max(1, p.total);
            PrgDownload.Value = p.done;
            TxtProgressStatus.Text = $"در حال دریافت: {p.done:N0} از {p.total:N0}  |  جدید: {p.downloaded:N0}  |  موجود در کش: {p.skipped:N0}";
        });

        var (dl, sk, fl) = await SatelliteTileService.DownloadAreaTilesAsync(
            _provider, _minLat, _maxLat, _minLon, _maxLon, minZ, maxZ, prog, _cts.Token);

        _isDownloading = false;
        BtnStartDownload.IsEnabled = true;
        CmbMinZoom.IsEnabled = true;
        CmbMaxZoom.IsEnabled = true;

        TxtProgressStatus.Text = $"✓ پایان یافت! دانلود جدید: {dl:N0} | موجود در کش: {sk:N0} | ناموفق: {fl:N0}";
        MessageBox.Show($"ذخیره آفلاین محدوده تکمیل شد.\n\nکاشی‌های جدید: {dl:N0}\nموجود از قبل: {sk:N0}\nناموفق: {fl:N0}",
            "نقشه آفلاین آماده است", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnCancelDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _cts?.Cancel();
            TxtProgressStatus.Text = "در حال لغو دانلود...";
        }
        else
        {
            Close();
        }
    }
}
