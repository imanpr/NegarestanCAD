using NegarestanCAD.Controls;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Plugins;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class MainWindow
{
    private bool _isLeftPanelCollapsed;
    private LiveGpsService? _liveGps;
    private GridLength _savedLeftPanelWidth = new(255);

    private void InitV17StartupFeatures()
    {
        // 1. پر کردن کمبوباکس سال‌های مقایسه زمانی Esri Wayback
        CmbTemporalYear.Items.Clear();
        int selIdx = 0;
        for (int i = 0; i < SatelliteTileService.WaybackPresets.Length; i++)
        {
            var preset = SatelliteTileService.WaybackPresets[i];
            CmbTemporalYear.Items.Add(new ComboBoxItem { Content = preset.Label, Tag = preset.ReleaseId });
            if (preset.ReleaseId == _appSettings.TemporalCompareWaybackId)
                selIdx = i;
        }
        if (CmbTemporalYear.Items.Count > 0)
            CmbTemporalYear.SelectedIndex = selIdx;

        // 2. بارگذاری افزونه‌های جانبی از پوشه Plugins
        _loadedPlugins = PluginManagerService.LoadPlugins();
        if (_loadedPlugins.Count > 0)
            BtnMenuSystem.ToolTip = $"تنظیمات، افزونه‌ها ({_loadedPlugins.Count})، بررسی آپدیت و درباره ما";

        // 3. بررسی بازیابی خودکار پس از کرش یا قطع برق
        if (ProjectIoService.HasUnrecoveredCrashBackup())
        {
            var res = AppDialog.Show(
                "به نظر می‌رسد نشست قبلی برنامه به‌طور ناگهانی بسته شده است.\nآیا مایل به بازیابی آخرین نسخه پشتیبان خودکار هستید؟",
                "بازیابی خودکار پروژه — نگارستان کد",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.Yes,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

            if (res == MessageBoxResult.Yes && File.Exists(ProjectIoService.AutoBackupFilePath))
                _ = LoadProjectFromPathAsync(ProjectIoService.AutoBackupFilePath);
        }
        ProjectIoService.MarkSessionActive();
        CadCanvas.PlotWindowSelected += OnPlotWindowSelected;
        SatelliteMap.PlotWindowSelected += OnPlotWindowSelected;

        // 4. بررسی غیرمسدودکننده انتشار نسخه جدید
        if (_appSettings.CheckUpdatesOnStartup)
            _ = CheckUpdatesSilentlyAsync();
    }

    private void SyncGeoreferencedOverlaysToCanvases()
    {
        SatelliteMap.GeoreferencedOverlays = _georeferencedOverlays;
        CadCanvas.GeoreferencedOverlays = _georeferencedOverlays;
        SatelliteMap.InvalidateVisual();
        CadCanvas.InvalidateVisual();
    }

    #region پنل جمع‌شونده مدیریت لایه‌ها و تنظیمات نمایش (Collapsible Left Panel)

    private void BtnCollapseLeftPanel_Click(object sender, RoutedEventArgs e) => SetLeftPanelCollapsed(true);
    private void BtnExpandLeftPanel_Click(object sender, RoutedEventArgs e) => SetLeftPanelCollapsed(false);
    private void ToggleLeftPanelCollapsed() => SetLeftPanelCollapsed(!_isLeftPanelCollapsed);

    private void SetLeftPanelCollapsed(bool collapsed)
    {
        if (_isLeftPanelCollapsed == collapsed) return;
        _isLeftPanelCollapsed = collapsed;

        if (collapsed)
        {
            if (ColLeftPanel.Width.Value > 60)
                _savedLeftPanelWidth = ColLeftPanel.Width;
            ColLeftPanel.MinWidth = 0;
            ColLeftPanel.Width = new GridLength(0);
            ColLeftSplitter.Width = new GridLength(0);
            LeftLayersPanel.Visibility = Visibility.Collapsed;
            LeftPanelSplitter.Visibility = Visibility.Collapsed;
            BtnExpandLeftPanel.Visibility = Visibility.Visible;
        }
        else
        {
            ColLeftPanel.MinWidth = 205;
            ColLeftPanel.Width = _savedLeftPanelWidth.Value >= 205 ? _savedLeftPanelWidth : new GridLength(255);
            ColLeftSplitter.Width = new GridLength(4);
            LeftLayersPanel.Visibility = Visibility.Visible;
            LeftPanelSplitter.Visibility = Visibility.Visible;
            BtnExpandLeftPanel.Visibility = Visibility.Collapsed;
        }
    }

    #endregion

    #region اسلایدر مقایسه زمانی تصاویر ماهواره‌ای (پایش ساخت‌وساز غیرمجاز)

    private void BtnToggleTemporalSwipe_Click(object sender, RoutedEventArgs e)
    {
        bool enable = !SatelliteMap.EnableTemporalSwipe;
        SatelliteMap.EnableTemporalSwipe = enable;

        if (enable)
        {
            // اگر حالت فقط CAD است به نمایش دوگانه برو تا نقشه ماهواره‌ای دیده شود
            if (_currentViewMode == WorkspaceViewMode.CadOnly)
                SetViewMode(WorkspaceViewMode.SplitBoth);

            ApplySelectedTemporalYear();
            TemporalCompareBar.Visibility = Visibility.Visible;
            UpdateLayersMenuHighlight(CadCanvas.ToolMode == CanvasToolMode.LandUseInspector);
        }
        else
        {
            TemporalCompareBar.Visibility = Visibility.Collapsed;
            UpdateLayersMenuHighlight(CadCanvas.ToolMode == CanvasToolMode.LandUseInspector);
        }

        SatelliteMap.InvalidateVisual();
    }

    private void CmbTemporalYear_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingUi) return;
        ApplySelectedTemporalYear();
        SatelliteMap.InvalidateVisual();
    }

    private void ApplySelectedTemporalYear()
    {
        if (CmbTemporalYear.SelectedItem is ComboBoxItem cbi && cbi.Tag is string relId)
        {
            SatelliteMap.TemporalWaybackReleaseId = relId;
            SatelliteMap.TemporalCompareLabel = cbi.Content?.ToString() ?? relId;
            _appSettings.TemporalCompareWaybackId = relId;
        }
    }

    #endregion

    #region درگاه سرورهای GIS (WMS / WFS / ArcGIS REST / دیتابیس تیمی / PostGIS)

    private void BtnGisServer_Click(object sender, RoutedEventArgs e)
    {
        var bounds = SatelliteMap.GetVisibleGeoBounds();
        var win = new GisServerWindow(_appSettings, _features, ActiveUtmZone, ActiveIsNorthern, bounds) { Owner = this };
        if (win.ShowDialog() != true) return;

        if (win.ClearWmsRequested)
        {
            SatelliteMap.WmsOverlayImage = null;
            SatelliteMap.InvalidateVisual();
        }
        if (win.LoadedWmsOverlay != null)
        {
            SatelliteMap.WmsOverlayImage = win.LoadedWmsOverlay;
            SatelliteMap.WmsOverlayBounds = win.LoadedWmsBounds;
            SatelliteMap.WmsOverlayOpacity = win.LoadedWmsOpacity;
            SatelliteMap.InvalidateVisual();
        }
        if (win.FetchedVectorFeatures != null && win.FetchedVectorFeatures.Count > 0)
        {
            RecordUndoSnapshot();
            foreach (var f in win.FetchedVectorFeatures)
                _features.Add(f);
            _isFeatureSelectionCleared = false;
            _activeFeature = win.FetchedVectorFeatures[0];
            RefreshFeatureFilter();
            LstFeatures.SelectedItem = _activeFeature;
            SyncActiveFeatureEditors();
            RecalculateAndRefresh(recalculateAllFeatures: true);
            ZoomBothToAllVisible();
        }
        if (win.SyncedTeamFeatures != null)
        {
            RecordUndoSnapshot();
            _features.Clear();
            foreach (var f in win.SyncedTeamFeatures)
                _features.Add(f);
            if (_features.Count == 0)
                _features.Add(new SurveyFeature { Name = "محدوده 1", ColorHex = SurveyFeature.PickPaletteColor(0) });
            _isFeatureSelectionCleared = false;
            _activeFeature = _features[0];
            RefreshFeatureFilter();
            LstFeatures.SelectedItem = _activeFeature;
            SyncActiveFeatureEditors();
            RecalculateAndRefresh(recalculateAllFeatures: true);
        }
    }

    #endregion

    #region ابزارهای پیشرفته شهرسازی، ارتفاع و ژئورفرنس

    private void BtnUrbanTools_Click(object sender, RoutedEventArgs e)
    {
        double startX = _activeFeature.Points.FirstOrDefault()?.Easting
            ?? CoordinateConverter.LatLonToUtm(SatelliteMap.CenterLat, SatelliteMap.CenterLon, ActiveUtmZone).Easting;
        double startY = _activeFeature.Points.FirstOrDefault()?.Northing
            ?? CoordinateConverter.LatLonToUtm(SatelliteMap.CenterLat, SatelliteMap.CenterLon, ActiveUtmZone).Northing;

        var win = new UrbanToolsWindow(_features, _activeFeature, _appSettings, ActiveUtmZone, ActiveIsNorthern, startX, startY) { Owner = this };
        if (win.ShowDialog() != true) return;

        bool changed = false;
        if (win.ReplaceActiveFeaturePoints != null && win.ReplaceActiveFeaturePoints.Count >= 3)
        {
            RecordUndoSnapshot();
            _activeFeature.Points.Clear();
            foreach (var wp in win.ReplaceActiveFeaturePoints)
            {
                var g = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, ActiveUtmZone, ActiveIsNorthern);
                _activeFeature.Points.Add(new SurveyPoint
                {
                    Easting = Math.Round(wp.X, 3),
                    Northing = Math.Round(wp.Y, 3),
                    Latitude = g.Latitude,
                    Longitude = g.Longitude,
                    UtmZone = ActiveUtmZone,
                    IsNorthernHemisphere = ActiveIsNorthern
                });
            }
            GeometryCalculator.ReindexAndRelabel(_activeFeature.Points);
            changed = true;
        }

        if (win.NewFeaturesToAdd.Count > 0)
        {
            if (!changed) RecordUndoSnapshot();
            foreach (var nf in win.NewFeaturesToAdd)
                _features.Add(nf);
            _isFeatureSelectionCleared = false;
            _activeFeature = win.NewFeaturesToAdd[^1];
            changed = true;
        }

        if (changed)
        {
            RefreshFeatureFilter();
            LstFeatures.SelectedItem = _activeFeature;
            SyncActiveFeatureEditors();
            RecalculateAndRefresh(recalculateAllFeatures: true);
            ZoomBothToAllVisible();
        }
    }

    private void BtnElevationProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFeature.Points.Count < 2)
        {
            AppDialog.Show("برای تحلیل ارتفاع و پروفیل طولی، محدوده فعال باید حداقل ۲ نقطه داشته باشد.",
                "توجه", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var win = new ElevationProfileWindow(_activeFeature) { Owner = this };
        win.ShowDialog();
    }

    private void BtnGeoreference_Click(object sender, RoutedEventArgs e)
    {
        var win = new GeoreferenceWindow(_activeFeature, _georeferencedOverlays) { Owner = this };
        if (win.ShowDialog() == true)
        {
            _georeferencedOverlays.Clear();
            _georeferencedOverlays.AddRange(win.UpdatedOverlays);
            SyncGeoreferencedOverlaysToCanvases();
            MarkDirty();
        }
    }

    #endregion

    #region ورود خودکار عکس‌های میدانی با مختصات EXIF GPS

    private void BtnImportGeoPhotos_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "انتخاب عکس‌های میدانی دارای GPS (EXIF)",
            Filter = "تصاویر JPEG/PNG (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) return;

        int pinned = 0;
        int skipped = 0;
        RecordUndoSnapshot();

        foreach (string path in dlg.FileNames)
        {
            var info = ExifGeoPhotoService.TryReadGpsFromImage(path);
            if (info == null)
            {
                skipped++;
                continue;
            }
            var utm = CoordinateConverter.LatLonToUtm(info.Latitude, info.Longitude, ActiveUtmZone);
            _pins.Add(new MapAnnotationPin
            {
                Title = $"📷 {Path.GetFileNameWithoutExtension(info.FileName)}",
                Note = $"عکس میدانی: {info.FilePath}" + (string.IsNullOrWhiteSpace(info.DateTaken) ? "" : $"\nتاریخ ثبت: {info.DateTaken}"),
                ColorHex = "#38BDF8",
                Easting = Math.Round(utm.Easting, 3),
                Northing = Math.Round(utm.Northing, 3),
                Latitude = info.Latitude,
                Longitude = info.Longitude,
                UtmZone = ActiveUtmZone,
                IsNorthernHemisphere = ActiveIsNorthern
            });

            _activeFeature.Attachments.Add(new ParcelAttachment
            {
                FilePath = info.FilePath,
                Caption = $"📷 {Path.GetFileNameWithoutExtension(info.FileName)} (GPS)"
            });
            pinned++;
        }

        RecalculateAndRefresh(recalculateAllFeatures: false);
        AppDialog.Show(
            $"تعداد {pinned} عکس میدانی با مختصات دقیق GPS روی نقشه جانمایی و به پیوست‌ها اضافه شد." +
            (skipped > 0 ? $"\n({skipped} تصویر فاقد اطلاعات GPS در EXIF بود.)" : string.Empty),
            "جانمایی عکس‌های میدانی",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    #endregion

    #region معماری پلاگین (Plugins) و بررسی خودکار آپدیت (Auto-Updater)

    private sealed class MainWindowPluginHost : IPluginHostContext
    {
        private readonly MainWindow _win;
        public MainWindowPluginHost(MainWindow win) => _win = win;
        public IReadOnlyList<SurveyFeature> Features => _win._features;
        public SurveyFeature? ActiveFeature => _win._activeFeature;
        public int ActiveUtmZone => _win.ActiveUtmZone;
        public bool ActiveIsNorthern => _win.ActiveIsNorthern;

        public void AddFeature(SurveyFeature feature)
        {
            _win.RecordUndoSnapshot();
            _win._features.Add(feature);
            _win._isFeatureSelectionCleared = false;
            _win._activeFeature = feature;
            _win.RefreshFeatureFilter();
            _win.LstFeatures.SelectedItem = feature;
            _win.SyncActiveFeatureEditors();
            _win.RecalculateAndRefresh(recalculateAllFeatures: true);
        }

        public void RefreshWorkspace() => _win.RecalculateAndRefresh(recalculateAllFeatures: true);
        public void ShowInfoMessage(string title, string message) =>
            AppDialog.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnPluginsMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        if (_loadedPlugins.Count == 0)
        {
            menu.Items.Add(new MenuItem
            {
                Header = "هیچ افزونه‌ای در پوشه Plugins یافت نشد (فایل DLL افزونه را در پوشه Plugins قرار دهید)",
                IsEnabled = false
            });
            var openDirItem = new MenuItem { Header = "📂 باز کردن پوشه Plugins" };
            openDirItem.Click += (_, _) =>
            {
                Directory.CreateDirectory(PluginManagerService.PluginsDirectory);
                Process.Start(new ProcessStartInfo { FileName = PluginManagerService.PluginsDirectory, UseShellExecute = true });
            };
            menu.Items.Add(openDirItem);
        }
        else
        {
            var host = new MainWindowPluginHost(this);
            foreach (var plugin in _loadedPlugins)
            {
                var captured = plugin;
                var mi = new MenuItem { Header = $"🧩 {captured.Name} (v{captured.Version}) — {captured.Author}" };
                mi.ToolTip = captured.Description;
                mi.Click += (_, _) =>
                {
                    try { captured.Execute(host); }
                    catch (Exception ex)
                    {
                        AppDialog.Show($"خطا در اجرای افزونه {captured.Name}:\n{ex.Message}", "خطای افزونه", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                };
                menu.Items.Add(mi);
            }
        }
        menu.PlacementTarget = BtnMenuSystem;
        menu.IsOpen = true;
    }

    private async Task CheckUpdatesSilentlyAsync()
    {
        var result = await UpdateCheckerService.CheckForUpdatesAsync();
        if (result != null && result.IsUpdateAvailable)
        {
            Dispatcher.Invoke(() =>
            {
                TxtStatusMeasure.Text = $"✨ نسخه جدید v{result.LatestVersion} نگارستان کد منتشر شده است! (دکمه آپدیت را بزنید)";
            });
        }
    }

    private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        TxtStatusMeasure.Text = "در حال بررسی انتشار نسخه جدید...";
        var res = await UpdateCheckerService.CheckForUpdatesAsync();
        TxtStatusMeasure.Text = string.Empty;

        if (res == null)
        {
            AppDialog.Show("امکان ارتباط با سرور بررسی نسخه وجود نداشت. اتصال اینترنت را بررسی کنید.",
                "بررسی نسخه جدید", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (res.IsUpdateAvailable)
        {
            var ans = AppDialog.Show(
                $"نسخه جدید نگارستان کد (v{res.LatestVersion}) منتشر شده است!\nنسخه فعلی شما: v{res.CurrentVersion}\n\nآیا مایل به باز کردن صفحه دریافت نسخه جدید هستید؟",
                "نسخه جدید موجود است",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information,
                MessageBoxResult.Yes,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

            if (ans == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo { FileName = res.DownloadPageUrl, UseShellExecute = true });
        }
        else
        {
            AppDialog.Show($"شما از جدیدترین نسخه نگارستان کد (v{res.CurrentVersion}) استفاده می‌کنید.",
                "به‌روز هستید", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    
    private bool EnsureFeatureEditable()
    {
        if (_isFeatureSelectionCleared && LstFeatures.SelectedItem is SurveyFeature visSelected)
        {
            SetActiveFeature(visSelected, recalculate: false);
        }
        if (_isFeatureSelectionCleared || _activeFeature == null)
        {
            var fallback = (_activeFeature != null && _features.Contains(_activeFeature))
                ? _activeFeature
                : _features.FirstOrDefault();
            if (fallback != null)
            {
                SetActiveFeature(fallback, recalculate: false);
                TxtStatusMeasure.Text = $"✓ محدوده «{fallback.Name}» به‌صورت خودکار فعال شد.";
            }
            else
            {
                CreateNewFeature(focusNameBox: false);
            }
        }
        if (_activeFeature.IsLocked)
        {
            AppDialog.Show($"محدوده «{_activeFeature.Name}» قفل شده است. برای ویرایش یا حذف، ابتدا قفل آن را باز کنید (🔒).",
                "محدوده قفل است", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return true;
    }

    private void BtnUnselectFeature_Click(object sender, RoutedEventArgs e)
    {
        _isFeatureSelectionCleared = true;
        _isUpdatingFeatureUi = true;
        LstFeatures.SelectedItem = null;
        _isUpdatingFeatureUi = false;
        CadCanvas.SelectedPointIndex = -1;
        SatelliteMap.SelectedPointIndex = -1;
        SyncActiveFeatureEditors();
        RecalculateAndRefresh(recalculateAllFeatures: false);
        TxtStatusMeasure.Text = "انتخاب محدوده لغو شد (تمام محدوده‌ها همچنان قابل مشاهده هستند و ویرایش قفل است).";
    }

    private void BtnLockFeature_Click(object sender, RoutedEventArgs e)
    {
        if (_isFeatureSelectionCleared) return;
        _activeFeature.IsLocked = !_activeFeature.IsLocked;
        SyncActiveFeatureEditors();
        MarkDirty();
        TxtStatusMeasure.Text = _activeFeature.IsLocked
            ? $"🔒 محدوده «{_activeFeature.Name}» قفل شد."
            : $"🔓 قفل محدوده «{_activeFeature.Name}» باز شد.";
    }

    private void BtnIsolateLayer_Click(object sender, RoutedEventArgs e)
    {
        if (_cadModel == null || _cadModel.Layers.Count == 0) return;
        if (LstLayers.SelectedItem is not CadLayerItem selLayer)
        {
            AppDialog.Show("لطفاً ابتدا یک لایه را از لیست لایه‌ها انتخاب کنید.", "ایزوله کردن لایه", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        foreach (var l in _cadModel.Layers)
            l.IsVisible = string.Equals(l.Name, selLayer.Name, StringComparison.OrdinalIgnoreCase);
        CadCanvas.RefreshVisibleLayers();
        TxtStatusMeasure.Text = $"لایه «{selLayer.Name}» ایزوله شد.";
    }

    private void BtnOcrImport_Click(object sender, RoutedEventArgs e)
    {
        var win = new OcrImportWindow(ActiveUtmZone, ActiveIsNorthern, _appSettings.VisionApiKey) { Owner = this };
        if (win.ShowDialog() != true || win.ConfirmedPoints.Count < 3) return;

        RecordUndoSnapshot();
        var feat = new SurveyFeature
        {
            Name = win.ConfirmedFeatureName,
            OwnerName = win.ConfirmedFeatureName,
            ColorHex = SurveyFeature.PickPaletteColor(_features.Count),
            IsClosedPolygon = true,
            IsVisible = true
        };
        foreach (var op in win.ConfirmedPoints)
        {
            var geo = CoordinateConverter.UtmToLatLon(op.Easting, op.Northing, ActiveUtmZone, ActiveIsNorthern);
            feat.Points.Add(new SurveyPoint
            {
                Label = op.Label,
                Easting = op.Easting,
                Northing = op.Northing,
                Latitude = geo.Latitude,
                Longitude = geo.Longitude,
                UtmZone = ActiveUtmZone,
                IsNorthernHemisphere = ActiveIsNorthern,
                Description = "استخراج خودکار از برگه UTM"
            });
        }
        GeometryCalculator.ReindexAndRelabel(feat.Points);
        _features.Add(feat);
        _isFeatureSelectionCleared = false;
        _activeFeature = feat;
        RefreshFeatureFilter();
        LstFeatures.SelectedItem = feat;
        SyncActiveFeatureEditors();
        RecalculateAndRefresh(recalculateAllFeatures: true);
        ZoomBothToFeature(feat);
        MarkDirty();
        TxtStatusMeasure.Text = $"محدوده «{feat.Name}» با {feat.Points.Count} نقطه از برگه نقشه ساخته شد.";
    }

    private void BtnPlotWindow_Click(object sender, RoutedEventArgs e)
    {
        bool enable = !(CadCanvas.IsPlotWindowMode || SatelliteMap.IsPlotWindowMode);
        CadCanvas.IsPlotWindowMode = enable;
        SatelliteMap.IsPlotWindowMode = enable;
        CadCanvas.Cursor = enable ? System.Windows.Input.Cursors.Cross : System.Windows.Input.Cursors.Arrow;
        SatelliteMap.Cursor = System.Windows.Input.Cursors.Cross;
        TxtStatusMeasure.Text = enable
            ? "🖨️ چاپ کادر دلخواه: یک مستطیل روی نقشه CAD یا ماهواره بکشید (برای لغو Esc بزنید)."
            : string.Empty;
    }

    private void OnPlotWindowSelected(double minX, double minY, double maxX, double maxY)
    {
        CadCanvas.IsPlotWindowMode = false;
        SatelliteMap.IsPlotWindowMode = false;
        TxtStatusMeasure.Text = string.Empty;

        _printSettings.HasCustomPlotBounds = true;
        _printSettings.PlotMinX = minX;
        _printSettings.PlotMinY = minY;
        _printSettings.PlotMaxX = maxX;
        _printSettings.PlotMaxY = maxY;
        SyncPrintSettingsFromAppSettings(_printSettings);
        _printSettings.SatelliteProvider = SatelliteMap.Provider;
        if (_cadModel == null && _printSettings.MapMode != PrintMapMode.SatelliteOnly)
            _printSettings.MapMode = PrintMapMode.SatelliteOnly;

        var win = new PrintPreviewWindow(
            _cadModel, _features.ToList(), _isFeatureSelectionCleared ? null : _activeFeature.Id, _overlaps,
            _printSettings, _appSettings.UsePersianDigits,
            ActiveUtmZone, ActiveIsNorthern, SatelliteMap.CenterLat, SatelliteMap.CenterLon,
            _dimensions, _pins)
        { Owner = this };
        win.ShowDialog();
        _printSettings.HasCustomPlotBounds = false;
    }


    private string PromptSimpleInput(string title, string label, string defaultValue)
    {
        var dlg = new Window
        {
            Title = title, Width = 340, Height = 155,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this, ResizeMode = ResizeMode.NoResize,
            FlowDirection = FlowDirection.RightToLeft,
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42))
        };
        var sp = new StackPanel { Margin = new Thickness(14) };
        sp.Children.Add(new TextBlock { Text = label, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 6) });
        var tb = new TextBox { Text = defaultValue, Margin = new Thickness(0, 0, 0, 12) };
        tb.SelectAll();
        sp.Children.Add(tb);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var ok = new Button { Content = "تأیید", IsDefault = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 6, 0) };
        var cancel = new Button { Content = "انصراف", IsCancel = true, Padding = new Thickness(12, 5, 12, 5) };
        ok.Click += (_, _) => dlg.DialogResult = true;
        btns.Children.Add(ok);
        btns.Children.Add(cancel);
        sp.Children.Add(btns);
        dlg.Content = sp;
        return dlg.ShowDialog() == true ? tb.Text.Trim() : string.Empty;
    }

    private void BtnBookmarks_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var addItem = new MenuItem { Header = "➕ ذخیره موقعیت فعلی به عنوان نشانک جدید" };
        addItem.Click += (_, _) =>
        {
            var utm = CoordinateConverter.LatLonToUtm(SatelliteMap.CenterLat, SatelliteMap.CenterLon, ActiveUtmZone);
            string defaultName = $"نشانک {_appSettings.SpatialBookmarks.Count + 1}";
            string name = PromptSimpleInput("افزودن نشانک مکانی", "نام نشانک:", defaultName);
            if (string.IsNullOrWhiteSpace(name)) return;
            _appSettings.SpatialBookmarks.Add(new SpatialBookmark
            {
                Name = name.Trim(),
                CenterEasting = utm.Easting,
                CenterNorthing = utm.Northing,
                ViewSpanMeters = SatelliteMap.Zoom,
                UtmZone = ActiveUtmZone,
                IsNorthern = ActiveIsNorthern
            });
            SettingsService.Save(_appSettings);
            TxtStatusMeasure.Text = $"🔖 نشانک «{name.Trim()}» ذخیره شد.";
        };
        menu.Items.Add(addItem);

        if (_appSettings.SpatialBookmarks.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var bm in _appSettings.SpatialBookmarks.ToList())
            {
                var captured = bm;
                var mi = new MenuItem { Header = $"📍 {captured.Name}" };
                mi.Click += (_, _) =>
                {
                    var geo = CoordinateConverter.UtmToLatLon(captured.CenterEasting, captured.CenterNorthing, captured.UtmZone, captured.IsNorthern);
                    SatelliteMap.SetView(geo.Latitude, geo.Longitude, Math.Clamp(captured.ViewSpanMeters, 10, 20), raiseEvent: false);
                    CadCanvas.ZoomToWorldPoint(captured.CenterEasting, captured.CenterNorthing, 180.0);
                    TxtStatusMeasure.Text = $"پرش به نشانک «{captured.Name}»";
                };

                var delMi = new MenuItem { Header = "🗑️ حذف" };
                delMi.Click += (_, _) =>
                {
                    _appSettings.SpatialBookmarks.Remove(captured);
                    SettingsService.Save(_appSettings);
                };
                mi.Items.Add(new MenuItem { Header = "🎯 رفتن به این موقعیت" });
                ((MenuItem)mi.Items[0]).Click += (_, _) =>
                {
                    var geo = CoordinateConverter.UtmToLatLon(captured.CenterEasting, captured.CenterNorthing, captured.UtmZone, captured.IsNorthern);
                    SatelliteMap.SetView(geo.Latitude, geo.Longitude, Math.Clamp(captured.ViewSpanMeters, 10, 20), raiseEvent: false);
                    CadCanvas.ZoomToWorldPoint(captured.CenterEasting, captured.CenterNorthing, 180.0);
                };
                mi.Items.Add(delMi);
                menu.Items.Add(mi);
            }
        }

        menu.PlacementTarget = BtnMenuGis;
        menu.IsOpen = true;
    }

    
    private void BtnAiAssistant_Click(object sender, RoutedEventArgs e)
    {
        var active = _isFeatureSelectionCleared ? null : _activeFeature;
        var win = new AiAssistantWindow(_features.ToList(), active, _cadModel, _appSettings) { Owner = this };
        win.ShowDialog();
        if (win.FeatureUpdated)
        {
            MarkDirty();
            RecalculateAndRefresh(recalculateAllFeatures: false);
        }
    }

    private void BtnCaseManagement_Click(object sender, RoutedEventArgs e)
    {
        if (_isFeatureSelectionCleared)
        {
            AppDialog.Show("لطفاً ابتدا یک محدوده را از لیست انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var win = new CaseManagementWindow(_activeFeature, _appSettings) { Owner = this };
        win.ShowDialog();
        if (win.Changed)
        {
            MarkDirty();
            RecalculateAndRefresh(recalculateAllFeatures: false);
        }
    }

    private void BtnArchiveTools_Click(object sender, RoutedEventArgs e)
    {
        var doc = BuildCurrentProjectDocument();
        var active = _isFeatureSelectionCleared ? null : _activeFeature;
        var win = new ArchiveToolsWindow(doc, _features.ToList(), active, _printSettings, _appSettings.UseGroundMeasurements, _appSettings.UsePersianDigits)
        { Owner = this };
        if (win.ShowDialog() == true && !string.IsNullOrWhiteSpace(win.ProjectPathToOpen))
        {
            _ = LoadProjectFromPathAsync(win.ProjectPathToOpen);
        }
    }

    private void BtnLiveGps_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        if (_liveGps != null && _liveGps.IsRunning)
        {
            var addPt = new MenuItem { Header = "📍 ثبت موقعیت فعلی GPS به عنوان گوشه جدید" };
            addPt.Click += (_, _) =>
            {
                if (_liveGps.LastFix is LiveGpsFix fix)
                {
                    var utm = CoordinateConverter.LatLonToUtm(fix.Latitude, fix.Longitude, ActiveUtmZone);
                    AddSurveyPoint(utm.Easting, utm.Northing, fix.Latitude, fix.Longitude, $"برداشت زنده GPS ({fix.FixQuality})");
                }
                else
                {
                    AppDialog.Show("هنوز سیگنال معتبر GPS دریافت نشده است.", "GPS زنده", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            };
            var stopItem = new MenuItem { Header = "⏹️ قطع اتصال GPS زنده" };
            stopItem.Click += (_, _) =>
            {
                _liveGps.Stop();
                CadCanvas.SetLiveGpsLocation(null, null);
                SatelliteMap.SetLiveGpsLocation(null, null);
                BtnMenuGis.Content = "🌐 GIS و نقشه ▾";
            };
            menu.Items.Add(addPt);
            menu.Items.Add(stopItem);
        }
        else
        {
            var comItem = new MenuItem { Header = "🔌 اتصال از طریق پورت سریال / بلوتوث (COM)" };
            comItem.Click += (_, _) =>
            {
                string port = PromptSimpleInput("اتصال GPS سریال", "نام پورت (مثلاً COM3 یا COM5):", "COM3");
                if (string.IsNullOrWhiteSpace(port)) return;
                EnsureLiveGpsInitialized();
                _liveGps!.StartComPort(port.Trim(), 9600);
                BtnMenuGis.Content = $"🌐 GIS (GPS:{port.Trim()}) ▾";
            };
            var tcpItem = new MenuItem { Header = "📶 اتصال از طریق شبکه / موبایل (TCP NMEA)" };
            tcpItem.Click += (_, _) =>
            {
                string addr = PromptSimpleInput("اتصال TCP NMEA", "آدرس و پورت (مثلاً 127.0.0.1:10110):", "127.0.0.1:10110");
                if (string.IsNullOrWhiteSpace(addr)) return;
                var parts = addr.Split(':');
                int port = parts.Length > 1 && int.TryParse(parts[1], out int p) ? p : 10110;
                EnsureLiveGpsInitialized();
                _liveGps!.StartTcpStream(parts[0].Trim(), port);
                BtnMenuGis.Content = "🌐 GIS (GPS:TCP) ▾";
            };
            menu.Items.Add(comItem);
            menu.Items.Add(tcpItem);
        }
        menu.PlacementTarget = BtnMenuGis;
        menu.IsOpen = true;
    }

    private void EnsureLiveGpsInitialized()
    {
        if (_liveGps != null) return;
        _liveGps = new LiveGpsService();
        _liveGps.StatusChanged += msg => Dispatcher.BeginInvoke(() => TxtStatusMeasure.Text = msg);
        _liveGps.FixReceived += fix => Dispatcher.BeginInvoke(() =>
        {
            var utm = CoordinateConverter.LatLonToUtm(fix.Latitude, fix.Longitude, ActiveUtmZone);
            CadCanvas.SetLiveGpsLocation(utm.Easting, utm.Northing);
            SatelliteMap.SetLiveGpsLocation(fix.Latitude, fix.Longitude);
            TxtStatusMeasure.Text = $"📡 GPS زنده [{fix.FixQuality} | {fix.Satellites} ماهواره] — E={utm.Easting:F2}, N={utm.Northing:F2}";
        });
    }

    private void BtnCommandPalette_Click(object sender, RoutedEventArgs e)
    {
        var entries = new List<CommandPaletteEntry>
        {
            new() { Title = "🖨️ چاپ کادر دلخواه (Plot Window)", Category = "چاپ", Keywords = "چاپ کادر plot print", Execute = () => BtnPlotWindow_Click(this, new RoutedEventArgs()) },
            new() { Title = "📄 استخراج خودکار UTM از عکس و PDF", Category = "ورودی", Keywords = "ocr عکس pdf utm استخراج", Execute = () => BtnOcrImport_Click(this, new RoutedEventArgs()) },
            new() { Title = "✨ دستیار هوش مصنوعی (Gemini Copilot و گزارش‌نویس)", Category = "هوش مصنوعی", Keywords = "ai gemini هوش مصنوعی گزارش استعلام", Execute = () => BtnAiAssistant_Click(this, new RoutedEventArgs()) },
            new() { Title = "🏗️ ابزارهای شهرسازی (اصلاحی، پَخ، تفکیک چندقطعه‌ای، تراکم، حریم)", Category = "شهرسازی", Keywords = "پخ تفکیک اصلاحی تراکم حریم داتوم", Execute = () => BtnUrbanTools_Click(this, new RoutedEventArgs()) },
            new() { Title = "🚧 بررسی هوشمند تداخل ملک با معبر و استخراج نقاط اصلاحی", Category = "شهرسازی", Keywords = "تداخل معبر اصلاحی تعریض برش", Execute = () => BtnStreetEncroachment_Click(this, new RoutedEventArgs()) },
            new() { Title = "📋 فهرست کامل و جستجوی پیشرفته محدوده‌های پروژه (پنجره شناور)", Category = "محدوده", Keywords = "فهرست لیست جستجو محدوده تاریخ", Execute = () => BtnOpenFeatureBrowser_Click(this, new RoutedEventArgs()) },
            new() { Title = "🛡️ کنترل کیفیت و خطایابی نقاط UTM محدوده (Geometry QA)", Category = "شهرسازی", Keywords = "خطایابی کنترل کیفیت پروانه ای تکراری qa", Execute = () => BtnGeometryQaCheck_Click(this, new RoutedEventArgs()) },
            new() { Title = "📄 صدور برگه رسمی دستور نقشه (Word .docx)", Category = "چاپ و گزارش", Keywords = "دستور نقشه پروانه word", Execute = () => BtnExportDastoorNaghshe_Click(this, new RoutedEventArgs()) },
            new() { Title = "📝 صدور فرم گزارش بازدید کارشناس و بر و کف (Word .docx)", Category = "چاپ و گزارش", Keywords = "بازدید کارشناس بر و کف فرم word", Execute = () => BtnExportInspectionForm_Click(this, new RoutedEventArgs()) },
            new() { Title = "⚖️ پرونده ماده ۱۰۰، سوابق بازدید و ماشین‌حساب عوارض", Category = "شهرسازی", Keywords = "ماده 100 بازدید عوارض ضریب P", Execute = () => BtnCaseManagement_Click(this, new RoutedEventArgs()) },
            new() { Title = "📦 بایگانی، مقایسه پروژه، خروجی HTML موبایل، اکسل مدیریتی و Stakeout", Category = "بایگانی و خروجی", Keywords = "بایگانی diff html excel ngpack stakeout", Execute = () => BtnArchiveTools_Click(this, new RoutedEventArgs()) },
            new() { Title = "🌐 اتصال به سرور GIS سازمانی (WMS / WFS / PostGIS)", Category = "GIS", Keywords = "gis wms wfs postgis", Execute = () => BtnGisServer_Click(this, new RoutedEventArgs()) },
            new() { Title = "⛰️ تحلیل ارتفاع DEM، شیب و پروفیل طولی", Category = "تحلیل", Keywords = "ارتفاع شیب dem پروفیل", Execute = () => BtnElevationProfile_Click(this, new RoutedEventArgs()) },
            new() { Title = "🗺️ ژئورفرنس نقشه اسکن‌شده و عکس هوایی", Category = "نقشه", Keywords = "ژئورفرنس اسکن عکس هوایی", Execute = () => BtnGeoreference_Click(this, new RoutedEventArgs()) },
            new() { Title = "📡 اتصال GPS زنده میدانی (COM / TCP)", Category = "میدانی", Keywords = "gps rtk nmea زنده", Execute = () => BtnLiveGps_Click(this, new RoutedEventArgs()) },
            new() { Title = "🔓 لغو انتخاب محدوده فعلی (Unselect)", Category = "محدوده", Keywords = "لغو انتخاب unselect", Execute = () => BtnUnselectFeature_Click(this, new RoutedEventArgs()) },
            new() { Title = "🖨️ پیش‌نمایش چاپ رسمی و خروجی Word", Category = "چاپ", Keywords = "پرینت رسمی word docx", Execute = () => BtnOfficialPrint_Click(this, new RoutedEventArgs()) },
            new() { Title = "⚙️ تنظیمات برنامه و کلید API هوش مصنوعی", Category = "تنظیمات", Keywords = "تنظیمات api کلید", Execute = () => BtnSettings_Click(this, new RoutedEventArgs()) }
        };

        foreach (var f in _features.OrderByDescending(x => x.CreatedAtUtc).Take(200))
        {
            var captured = f;
            entries.Add(new CommandPaletteEntry
            {
                Title = $"📍 {captured.DisplayTitleWithDate} ({captured.EffectiveOwnerName})",
                Category = "محدوده",
                Keywords = $"{captured.ParcelNumber} {captured.GroupName} {captured.LandUse} {captured.CreatedAtShamsi}",
                Execute = () =>
                {
                    SelectFeatureById(captured.Id);
                    if (captured.Points.Count > 0) ZoomBothToFeature(captured);
                }
            });
        }

        var win = new CommandPaletteWindow(entries) { Owner = this };
        win.ShowDialog();
    }

    #endregion

    #region منوهای کشویی نوار ابزار بهینه (۲ ردیفه — نسخه 1.8.0)

    private void UpdateLayersMenuHighlight(bool isLandUseToolActive)
    {
        bool anyActive = isLandUseToolActive || _appSettings.EnableDwgSwipeOverlay || SatelliteMap.EnableTemporalSwipe;
        if (anyActive)
        {
            BtnMenuLayers.Background = new SolidColorBrush(Color.FromRgb(14, 116, 144));
            BtnMenuLayers.BorderBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248));
        }
        else
        {
            BtnMenuLayers.ClearValue(Button.BackgroundProperty);
            BtnMenuLayers.ClearValue(Button.BorderBrushProperty);
        }
    }

    private ContextMenu CreateToolbarDropdown(Button anchor)
    {
        var menu = new ContextMenu
        {
            FlowDirection = FlowDirection.RightToLeft,
            PlacementTarget = anchor,
            Style = Application.Current.TryFindResource("ModernContextMenuStyle") as Style,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
        };
        return menu;
    }

    private static MenuItem MakeDropdownItem(string header, Action onClick, bool isChecked = false)
    {
        var mi = new MenuItem { Header = header };
        if (isChecked)
        {
            mi.IsCheckable = true;
            mi.IsChecked = true;
        }
        mi.Click += (_, _) => onClick();
        return mi;
    }

    private static MenuItem MakeNewBadgeDropdownItem(string header, Action onClick, bool isChecked = false)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = header, VerticalAlignment = VerticalAlignment.Center });
        var badge = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(16, 185, 129)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "جدید", FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
        };
        sp.Children.Add(badge);
        var mi = new MenuItem { Header = sp };
        if (isChecked)
        {
            mi.IsCheckable = true;
            mi.IsChecked = true;
        }
        mi.Click += (_, _) => onClick();
        return mi;
    }

    private void BtnMenuProject_Click(object sender, RoutedEventArgs e)
    {
        var menu = CreateToolbarDropdown(BtnMenuProject);
        menu.Items.Add(MakeDropdownItem("💾 ذخیره پروژه (Ctrl+S)", () => BtnSaveProject_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("💾 ذخیره با نام جدید (Ctrl+Shift+S)", () => SaveProjectSmart(forceSaveAs: true)));
        menu.Items.Add(MakeDropdownItem("📁 باز کردن پروژه (.cadproj)", () => BtnLoadProject_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("🕘 پروژه‌ها و فایل‌های اخیر...", () => BtnRecentProjects_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📦 بایگانی، مقایسه پروژه و بسته قابل حمل (.ngpack)", () => BtnArchiveTools_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeNewBadgeDropdownItem("🔎 جستجوی سراسری در آرشیو کل پروژه‌ها (.cadproj)", () => OpenV19ProTools(6)));
        menu.IsOpen = true;
    }

    private void BtnMenuImport_Click(object sender, RoutedEventArgs e)
    {
        var menu = CreateToolbarDropdown(BtnMenuImport);
        menu.Items.Add(MakeDropdownItem("📥 ایمپورت با پیش‌نمایش (Excel / CSV / KML / SHP / GPX / GSI)", () => BtnImportPoints_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📄 استخراج خودکار UTM از عکس یا PDF نقشه", () => BtnOcrImport_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📜 جانمایی سند تک‌برگ (کد جام ۲۳ رقمی / ۴ و ۵ ضلعی)", () => BtnSingleLeafDeed_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📷 ورود عکس‌های میدانی GPS (EXIF GeoPhotos)", () => BtnImportGeoPhotos_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("📋 پیست مختصات یا لینک گوگل‌مپ (Ctrl+V)", () => BtnPasteCoords_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeNewBadgeDropdownItem("✨ پیست هوشمند مختصات از متن واتساپ / ایتا", () => OpenV19ProTools(3)));
        menu.Items.Add(MakeNewBadgeDropdownItem("📡 ورود کدبرداری توتال‌استیشن (Code-to-Line)", () => OpenV19ProTools(5)));
        menu.Items.Add(MakeNewBadgeDropdownItem("📏 ترسیم دقیق از روی متراژ دستی و قطر (Tape Survey)", () => OpenV19ProTools(6)));
        menu.IsOpen = true;
    }

    private void BtnMenuExport_Click(object sender, RoutedEventArgs e)
    {
        var menu = CreateToolbarDropdown(BtnMenuExport);
        menu.Items.Add(MakeDropdownItem("📊 خروجی Excel (جدول مختصات و محدوده‌ها)", () => BtnExportExcel_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📄 خروجی CSV / TXT", () => BtnExportCsv_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📐 خروجی اتوکد (DXF)", () => BtnExportDxf_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📐 خروجی شیت استاندارد DXF (شمیم / نظام مهندسی + جدول UTM)", () => BtnExportShamimDxf_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🌍 خروجی گوگل ارث (KML / KMZ)", () => BtnExportKml_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🗺️ خروجی استاندارد GIS (GeoJSON / Shapefile)", () => BtnExportGis_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("📱 QR بازدید میدانی و بسته تبادل سامانه شهریار (JSON)", () => BtnQrAndShahryar_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🌐 نقشه تعاملی HTML موبایل، اکسل مدیریتی، Stakeout و .ngpack", () => BtnArchiveTools_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeNewBadgeDropdownItem("🖼️ خروجی کروکی تمیز تک‌پلاک (PNG شفاف / SVG)", () => OpenV19ProTools(5)));
        menu.Items.Add(MakeNewBadgeDropdownItem("📊 جدول اکسل تجمیعی تعریض محور (با SUM)", () => OpenV19ProTools(5)));
        menu.Items.Add(MakeNewBadgeDropdownItem("🏆 کارت خلاصه مدیریتی پروژه (PNG برای شهردار/شورا)", () => OpenV19ProTools(5)));
        menu.IsOpen = true;
    }

    private void BtnMenuPrint_Click(object sender, RoutedEventArgs e)
    {
        var menu = CreateToolbarDropdown(BtnMenuPrint);
        menu.Items.Add(MakeDropdownItem("🖨️ پرینت رسمی و کارتوش / خروجی Word (Ctrl+P)", () => BtnOfficialPrint_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🔲 چاپ کادر دلخواه از نقشه (Plot Window)", () => BtnPlotWindow_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📚 چاپ گروهی چندین ملک (PDF / PNG)", () => BtnBatchPrint_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("📄 صدور برگه رسمی دستور نقشه (Word .docx)", () => BtnExportDastoorNaghshe_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📝 صدور فرم گزارش بازدید کارشناس و بر و کف (Word .docx)", () => BtnExportInspectionForm_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📝 فرم آماده Word پاسخ استعلام کاربری و وضعیت تعریض", () => BtnExportLandUseInquiry_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeNewBadgeDropdownItem("⚖️ برگه رسمی مقایسه «قبل و بعد» کنار هم (PNG)", () => OpenV19ProTools(7)));
        menu.IsOpen = true;
    }

    private void BtnMenuUrban_Click(object sender, RoutedEventArgs e)
    {
        var menu = CreateToolbarDropdown(BtnMenuUrban);
        menu.Items.Add(MakeDropdownItem("🚧 بررسی هوشمند تداخل با معبر و استخراج نقاط اصلاحی", () => BtnStreetEncroachment_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("⚠️ تشخیص خودکار معارض و همپوشانی املاک", () => BtnOverlapDetector_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🏢 تحلیل بَرِ معبر (نبش/سه‌بر) و ترسیم پاکات ساختمانی مجاز", () => BtnFrontageAndFootprint_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📐 ابزارهای هندسی اتوکد (تجمیع، تفریق، چرخش، تنظیم مساحت)", () => BtnCadTransformTools_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🏗️ ابزارهای شهرسازی (اصلاحی، پخ نبش، تفکیک، تجمیع، تراکم)", () => BtnUrbanTools_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🛡️ کنترل کیفیت و خطایابی نقاط UTM محدوده (QA)", () => BtnGeometryQaCheck_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("⚖️ پرونده ماده ۱۰۰، سوابق بازدید و ماشین‌حساب عوارض", () => BtnCaseManagement_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("⛰️ تحلیل ارتفاع DEM، شیب و پروفیل طولی", () => BtnElevationProfile_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("📜 تولید خودکار حدود اربعه، عرض گذر و خسارت تعریض", () => BtnLegalBoundaries_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("⚖️ تطبیق سند با وضع موجود (ماده ۱۴۷ / کمیسیون ماده ۱۰۰)", () => BtnDeedCompare_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🛣️ ایستگاه‌گذاری و متره مسیرهای عمرانی (0+000)", () => BtnRoadStationing_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🕒 تاریخچه نسخه‌های ملک (Parcel Timeline)", () => BtnParcelTimeline_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeNewBadgeDropdownItem("✂️ پخ ۴۵° نبش، استانداردسازی NW و تشخیص پلاک تکراری", () => OpenV19ProTools(0)));
        menu.Items.Add(MakeNewBadgeDropdownItem("📐 تفکیک گروهی خودکار زمین به N قطعه مساوی", () => OpenV19ProTools(7)));
        menu.Items.Add(MakeNewBadgeDropdownItem("⚖️ ماشین‌حساب تفکیک ماده ۱۰۱ و برآورد خاکبرداری", () => OpenV19ProTools(1)));
        menu.Items.Add(MakeNewBadgeDropdownItem("🌊 کنترل حریم قانونی (۶۰متر دریا) و مشاور خورشید", () => OpenV19ProTools(2)));
        menu.Items.Add(MakeNewBadgeDropdownItem("📝 بانک جملات آماده کارشناسی و اداری", () => OpenV19ProTools(3)));
        menu.Items.Add(MakeNewBadgeDropdownItem("🚗 بهینه‌ساز مسیر بازدید میدانی و مقایسه بصری تاریخچه", () => OpenV19ProTools(4)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("📊 داشبورد آماری مساحت‌ها و کاربری‌ها", () => BtnDashboard_Click(this, new RoutedEventArgs())));
        menu.IsOpen = true;
    }

    private void BtnMenuGis_Click(object sender, RoutedEventArgs e)
    {
        var menu = CreateToolbarDropdown(BtnMenuGis);
        menu.Items.Add(MakeDropdownItem("🌐 سرور GIS (WMS / WFS / ArcGIS REST / PostGIS)", () => BtnGisServer_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🗺️ ژئورفرنس نقشه کاغذی یا عکس هوایی", () => BtnGeoreference_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem(_liveGps?.IsRunning == true ? "📡 GPS زنده (متصل — تنظیمات / ثبت نقطه)..." : "📡 اتصال GPS زنده میدانی (COM / TCP)...", () => BtnLiveGps_Click(this, new RoutedEventArgs()), _liveGps?.IsRunning == true));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("🔖 نشانک‌های مکانی (Spatial Bookmarks)...", () => BtnBookmarks_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("📦 بایگانی پروژه‌ها و مقایسه تغییرات (Diff)", () => BtnArchiveTools_Click(this, new RoutedEventArgs())));
        menu.IsOpen = true;
    }

    private void BtnMenuLayers_Click(object sender, RoutedEventArgs e)
    {
        var menu = CreateToolbarDropdown(BtnMenuLayers);
        menu.Items.Add(MakeDropdownItem("🛰️ مدیریت سرویس‌دهنده‌های نقشه، Wayback و پهپاد", () => BtnManageMaps_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🌗 پرده کشویی مقایسه DWG روی ماهواره", () => BtnToggleSwipeOverlay_Click(this, new RoutedEventArgs()), _appSettings.EnableDwgSwipeOverlay));
        menu.Items.Add(MakeDropdownItem("🕰️ مقایسه زمانی تصاویر ماهواره‌ای (Wayback)", () => BtnToggleTemporalSwipe_Click(this, new RoutedEventArgs()), SatelliteMap.EnableTemporalSwipe));
        menu.Items.Add(MakeDropdownItem("📥 دانلود آفلاین کاشی‌های ماهواره‌ای محدوده فعلی", () => BtnOfflineDownload_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("🎨 یافتن و هایلایت هم‌کاربری روی نقشه (کلید 8)", () => BtnToolLandUse_Click(this, new RoutedEventArgs()), CadCanvas.ToolMode == CanvasToolMode.LandUseInspector));
        menu.Items.Add(MakeDropdownItem("🔎 جستجوی متن داخل نقشه DWG (Ctrl+F)", () => BtnToggleDwgSearch_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("👁️‍🗨️ خاموش کردن لایه با کلیک روی نقشه (LAYOFF)", () => BtnToolLayerOff_Click(this, new RoutedEventArgs()), CadCanvas.ToolMode == CanvasToolMode.LayerOff));
        menu.Items.Add(MakeDropdownItem("🎯 ایزوله کردن لایه با کلیک روی نقشه (LAYISO)", () => BtnToolLayerIsolate_Click(this, new RoutedEventArgs()), CadCanvas.ToolMode == CanvasToolMode.LayerIsolate));
        menu.Items.Add(MakeDropdownItem("👁️ نمایش مجدد همه لایه‌های DWG (LAYON)", () => BtnLayerAllOn_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🎯 کالیبراسیون DWG روی ماهواره و استخراج گروهی بلوک", () => BtnDwgCalibrationAndBlock_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeNewBadgeDropdownItem("📐 مقایسه دو نقشه DWG همزمان روی بوم (لایه نارنجی)", BtnCompareSecondDwg_Click, CadCanvas.HasComparisonCadModel));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("🎨 نقشه موضوعی: رنگ‌بندی بر اساس کاربری", () => SetThematicColorMode(_thematicMode == ThematicColorMode.ByLandUse ? ThematicColorMode.DefaultManual : ThematicColorMode.ByLandUse), _thematicMode == ThematicColorMode.ByLandUse));
        menu.Items.Add(MakeDropdownItem("🏷️ نقشه موضوعی: رنگ‌بندی بر اساس وضعیت پرونده", () => SetThematicColorMode(_thematicMode == ThematicColorMode.ByCaseStatus ? ThematicColorMode.DefaultManual : ThematicColorMode.ByCaseStatus), _thematicMode == ThematicColorMode.ByCaseStatus));
        menu.Items.Add(MakeDropdownItem("🖥️ حالت جلسه و ارائه تمام‌صفحه (F11)", TogglePresentationMode, _isPresentationMode));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("⌘ نمایش/مخفی‌سازی خط فرمان اتوکد (Ctrl+9)", ToggleMiniCommandLine, MiniCommandBar.Visibility == Visibility.Visible));
        menu.IsOpen = true;
    }

    private void BtnMenuSystem_Click(object sender, RoutedEventArgs e)
    {
        var menu = CreateToolbarDropdown(BtnMenuSystem);
        menu.Items.Add(MakeDropdownItem("⚙️ تنظیمات برنامه و کلید API", () => BtnSettings_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem($"🧩 افزونه‌های جانبی ({_loadedPlugins.Count})...", () => BtnPluginsMenu_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🔄 بررسی انتشار نسخه جدید", () => BtnCheckUpdates_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDropdownItem("ℹ️ درباره نگارستان کد", () => BtnAbout_Click(this, new RoutedEventArgs())));
        menu.IsOpen = true;
    }

    #endregion


    #region لایه‌های پیش‌فرض، پروفیل لایه، فهرست شناور، تداخل معبر، QA و فرم‌های دستور نقشه

    private FeatureBrowserWindow? _featureBrowserWindow;

    private void BtnRestoreDefaultLayers_Click(object sender, RoutedEventArgs e)
    {
        if (_cadModel == null || _cadModel.Layers.Count == 0)
        {
            AppDialog.Show("هیچ فایل DWG بارگذاری نشده است.", "لایه‌های پیش‌فرض", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        foreach (var l in _cadModel.Layers)
            l.IsVisible = l.DefaultIsVisible;
        CadCanvas.RefreshVisibleLayers();
        TxtStatusMeasure.Text = "وضعیت لایه‌ها دقیقاً به حالت پیش‌فرض فایل DWG بازگردانده شد.";
    }

    private void BtnLayerPresets_Click(object sender, RoutedEventArgs e)
    {
        if (_cadModel == null)
        {
            AppDialog.Show("ابتدا یک فایل DWG باز کنید.", "پروفیل لایه‌ها", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var menu = CreateToolbarDropdown(BtnLayerPresets);
        menu.Items.Add(MakeDropdownItem("➕ ذخیره چیدمان فعلی لایه‌ها به‌عنوان پروفیل جدید...", () =>
        {
            string name = PromptSimpleInput("ذخیره پروفیل لایه‌ها", "نام دلخواه پروفیل (مثلاً: نمای چاپ خلوت یا فقط معابر):", $"پروفیل {_appSettings.LayerPresets.Count + 1}");
            if (string.IsNullOrWhiteSpace(name)) return;
            var visible = _cadModel.Layers.Where(l => l.IsVisible).Select(l => l.Name).ToList();
            _appSettings.LayerPresets.RemoveAll(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
            _appSettings.LayerPresets.Add(new LayerVisibilityPreset { Name = name.Trim(), VisibleLayers = visible });
            SettingsService.Save(_appSettings);
            TxtStatusMeasure.Text = $"پروفیل لایه «{name.Trim()}» با {visible.Count} لایه روشن ذخیره شد.";
        }));

        if (_appSettings.LayerPresets.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var preset in _appSettings.LayerPresets.ToList())
            {
                var captured = preset;
                var mi = new MenuItem { Header = $"📂 {captured.Name} ({captured.VisibleLayers.Count} لایه)" };
                mi.Click += (_, _) =>
                {
                    var set = captured.VisibleLayers.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var l in _cadModel.Layers) l.IsVisible = set.Contains(l.Name);
                    CadCanvas.RefreshVisibleLayers();
                    TxtStatusMeasure.Text = $"پروفیل لایه «{captured.Name}» اعمال شد.";
                };
                var del = new MenuItem { Header = "🗑️ حذف این پروفیل" };
                del.Click += (_, _) =>
                {
                    _appSettings.LayerPresets.Remove(captured);
                    SettingsService.Save(_appSettings);
                };
                mi.Items.Add(del);
                menu.Items.Add(mi);
            }
        }
        menu.IsOpen = true;
    }

    private void BtnOpenFeatureBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (_featureBrowserWindow != null && _featureBrowserWindow.IsLoaded)
        {
            _featureBrowserWindow.ReloadData();
            _featureBrowserWindow.Activate();
            return;
        }
        _featureBrowserWindow = new FeatureBrowserWindow(
            () => _features,
            (featureId, shouldZoom) =>
            {
                SelectFeatureById(featureId);
                if (shouldZoom && _activeFeature != null)
                    ZoomBothToFeature(_activeFeature);
            },
            () => RecalculateAndRefresh(recalculateAllFeatures: false))
        {
            Owner = this
        };
        _featureBrowserWindow.Closed += (_, _) => _featureBrowserWindow = null;
        _featureBrowserWindow.Show();
    }

    private void BtnStreetEncroachment_Click(object sender, RoutedEventArgs e)
    {
        if (_isFeatureSelectionCleared || _activeFeature == null || _activeFeature.Points.Count < 3)
        {
            AppDialog.Show("ابتدا یک محدوده بسته (حداقل ۳ نقطه) را انتخاب کنید.", "بررسی تداخل معبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var win = new StreetEncroachmentWindow(_activeFeature, _cadModel, ActiveUtmZone, ActiveIsNorthern) { Owner = this };
        if (win.ShowDialog() != true || win.SelectedApplyMode == EncroachmentApplyMode.None)
            return;

        var res = win.AnalysisResult;
        RecordUndoSnapshot();

        // ثبت مقادیر کسری اصلاحی و بلامانع در پرونده محدوده فعلی
        _activeFeature.ManualStreetDeductionSqMeters = Math.Round(res.EncroachmentAreaSqMeters, 2);

        SurveyFeature BuildPartFeature(string suffix, List<WorldPoint> pts, string colorHex)
        {
            var nf = new SurveyFeature
            {
                Name = $"{_activeFeature.Name} — {suffix}",
                OwnerName = _activeFeature.OwnerName,
                ParcelNumber = _activeFeature.ParcelNumber,
                GroupName = _activeFeature.GroupName,
                LandUse = _activeFeature.LandUse,
                CaseStatus = _activeFeature.CaseStatus,
                Address = _activeFeature.Address,
                ColorHex = colorHex,
                IsVisible = true,
                IsClosedPolygon = true
            };
            foreach (var wp in pts)
            {
                var g = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, ActiveUtmZone, ActiveIsNorthern);
                nf.Points.Add(new SurveyPoint
                {
                    Easting = Math.Round(wp.X, 3),
                    Northing = Math.Round(wp.Y, 3),
                    Latitude = g.Latitude,
                    Longitude = g.Longitude,
                    UtmZone = ActiveUtmZone,
                    IsNorthernHemisphere = ActiveIsNorthern
                });
            }
            GeometryCalculator.ReindexAndRelabel(nf.Points);
            nf.Metrics = GeometryCalculator.CalculateMetrics(nf.Points, true);
            nf.UpdateBounds();
            return nf;
        }

        if (win.SelectedApplyMode != EncroachmentApplyMode.ReportOnly)
            AutoSnapshotFeature(_activeFeature, "پیش از اعمال برش اصلاحی معبر");

        switch (win.SelectedApplyMode)
        {
            case EncroachmentApplyMode.ReportOnly:
                TxtStatusMeasure.Text = $"گزارش تداخل معبر ثبت شد: {res.EncroachmentAreaSqMeters:N2} م² کسری اصلاحی و {res.ClearAreaSqMeters:N2} م² بلامانع.";
                break;
            case EncroachmentApplyMode.ExtractClearOnly:
                var clearF = BuildPartFeature("بخش بلامانع", res.ClearPolygon, "#10B981");
                _features.Add(clearF);
                SelectFeatureById(clearF.Id);
                break;
            case EncroachmentApplyMode.ExtractEncroachmentOnly:
                var encF = BuildPartFeature("کسری معبر", res.EncroachmentPolygon, "#EF4444");
                _features.Add(encF);
                SelectFeatureById(encF.Id);
                break;
            case EncroachmentApplyMode.ExtractBothParts:
                var cBoth = BuildPartFeature("بخش بلامانع", res.ClearPolygon, "#10B981");
                var eBoth = BuildPartFeature("کسری معبر", res.EncroachmentPolygon, "#EF4444");
                _features.Add(cBoth);
                _features.Add(eBoth);
                SelectFeatureById(cBoth.Id);
                break;
        }

        RefreshFeatureFilter();
        RecalculateAndRefresh(recalculateAllFeatures: false);
        _featureBrowserWindow?.ReloadData();
    }

    private void BtnGeometryQaCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_isFeatureSelectionCleared || _activeFeature == null || _activeFeature.Points.Count == 0)
        {
            AppDialog.Show("ابتدا یک محدوده دارای نقطه را انتخاب کنید.", "کنترل کیفیت هندسی", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var qa = GeometryAnalysisService.CheckGeometryQuality(_activeFeature, _cadModel);
        if (!qa.HasAnyIssue)
        {
            AppDialog.Show($"محدوده «{_activeFeature.Name}» کاملاً سالم است و هیچ خطای هندسی (جابه‌جایی X/Y، نقطه تکراری، خودتقاطعی یا خروج از محدوده) یافت نشد.", "کنترل کیفیت هندسی (QA)", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string msg = "موارد زیر در محدوده فعلی شناسایی شد:\n\n• " + string.Join("\n• ", qa.Issues) +
                     "\n\nآیا مایلید نرم‌افزار خطاهای قابل اصلاح (جابه‌جایی X/Y، نقاط تکراری و ترتیب ساعتگرد نقاط) را به‌صورت خودکار اصلاح کند؟";
        if (AppDialog.Show(msg, "هشدار کنترل کیفیت هندسی (QA)", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
        {
            RecordUndoSnapshot();
            AutoSnapshotFeature(_activeFeature, "پیش از اصلاح خودکار هندسه (QA)");
            if (GeometryAnalysisService.AutoFixGeometry(_activeFeature))
            {
                RecalculateAndRefresh(recalculateAllFeatures: false);
                ZoomBothToFeature(_activeFeature);
                AppDialog.Show("اصلاح خودکار نقاط انجام و نقشه بروزرسانی شد.", "اصلاح موفق", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }

    private void BtnExportDastoorNaghshe_Click(object sender, RoutedEventArgs e)
    {
        if (_isFeatureSelectionCleared || _activeFeature == null || _activeFeature.Points.Count < 3)
        {
            AppDialog.Show("ابتدا یک محدوده انتخاب کنید.", "دستور نقشه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dlg = new SaveFileDialog
        {
            Title = "ذخیره برگه رسمی دستور نقشه (Word)",
            Filter = "Word Document (*.docx)|*.docx",
            FileName = $"دستور_نقشه_{_activeFeature.Name}.docx"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var settings = BuildSyncedPrintSettings();
            WordReportService.ExportDastoorNaghsheDocx(dlg.FileName, _activeFeature, settings, _appSettings.UsePersianDigits, _cadModel, _features);
            AppDialog.Show("برگه رسمی دستور نقشه با موفقیت در قالب Word ذخیره شد.", "خروجی موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در تولید دستور نقشه:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnExportInspectionForm_Click(object sender, RoutedEventArgs e)
    {
        if (_isFeatureSelectionCleared || _activeFeature == null || _activeFeature.Points.Count < 2)
        {
            AppDialog.Show("ابتدا یک محدوده انتخاب کنید.", "فرم بازدید کارشناس", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dlg = new SaveFileDialog
        {
            Title = "ذخیره فرم رسمی بازدید کارشناس و بر و کف (Word)",
            Filter = "Word Document (*.docx)|*.docx",
            FileName = $"گزارش_بازدید_{_activeFeature.Name}.docx"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var settings = BuildSyncedPrintSettings();
            WordReportService.ExportInspectionFormDocx(dlg.FileName, _activeFeature, settings, _appSettings.UsePersianDigits, _cadModel, _features);
            AppDialog.Show("فرم رسمی گزارش بازدید کارشناس با موفقیت در قالب Word ذخیره شد.", "خروجی موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در تولید فرم بازدید:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    #endregion

}
