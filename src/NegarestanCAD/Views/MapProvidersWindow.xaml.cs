using System.Windows;
using System.Windows.Controls;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class MapProvidersWindow : Window
{
    private readonly AppSettings _settings;
    private readonly List<CustomMapProviderItem> _customList;
    private string _activeCustomId;

    public MapProvidersWindow(AppSettings settings)
    {
        InitializeComponent();
        FontFamily = App.PersianFontFamily;
        _settings = settings;
        _customList = settings.CustomMapProviders
            .Select(c => new CustomMapProviderItem
            {
                Id = c.Id, Name = c.Name, UrlTemplate = c.UrlTemplate,
                MaxZoom = c.MaxZoom, Attribution = c.Attribution, IsEnabled = c.IsEnabled
            }).ToList();
        _activeCustomId = settings.ActiveCustomMapId ?? string.Empty;

        LoadFields();
    }

    private void LoadFields()
    {
        var dis = new HashSet<string>(_settings.DisabledProviders ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        ChkProvGoogleHybrid.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.GoogleHybrid));
        ChkProvGoogleSat.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.GoogleSatellite));
        ChkProvEsri.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.EsriWorldImagery));
        ChkProvEsriWayback.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.EsriWayback));
        ChkProvBingAerial.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.BingAerial));
        ChkProvBingHybrid.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.BingHybrid));
        ChkProvYandex.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.YandexSatellite));
        ChkProvOpenTopo.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.OpenTopoMap));
        ChkProvOsm.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.OpenStreetMap));
        ChkProvMapbox.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.MapboxSatellite));
        ChkProvNeshan.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.NeshanMap));
        ChkProvCustom.IsChecked = !dis.Contains(nameof(SatelliteMapProvider.CustomXyz));

        CmbWaybackYear.Items.Clear();
        int selIdx = 0;
        for (int i = 0; i < SatelliteTileService.WaybackPresets.Length; i++)
        {
            var preset = SatelliteTileService.WaybackPresets[i];
            CmbWaybackYear.Items.Add(new ComboBoxItem { Content = preset.Label, Tag = preset.ReleaseId });
            if (preset.ReleaseId == _settings.EsriWaybackReleaseId) selIdx = i;
        }
        CmbWaybackYear.SelectedIndex = selIdx;

        TxtMapboxKey.Text = _settings.MapboxApiKey;
        TxtNeshanKey.Text = _settings.NeshanApiKey;
        TxtCustomName.Text = "عکس هوایی پهپاد";
        RefreshCustomList();
    }

    private void RefreshCustomList()
    {
        LstCustomProviders.Items.Clear();
        foreach (var item in _customList)
        {
            string star = item.Id == _activeCustomId ? "⭐ [فعال] " : "";
            LstCustomProviders.Items.Add(new ListBoxItem
            {
                Content = $"{star}{item.Name}  (MaxZ: {item.MaxZoom}) — {item.UrlTemplate}",
                Tag = item.Id
            });
        }
    }

    private void BtnAddCustom_Click(object sender, RoutedEventArgs e)
    {
        string name = TxtCustomName.Text.Trim();
        string url = TxtCustomUrl.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
        {
            MessageBox.Show("لطفاً نام لایه و آدرس URL (شامل {z}/{x}/{y}) را وارد کنید.", "اطلاعات ناقص", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!int.TryParse(TxtCustomMaxZoom.Text.Trim(), out int mz)) mz = 20;
        var item = new CustomMapProviderItem { Name = name, UrlTemplate = url, MaxZoom = Math.Clamp(mz, 10, 22), IsEnabled = true };
        _customList.Add(item);
        if (string.IsNullOrEmpty(_activeCustomId)) _activeCustomId = item.Id;
        TxtCustomUrl.Clear();
        RefreshCustomList();
    }

    private void BtnSetActiveCustom_Click(object sender, RoutedEventArgs e)
    {
        if (LstCustomProviders.SelectedItem is ListBoxItem lbi && lbi.Tag is string id)
        {
            _activeCustomId = id;
            RefreshCustomList();
        }
    }

    private void BtnDeleteCustom_Click(object sender, RoutedEventArgs e)
    {
        if (LstCustomProviders.SelectedItem is ListBoxItem lbi && lbi.Tag is string id)
        {
            _customList.RemoveAll(c => c.Id == id);
            if (_activeCustomId == id) _activeCustomId = _customList.FirstOrDefault()?.Id ?? string.Empty;
            RefreshCustomList();
        }
    }

    private void BtnSaveMaps_Click(object sender, RoutedEventArgs e)
    {
        var dis = new List<string>();
        if (ChkProvGoogleHybrid.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.GoogleHybrid));
        if (ChkProvGoogleSat.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.GoogleSatellite));
        if (ChkProvEsri.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.EsriWorldImagery));
        if (ChkProvEsriWayback.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.EsriWayback));
        if (ChkProvBingAerial.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.BingAerial));
        if (ChkProvBingHybrid.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.BingHybrid));
        if (ChkProvYandex.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.YandexSatellite));
        if (ChkProvOpenTopo.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.OpenTopoMap));
        if (ChkProvOsm.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.OpenStreetMap));
        if (ChkProvMapbox.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.MapboxSatellite));
        if (ChkProvNeshan.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.NeshanMap));
        if (ChkProvCustom.IsChecked != true) dis.Add(nameof(SatelliteMapProvider.CustomXyz));

        if (dis.Count >= 12)
        {
            MessageBox.Show("حداقل یک منبع نقشه باید فعال بماند.", "هشدار", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _settings.DisabledProviders = dis;
        if (CmbWaybackYear.SelectedItem is ComboBoxItem cbi && cbi.Tag is string relId)
            _settings.EsriWaybackReleaseId = relId;
        _settings.MapboxApiKey = TxtMapboxKey.Text.Trim();
        _settings.NeshanApiKey = TxtNeshanKey.Text.Trim();
        _settings.CustomMapProviders = _customList;
        _settings.ActiveCustomMapId = _activeCustomId;

        SatelliteTileService.ApplySettings(_settings);
        DialogResult = true;
        Close();
    }
}
