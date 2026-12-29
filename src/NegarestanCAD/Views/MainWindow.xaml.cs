using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using NegarestanCAD.Controls;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<SurveyFeature> _features = new();
    private readonly List<CadDimensionItem> _dimensions = new();
    private readonly List<MapAnnotationPin> _pins = new();
    private readonly List<GeoreferencedImageOverlay> _georeferencedOverlays = new();
    private List<NegarestanCAD.Plugins.INegarestanPlugin> _loadedPlugins = new();
    private SurveyFeature _activeFeature = null!;
    private bool _isFeatureSelectionCleared;
    private List<FeatureOverlapInfo> _overlaps = new();
    private readonly UndoRedoManager _undoManager = new();
    private readonly DispatcherTimer _autoSaveTimer = new();

    private CadRenderModel? _cadModel;
    private PrintSettings _printSettings = new();
    private AppSettings _appSettings = new();
    private string? _currentProjectPath;
    private bool _hasUnsavedChanges;
    private LandUseMatchInfo? _lastLandUseMatch;

    private WorkspaceViewMode _currentViewMode = WorkspaceViewMode.SatelliteOnly;
    private readonly DispatcherTimer _overlapDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _isSyncingViewports;
    private bool _isInitializingUi = true;
    private bool _isUpdatingFeatureUi;

    private Point _dragStartPoint;
    private SurveyPoint? _draggedPoint;

    private ObservableCollection<SurveyPoint> ActivePoints => _activeFeature.Points;

    public MainWindow()
    {
        InitializeComponent();

        _appSettings = SettingsService.Load();
        GeminiAiService.Configure(_appSettings);

        for (int z = 1; z <= 60; z++) CmbUtmZone.Items.Add(z);
        CmbUtmZone.SelectedItem = Math.Clamp(_appSettings.DefaultUtmZone, 1, 60);
        CmbHemisphere.SelectedIndex = _appSettings.DefaultIsNorthern ? 0 : 1;

        var initial = new SurveyFeature
        {
            Name = "محدوده 1",
            OwnerName = "محدوده 1",
            ColorHex = SurveyFeature.PickPaletteColor(0),
            IsVisible = true,
            IsClosedPolygon = true
        };
        _features.Add(initial);
        _activeFeature = initial;
        LstFeatures.ItemsSource = _features;
        LstFeatures.SelectedItem = initial;
        LstPoints.ItemsSource = _activeFeature.Points;

        // اتصال رویدادهای بوم CAD
        CadCanvas.CursorWorldMoved += CadCanvas_CursorWorldMoved;
        CadCanvas.PointClickedToAdd += CadCanvas_PointClickedToAdd;
        CadCanvas.PointDragStarted += RecordUndoSnapshot;
        CadCanvas.PointDragged += CadCanvas_PointDragged;
        CadCanvas.PointSelected += Canvas_PointSelected;
        CadCanvas.EdgeMidpointInsertRequested += Canvas_EdgeMidpointInsertRequested;
        CadCanvas.MeasurementUpdated += msg => TxtStatusMeasure.Text = msg;
        CadCanvas.ViewportChanged += CadCanvas_ViewportChanged;
        CadCanvas.PolylinePickedFromDwg += CadCanvas_PolylinePickedFromDwg;
        CadCanvas.FeatureSelectedByClick += SelectFeatureById;
        CadCanvas.DimensionCreated += OnDimensionCreated;
        CadCanvas.DimensionSelected += OnDimensionSelected;
        CadCanvas.DimensionOffsetDragged += OnDimensionOffsetDragged;
        CadCanvas.DimensionDeleteRequested += DeleteDimensionById;
        CadCanvas.ClearAllDimensionsRequested += ClearAllDimensionsOnly;
        CadCanvas.PinClickedToAdd += CadCanvas_PinClickedToAdd;
        CadCanvas.PinSelected += OnPinSelected;
        CadCanvas.PinDragged += OnPinDragged;
        CadCanvas.PinEditRequested += EditPinById;
        CadCanvas.PinDeleteRequested += DeletePinById;
        CadCanvas.ClearAllPinsRequested += ClearAllPinsOnly;
        CadCanvas.LandUseInspected += CadCanvas_LandUseInspected;

        // اتصال رویدادهای نقشه ماهواره‌ای
        SatelliteMap.CursorGeoMoved += SatelliteMap_CursorGeoMoved;
        SatelliteMap.PointClickedToAdd += SatelliteMap_PointClickedToAdd;
        SatelliteMap.PointDragStarted += RecordUndoSnapshot;
        SatelliteMap.PointDragged += SatelliteMap_PointDragged;
        SatelliteMap.PointSelected += Canvas_PointSelected;
        SatelliteMap.EdgeMidpointInsertRequested += Canvas_EdgeMidpointInsertRequested;
        SatelliteMap.MeasurementUpdated += msg => TxtStatusMeasure.Text = msg;
        SatelliteMap.ViewportChanged += SatelliteMap_ViewportChanged;
        SatelliteMap.FeatureSelectedByClick += SelectFeatureById;
        SatelliteMap.DimensionCreated += OnDimensionCreated;
        SatelliteMap.DimensionSelected += OnDimensionSelected;
        SatelliteMap.DimensionOffsetDragged += OnDimensionOffsetDragged;
        SatelliteMap.DimensionDeleteRequested += DeleteDimensionById;
        SatelliteMap.ClearAllDimensionsRequested += ClearAllDimensionsOnly;
        SatelliteMap.PinClickedToAdd += SatelliteMap_PinClickedToAdd;
        SatelliteMap.PinSelected += OnPinSelected;
        SatelliteMap.PinDragged += OnPinDragged;
        SatelliteMap.PinEditRequested += EditPinById;
        SatelliteMap.PinDeleteRequested += DeletePinById;
        SatelliteMap.ClearAllPinsRequested += ClearAllPinsOnly;

        _autoSaveTimer.Tick += (_, _) => RunAutoSaveBackup();
        _overlapDebounceTimer.Tick += (_, _) =>
        {
            _overlapDebounceTimer.Stop();
            RunOverlapDetectionNow();
        };
        App.ExternalLaunchReceived += OnExternalLaunchReceived;

        ApplyPersistentSettingsToUi();
        SyncActiveFeatureEditors();
        SetToolMode(CanvasToolMode.Pan);
        _isInitializingUi = false;
        RecalculateAndRefresh(recalculateAllFeatures: true);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        InitV17StartupFeatures();
        InitV18StartupFeatures();
        SatelliteMap.SetView(_appSettings.DefaultMapLatitude, _appSettings.DefaultMapLongitude, _appSettings.DefaultMapZoom, raiseEvent: false);
        var initUtm = CoordinateConverter.LatLonToUtm(_appSettings.DefaultMapLatitude, _appSettings.DefaultMapLongitude, ActiveUtmZone);
        double initMpp = SatelliteTileService.MetersPerPixel(_appSettings.DefaultMapLatitude, _appSettings.DefaultMapZoom);
        CadCanvas.SetViewByCenterAndMetersPerPixel(initUtm.Easting, initUtm.Northing, initMpp, raiseEvent: false);

        // 1. اولویت اول: فایلی که با دبل‌کلیک در ویندوز باز شده (.cadproj یا .dwg/.dxf)
        if (!string.IsNullOrWhiteSpace(App.StartupFilePath) && File.Exists(App.StartupFilePath))
        {
            string ext = Path.GetExtension(App.StartupFilePath).ToLowerInvariant();
            if (ext == ".cadproj")
            {
                await LoadProjectFromPathAsync(App.StartupFilePath);
                return;
            }
            if (ext is ".dwg" or ".dxf")
            {
                await LoadCadFromPathAsync(App.StartupFilePath);
                return;
            }
        }

        // 2. در غیر این صورت فایل DWG پیش‌فرض تنظیمات
        if (!string.IsNullOrWhiteSpace(_appSettings.DefaultStartupCadPath) && File.Exists(_appSettings.DefaultStartupCadPath))
        {
            await LoadCadFromPathAsync(_appSettings.DefaultStartupCadPath);
        }
    }

    private void ApplyPersistentSettingsToUi()
    {
        SatelliteTileService.ApplySettings(_appSettings);
        RebuildSatProviderCombo();
        SatelliteMap.EnableDwgSwipeOverlay = _appSettings.EnableDwgSwipeOverlay;
        SatelliteMap.DwgOverlayOpacity = _appSettings.DwgOverlayOpacity;
        UpdateSwipeOverlayButtonStyle();
        _printSettings.EngineerOrCompany = string.IsNullOrWhiteSpace(_appSettings.DefaultOrganizationName)
            ? "شهرداری بریس"
            : _appSettings.DefaultOrganizationName;
        if (!string.IsNullOrWhiteSpace(_appSettings.DefaultLicenseNumber))
            _printSettings.EngineerLicenseNumber = _appSettings.DefaultLicenseNumber;
        if (!string.IsNullOrWhiteSpace(_appSettings.DefaultLogoPath) && File.Exists(_appSettings.DefaultLogoPath))
            _printSettings.LogoPath = _appSettings.DefaultLogoPath;
        SyncPrintSettingsFromAppSettings(_printSettings);
        _printSettings.SatelliteProvider = _appSettings.DefaultSatelliteProvider;

        CadCanvas.IsDarkBackground = _appSettings.IsDarkCanvas;
        BtnToggleTheme.Content = _appSettings.IsDarkCanvas ? "☀️ بوم روشن" : "🌙 بوم تیره";

        SatelliteMap.Provider = _appSettings.DefaultSatelliteProvider;
        CmbSatProviderToolbar.SelectedIndex = _appSettings.DefaultSatelliteProvider switch
        {
            SatelliteMapProvider.GoogleHybrid => 0,
            SatelliteMapProvider.GoogleSatellite => 1,
            SatelliteMapProvider.EsriWorldImagery => 2,
            SatelliteMapProvider.OpenStreetMap => 3,
            _ => 0
        };

        ChkSyncViewports.IsChecked = _appSettings.SyncCadAndSatellite;
        ChkEnableSnap.IsChecked = _appSettings.EnableSnap;
        ChkShowDistances.IsChecked = _appSettings.ShowEdgeDistances;
        ChkShowAngles.IsChecked = _appSettings.ShowInteriorAngles;
        ChkUseGroundArea.IsChecked = _appSettings.UseGroundMeasurements;
        ChkFixShx.IsChecked = _appSettings.FixLegacyPersianShx;
        ChkPersianDigits.IsChecked = _appSettings.UsePersianDigits;

        _autoSaveTimer.Stop();
        if (_appSettings.AutoSaveIntervalMinutes > 0)
        {
            _autoSaveTimer.Interval = TimeSpan.FromMinutes(_appSettings.AutoSaveIntervalMinutes);
            _autoSaveTimer.Start();
        }

        if (_cadModel == null)
            SetViewMode(WorkspaceViewMode.SatelliteOnly);
        else
            SetViewMode(_currentViewMode);
    }

    private int ActiveUtmZone => CmbUtmZone.SelectedItem is int z ? z : 41;
    private bool ActiveIsNorthern => CmbHemisphere.SelectedIndex != 1;
    private int CoordDecimals => Math.Clamp(_appSettings.CoordinateDecimals, 2, 4);

    #region تاریخچه Undo / Redo و ذخیره خودکار

    private void RecordUndoSnapshot()
    {
        _undoManager.PushState(_features, _activeFeature?.Id, _dimensions, _pins);
        UpdateUndoRedoButtons();
        MarkDirty();
    }

    private void MarkDirty()
    {
        if (_isInitializingUi) return;
        if (!_hasUnsavedChanges)
        {
            _hasUnsavedChanges = true;
            UpdateWindowTitle();
        }
    }

    private void UpdateWindowTitle()
    {
        string star = _hasUnsavedChanges ? "* " : string.Empty;
        string name = string.IsNullOrWhiteSpace(_currentProjectPath)
            ? "پروژه جدید"
            : Path.GetFileName(_currentProjectPath);
        Title = $"{star}نگارستان کد v1.9.0 — {name} | شهرداری بریس";
    }

    private bool ConfirmSaveIfDirty(string actionLabel)
    {
        if (!_hasUnsavedChanges) return true;
        var res = AppDialog.Show(
            $"تغییرات ذخیره‌نشده‌ای در پروژه وجود دارد.\nآیا پیش از {actionLabel} مایل به ذخیره آن‌ها هستید؟",
            "تغییرات ذخیره‌نشده — نگارستان کد",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Yes,
            MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

        if (res == MessageBoxResult.Cancel) return false;
        if (res == MessageBoxResult.Yes) return SaveProjectSmart(forceSaveAs: false);
        return true;
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!ConfirmSaveIfDirty("بستن برنامه"))
        {
            e.Cancel = true;
            return;
        }
        ProjectIoService.MarkSessionClosedCleanly();
        App.ExternalLaunchReceived -= OnExternalLaunchReceived;
    }

    private async void OnExternalLaunchReceived(string? filePath)
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return;

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".cadproj")
        {
            if (!ConfirmSaveIfDirty("باز کردن پروژه جدید")) return;
            await LoadProjectFromPathAsync(filePath);
        }
        else if (ext == ".dwg" || ext == ".dxf")
        {
            await LoadCadFromPathAsync(filePath);
        }
    }

    private void MainWindow_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            bool supported = files != null && files.Any(f =>
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                return ext is ".dwg" or ".dxf" or ".cadproj";
            });
            e.Effects = supported ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }
    }

    private async void MainWindow_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        string? file = files?.FirstOrDefault(File.Exists);
        if (string.IsNullOrWhiteSpace(file)) return;

        string ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext == ".cadproj")
        {
            if (!ConfirmSaveIfDirty("باز کردن پروژه جدید")) return;
            await LoadProjectFromPathAsync(file);
        }
        else if (ext is ".dwg" or ".dxf")
        {
            await LoadCadFromPathAsync(file, autoSwitchToSplit: true);
        }
    }

    private void UpdateUndoRedoButtons()
    {
        BtnUndo.IsEnabled = _undoManager.CanUndo;
        BtnRedo.IsEnabled = _undoManager.CanRedo;
    }

    private void RestoreSnapshot(WorkspaceSnapshot snapshot)
    {
        _isUpdatingFeatureUi = true;
        _features.Clear();
        foreach (var f in snapshot.Features) _features.Add(f);
        if (_features.Count == 0)
            _features.Add(new SurveyFeature { Name = "محدوده 1", ColorHex = SurveyFeature.PickPaletteColor(0) });

        _dimensions.Clear();
        _dimensions.AddRange(snapshot.Dimensions);
        _pins.Clear();
        _pins.AddRange(snapshot.Pins);

        _isFeatureSelectionCleared = false;
        _activeFeature = _features.FirstOrDefault(f => f.Id == snapshot.ActiveFeatureId) ?? _features[0];
        RefreshFeatureFilter();
        LstFeatures.SelectedItem = _activeFeature;
        LstPoints.ItemsSource = _activeFeature.Points;
        _isUpdatingFeatureUi = false;

        SyncActiveFeatureEditors();
        RecalculateAndRefresh(recalculateAllFeatures: true);
        UpdateUndoRedoButtons();
    }

    private void BtnUndo_Click(object sender, RoutedEventArgs e)
    {
        var snap = _undoManager.Undo(_features, _activeFeature?.Id, _dimensions, _pins);
        if (snap != null) RestoreSnapshot(snap);
    }

    private void BtnRedo_Click(object sender, RoutedEventArgs e)
    {
        var snap = _undoManager.Redo(_features, _activeFeature?.Id, _dimensions, _pins);
        if (snap != null) RestoreSnapshot(snap);
    }

    private void RunAutoSaveBackup()
    {
        if (!_features.Any(f => f.Points.Count > 0) && _dimensions.Count == 0 && _pins.Count == 0) return;
        var doc = BuildCurrentProjectDocument();
        _ = Task.Run(() => ProjectIoService.SaveAutoBackup(doc));
    }

    private ProjectDocument BuildCurrentProjectDocument() => new()
    {
        FormatVersion = "1.9",
        ProjectName = _printSettings.ProjectTitle,
        LinkedCadFilePath = _cadModel?.FilePath,
        SavedViewMode = _currentViewMode,
        UtmZone = ActiveUtmZone,
        IsNorthernHemisphere = ActiveIsNorthern,
        Points = _activeFeature.Points.ToList(),
        IsClosedPolygon = _activeFeature.IsClosedPolygon,
        Features = _features.ToList(),
        ActiveFeatureId = _activeFeature.Id,
        Dimensions = _dimensions.ToList(),
        Pins = _pins.ToList(),
        Leaders = _leaders.ToList(),
        GeoreferencedOverlays = _georeferencedOverlays.ToList(),
        PrintSettings = _printSettings,
        AppSettings = _appSettings
    };

    private void AddToRecentProjects(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        _appSettings.RecentProjects ??= new List<string>();
        _appSettings.RecentProjects.RemoveAll(p => string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase));
        _appSettings.RecentProjects.Insert(0, filePath);
        if (_appSettings.RecentProjects.Count > 10)
            _appSettings.RecentProjects.RemoveRange(10, _appSettings.RecentProjects.Count - 10);
        SettingsService.Save(_appSettings);
    }

    private void BtnRecentProjects_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft, FontFamily = App.PersianFontFamily };
        var valid = (_appSettings.RecentProjects ?? new List<string>()).Where(File.Exists).Take(8).ToList();
        if (valid.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "هنوز پروژه اخیری ثبت نشده است", IsEnabled = false });
        }
        else
        {
            foreach (string path in valid)
            {
                string captured = path;
                var item = new MenuItem { Header = Path.GetFileName(path), ToolTip = path };
                item.Click += async (_, _) =>
                {
                    string ext = Path.GetExtension(captured).ToLowerInvariant();
                    if (ext == ".cadproj") await LoadProjectFromPathAsync(captured);
                    else if (ext is ".dwg" or ".dxf") await LoadCadFromPathAsync(captured);
                };
                menu.Items.Add(item);
            }
        }
        menu.PlacementTarget = BtnMenuProject;
        menu.IsOpen = true;
    }

    #endregion

    #region مدیریت ۱۰۰۰+ محدوده، جستجو، مشخصات کامل و افراز قطعه

    private static string NormalizeFa(string? s)
        => string.IsNullOrEmpty(s) ? string.Empty
            : PersianTextHelper.ToEnglishDigits(s.Trim()).Replace('ي', 'ی').Replace('ك', 'ک').Replace('ة', 'ه');

    private void CmbFeatureSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializingUi) RefreshFeatureFilter();
    }

    private void CmbAreaFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializingUi) RefreshFeatureFilter();
    }

    private void RefreshFeatureFilter()
    {
        string q = NormalizeFa(TxtFeatureSearch.Text);
        IEnumerable<SurveyFeature> seq = _features;

        if (!string.IsNullOrEmpty(q))
        {
            seq = seq.Where(f =>
                NormalizeFa(f.DisplayTitleWithDate).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                NormalizeFa(f.CreatedAtShamsi).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                NormalizeFa(f.Name).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                NormalizeFa(f.OwnerName).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                NormalizeFa(f.ParcelNumber).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                NormalizeFa(f.PhoneNumber).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                NormalizeFa(f.LandUse).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                NormalizeFa(f.GroupName).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                NormalizeFa(f.CaseStatus).Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = ApplyGroupFilter(seq);
        int areaIdx = CmbAreaFilter?.SelectedIndex ?? 0;
        if (areaIdx == 1) filtered = filtered.Where(f => f.Metrics.GroundAreaSqMeters > 0 && f.Metrics.GroundAreaSqMeters < 200.0).ToList();
        else if (areaIdx == 2) filtered = filtered.Where(f => f.Metrics.GroundAreaSqMeters >= 200.0 && f.Metrics.GroundAreaSqMeters <= 500.0).ToList();
        else if (areaIdx == 3) filtered = filtered.Where(f => f.Metrics.GroundAreaSqMeters > 500.0).ToList();
        int sortIdx = CmbFeatureSort?.SelectedIndex ?? 0;
        filtered = sortIdx switch
        {
            1 => filtered.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            2 => filtered.OrderByDescending(f => f.Metrics.GroundAreaSqMeters).ToList(),
            3 => filtered.Where(f => f.IsLocked).OrderByDescending(f => f.CreatedAtUtc).ToList(),
            _ => filtered.OrderByDescending(f => f.CreatedAtUtc).ToList()
        };

        bool prevUpdating = _isUpdatingFeatureUi;
        _isUpdatingFeatureUi = true;
        LstFeatures.ItemsSource = filtered;
        if (!_isFeatureSelectionCleared && _activeFeature != null && filtered.Contains(_activeFeature))
            LstFeatures.SelectedItem = _activeFeature;
        else if (_isFeatureSelectionCleared)
            LstFeatures.SelectedItem = null;
        _isUpdatingFeatureUi = prevUpdating;
        TxtFeatureSearchCount.Text = filtered.Count == _features.Count
            ? $"{_features.Count} مورد"
            : $"{filtered.Count} از {_features.Count}";
    }

    private List<SurveyFeature> ApplyGroupFilter(IEnumerable<SurveyFeature> source)
    {
        if (CmbGroupFilter.SelectedItem is not ComboBoxItem cbi || cbi.Tag is not string tag || string.IsNullOrEmpty(tag))
            return source.ToList();
        if (tag.StartsWith("GRP:"))
        {
            string g = tag.Substring(4);
            return source.Where(f => string.Equals(f.GroupName?.Trim(), g, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (tag.StartsWith("ST:"))
        {
            string st = tag.Substring(3);
            return source.Where(f => string.Equals(f.CaseStatus?.Trim(), st, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        return source.ToList();
    }

    private void RebuildGroupFilterCombo()
    {
        string? prevTag = (CmbGroupFilter.SelectedItem as ComboBoxItem)?.Tag as string;
        bool prevInit = _isInitializingUi;
        _isInitializingUi = true;
        CmbGroupFilter.Items.Clear();
        CmbGroupFilter.Items.Add(new ComboBoxItem { Content = "فیلتر گروه/وضعیت: همه محدوده‌ها", Tag = "" });

        foreach (var grp in _features.Select(f => f.GroupName?.Trim()).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().OrderBy(s => s))
            CmbGroupFilter.Items.Add(new ComboBoxItem { Content = $"📁 محله/گروه: {grp}", Tag = $"GRP:{grp}" });

        foreach (var st in _features.Select(f => f.CaseStatus?.Trim()).Where(s => !string.IsNullOrWhiteSpace(s) && s != "نامشخص").Distinct().OrderBy(s => s))
            CmbGroupFilter.Items.Add(new ComboBoxItem { Content = $"🏷️ وضعیت: {st}", Tag = $"ST:{st}" });

        int sel = 0;
        if (!string.IsNullOrEmpty(prevTag))
        {
            for (int i = 0; i < CmbGroupFilter.Items.Count; i++)
                if ((CmbGroupFilter.Items[i] as ComboBoxItem)?.Tag as string == prevTag) { sel = i; break; }
        }
        CmbGroupFilter.SelectedIndex = sel;
        _isInitializingUi = prevInit;
    }

    private void CmbGroupFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingUi) return;
        string q = NormalizeFa(TxtFeatureSearch.Text);
        if (string.IsNullOrWhiteSpace(q))
        {
            var filtered = ApplyGroupFilter(_features);
            bool prevUpdating = _isUpdatingFeatureUi;
            _isUpdatingFeatureUi = true;
            LstFeatures.ItemsSource = filtered;
            if (!_isFeatureSelectionCleared && _activeFeature != null && filtered.Contains(_activeFeature))
                LstFeatures.SelectedItem = _activeFeature;
            else if (_isFeatureSelectionCleared)
                LstFeatures.SelectedItem = null;
            _isUpdatingFeatureUi = prevUpdating;
            TxtFeatureSearchCount.Text = filtered.Count == _features.Count ? $"{_features.Count} مورد" : $"{filtered.Count} از {_features.Count}";
        }
        else RefreshFeatureFilter();
    }

    private void TxtFeatureSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshFeatureFilter();

    private void TxtFeatureSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && LstFeatures.Items.Count > 0)
        {
            if (LstFeatures.Items[0] is SurveyFeature first)
            {
                SelectFeatureById(first.Id);
                ZoomBothToFeature(first);
            }
            e.Handled = true;
        }
    }

    private void BtnAllFeaturesShow_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in _features) f.IsVisible = true;
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void BtnAllFeaturesHide_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in _features) f.IsVisible = false;
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void BtnOnlyActiveFeature_Click(object sender, RoutedEventArgs e)
    {
        if (_isFeatureSelectionCleared || _activeFeature == null)
        {
            AppDialog.Show("ابتدا یک محدوده را از لیست انتخاب کنید تا فقط همان محدوده نمایش داده شود.", "انتخاب محدوده", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var target = _activeFeature;
        foreach (var f in _features) f.IsVisible = ReferenceEquals(f, target);
        _isUpdatingFeatureUi = true;
        LstFeatures.SelectedItem = target;
        _isUpdatingFeatureUi = false;
        RecalculateAndRefresh(recalculateAllFeatures: false);
        TxtStatusMeasure.Text = $"فقط محدوده «{target.Name}» در حالت نمایش قرار گرفت.";
    }

    private void SyncActiveFeatureEditors()
    {
        _isUpdatingFeatureUi = true;
        if (_isFeatureSelectionCleared)
        {
            TxtActiveFeatureName.Text = "— هیچ محدوده‌ای انتخاب نشده است —";
            TxtActiveFeatureName.IsEnabled = false;
            BtnLockFeature.Content = "🔓";
            BtnLockFeature.IsEnabled = false;
            LstPoints.ItemsSource = null;
            _isUpdatingFeatureUi = false;
            return;
        }
        TxtActiveFeatureName.IsEnabled = true;
        BtnLockFeature.IsEnabled = true;
        BtnLockFeature.Content = _activeFeature.IsLocked ? "🔒" : "🔓";
        TxtActiveFeatureName.Text = _activeFeature.Name;
        ChkClosePolygon.IsChecked = _activeFeature.IsClosedPolygon;
        TxtOffsetMeters.Text = _activeFeature.OffsetMeters.ToString("0.##", CultureInfo.InvariantCulture);
        try { ActiveFeatureColorDot.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_activeFeature.ColorHex)); }
        catch { }
        LstPoints.ItemsSource = _activeFeature.Points;
        _isUpdatingFeatureUi = false;
    }

    private void SetActiveFeature(SurveyFeature feature, bool refreshFilter = false, bool recalculate = true)
    {
        if (feature == null) return;
        _isFeatureSelectionCleared = false;
        _activeFeature = feature;
        if (refreshFilter)
            RefreshFeatureFilter();
        bool prevUpdating = _isUpdatingFeatureUi;
        _isUpdatingFeatureUi = true;
        LstFeatures.SelectedItem = feature;
        LstFeatures.ScrollIntoView(feature);
        _isUpdatingFeatureUi = prevUpdating;
        CadCanvas.SelectedPointIndex = -1;
        SatelliteMap.SelectedPointIndex = -1;
        SyncActiveFeatureEditors();
        if (recalculate)
            RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void SelectFeatureById(string featureId)
    {
        var found = _features.FirstOrDefault(f => f.Id == featureId);
        if (found == null) return;
        SetActiveFeature(found);
    }

    private void BtnAddFeature_Click(object sender, RoutedEventArgs e) => CreateNewFeature(focusNameBox: true);

    private void CreateNewFeature(bool focusNameBox)
    {
        RecordUndoSnapshot();
        string defaultName = $"محدوده {_features.Count + 1}";
        var feat = new SurveyFeature
        {
            Name = defaultName,
            OwnerName = defaultName,
            ColorHex = SurveyFeature.PickPaletteColor(_features.Count),
            IsVisible = true,
            IsClosedPolygon = true
        };
        _features.Add(feat);
        SetActiveFeature(feat, refreshFilter: true, recalculate: true);

        if (focusNameBox)
        {
            TxtActiveFeatureName.Focus();
            TxtActiveFeatureName.SelectAll();
        }
        else
        {
            TxtStatusMeasure.Text = $"✓ {defaultName} ساخته شد — کلید + را بزنید و نقاط را وارد کنید (F2 = ویرایش مشخصات)";
            CadCanvas.Focus();
        }
    }

    private void BtnEditFeatureDetails_Click(object sender, RoutedEventArgs e)
    {
        if (_isFeatureSelectionCleared) { AppDialog.Show("ابتدا یک محدوده را انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        RecordUndoSnapshot();
        var win = new FeatureDetailsWindow(_activeFeature) { Owner = this };
        if (win.ShowDialog() == true)
        {
            SyncActiveFeatureEditors();
            RefreshFeatureFilter();
            RecalculateAndRefresh(recalculateAllFeatures: false);
        }
    }

    private void BtnSplitParcel_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureFeatureEditable()) return;
        if (!_activeFeature.IsClosedPolygon || _activeFeature.Points.Count < 3 || !_activeFeature.Metrics.IsPolygonClosed)
        {
            AppDialog.Show("برای افراز، محدوده فعال باید یک چندضلعی بسته با حداقل ۳ گوشه باشد.", "افراز قطعه", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        double totalArea = _appSettings.UseGroundMeasurements
            ? _activeFeature.Metrics.GroundAreaSqMeters
            : _activeFeature.Metrics.PlanarAreaSqMeters;

        var win = new SplitParcelWindow(_activeFeature.Name, totalArea, _activeFeature.Points) { Owner = this };
        if (win.ShowDialog() != true) return;

        var pieces = new List<List<WorldPoint>>();
        if (win.SplitMode == ParcelSplitMode.CustomArea)
        {
            var split = GeometryAnalysisService.SplitPolygonByArea(
                _activeFeature.Points, win.TargetAreaSqMeters, win.CutAngleDegrees, _appSettings.UseGroundMeasurements);
            if (split != null) { pieces.Add(split.PartA); pieces.Add(split.PartB); }
        }
        else
        {
            var worldPoly = _activeFeature.Points.Select(p => new WorldPoint(p.Easting, p.Northing)).ToList();
            pieces = win.SplitMode == ParcelSplitMode.TwoAxisGrid
                ? GeometryAnalysisService.SplitPolygonGrid(worldPoly, win.GridRows, win.GridCols, win.CutAngleDegrees)
                : GeometryAnalysisService.SplitPolygonIntoEqualParts(worldPoly, win.EqualPartsCount, win.CutAngleDegrees);
        }

        if (pieces.Count < 2)
        {
            AppDialog.Show("امکان افراز با تنظیمات انتخاب‌شده وجود ندارد. لطفاً جهت برش یا تعداد قطعات را تغییر دهید.", "خطای افراز", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        AutoSnapshotFeature(_activeFeature, "پیش از افراز و تفکیک قطعه");

        RecordUndoSnapshot();
        var src = _activeFeature;
        src.IsVisible = false;
        SurveyFeature? firstCreated = null;
        for (int i = 0; i < pieces.Count; i++)
        {
            var nf = BuildFeatureFromWorldPoints($"{src.Name} (قطعه {i + 1})", pieces[i], _features.Count);
            nf.OwnerName = src.OwnerName;
            nf.LandUse = src.LandUse;
            nf.GroupName = src.GroupName;
            nf.CaseStatus = src.CaseStatus;
            _features.Add(nf);
            firstCreated ??= nf;
        }

        if (firstCreated != null)
        {
            SetActiveFeature(firstCreated, refreshFilter: true, recalculate: false);
        }
        RecalculateAndRefresh(recalculateAllFeatures: true);
        TxtStatusMeasure.Text = $"✓ افراز با موفقیت به {pieces.Count} قطعه انجام شد (زاویه {win.CutAngleDegrees:0.#}° — Ctrl+Z برای بازگشت)";
    }

    private SurveyFeature BuildFeatureFromWorldPoints(string name, IReadOnlyList<WorldPoint> pts, int colorIdx)
    {
        var f = new SurveyFeature
        {
            Name = name,
            OwnerName = _activeFeature.EffectiveOwnerName,
            ParcelNumber = _activeFeature.ParcelNumber,
            LandUse = _activeFeature.LandUse,
            ColorHex = SurveyFeature.PickPaletteColor(colorIdx),
            IsVisible = true,
            IsClosedPolygon = true
        };
        foreach (var wp in pts)
        {
            var g = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, ActiveUtmZone, ActiveIsNorthern);
            f.Points.Add(new SurveyPoint
            {
                Easting = wp.X, Northing = wp.Y, Latitude = g.Latitude, Longitude = g.Longitude,
                UtmZone = ActiveUtmZone, IsNorthernHemisphere = ActiveIsNorthern
            });
        }
        GeometryCalculator.ReindexAndRelabel(f.Points);
        f.UpdateBounds();
        return f;
    }

    private void LstFeatures_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingFeatureUi || _isInitializingUi) return;
        if (LstFeatures.SelectedItem is SurveyFeature selected && (_isFeatureSelectionCleared || !ReferenceEquals(selected, _activeFeature)))
        {
            SetActiveFeature(selected);
        }
    }

    private void LstFeatures_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isUpdatingFeatureUi || _isInitializingUi) return;
        if (e.OriginalSource is DependencyObject dep)
        {
            if (FindAncestor<CheckBox>(dep) != null) return;
            var item = FindAncestor<ListBoxItem>(dep);
            if (item?.DataContext is SurveyFeature clicked && (_isFeatureSelectionCleared || !ReferenceEquals(clicked, _activeFeature)))
            {
                SetActiveFeature(clicked);
            }
        }
    }

    private void LstFeatures_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LstFeatures.SelectedItem is SurveyFeature selected && selected.Points.Count > 0)
            ZoomBothToFeature(selected);
    }

    private void ChkFeatureVisible_Click(object sender, RoutedEventArgs e) => RecalculateAndRefresh(recalculateAllFeatures: false);

    private void TxtActiveFeatureName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingFeatureUi || _isInitializingUi) return;
        string oldName = _activeFeature.Name;
        string newName = TxtActiveFeatureName.Text.Trim();
        _activeFeature.Name = newName;
        if (string.IsNullOrWhiteSpace(_activeFeature.OwnerName) || _activeFeature.OwnerName == oldName)
            _activeFeature.OwnerName = newName;
        CadCanvas.InvalidateVisual();
        SatelliteMap.InvalidateVisual();
    }

    private void BtnCycleFeatureColor_Click(object sender, RoutedEventArgs e)
    {
        RecordUndoSnapshot();
        int idx = Array.FindIndex(SurveyFeature.DefaultColorPalette, c => c.Equals(_activeFeature.ColorHex, StringComparison.OrdinalIgnoreCase));
        _activeFeature.ColorHex = SurveyFeature.PickPaletteColor(idx + 1);
        SyncActiveFeatureEditors();
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void BtnDeleteFeature_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureFeatureEditable()) return;
        if (_features.Count <= 1)
        {
            if (_activeFeature.Points.Count > 0 &&
                AppDialog.Show("این تنها محدوده پروژه است. آیا نقاط آن پاک شود؟", "پاک‌سازی", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                RecordUndoSnapshot();
                _activeFeature.Points.Clear();
                _activeFeature.OffsetMeters = 0;
                SyncActiveFeatureEditors();
                RecalculateAndRefresh(recalculateAllFeatures: false);
            }
            return;
        }

        if (AppDialog.Show($"آیا از حذف محدوده «{_activeFeature.Name}» مطمئن هستید؟", "تأیید حذف", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        RecordUndoSnapshot();
        int oldIdx = _features.IndexOf(_activeFeature);
        _features.Remove(_activeFeature);
        _isFeatureSelectionCleared = false;
        _activeFeature = _features[Math.Clamp(oldIdx - 1, 0, _features.Count - 1)];
        RefreshFeatureFilter();
        LstFeatures.SelectedItem = _activeFeature;
        SyncActiveFeatureEditors();
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void ChkClosePolygon_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isInitializingUi || _isUpdatingFeatureUi) return;
        RecordUndoSnapshot();
        _activeFeature.IsClosedPolygon = ChkClosePolygon.IsChecked == true;
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    #endregion

    #region دایمنشن، پین یادداشت، یافتن کاربری، پیست گوگل‌مپ و حریم‌گذاری

    private string? _selectedDimensionId;
    private string? _selectedPinId;

    private void OnDimensionCreated(double x1, double y1, double x2, double y2, double offset)
    {
        RecordUndoSnapshot();
        var item = new CadDimensionItem
        {
            X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, OffsetDistance = offset,
            UtmZone = ActiveUtmZone, IsNorthernHemisphere = ActiveIsNorthern
        };
        _dimensions.Add(item);
        RefreshMapAndSummaryState();
        TxtStatusMeasure.Text = $"✓ دایمنشن ثبت شد ({item.PlanarDistance:N2} متر) — برای حذف روی آن کلیک راست کنید یا در حالت جابجایی انتخاب و Delete بزنید";
    }

    private void OnDimensionSelected(string? dimId)
    {
        _selectedDimensionId = dimId;
        CadCanvas.SelectedDimensionId = dimId;
        SatelliteMap.SelectedDimensionId = dimId;
        CadCanvas.InvalidateVisual();
        SatelliteMap.InvalidateVisual();
        if (!string.IsNullOrEmpty(dimId))
        {
            var d = _dimensions.FirstOrDefault(x => x.Id == dimId);
            if (d != null)
                TxtStatusMeasure.Text = $"دایمنشن انتخاب شد ({d.PlanarDistance:N2} متر) — کلید Delete یا کلیک راست برای حذف";
        }
    }

    private void OnPinSelected(string? pinId)
    {
        _selectedPinId = pinId;
        CadCanvas.SelectedPinId = pinId;
        SatelliteMap.SelectedPinId = pinId;
        CadCanvas.InvalidateVisual();
        SatelliteMap.InvalidateVisual();
        if (!string.IsNullOrEmpty(pinId))
        {
            var p = _pins.FirstOrDefault(x => x.Id == pinId);
            if (p != null)
                TxtStatusMeasure.Text = $"پین «{p.Title}» انتخاب شد — کلید Delete یا کلیک راست برای حذف";
        }
    }

    private void DeleteDimensionById(string dimId)
    {
        var idx = _dimensions.FindIndex(d => d.Id == dimId);
        if (idx < 0) return;
        RecordUndoSnapshot();
        _dimensions.RemoveAt(idx);
        if (_selectedDimensionId == dimId) OnDimensionSelected(null);
        RefreshMapAndSummaryState();
        TxtStatusMeasure.Text = "🗑️ دایمنشن حذف شد (Ctrl+Z برای بازگشت)";
    }

    private void ClearAllDimensionsOnly()
    {
        if (_dimensions.Count == 0) return;
        if (AppDialog.Show($"همه {_dimensions.Count} دایمنشن روی نقشه حذف شوند؟", "حذف دایمنشن‌ها",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        RecordUndoSnapshot();
        _dimensions.Clear();
        OnDimensionSelected(null);
        RefreshMapAndSummaryState();
        TxtStatusMeasure.Text = "🧹 همه دایمنشن‌ها پاک شدند (Ctrl+Z برای بازگشت)";
    }

    private void DeletePinById(string pinId)
    {
        var idx = _pins.FindIndex(p => p.Id == pinId);
        if (idx < 0) return;
        RecordUndoSnapshot();
        _pins.RemoveAt(idx);
        if (_selectedPinId == pinId) OnPinSelected(null);
        RefreshMapAndSummaryState();
        TxtStatusMeasure.Text = "🗑️ پین حذف شد (Ctrl+Z برای بازگشت)";
    }

    private void ClearAllPinsOnly()
    {
        if (_pins.Count == 0) return;
        if (AppDialog.Show($"همه {_pins.Count} پین روی نقشه حذف شوند؟", "حذف پین‌ها",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        RecordUndoSnapshot();
        _pins.Clear();
        OnPinSelected(null);
        RefreshMapAndSummaryState();
        TxtStatusMeasure.Text = "🧹 همه پین‌ها پاک شدند (Ctrl+Z برای بازگشت)";
    }

    private void CadCanvas_PinClickedToAdd(double wx, double wy)
    {
        var geo = CoordinateConverter.UtmToLatLon(wx, wy, ActiveUtmZone, ActiveIsNorthern);
        PromptAndAddPin(wx, wy, geo.Latitude, geo.Longitude);
    }

    private void SatelliteMap_PinClickedToAdd(double lat, double lon)
    {
        var utm = CoordinateConverter.LatLonToUtm(lat, lon, ActiveUtmZone);
        PromptAndAddPin(utm.Easting, utm.Northing, lat, lon);
    }

    private void PromptAndAddPin(double easting, double northing, double lat, double lon)
    {
        var dlg = new Window
        {
            Title = "ثبت پین / یادداشت روی نقشه",
            Width = 360, Height = 215, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this,
            FlowDirection = FlowDirection.RightToLeft, FontFamily = App.PersianFontFamily,
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            Foreground = new SolidColorBrush(Color.FromRgb(248, 250, 252))
        };
        var sp = new StackPanel { Margin = new Thickness(14) };
        sp.Children.Add(new TextBlock { Text = "عنوان پین (مثلاً تیر برق، انشعاب، بنای تاریخی):", FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
        var tbTitle = new TextBox { Text = $"نقطه {_pins.Count + 1}", Margin = new Thickness(0, 0, 0, 8) };
        sp.Children.Add(tbTitle);
        sp.Children.Add(new TextBlock { Text = "یادداشت کوتاه (اختیاری):", FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
        var tbNote = new TextBox { Margin = new Thickness(0, 0, 0, 12) };
        sp.Children.Add(tbNote);
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var btnOk = new Button { Content = "ثبت پین", Width = 90, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var btnCancel = new Button { Content = "انصراف", Width = 75, IsCancel = true };
        btnOk.Click += (_, _) => { dlg.DialogResult = true; dlg.Close(); };
        btnRow.Children.Add(btnOk); btnRow.Children.Add(btnCancel);
        sp.Children.Add(btnRow);
        dlg.Content = sp;
        tbTitle.SelectAll(); tbTitle.Focus();

        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(tbTitle.Text))
        {
            RecordUndoSnapshot();
            _pins.Add(new MapAnnotationPin
            {
                Title = tbTitle.Text.Trim(), Note = tbNote.Text.Trim(),
                Easting = easting, Northing = northing, Latitude = lat, Longitude = lon,
                UtmZone = ActiveUtmZone, IsNorthernHemisphere = ActiveIsNorthern
            });
            RefreshMapAndSummaryState();
        }
    }

    private void BtnClearDimsPins_Click(object sender, RoutedEventArgs e)
    {
        if (_dimensions.Count == 0 && _pins.Count == 0) return;
        if (AppDialog.Show($"آیا از پاک کردن {_dimensions.Count} دایمنشن و {_pins.Count} پین مطمئن هستید؟", "پاک‌سازی", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            RecordUndoSnapshot();
            _dimensions.Clear();
            _pins.Clear();
            RefreshMapAndSummaryState();
        }
    }

    private void CadCanvas_LandUseInspected(LandUseMatchInfo info)
    {
        _lastLandUseMatch = info;
        LandUseColorBox.Background = new SolidColorBrush(Color.FromRgb(info.Color.R, info.Color.G, info.Color.B));
        TxtLandUseMatch.Text = $"لایه: {info.LayerName}  |  رنگ: {info.ColorHex}  |  {info.MatchCount} قطعه هم‌رنگ در نقشه و راهنمای کناری هایلایت شد";
        LandUseInfoBar.Visibility = Visibility.Visible;
    }

    private void BtnApplyLandUseToFeature_Click(object sender, RoutedEventArgs e)
    {
        if (_lastLandUseMatch == null) return;
        RecordUndoSnapshot();
        _activeFeature.LandUse = _lastLandUseMatch.SuggestedLabel;
        RefreshFeatureFilter();
        TxtStatusMeasure.Text = $"✓ کاربری «{_activeFeature.LandUse}» روی محدوده «{_activeFeature.Name}» ثبت شد.";
    }

    private void BtnCloseLandUseHighlight_Click(object sender, RoutedEventArgs e)
    {
        LandUseInfoBar.Visibility = Visibility.Collapsed;
        _lastLandUseMatch = null;
        CadCanvas.ClearLandUseHighlight();
    }

    private void BtnPasteCoords_Click(object sender, RoutedEventArgs e)
    {
        string clip = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
        if (!GeometryAnalysisService.TryParseGoogleMapsOrCoords(clip, ActiveUtmZone, ActiveIsNorthern,
                out double easting, out double northing, out double lat, out double lon, out _))
        {
            AppDialog.Show("در کلیپ‌بورد مختصات یا لینک گوگل‌مپ معتبر یافت نشد.\nمثال‌های معتبر:\n• لینک Google Maps\n• 25.135843 61.188676\n• 316715.368, 2781695.808",
                "پیست هوشمند مختصات", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var ans = AppDialog.Show(
            $"مختصات شناسایی شد:\nUTM: {easting:F3}, {northing:F3}\nLat/Lon: {lat:F6}, {lon:F6}\n\n• بله = افزودن به نقاط «{_activeFeature.Name}» و رفتن به نقطه\n• خیر = فقط رفتن نقشه به این موقعیت",
            "مختصات‌یاب هوشمند", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

        if (ans == MessageBoxResult.Cancel) return;
        if (ans == MessageBoxResult.Yes)
            AddSurveyPoint(easting, northing, lat, lon, "پیست هوشمند مختصات");

        SatelliteMap.SetView(lat, lon, 18.0, raiseEvent: false);
        double mpp = SatelliteTileService.MetersPerPixel(lat, 18.0);
        CadCanvas.SetViewByCenterAndMetersPerPixel(easting, northing, mpp, raiseEvent: false);
    }

    private void BtnApplyOffset_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseDouble(TxtOffsetMeters.Text, out double offsetVal))
        {
            AppDialog.Show("لطفاً مقدار حریم یا عقب‌نشینی را به صورت عددی (به متر) وارد کنید.", "ورودی نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        RecordUndoSnapshot();
        _activeFeature.OffsetMeters = offsetVal;
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void BtnClearOffset_Click(object sender, RoutedEventArgs e)
    {
        if (Math.Abs(_activeFeature.OffsetMeters) < 1e-6) return;
        RecordUndoSnapshot();
        _activeFeature.OffsetMeters = 0;
        TxtOffsetMeters.Text = "0";
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    #endregion

    #region جستجوی متن DWG و انتخاب قطعه (Pick Polyline)

    private void BtnToggleDwgSearch_Click(object sender, RoutedEventArgs e)
    {
        if (_cadModel == null || _cadModel.Texts.Count == 0)
        {
            AppDialog.Show("ابتدا یک فایل DWG یا DXF حاوی متن باز کنید.", "فایل CAD باز نیست", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (DwgTextSearchPanel.Visibility == Visibility.Visible) CloseDwgSearchPanel();
        else
        {
            DwgTextSearchPanel.Visibility = Visibility.Visible;
            TxtDwgSearchQuery.Focus();
            TxtDwgSearchQuery.SelectAll();
            RunDwgTextSearch();
        }
    }

    private void BtnCloseDwgSearch_Click(object sender, RoutedEventArgs e) => CloseDwgSearchPanel();

    private void CloseDwgSearchPanel()
    {
        DwgTextSearchPanel.Visibility = Visibility.Collapsed;
        CadCanvas.ClearSearchHighlight();
        CadCanvas.Focus();
    }

    private void TxtDwgSearchQuery_TextChanged(object sender, TextChangedEventArgs e) => RunDwgTextSearch();

    private void TxtDwgSearchQuery_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CloseDwgSearchPanel(); e.Handled = true; }
        else if (e.Key == Key.Enter && LstDwgSearchResults.Items.Count > 0) { LstDwgSearchResults.SelectedIndex = 0; e.Handled = true; }
    }

    private void RunDwgTextSearch()
    {
        if (_cadModel == null) return;
        string q = TxtDwgSearchQuery.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(q))
        {
            LstDwgSearchResults.ItemsSource = null;
            TxtDwgSearchCount.Text = $"کل متون نقشه: {_cadModel.Texts.Count:N0} مورد";
            return;
        }
        var visibleLayers = _cadModel.Layers.Where(l => l.IsVisible).Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hits = CadFileService.SearchTexts(_cadModel, q, visibleLayers, maxResults: 80);
        LstDwgSearchResults.ItemsSource = hits;
        TxtDwgSearchCount.Text = hits.Count > 0 ? $"{hits.Count} نتیجه یافت شد" : "موردی یافت نشد.";
    }

    private void LstDwgSearchResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LstDwgSearchResults.SelectedItem is CadTextSearchResult hit)
            CadCanvas.HighlightSearchPoint(hit.X, hit.Y, hit.Text);
    }

    private void CadCanvas_PolylinePickedFromDwg(IReadOnlyList<WorldPoint> worldPoints, bool isClosed)
    {
        if (worldPoints.Count < 2) return;
        var cleaned = worldPoints.ToList();
        if (cleaned.Count > 2)
        {
            double dx = cleaned[0].X - cleaned[^1].X, dy = cleaned[0].Y - cleaned[^1].Y;
            if (dx * dx + dy * dy < 1e-4) { cleaned.RemoveAt(cleaned.Count - 1); isClosed = true; }
        }

        if (_activeFeature.Points.Count > 0)
        {
            var ans = AppDialog.Show(
                $"قطعه انتخاب‌شده دارای {cleaned.Count} گوشه است.\n• بله = ساخت محدوده جدید\n• خیر = جایگزینی در محدوده فعلی ({_activeFeature.Name})",
                "انتخاب قطعه از DWG", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (ans == MessageBoxResult.Cancel) return;
            RecordUndoSnapshot();
            if (ans == MessageBoxResult.Yes)
            {
                string n = $"قطعه {_features.Count + 1}";
                var newFeat = new SurveyFeature { Name = n, OwnerName = n, ColorHex = SurveyFeature.PickPaletteColor(_features.Count), IsVisible = true, IsClosedPolygon = isClosed };
                _features.Add(newFeat);
                _isFeatureSelectionCleared = false;
            _activeFeature = newFeat;
                RefreshFeatureFilter();
                LstFeatures.SelectedItem = newFeat;
            }
            else
            {
                _isFeatureSelectionCleared = false;
                _activeFeature.Points.Clear();
                _activeFeature.IsClosedPolygon = isClosed;
            }
        }
        else
        {
            RecordUndoSnapshot();
            _isFeatureSelectionCleared = false;
            _activeFeature.IsClosedPolygon = isClosed;
        }

        foreach (var wp in cleaned)
        {
            var geo = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, ActiveUtmZone, ActiveIsNorthern);
            _activeFeature.Points.Add(new SurveyPoint
            {
                Easting = wp.X, Northing = wp.Y, Latitude = geo.Latitude, Longitude = geo.Longitude,
                UtmZone = ActiveUtmZone, IsNorthernHemisphere = ActiveIsNorthern, Description = "استخراج از DWG"
            });
        }
        GeometryCalculator.ReindexAndRelabel(_activeFeature.Points);
        SyncActiveFeatureEditors();
        RecalculateAndRefresh(recalculateAllFeatures: false);
        SetToolMode(CanvasToolMode.Pan);
    }

    #endregion

    #region نمایش سه‌حالته و همگام‌سازی CAD ↔ ماهواره

    private void BtnViewCadOnly_Click(object sender, RoutedEventArgs e) => SetViewMode(WorkspaceViewMode.CadOnly);
    private void BtnViewSatOnly_Click(object sender, RoutedEventArgs e) => SetViewMode(WorkspaceViewMode.SatelliteOnly);
    private void BtnViewBoth_Click(object sender, RoutedEventArgs e) => SetViewMode(WorkspaceViewMode.SplitBoth);

    private void SetViewMode(WorkspaceViewMode mode)
    {
        _currentViewMode = mode;
        var activeBrush = new SolidColorBrush(Color.FromRgb(14, 165, 233));
        var idleBrush = new SolidColorBrush(Color.FromRgb(30, 41, 59));

        BtnViewCadOnly.Background = mode == WorkspaceViewMode.CadOnly ? activeBrush : idleBrush;
        BtnViewSatOnly.Background = mode == WorkspaceViewMode.SatelliteOnly ? activeBrush : idleBrush;
        BtnViewBoth.Background = mode == WorkspaceViewMode.SplitBoth ? activeBrush : idleBrush;

        switch (mode)
        {
            case WorkspaceViewMode.CadOnly:
                ColCad.Width = new GridLength(1, GridUnitType.Star); ColMapSplitter.Width = new GridLength(0); ColSat.Width = new GridLength(0);
                CadContainer.Visibility = Visibility.Visible; MapGridSplitter.Visibility = Visibility.Collapsed; SatContainer.Visibility = Visibility.Collapsed;
                break;
            case WorkspaceViewMode.SatelliteOnly:
                ColCad.Width = new GridLength(0); ColMapSplitter.Width = new GridLength(0); ColSat.Width = new GridLength(1, GridUnitType.Star);
                CadContainer.Visibility = Visibility.Collapsed; MapGridSplitter.Visibility = Visibility.Collapsed; SatContainer.Visibility = Visibility.Visible;
                break;
            case WorkspaceViewMode.SplitBoth:
                ColCad.Width = new GridLength(1, GridUnitType.Star); ColMapSplitter.Width = new GridLength(5); ColSat.Width = new GridLength(1, GridUnitType.Star);
                CadContainer.Visibility = Visibility.Visible; MapGridSplitter.Visibility = Visibility.Visible; SatContainer.Visibility = Visibility.Visible;
                break;
        }
        CadCanvas.InvalidateCadCache();
        SatelliteMap.InvalidateVisual();
    }

    private void RebuildSatProviderCombo()
    {
        bool prev = _isInitializingUi;
        _isInitializingUi = true;
        var disabled = new HashSet<string>(_appSettings.DisabledProviders ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        CmbSatProviderToolbar.Items.Clear();
        int selIdx = 0;
        int idx = 0;
        foreach (SatelliteMapProvider p in Enum.GetValues(typeof(SatelliteMapProvider)))
        {
            if (disabled.Contains(p.ToString())) continue;
            CmbSatProviderToolbar.Items.Add(new ComboBoxItem
            {
                Content = SatelliteTileService.GetProviderDisplayName(p),
                Tag = p
            });
            if (p == _appSettings.DefaultSatelliteProvider) selIdx = idx;
            idx++;
        }
        if (CmbSatProviderToolbar.Items.Count > 0)
            CmbSatProviderToolbar.SelectedIndex = selIdx;
        _isInitializingUi = prev;
    }

    private void CmbSatProviderToolbar_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingUi) return;
        if (CmbSatProviderToolbar.SelectedItem is not ComboBoxItem cbi || cbi.Tag is not SatelliteMapProvider provider)
            return;
        SatelliteMap.Provider = provider;
        _printSettings.SatelliteProvider = provider;
        _appSettings.DefaultSatelliteProvider = provider;
        SatelliteMap.InvalidateVisual();
    }

    private void ChkSyncViewports_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        _appSettings.SyncCadAndSatellite = ChkSyncViewports.IsChecked == true;
    }

    private void CadCanvas_ViewportChanged(double utmX, double utmY, double metersPerPixel)
    {
        if (_isSyncingViewports || !_appSettings.SyncCadAndSatellite) return;
        if (double.IsNaN(utmX) || double.IsNaN(utmY) || double.IsNaN(metersPerPixel) || metersPerPixel <= 0) return;
        try
        {
            _isSyncingViewports = true;
            var geo = CoordinateConverter.UtmToLatLon(utmX, utmY, ActiveUtmZone, ActiveIsNorthern);
            if (geo.Latitude is >= -85 and <= 85 && geo.Longitude is >= -180 and <= 180)
                SatelliteMap.SetViewByCenterAndMetersPerPixel(geo.Latitude, geo.Longitude, metersPerPixel, raiseEvent: false);
        }
        catch { }
        finally { _isSyncingViewports = false; }
    }

    private void SatelliteMap_ViewportChanged(double lat, double lon, double metersPerPixel)
    {
        if (_isSyncingViewports || !_appSettings.SyncCadAndSatellite) return;
        if (double.IsNaN(lat) || double.IsNaN(lon) || double.IsNaN(metersPerPixel) || metersPerPixel <= 0) return;
        try
        {
            _isSyncingViewports = true;
            var utm = CoordinateConverter.LatLonToUtm(lat, lon, ActiveUtmZone);
            CadCanvas.SetViewByCenterAndMetersPerPixel(utm.Easting, utm.Northing, metersPerPixel, raiseEvent: false);
        }
        catch { }
        finally { _isSyncingViewports = false; }
    }

    #endregion

    #region مدیریت فایل‌های DWG و پروژه (.cadproj با ذخیره هوشمند و اتمی)

    private async void BtnOpenCad_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "انتخاب فایل نقشه اتوکد (DWG / DXF)",
            Filter = "فایل‌های نقشه اتوکد (*.dwg;*.dxf)|*.dwg;*.dxf|فایل DWG (*.dwg)|*.dwg|فایل DXF (*.dxf)|*.dxf"
        };
        if (dlg.ShowDialog() == true)
            await LoadCadFromPathAsync(dlg.FileName);
    }

    private async Task LoadCadFromPathAsync(string path, bool autoSwitchToSplit = true)
    {
        try
        {
            OverlayLoading.Visibility = Visibility.Visible;
            TxtLoadingMessage.Text = $"در حال خواندن و شاخص‌گذاری فضایی {Path.GetFileName(path)} ...";
            Mouse.OverrideCursor = Cursors.Wait;

            bool fixShx = _appSettings.FixLegacyPersianShx;
            var loadedModel = await Task.Run(() => CadFileService.LoadCadFile(path, fixShx));

            _cadModel = loadedModel;
            CadCanvas.SetCadModel(_cadModel);
            SatelliteMap.CadOverlayModel = _cadModel;
            AddToRecentProjects(path);

            TxtLoadedCadFile.Text = $"{_cadModel.FileName} ({_cadModel.TotalEntityCount:N0} المان)";
            RefreshLayerList();
            if (autoSwitchToSplit)
                SetViewMode(WorkspaceViewMode.SplitBoth);
            RecalculateAndRefresh(recalculateAllFeatures: false);

            var (cx, cy, mpp) = CadCanvas.GetViewportCenterAndMetersPerPixel();
            CadCanvas_ViewportChanged(cx, cy, mpp);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در خواندن فایل نقشه:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            OverlayLoading.Visibility = Visibility.Collapsed;
            Mouse.OverrideCursor = null;
        }
    }

    private void BtnSaveProject_Click(object sender, RoutedEventArgs e) => SaveProjectSmart(forceSaveAs: false);

    private bool SaveProjectSmart(bool forceSaveAs)
    {
        string? targetPath = _currentProjectPath;
        if (forceSaveAs || string.IsNullOrWhiteSpace(targetPath))
        {
            var dlg = new SaveFileDialog
            {
                Title = forceSaveAs ? "ذخیره پروژه با نام جدید" : "ذخیره فایل پروژه نگارستان کد",
                Filter = "فایل پروژه نگارستان کد (*.cadproj)|*.cadproj",
                FileName = string.IsNullOrWhiteSpace(_currentProjectPath) ? "SurveyProject.cadproj" : Path.GetFileName(_currentProjectPath)
            };
            if (dlg.ShowDialog() != true) return false;
            targetPath = dlg.FileName;
        }

        try
        {
            var doc = BuildCurrentProjectDocument();
            ProjectIoService.SaveProject(targetPath, doc);
            _currentProjectPath = targetPath;
            _hasUnsavedChanges = false;
            AddToRecentProjects(targetPath);
            UpdateWindowTitle();
            TxtStatusMeasure.Text = $"✓ پروژه با موفقیت و به‌صورت ایمن ذخیره شد ({DateTime.Now:HH:mm:ss})";
            return true;
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در ذخیره پروژه:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private async void BtnLoadProject_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "باز کردن فایل پروژه نگارستان کد",
            Filter = "فایل پروژه نگارستان کد (*.cadproj)|*.cadproj"
        };
        if (dlg.ShowDialog() == true)
            await LoadProjectFromPathAsync(dlg.FileName);
    }

    private async Task LoadProjectFromPathAsync(string filePath)
    {
        try
        {
            var doc = ProjectIoService.LoadProject(filePath);
            _currentProjectPath = filePath;
            AddToRecentProjects(filePath);
            _hasUnsavedChanges = false;
            UpdateWindowTitle();

            _printSettings = doc.PrintSettings ?? new PrintSettings();
            if (string.IsNullOrWhiteSpace(_printSettings.LogoPath) && !string.IsNullOrWhiteSpace(_appSettings.DefaultLogoPath))
                _printSettings.LogoPath = _appSettings.DefaultLogoPath;

            CmbUtmZone.SelectedItem = Math.Clamp(doc.UtmZone, 1, 60);
            CmbHemisphere.SelectedIndex = doc.IsNorthernHemisphere ? 0 : 1;

            _undoManager.Clear();
            _isUpdatingFeatureUi = true;
            _features.Clear();
            foreach (var f in doc.Features) _features.Add(f);
            if (_features.Count == 0)
                _features.Add(new SurveyFeature { Name = "محدوده 1", ColorHex = SurveyFeature.PickPaletteColor(0) });

            _dimensions.Clear();
            _dimensions.AddRange(doc.Dimensions ?? new List<CadDimensionItem>());
            _pins.Clear();
            _pins.AddRange(doc.Pins ?? new List<MapAnnotationPin>());
            _leaders.Clear();
            _leaders.AddRange(doc.Leaders ?? new List<CadLeaderAnnotation>());
            CadCanvas.Leaders = _leaders;
            _georeferencedOverlays.Clear();
            _georeferencedOverlays.AddRange(doc.GeoreferencedOverlays ?? new List<GeoreferencedImageOverlay>());
            SyncGeoreferencedOverlaysToCanvases();

            _isFeatureSelectionCleared = false;
            _activeFeature = _features.FirstOrDefault(f => f.Id == doc.ActiveFeatureId) ?? _features[0];
            RefreshFeatureFilter();
            LstFeatures.SelectedItem = _activeFeature;
            _isUpdatingFeatureUi = false;

            SyncActiveFeatureEditors();
            UpdateUndoRedoButtons();

            if (!string.IsNullOrWhiteSpace(doc.LinkedCadFilePath) && File.Exists(doc.LinkedCadFilePath))
                await LoadCadFromPathAsync(doc.LinkedCadFilePath, autoSwitchToSplit: false);

            var targetViewMode = doc.SavedViewMode
                ?? (_cadModel != null ? WorkspaceViewMode.SplitBoth : WorkspaceViewMode.SatelliteOnly);
            if (_cadModel == null && targetViewMode == WorkspaceViewMode.CadOnly)
                targetViewMode = WorkspaceViewMode.SatelliteOnly;
            SetViewMode(targetViewMode);

            RecalculateAndRefresh(recalculateAllFeatures: true);
            ZoomBothToAllVisible();
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در باز کردن پروژه:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    #endregion

    #region ورود، تبدیل و جابجایی نقاط

    private void BtnConvertUtmToLatLon_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseDouble(TxtUtmX.Text, out double x) || !TryParseDouble(TxtUtmY.Text, out double y))
        {
            AppDialog.Show("لطفاً مقادیر عددی معتبر برای X و Y وارد کنید.", "ورودی نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var geo = CoordinateConverter.UtmToLatLon(x, y, ActiveUtmZone, ActiveIsNorthern);
        TxtLat.Text = geo.Latitude.ToString("F7", CultureInfo.InvariantCulture);
        TxtLon.Text = geo.Longitude.ToString("F7", CultureInfo.InvariantCulture);
        TxtDmsPreview.Text = $"DMS: {CoordinateConverter.ToDmsString(geo.Latitude, true)}  |  {CoordinateConverter.ToDmsString(geo.Longitude, false)}";
    }

    private void BtnConvertLatLonToUtm_Click(object sender, RoutedEventArgs e)
    {
        if (!CoordinateConverter.TryParseGeoAngle(TxtLat.Text, out double lat) ||
            !CoordinateConverter.TryParseGeoAngle(TxtLon.Text, out double lon))
        {
            AppDialog.Show("لطفاً عرض و طول جغرافیایی معتبر وارد کنید.", "ورودی نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var utm = CoordinateConverter.LatLonToUtm(lat, lon, ActiveUtmZone);
        TxtUtmX.Text = utm.Easting.ToString($"F{CoordDecimals}", CultureInfo.InvariantCulture);
        TxtUtmY.Text = utm.Northing.ToString($"F{CoordDecimals}", CultureInfo.InvariantCulture);
        TxtDmsPreview.Text = $"DMS: {CoordinateConverter.ToDmsString(lat, true)}  |  {CoordinateConverter.ToDmsString(lon, false)}";
    }

    private void BtnGoToCoord_Click(object sender, RoutedEventArgs e)
    {
        double easting, northing, lat, lon;
        if (TryParseDouble(TxtUtmX.Text, out easting) && TryParseDouble(TxtUtmY.Text, out northing))
        {
            var geo = CoordinateConverter.UtmToLatLon(easting, northing, ActiveUtmZone, ActiveIsNorthern);
            lat = geo.Latitude; lon = geo.Longitude;
        }
        else if (CoordinateConverter.TryParseGeoAngle(TxtLat.Text, out lat) && CoordinateConverter.TryParseGeoAngle(TxtLon.Text, out lon))
        {
            var utm = CoordinateConverter.LatLonToUtm(lat, lon, ActiveUtmZone);
            easting = utm.Easting; northing = utm.Northing;
        }
        else
        {
            AppDialog.Show("ابتدا مختصات UTM یا Lat/Lon را وارد کنید.", "مختصات خالی", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SatelliteMap.SetView(lat, lon, 18.0, raiseEvent: false);
        CadCanvas.SetViewByCenterAndMetersPerPixel(easting, northing, SatelliteTileService.MetersPerPixel(lat, 18.0), raiseEvent: false);
    }

    private void BtnAddPoint_Click(object sender, RoutedEventArgs e)
    {
        double easting = 0, northing = 0, lat = 0, lon = 0;
        bool hasUtm = TryParseDouble(TxtUtmX.Text, out easting) && TryParseDouble(TxtUtmY.Text, out northing);
        bool hasGeo = CoordinateConverter.TryParseGeoAngle(TxtLat.Text, out lat) && CoordinateConverter.TryParseGeoAngle(TxtLon.Text, out lon);

        if (hasUtm) { var geo = CoordinateConverter.UtmToLatLon(easting, northing, ActiveUtmZone, ActiveIsNorthern); lat = geo.Latitude; lon = geo.Longitude; }
        else if (hasGeo) { var utm = CoordinateConverter.LatLonToUtm(lat, lon, ActiveUtmZone); easting = utm.Easting; northing = utm.Northing; }
        else { AppDialog.Show("لطفاً مختصات UTM یا Lat/Lon وارد کنید.", "ورودی ناقص", MessageBoxButton.OK, MessageBoxImage.Warning); return; }

        AddSurveyPoint(easting, northing, lat, lon, TxtPointDesc.Text.Trim());
        TxtUtmX.Clear(); TxtUtmY.Clear(); TxtLat.Clear(); TxtLon.Clear(); TxtPointDesc.Clear(); TxtDmsPreview.Text = string.Empty;
    }

    private void CadCanvas_PointClickedToAdd(double wx, double wy)
    {
        var geo = CoordinateConverter.UtmToLatLon(wx, wy, ActiveUtmZone, ActiveIsNorthern);
        AddSurveyPoint(wx, wy, geo.Latitude, geo.Longitude, "ثبت از روی نقشه CAD");
    }

    private void SatelliteMap_PointClickedToAdd(double lat, double lon)
    {
        var utm = CoordinateConverter.LatLonToUtm(lat, lon, ActiveUtmZone);
        AddSurveyPoint(utm.Easting, utm.Northing, lat, lon, "ثبت از روی نقشه ماهواره‌ای");
    }


    private void Canvas_PointSelected(int index)
    {
        if (_isFeatureSelectionCleared || _activeFeature == null) return;
        if (index < 0 || index >= _activeFeature.Points.Count) return;

        CadCanvas.SelectedPointIndex = index;
        SatelliteMap.SelectedPointIndex = index;
        LstPoints.SelectedIndex = index;
        LstPoints.ScrollIntoView(_activeFeature.Points[index]);
        CadCanvas.InvalidateVisual();
        SatelliteMap.InvalidateVisual();
        TxtStatusMeasure.Text = $"نقطه {_activeFeature.Points[index].Label} انتخاب شد (برای حذف، دکمه حذف یا کلید Delete را بزنید).";
    }

    private void Canvas_EdgeMidpointInsertRequested(int edgeIndex, double easting, double northing)
    {
        if (_isFeatureSelectionCleared || _activeFeature == null || _activeFeature.IsLocked) return;
        if (edgeIndex < 0 || edgeIndex >= _activeFeature.Points.Count) return;

        RecordUndoSnapshot();
        var geo = CoordinateConverter.UtmToLatLon(easting, northing, ActiveUtmZone, ActiveIsNorthern);
        var newPt = new SurveyPoint
        {
            Easting = Math.Round(easting, 3),
            Northing = Math.Round(northing, 3),
            Latitude = geo.Latitude,
            Longitude = geo.Longitude,
            UtmZone = ActiveUtmZone,
            IsNorthernHemisphere = ActiveIsNorthern
        };
        int insertAt = edgeIndex + 1;
        _activeFeature.Points.Insert(insertAt, newPt);
        GeometryCalculator.ReindexAndRelabel(_activeFeature.Points);
        RecalculateAndRefresh(recalculateAllFeatures: false);
        Canvas_PointSelected(insertAt);
        TxtStatusMeasure.Text = $"نقطه جدید {_activeFeature.Points[insertAt].Label} روی ضلع انتخابی درج شد (Shift+کلیک روی ضلع).";
    }

    private void CadCanvas_PointDragged(int index, double wx, double wy)
    {
        if (_isFeatureSelectionCleared || _activeFeature.IsLocked) return;
        if (index < 0 || index >= ActivePoints.Count) return;
        var pt = ActivePoints[index];
        pt.Easting = wx; pt.Northing = wy;
        var geo = CoordinateConverter.UtmToLatLon(wx, wy, pt.UtmZone, pt.IsNorthernHemisphere);
        pt.Latitude = geo.Latitude; pt.Longitude = geo.Longitude;
        SyncSelectedPointEditors(index, pt);
    }

    private void SatelliteMap_PointDragged(int index, double lat, double lon)
    {
        if (_isFeatureSelectionCleared || _activeFeature.IsLocked) return;
        if (index < 0 || index >= ActivePoints.Count) return;
        var pt = ActivePoints[index];
        pt.Latitude = lat; pt.Longitude = lon;
        var utm = CoordinateConverter.LatLonToUtm(lat, lon, pt.UtmZone);
        pt.Easting = utm.Easting; pt.Northing = utm.Northing;
        SyncSelectedPointEditors(index, pt);
    }

    private void SyncSelectedPointEditors(int index, SurveyPoint pt)
    {
        LstPoints.SelectedIndex = index;
        TxtUtmX.Text = pt.Easting.ToString($"F{CoordDecimals}", CultureInfo.InvariantCulture);
        TxtUtmY.Text = pt.Northing.ToString($"F{CoordDecimals}", CultureInfo.InvariantCulture);
        TxtLat.Text = pt.Latitude.ToString("F7", CultureInfo.InvariantCulture);
        TxtLon.Text = pt.Longitude.ToString("F7", CultureInfo.InvariantCulture);
        TxtDmsPreview.Text = $"DMS: {CoordinateConverter.ToDmsString(pt.Latitude, true)}  |  {CoordinateConverter.ToDmsString(pt.Longitude, false)}";
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void AddSurveyPoint(double easting, double northing, double lat, double lon, string desc)
    {
        if (!EnsureFeatureEditable()) return;
        RecordUndoSnapshot();
        ActivePoints.Add(new SurveyPoint
        {
            Easting = easting, Northing = northing, Latitude = lat, Longitude = lon,
            UtmZone = ActiveUtmZone, IsNorthernHemisphere = ActiveIsNorthern, Description = desc
        });
        GeometryCalculator.ReindexAndRelabel(ActivePoints);
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void LstPoints_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        var item = FindAncestor<ListViewItem>((DependencyObject)e.OriginalSource);
        _draggedPoint = item?.DataContext as SurveyPoint;
    }

    private void LstPoints_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedPoint == null) return;
        Point pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(pos.Y - _dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            DragDrop.DoDragDrop(LstPoints, _draggedPoint, DragDropEffects.Move);
            _draggedPoint = null;
        }
    }

    private void LstPoints_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(SurveyPoint))) return;
        var droppedData = (SurveyPoint)e.Data.GetData(typeof(SurveyPoint));
        var targetItem = FindAncestor<ListViewItem>((DependencyObject)e.OriginalSource);
        var targetData = targetItem?.DataContext as SurveyPoint;
        int oldIndex = ActivePoints.IndexOf(droppedData);
        int newIndex = targetData != null ? ActivePoints.IndexOf(targetData) : ActivePoints.Count - 1;
        if (oldIndex >= 0 && newIndex >= 0 && oldIndex != newIndex)
        {
            RecordUndoSnapshot();
            ActivePoints.Move(oldIndex, newIndex);
            GeometryCalculator.ReindexAndRelabel(ActivePoints);
            LstPoints.SelectedIndex = newIndex;
            RecalculateAndRefresh(recalculateAllFeatures: false);
        }
    }

    private void LstPoints_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CadCanvas.SelectedPointIndex = LstPoints.SelectedIndex;
        SatelliteMap.SelectedPointIndex = LstPoints.SelectedIndex;
        CadCanvas.InvalidateVisual();
        SatelliteMap.InvalidateVisual();
        if (LstPoints.SelectedItem is SurveyPoint p)
        {
            TxtUtmX.Text = p.Easting.ToString($"F{CoordDecimals}", CultureInfo.InvariantCulture);
            TxtUtmY.Text = p.Northing.ToString($"F{CoordDecimals}", CultureInfo.InvariantCulture);
            TxtLat.Text = p.Latitude.ToString("F7", CultureInfo.InvariantCulture);
            TxtLon.Text = p.Longitude.ToString("F7", CultureInfo.InvariantCulture);
            TxtDmsPreview.Text = $"DMS: {CoordinateConverter.ToDmsString(p.Latitude, true)}  |  {CoordinateConverter.ToDmsString(p.Longitude, false)}";
        }
    }

    private void BtnMoveUp_Click(object sender, RoutedEventArgs e)
    {
        int idx = LstPoints.SelectedIndex;
        if (idx <= 0) return;
        RecordUndoSnapshot();
        ActivePoints.Move(idx, idx - 1);
        GeometryCalculator.ReindexAndRelabel(ActivePoints);
        LstPoints.SelectedIndex = idx - 1;
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void BtnMoveDown_Click(object sender, RoutedEventArgs e)
    {
        int idx = LstPoints.SelectedIndex;
        if (idx < 0 || idx >= ActivePoints.Count - 1) return;
        RecordUndoSnapshot();
        ActivePoints.Move(idx, idx + 1);
        GeometryCalculator.ReindexAndRelabel(ActivePoints);
        LstPoints.SelectedIndex = idx + 1;
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void BtnSortClockwise_Click(object sender, RoutedEventArgs e)
    {
        if (ActivePoints.Count < 3) return;
        RecordUndoSnapshot();
        var sorted = GeometryCalculator.SortPointsRadially(ActivePoints, clockwise: true);
        ActivePoints.Clear();
        foreach (var p in sorted) ActivePoints.Add(p);
        GeometryCalculator.ReindexAndRelabel(ActivePoints);
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void BtnDeletePoint_Click(object sender, RoutedEventArgs e)
    {
        int idx = LstPoints.SelectedIndex;
        if (idx < 0 || idx >= ActivePoints.Count) return;
        RecordUndoSnapshot();
        ActivePoints.RemoveAt(idx);
        GeometryCalculator.ReindexAndRelabel(ActivePoints);
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void BtnClearPoints_Click(object sender, RoutedEventArgs e)
    {
        if (ActivePoints.Count == 0) return;
        if (AppDialog.Show($"آیا از پاک کردن تمام نقاط محدوده «{_activeFeature.Name}» مطمئن هستید؟", "تأیید", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            RecordUndoSnapshot();
            ActivePoints.Clear();
            RecalculateAndRefresh(recalculateAllFeatures: false);
        }
    }

    #endregion

    #region ایمپورت با پیش‌نمایش و اکسپورت هوشمند (تکی یا چندمحدوده‌ای)

    private void BtnImportPoints_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "ایمپورت محدوده و نقاط (با پیش‌نمایش)",
            Filter = "همه فرمت‌های پشتیبانی‌شده (*.xlsx;*.csv;*.txt;*.kml;*.kmz;*.geojson;*.shp;*.gpx;*.gsi;*.cadproj)|*.xlsx;*.csv;*.txt;*.kml;*.kmz;*.geojson;*.json;*.shp;*.gpx;*.gsi;*.cadproj|GPS / GPX (*.gpx)|*.gpx|توتال‌استیشن لایکا (*.gsi)|*.gsi|GeoJSON (*.geojson;*.json)|*.geojson;*.json|ESRI Shapefile (*.shp)|*.shp|اکسل (*.xlsx)|*.xlsx|CSV/TXT (*.csv;*.txt)|*.csv;*.txt|گوگل ارث (*.kml;*.kmz)|*.kml;*.kmz|پروژه نگارستان (*.cadproj)|*.cadproj"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var parsed = ProjectIoService.ParseImportFile(dlg.FileName, ActiveUtmZone, ActiveIsNorthern);
            if (parsed.Count == 0)
            {
                AppDialog.Show("هیچ محدوده یا نقطه معتبری در فایل یافت نشد.", "هشدار", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var preview = new ImportPreviewWindow(dlg.FileName, parsed) { Owner = this };
            if (preview.ShowDialog() != true) return;

            RecordUndoSnapshot();
            if (preview.ReplaceActiveFeature)
            {
                var first = preview.SelectedFeatures[0];
                _activeFeature.Points.Clear();
                foreach (var p in first.Points) _activeFeature.Points.Add(p);
                _activeFeature.IsClosedPolygon = first.IsClosedPolygon;
                if (!string.IsNullOrWhiteSpace(first.OwnerName)) _activeFeature.OwnerName = first.OwnerName;
                if (!string.IsNullOrWhiteSpace(first.ParcelNumber)) _activeFeature.ParcelNumber = first.ParcelNumber;
                if (!string.IsNullOrWhiteSpace(first.PhoneNumber)) _activeFeature.PhoneNumber = first.PhoneNumber;
                if (!string.IsNullOrWhiteSpace(first.LandUse)) _activeFeature.LandUse = first.LandUse;
                if (!string.IsNullOrWhiteSpace(first.Address)) _activeFeature.Address = first.Address;
                GeometryCalculator.ReindexAndRelabel(_activeFeature.Points);
            }
            else
            {
                foreach (var f in preview.SelectedFeatures)
                {
                    f.Id = Guid.NewGuid().ToString("N");
                    f.ColorHex = SurveyFeature.PickPaletteColor(_features.Count);
                    f.IsVisible = true;
                    _features.Add(f);
                    _activeFeature = f;
                }
            }

            _isFeatureSelectionCleared = false;
            RefreshFeatureFilter();
            LstFeatures.SelectedItem = _activeFeature;
            SyncActiveFeatureEditors();
            RecalculateAndRefresh(recalculateAllFeatures: true);
            ZoomBothToFeature(_activeFeature);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در ایمپورت فایل:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private List<SurveyFeature>? ResolveFeaturesForExport(string formatName)
    {
        var visible = _features.Where(f => f.IsVisible && f.Points.Count > 0).ToList();
        if (visible.Count == 0)
        {
            if (ActivePoints.Count > 0) return new List<SurveyFeature> { _activeFeature };
            AppDialog.Show("ابتدا حداقل یک محدوده دارای نقطه وارد کنید.", "نقطه‌ای وجود ندارد", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        if (visible.Count == 1) return visible;

        var defaultResult = _appSettings.DefaultExportAllVisible ? MessageBoxResult.No : MessageBoxResult.Yes;
        var ans = AppDialog.Show(
            $"در حال حاضر {visible.Count} محدوده روشن در پروژه وجود دارد.\nخروجی {formatName} چگونه ساخته شود؟\n\n• بله = فقط محدوده فعال ({_activeFeature.Name})\n• خیر = همه محدوده‌های روشن ({visible.Count} مورد)",
            $"انتخاب دامنه خروجی {formatName}", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, defaultResult);

        if (ans == MessageBoxResult.Cancel) return null;
        if (ans == MessageBoxResult.Yes)
        {
            if (_activeFeature.Points.Count == 0)
            {
                AppDialog.Show("محدوده فعال هیچ نقطه‌ای ندارد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            return new List<SurveyFeature> { _activeFeature };
        }
        return visible;
    }

    private void BtnExportExcel_Click(object sender, RoutedEventArgs e)
    {
        var list = ResolveFeaturesForExport("Excel");
        if (list == null) return;
        var dlg = new SaveFileDialog { Title = "خروجی اکسل", Filter = "فایل اکسل (*.xlsx)|*.xlsx", FileName = list.Count == 1 ? $"{list[0].Name}.xlsx" : "SurveyParcels.xlsx" };
        if (dlg.ShowDialog() == true)
        {
            SyncPrintSettingsFromAppSettings(_printSettings);
            ProjectIoService.ExportExcelFeatures(dlg.FileName, list, _printSettings, _appSettings.UseGroundMeasurements, _cadModel);
            AppDialog.Show($"گزارش رسمی اکسل ({list.Count} محدوده با فرمول‌های محاسباتی، سربرگ سازمانی و چیدمان قابل پرینت) با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var list = ResolveFeaturesForExport("CSV");
        if (list == null) return;
        var dlg = new SaveFileDialog { Title = "خروجی CSV", Filter = "فایل CSV (*.csv)|*.csv|فایل متنی (*.txt)|*.txt", FileName = list.Count == 1 ? $"{list[0].Name}.csv" : "SurveyParcels.csv" };
        if (dlg.ShowDialog() == true)
        {
            ProjectIoService.ExportCsvFeatures(dlg.FileName, list);
            AppDialog.Show($"فایل CSV ({list.Count} محدوده با مشخصات کامل) با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnExportDxf_Click(object sender, RoutedEventArgs e)
    {
        var list = ResolveFeaturesForExport("DXF");
        if (list == null) return;
        var dlg = new SaveFileDialog { Title = "خروجی اتوکد DXF", Filter = "فایل اتوکد (*.dxf)|*.dxf", FileName = list.Count == 1 ? $"{list[0].Name}.dxf" : "SurveyBoundaries.dxf" };
        if (dlg.ShowDialog() == true)
        {
            CadFileService.ExportFeaturesToDxf(dlg.FileName, list, _appSettings.UseGroundMeasurements, _dimensions, _pins);
            AppDialog.Show($"فایل DXF (شامل {list.Count} محدوده، دایمنشن‌ها و پین‌ها) با موفقیت ساخته شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnExportKml_Click(object sender, RoutedEventArgs e)
    {
        var list = ResolveFeaturesForExport("KML/KMZ");
        if (list == null) return;
        var dlg = new SaveFileDialog { Title = "خروجی گوگل‌ارث KML/KMZ", Filter = "Google Earth KMZ (*.kmz)|*.kmz|Google Earth KML (*.kml)|*.kml", FileName = list.Count == 1 ? $"{list[0].Name}.kmz" : "SurveyParcels.kmz" };
        if (dlg.ShowDialog() == true)
        {
            ProjectIoService.ExportFeaturesKmlOrKmz(dlg.FileName, list, _printSettings.ProjectTitle, _appSettings.UseGroundMeasurements, ActiveUtmZone, ActiveIsNorthern);
            AppDialog.Show($"فایل Google Earth (شامل {list.Count} محدوده با رنگ و مشخصات کامل) با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    #endregion

    #region پرینت، تنظیمات، درباره ما، ابزارها و میانبرهای کیبورد

    /// <summary>
    /// همگام‌سازی خودکار تنظیمات یکپارچه سازمانی (نام سازمان، پروانه، لوگو، فونت، فرمت لوگو و امضاکنندگان) از SettingsWindow به تمام خروجی‌ها و چاپ‌ها
    /// </summary>
    private void SyncPrintSettingsFromAppSettings(PrintSettings target)
    {
        target.EngineerOrCompany = string.IsNullOrWhiteSpace(_appSettings.DefaultOrganizationName)
            ? "شهرداری بریس"
            : _appSettings.DefaultOrganizationName.Trim();
        target.EngineerLicenseNumber = _appSettings.DefaultLicenseNumber?.Trim() ?? string.Empty;
        target.LogoPath = _appSettings.DefaultLogoPath?.Trim() ?? string.Empty;
        target.SignatureTitle1 = string.IsNullOrWhiteSpace(_appSettings.DefaultSignatureTitle1) ? "نقشه‌بردار / کارشناس فنی" : _appSettings.DefaultSignatureTitle1.Trim();
        target.SignatureName1 = _appSettings.DefaultSignatureName1?.Trim() ?? string.Empty;
        target.SignatureTitle2 = string.IsNullOrWhiteSpace(_appSettings.DefaultSignatureTitle2) ? "مسئول واحد شهرسازی" : _appSettings.DefaultSignatureTitle2.Trim();
        target.SignatureName2 = _appSettings.DefaultSignatureName2?.Trim() ?? string.Empty;
        target.SignatureTitle3 = string.IsNullOrWhiteSpace(_appSettings.DefaultSignatureTitle3) ? "شهردار / مدیر مجموعه" : _appSettings.DefaultSignatureTitle3.Trim();
        target.SignatureName3 = _appSettings.DefaultSignatureName3?.Trim() ?? string.Empty;
        target.ReportFontName = string.IsNullOrWhiteSpace(_appSettings.DefaultReportFont) ? "B Nazanin" : _appSettings.DefaultReportFont.Trim();
        target.ReportLogoWidthMm = _appSettings.DefaultReportLogoWidthMm is >= 12 and <= 45 ? _appSettings.DefaultReportLogoWidthMm : 24;
        target.ReportLogoPosition = string.IsNullOrWhiteSpace(_appSettings.DefaultReportLogoPosition) ? "Right" : _appSettings.DefaultReportLogoPosition.Trim();
        target.UseGroundArea = _appSettings.UseGroundMeasurements;
    }

    private PrintSettings BuildSyncedPrintSettings()
    {
        SyncPrintSettingsFromAppSettings(_printSettings);
        return new PrintSettings
        {
            EngineerOrCompany = _printSettings.EngineerOrCompany,
            EngineerLicenseNumber = _printSettings.EngineerLicenseNumber,
            LogoPath = _printSettings.LogoPath,
            SignatureTitle1 = _printSettings.SignatureTitle1,
            SignatureName1 = _printSettings.SignatureName1,
            SignatureTitle2 = _printSettings.SignatureTitle2,
            SignatureName2 = _printSettings.SignatureName2,
            SignatureTitle3 = _printSettings.SignatureTitle3,
            SignatureName3 = _printSettings.SignatureName3,
            ShowSignatureBlock = _printSettings.ShowSignatureBlock,
            ReportFontName = _printSettings.ReportFontName,
            ReportLogoWidthMm = _printSettings.ReportLogoWidthMm,
            ReportLogoPosition = _printSettings.ReportLogoPosition,
            UseGroundArea = _appSettings.UseGroundMeasurements,
            ShowQrCode = _printSettings.ShowQrCode,
            ShowParcelAnalysisInPrint = _printSettings.ShowParcelAnalysisInPrint,
            ProjectTitle = _printSettings.ProjectTitle,
            CustomDateShamsi = _printSettings.CustomDateShamsi,
            Notes = _printSettings.Notes
        };
    }

    private void BtnOfficialPrint_Click(object sender, RoutedEventArgs e)
    {
        _printSettings.HasCustomPlotBounds = false;
        SyncPrintSettingsFromAppSettings(_printSettings);
        _printSettings.SatelliteProvider = SatelliteMap.Provider;
        if (_cadModel == null && _printSettings.MapMode != PrintMapMode.SatelliteOnly)
            _printSettings.MapMode = PrintMapMode.SatelliteOnly;

        var win = new PrintPreviewWindow(
            _cadModel, _features.ToList(), _activeFeature.Id, _overlaps,
            _printSettings, _appSettings.UsePersianDigits,
            ActiveUtmZone, ActiveIsNorthern, SatelliteMap.CenterLat, SatelliteMap.CenterLon,
            _dimensions, _pins, _appSettings, () => SyncPrintSettingsFromAppSettings(_printSettings))
        { Owner = this };
        win.ShowDialog();
    }

    private async void BtnSettings_Click(object sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_appSettings) { Owner = this };
        if (win.ShowDialog() == true)
        {
            _isInitializingUi = true;
            ApplyPersistentSettingsToUi();
            _isInitializingUi = false;
            CadCanvas.InvalidateCadCache();
            SatelliteMap.InvalidateVisual();
            RecalculateAndRefresh(recalculateAllFeatures: false);

            if (win.StartupCadPathChanged && !string.IsNullOrWhiteSpace(_appSettings.DefaultStartupCadPath) && File.Exists(_appSettings.DefaultStartupCadPath))
                await LoadCadFromPathAsync(_appSettings.DefaultStartupCadPath);
        }
    }

    private void BtnAbout_Click(object sender, RoutedEventArgs e)
    {
        var win = new Window
        {
            Title = "درباره برنامه — نگارستان کد",
            Width = 460, Height = 370, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this,
            FlowDirection = FlowDirection.RightToLeft, FontFamily = App.PersianFontFamily,
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            Foreground = new SolidColorBrush(Color.FromRgb(248, 250, 252))
        };

        var card = new Border
        {
            Margin = new Thickness(18), Padding = new Thickness(20), CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248)), BorderThickness = new Thickness(1)
        };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock { Text = "نگارستان کد (NegarestanCAD)", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248)), HorizontalAlignment = HorizontalAlignment.Center });
        stack.Children.Add(new TextBlock { Text = "سامانه نمایش DWG، نقشه ماهواره‌ای و نقشه‌برداری UTM — نسخه 1.9.0", FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 14) });
        stack.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)), Margin = new Thickness(0, 0, 0, 12) });
        stack.Children.Add(new TextBlock { Text = "توسعه یافته توسط شهرداری بریس", FontSize = 14, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 5) });
        stack.Children.Add(new TextBlock { Text = "ایمان پرهیزکار", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(167, 243, 208)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) });
        stack.Children.Add(new TextBlock { Text = "سال 1405", FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) });

        static System.Windows.Documents.Hyperlink MakeLink(string display, string url)
        {
            var hl = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(display))
            { NavigateUri = new Uri(url), Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248)) };
            hl.RequestNavigate += (_, args) => { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true }); args.Handled = true; };
            return hl;
        }
        var linksBlock = new TextBlock { FontSize = 12, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 16) };
        linksBlock.Inlines.Add(MakeLink("www.beris.ir", "https://www.beris.ir"));
        linksBlock.Inlines.Add(new System.Windows.Documents.Run("   |   ") { Foreground = Brushes.Gray });
        linksBlock.Inlines.Add(MakeLink("imanic.ir", "https://imanic.ir"));
        stack.Children.Add(linksBlock);

        var btnClose = new Button { Content = "بستن", Width = 100, HorizontalAlignment = HorizontalAlignment.Center };
        btnClose.Click += (_, _) => win.Close();
        stack.Children.Add(btnClose);
        card.Child = stack; win.Content = card; win.ShowDialog();
    }

    private void BtnToolPan_Click(object sender, RoutedEventArgs e) => SetToolMode(CanvasToolMode.Pan);
    private void BtnToolAddPoint_Click(object sender, RoutedEventArgs e) => SetToolMode(CanvasToolMode.AddPoint);
    private void BtnToolPickPolyline_Click(object sender, RoutedEventArgs e) => SetToolMode(CanvasToolMode.PickPolyline);
    private void BtnToolRuler_Click(object sender, RoutedEventArgs e) => SetToolMode(CanvasToolMode.Ruler);
    private void BtnToolAngle_Click(object sender, RoutedEventArgs e) => SetToolMode(CanvasToolMode.AngleMeasure);
    private void BtnToolDimension_Click(object sender, RoutedEventArgs e) => SetToolMode(CanvasToolMode.Dimension);
    private void BtnToolAddPin_Click(object sender, RoutedEventArgs e) => SetToolMode(CanvasToolMode.AddPin);
    private void BtnToolLandUse_Click(object sender, RoutedEventArgs e) => SetToolMode(CanvasToolMode.LandUseInspector);

    private void SetToolMode(CanvasToolMode mode)
    {
        CadCanvas.ToolMode = mode;
        SatelliteMap.ToolMode = mode;
        CadCanvas.ClearMeasurements();
        SatelliteMap.ClearMeasurements();

        var activeBrush = new SolidColorBrush(Color.FromRgb(14, 165, 233));
        var idleBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85));

        BtnToolPan.Background = mode == CanvasToolMode.Pan ? activeBrush : idleBrush;
        BtnToolAddPoint.Background = mode == CanvasToolMode.AddPoint ? activeBrush : idleBrush;
        BtnToolPickPolyline.Background = mode == CanvasToolMode.PickPolyline ? activeBrush : idleBrush;
        BtnToolRuler.Background = mode == CanvasToolMode.Ruler ? activeBrush : idleBrush;
        BtnToolAngle.Background = mode == CanvasToolMode.AngleMeasure ? activeBrush : idleBrush;
        BtnToolDimension.Background = mode == CanvasToolMode.Dimension ? activeBrush : idleBrush;
        BtnToolAddPin.Background = mode == CanvasToolMode.AddPin ? activeBrush : idleBrush;
        UpdateLayersMenuHighlight(mode == CanvasToolMode.LandUseInspector);

        TxtActiveToolHint.Text = mode switch
        {
            CanvasToolMode.Pan => "ابزار فعال: جابجایی (Z = زوم محدوده | Home = کل نقشه | Ctrl+N = محدوده جدید | + = ثبت سریع)",
            CanvasToolMode.AddPoint => "ابزار فعال: ثبت نقطه با کلیک روی نقشه CAD یا ماهواره",
            CanvasToolMode.PickPolyline => "ابزار فعال: انتخاب قطعه از DWG — روی مرز قطعه کلیک کنید",
            CanvasToolMode.Ruler => "ابزار فعال: خط‌کش چندنقطه‌ای (دبل‌کلیک یا Esc = پاک‌سازی)",
            CanvasToolMode.AngleMeasure => "ابزار فعال: زاویه‌سنج (سه نقطه: ضلع اول، رأس، ضلع دوم)",
            CanvasToolMode.Dimension => "ابزار فعال: دایمنشن مهندسی — نقطه اول، نقطه دوم، سپس فاصله خط اندازه را کلیک کنید",
            CanvasToolMode.AddPin => "ابزار فعال: ثبت پین و یادداشت متنی — روی نقشه کلیک کنید",
            CanvasToolMode.LandUseInspector => "ابزار فعال: یافتن کاربری — روی هر قطعه/رنگ در DWG کلیک کنید تا هم‌رنگ‌ها در نقشه و راهنما هایلایت شوند",
            _ => string.Empty
        };
    }

    private void BtnZoomExtents_Click(object sender, RoutedEventArgs e)
    {
        if (_cadModel != null && _cadModel.HasGeometry) CadCanvas.ZoomToExtents();
        else if (_features.Any(f => f.IsVisible && f.Points.Count > 0)) ZoomBothToAllVisible();
        else SatelliteMap.SetView(_appSettings.DefaultMapLatitude, _appSettings.DefaultMapLongitude, _appSettings.DefaultMapZoom, raiseEvent: true);
    }

    private void BtnZoomPoints_Click(object sender, RoutedEventArgs e) => ZoomBothToFeature(_activeFeature);

    private void ZoomBothToFeature(SurveyFeature feat)
    {
        if (feat.Points.Count == 0) { ZoomBothToAllVisible(); return; }
        if (_currentViewMode == WorkspaceViewMode.SatelliteOnly) SatelliteMap.ZoomToFeature(feat, raiseEvent: true);
        else CadCanvas.ZoomToFeature(feat);
    }

    private void ZoomBothToAllVisible()
    {
        if (!_features.Any(f => f.IsVisible && f.Points.Count > 0)) { BtnZoomExtents_Click(this, new RoutedEventArgs()); return; }
        if (_currentViewMode == WorkspaceViewMode.SatelliteOnly) SatelliteMap.ZoomToAllVisibleFeatures(raiseEvent: true);
        else CadCanvas.ZoomToAllVisibleFeatures();
    }

    private void BtnToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _appSettings.IsDarkCanvas = !_appSettings.IsDarkCanvas;
        CadCanvas.IsDarkBackground = _appSettings.IsDarkCanvas;
        BtnToggleTheme.Content = _appSettings.IsDarkCanvas ? "☀️ بوم روشن" : "🌙 بوم تیره";
        CadCanvas.InvalidateCadCache();
        SettingsService.Save(_appSettings);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // میانبر سریع Ctrl+K (سازگار با کیبورد انگلیسی و فارسی)
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control &&
            (Keyboard.Modifiers & ModifierKeys.Alt) == 0 &&
            (e.Key == Key.K || e.ImeProcessedKey == Key.K || (e.Key == Key.System && e.SystemKey == Key.K)))
        {
            BtnCommandPalette_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F9)
        {
            ToggleLeftPanelCollapsed();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F11)
        {
            TogglePresentationMode();
            e.Handled = true;
            return;
        }
        bool inTextBox = Keyboard.FocusedElement is TextBox;
        if (e.Key == Key.Escape && !inTextBox)
        {
            if (CadCanvas.IsPlotWindowMode || SatelliteMap.IsPlotWindowMode)
            {
                CadCanvas.IsPlotWindowMode = false;
                SatelliteMap.IsPlotWindowMode = false;
                CadCanvas.Cursor = Cursors.Arrow;
                SatelliteMap.Cursor = Cursors.Cross;
                TxtStatusMeasure.Text = "حالت چاپ کادر دلخواه لغو شد.";
                e.Handled = true;
                return;
            }
            if (DwgTextSearchPanel.Visibility == Visibility.Visible) { CloseDwgSearchPanel(); e.Handled = true; return; }
            if (QuickCoordBar.Visibility == Visibility.Visible) { QuickCoordBar.Visibility = Visibility.Collapsed; CadCanvas.Focus(); e.Handled = true; return; }
            if (LandUseInfoBar.Visibility == Visibility.Visible) { BtnCloseLandUseHighlight_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
            if (CadCanvas.ToolMode != CanvasToolMode.Pan)
            {
                SetToolMode(CanvasToolMode.Pan);
                TxtStatusMeasure.Text = "ابزار فعلی لغو شد (حالت جابه‌جایی فعال است؛ محدوده انتخابی همچنان فعال باقی ماند).";
                e.Handled = true;
                return;
            }
            return;
        }
        var mods = Keyboard.Modifiers;

        if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (e.Key == Key.S) { SaveProjectSmart(forceSaveAs: true); e.Handled = true; return; }
            if (e.Key == Key.D9) { ToggleMiniCommandLine(); e.Handled = true; return; }
            if (e.Key == Key.Z && !inTextBox) { BtnRedo_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
        }
        else if (mods == ModifierKeys.Control)
        {
            if (e.Key == Key.O) { BtnOpenCad_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
            if (e.Key == Key.S) { SaveProjectSmart(forceSaveAs: false); e.Handled = true; return; }
            if (e.Key == Key.P) { BtnOfficialPrint_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
            if (e.Key == Key.F) { BtnToggleDwgSearch_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
            // Ctrl+K در ابتدای متد به پالت فرمان‌ها هدایت شده است
            if (e.Key == Key.N) { CreateNewFeature(focusNameBox: false); e.Handled = true; return; }
            if (e.Key == Key.Z && !inTextBox) { BtnUndo_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
            if (e.Key == Key.Y && !inTextBox) { BtnRedo_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
            if (e.Key == Key.V && !inTextBox) { BtnPasteCoords_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
        }
        else if (mods == ModifierKeys.Shift && !inTextBox)
        {
            if (e.Key == Key.Z) { BtnZoomExtents_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
        }
        else if (mods == ModifierKeys.None)
        {
            if (e.Key == Key.Escape)
            {
                if (DwgTextSearchPanel.Visibility == Visibility.Visible) { CloseDwgSearchPanel(); e.Handled = true; return; }
                if (QuickCoordBar.Visibility == Visibility.Visible) { QuickCoordBar.Visibility = Visibility.Collapsed; CadCanvas.Focus(); e.Handled = true; return; }
                if (LandUseInfoBar.Visibility == Visibility.Visible) { BtnCloseLandUseHighlight_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
                SetToolMode(CanvasToolMode.Pan);
                return;
            }
            if (e.Key == Key.F2 && !inTextBox) { BtnEditFeatureDetails_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
            if (!inTextBox)
            {
                if (e.Key == Key.Add || e.Key == Key.OemPlus) { OpenQuickCoordEntry(); e.Handled = true; return; }
                if (e.Key == Key.Z) { ZoomBothToFeature(_activeFeature); e.Handled = true; return; }
                if (e.Key == Key.Home) { BtnZoomExtents_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
                if (e.Key == Key.Delete)
                {
                    if (!string.IsNullOrEmpty(_selectedDimensionId)) { DeleteDimensionById(_selectedDimensionId); e.Handled = true; return; }
                    if (!string.IsNullOrEmpty(_selectedPinId)) { DeletePinById(_selectedPinId); e.Handled = true; return; }
                    if (LstPoints.SelectedIndex >= 0) { BtnDeletePoint_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
                }
                if (e.Key == Key.D1) { SetToolMode(CanvasToolMode.Pan); e.Handled = true; return; }
                if (e.Key == Key.D2) { SetToolMode(CanvasToolMode.AddPoint); e.Handled = true; return; }
                if (e.Key == Key.D3) { SetToolMode(CanvasToolMode.PickPolyline); e.Handled = true; return; }
                if (e.Key == Key.D4) { SetToolMode(CanvasToolMode.Ruler); e.Handled = true; return; }
                if (e.Key == Key.D5) { SetToolMode(CanvasToolMode.AngleMeasure); e.Handled = true; return; }
                if (e.Key == Key.D6) { SetToolMode(CanvasToolMode.Dimension); e.Handled = true; return; }
                if (e.Key == Key.D7) { SetToolMode(CanvasToolMode.AddPin); e.Handled = true; return; }
                if (e.Key == Key.D8) { SetToolMode(CanvasToolMode.LandUseInspector); e.Handled = true; return; }
                if (e.Key == Key.F3) { ToggleOsnapMode(); e.Handled = true; return; }
                if (e.Key == Key.F8) { ToggleOrthoMode(); e.Handled = true; return; }
                if (e.Key == Key.F10) { TogglePolarTracking(); e.Handled = true; return; }
            }
        }
    }

    private void OpenQuickCoordEntry()
    {
        if (!EnsureFeatureEditable()) return;
        string nextLabel = GeometryCalculator.IndexToAlphabetLabel(ActivePoints.Count);
        TxtQuickPointLabel.Text = $"ورود سریع نقطه {nextLabel} ({_activeFeature.Name}):";
        TxtQuickCoord.Clear();
        QuickCoordBar.Visibility = Visibility.Visible;
        TxtQuickCoord.Focus();
    }

    private void TxtQuickCoord_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;

        if (!GeometryAnalysisService.TryParseGoogleMapsOrCoords(
                TxtQuickCoord.Text, ActiveUtmZone, ActiveIsNorthern,
                out double easting, out double northing, out double lat, out double lon, out _))
        {
            AppDialog.Show("فرمت صحیح را وارد کنید (جداکننده اسپیس یا کاما)؛ مثال:\n316715.368 2781695.808\n25.135843 61.188676",
                "ورودی نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtQuickCoord.SelectAll();
            return;
        }

        AddSurveyPoint(easting, northing, lat, lon, "ورود سریع کیبورد");
        QuickCoordBar.Visibility = Visibility.Collapsed;
        CadCanvas.Focus();
    }

    private void CadCanvas_CursorWorldMoved(double wx, double wy, SnapCandidate? snap)
    {
        bool fa = _appSettings.UsePersianDigits;
        TxtStatusCoordsUtm.Text = $"UTM ({ActiveUtmZone}{(ActiveIsNorthern ? "N" : "S")}):  X = {PersianTextHelper.FormatPlainNumber(wx, CoordDecimals, fa)}   |   Y = {PersianTextHelper.FormatPlainNumber(wy, CoordDecimals, fa)}";
        try
        {
            var geo = CoordinateConverter.UtmToLatLon(wx, wy, ActiveUtmZone, ActiveIsNorthern);
            TxtStatusCoordsGeo.Text = $"Lat: {PersianTextHelper.FormatPlainNumber(geo.Latitude, 6, fa)}  |  Lon: {PersianTextHelper.FormatPlainNumber(geo.Longitude, 6, fa)}";
        }
        catch { }
        TxtStatusSnap.Text = snap.HasValue ? $"[SNAP: {snap.Value.Kind} | {snap.Value.LayerName}]" : string.Empty;
    }

    private void SatelliteMap_CursorGeoMoved(double lat, double lon)
    {
        bool fa = _appSettings.UsePersianDigits;
        TxtStatusCoordsGeo.Text = $"Lat: {PersianTextHelper.FormatPlainNumber(lat, 6, fa)}  |  Lon: {PersianTextHelper.FormatPlainNumber(lon, 6, fa)}";
        try
        {
            var utm = CoordinateConverter.LatLonToUtm(lat, lon, ActiveUtmZone);
            TxtStatusCoordsUtm.Text = $"UTM ({utm.Zone}{(utm.IsNorthern ? "N" : "S")}):  X = {PersianTextHelper.FormatPlainNumber(utm.Easting, CoordDecimals, fa)}   |   Y = {PersianTextHelper.FormatPlainNumber(utm.Northing, CoordDecimals, fa)}";
        }
        catch { }
        TxtStatusSnap.Text = "[نقشه ماهواره‌ای]";
    }

    private void RefreshLayerList()
    {
        if (_cadModel == null) { LstLayers.ItemsSource = null; return; }
        string q = TxtLayerSearch.Text?.Trim() ?? string.Empty;
        LstLayers.ItemsSource = string.IsNullOrEmpty(q)
            ? _cadModel.Layers
            : _cadModel.Layers.Where(l => l.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void TxtLayerSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshLayerList();
    private void ChkLayerVisible_Click(object sender, RoutedEventArgs e) => CadCanvas.RefreshVisibleLayers();

    private void BtnAllLayersOn_Click(object sender, RoutedEventArgs e)
    {
        if (_cadModel == null) return;
        foreach (var l in _cadModel.Layers) l.IsVisible = true;
        CadCanvas.RefreshVisibleLayers();
    }

    private void BtnAllLayersOff_Click(object sender, RoutedEventArgs e)
    {
        if (_cadModel == null) return;
        foreach (var l in _cadModel.Layers) l.IsVisible = false;
        CadCanvas.RefreshVisibleLayers();
    }

    private void CmbUtmZone_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _isInitializingUi) return;
        SatelliteMap.ActiveUtmZone = ActiveUtmZone;
        SatelliteMap.ActiveIsNorthern = ActiveIsNorthern;
        foreach (var feat in _features)
        {
            foreach (var p in feat.Points)
            {
                p.UtmZone = ActiveUtmZone; p.IsNorthernHemisphere = ActiveIsNorthern;
                var geo = CoordinateConverter.UtmToLatLon(p.Easting, p.Northing, p.UtmZone, p.IsNorthernHemisphere);
                p.Latitude = geo.Latitude; p.Longitude = geo.Longitude;
            }
        }
        RecalculateAndRefresh(recalculateAllFeatures: true);
    }

    private void SettingChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isInitializingUi) return;
        _appSettings.EnableSnap = ChkEnableSnap.IsChecked == true;
        _appSettings.ShowEdgeDistances = ChkShowDistances.IsChecked == true;
        _appSettings.ShowInteriorAngles = ChkShowAngles.IsChecked == true;
        _appSettings.UseGroundMeasurements = ChkUseGroundArea.IsChecked == true;
        _appSettings.FixLegacyPersianShx = ChkFixShx.IsChecked == true;
        _appSettings.UsePersianDigits = ChkPersianDigits.IsChecked == true;

        CadCanvas.EnableSnap = _appSettings.EnableSnap;
        CadCanvas.ShowCadUnderlay = ChkShowCadUnderlay.IsChecked == true;
        CadCanvas.ShowEdgeDistances = _appSettings.ShowEdgeDistances;
        CadCanvas.ShowInteriorAngles = _appSettings.ShowInteriorAngles;
        CadCanvas.UseGroundMeasurements = _appSettings.UseGroundMeasurements;
        CadCanvas.UsePersianDigits = _appSettings.UsePersianDigits;

        SatelliteMap.ShowEdgeDistances = _appSettings.ShowEdgeDistances;
        SatelliteMap.ShowInteriorAngles = _appSettings.ShowInteriorAngles;
        SatelliteMap.UseGroundMeasurements = _appSettings.UseGroundMeasurements;
        SatelliteMap.UsePersianDigits = _appSettings.UsePersianDigits;

        if (_cadModel != null)
        {
            foreach (var txt in _cadModel.Texts)
                txt.CleanedText = PersianTextHelper.CleanCadText(txt.RawText, _appSettings.FixLegacyPersianShx);
            CadCanvas.InvalidateCadCache();
        }
        SatelliteMap.InvalidateVisual();
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    #endregion

    private void RecalculateSingleFeature(SurveyFeature feat, bool fa)
    {
        feat.UpdateBounds();
        feat.Metrics = GeometryCalculator.CalculateMetrics(feat.Points, feat.IsClosedPolygon);
        GeometryAnalysisService.ComputeFeatureOffset(feat);

        double fArea = _appSettings.UseGroundMeasurements ? feat.Metrics.GroundAreaSqMeters : feat.Metrics.PlanarAreaSqMeters;
        double fPerim = _appSettings.UseGroundMeasurements ? feat.Metrics.GroundPerimeterMeters : feat.Metrics.PlanarPerimeterMeters;
        feat.SummaryText = feat.Points.Count == 0
            ? "0 نقطه"
            : feat.Metrics.IsPolygonClosed
                ? $"{feat.Points.Count} نقطه | {PersianTextHelper.FormatNumber(fArea, 1, fa)} m²"
                : $"{feat.Points.Count} نقطه | مسیر {PersianTextHelper.FormatNumber(fPerim, 1, fa)} m";
    }

    private void RecalculateAndRefresh(bool recalculateAllFeatures)
    {
        bool fa = _appSettings.UsePersianDigits;

        if (recalculateAllFeatures)
        {
            foreach (var feat in _features)
            {
                feat.IsActive = !_isFeatureSelectionCleared && ReferenceEquals(feat, _activeFeature);
                RecalculateSingleFeature(feat, fa);
            }
        }
        else
        {
            foreach (var feat in _features) feat.IsActive = !_isFeatureSelectionCleared && ReferenceEquals(feat, _activeFeature);
            RecalculateSingleFeature(_activeFeature, fa);
        }

        // تشخیص همپوشانی با تأخیر کوتاه (Debounce 250ms) تا ثبت سریع نقاط بدون کوچک‌ترین لگ انجام شود
        if (_appSettings.EnableAutoOverlapDetection)
        {
            _overlapDebounceTimer.Stop();
            _overlapDebounceTimer.Start();
        }
        else
        {
            _overlapDebounceTimer.Stop();
            _overlaps = new List<FeatureOverlapInfo>();
            BannerOverlapWarning.Visibility = Visibility.Collapsed;
        }

        RefreshMapAndSummaryState();
    }

    private void RunOverlapDetectionNow()
    {
        bool fa = _appSettings.UsePersianDigits;
        if (_appSettings.EnableAutoOverlapDetection)
        {
            string? onlyActiveId = _features.Count > 150 ? _activeFeature?.Id : null;
            _overlaps = GeometryAnalysisService.DetectAllOverlaps(_features, _appSettings.UseGroundMeasurements, onlyActiveId);
        }
        else
        {
            _overlaps = new List<FeatureOverlapInfo>();
        }

        if (_overlaps.Count > 0)
        {
            BannerOverlapWarning.Visibility = Visibility.Visible;
            TxtOverlapDetails.Text = string.Join("\n", _overlaps.Take(5).Select(o =>
                $"⚠️ تداخل املاک: «{o.FeatureAName}» و «{o.FeatureBName}» — {PersianTextHelper.FormatNumber(o.OverlapAreaSqMeters, 2, fa)} m²"));
        }
        else
        {
            BannerOverlapWarning.Visibility = Visibility.Collapsed;
        }

        CadCanvas.SetSurveyFeatures(_features, _isFeatureSelectionCleared ? null : _activeFeature.Id, _overlaps, _dimensions, _pins);
        SatelliteMap.SetSurveyFeatures(_features, _isFeatureSelectionCleared ? null : _activeFeature.Id, _overlaps, _dimensions, _pins);
    }

    private void RefreshMapAndSummaryState()
    {
        bool fa = _appSettings.UsePersianDigits;
        CadCanvas.SetSurveyFeatures(_features, _isFeatureSelectionCleared ? null : _activeFeature.Id, _overlaps, _dimensions, _pins);
        SatelliteMap.ActiveUtmZone = ActiveUtmZone;
        SatelliteMap.ActiveIsNorthern = ActiveIsNorthern;
        SatelliteMap.SetSurveyFeatures(_features, _isFeatureSelectionCleared ? null : _activeFeature.Id, _overlaps, _dimensions, _pins);

        BtnClearDimsPins.Visibility = (_dimensions.Count > 0 || _pins.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        BtnToolDimension.Content = _dimensions.Count > 0 ? $"↔️ دایمنشن ({_dimensions.Count})" : "↔️ دایمنشن";
        BtnToolAddPin.Content = _pins.Count > 0 ? $"📌 پین ({_pins.Count})" : "📌 پین";
        RebuildGroupFilterCombo();

        var m = _activeFeature.Metrics;
        TxtPointCount.Text = $"{(fa ? PersianTextHelper.ToPersianDigits(_activeFeature.Points.Count.ToString()) : _activeFeature.Points.Count)} نقطه";
        BannerSelfIntersect.Visibility = m.HasSelfIntersection ? Visibility.Visible : Visibility.Collapsed;

        double primaryArea = _appSettings.UseGroundMeasurements ? m.GroundAreaSqMeters : m.PlanarAreaSqMeters;
        double primaryPerim = _appSettings.UseGroundMeasurements ? m.GroundPerimeterMeters : m.PlanarPerimeterMeters;
        TxtPerimeter.Text = $"{PersianTextHelper.FormatNumber(primaryPerim, 2, fa)} m";
        TxtScaleFactorInfo.Text = $"ضریب مقیاس میانگین UTM: {PersianTextHelper.FormatPlainNumber(m.AverageScaleFactor, 6, fa)}";

        if (_activeFeature.IsClosedPolygon)
        {
            TxtPerimeterTitle.Text = "محیط کل محدوده";
            TxtGroundArea.Text = $"{PersianTextHelper.FormatNumber(primaryArea, 2, fa)} m²";
            TxtGroundHectares.Text = $"{PersianTextHelper.FormatPlainNumber(primaryArea / 10000.0, 4, fa)} هکتار";
            TxtPlanarAreaSub.Text = $"مسطح UTM: {PersianTextHelper.FormatNumber(m.PlanarAreaSqMeters, 2, fa)} m²";
        }
        else
        {
            TxtPerimeterTitle.Text = "طول کل مسیر";
            TxtGroundArea.Text = "مسیر باز";
            TxtGroundHectares.Text = $"{PersianTextHelper.FormatPlainNumber(primaryPerim / 1000.0, 3, fa)} کیلومتر";
            TxtPlanarAreaSub.Text = $"طول مسطح UTM: {PersianTextHelper.FormatNumber(m.PlanarPerimeterMeters, 2, fa)} m";
        }

        if (Math.Abs(_activeFeature.OffsetMeters) > 1e-4 && _activeFeature.OffsetPolygon.Count >= 3)
        {
            string kind = _activeFeature.OffsetMeters > 0 ? "حریم بیرونی" : "عقب‌نشینی داخلی";
            TxtOffsetSummary.Text = $"{kind} ({PersianTextHelper.FormatPlainNumber(Math.Abs(_activeFeature.OffsetMeters), 2, fa)} m) — مساحت نوار حریم/عقب‌نشینی: {PersianTextHelper.FormatNumber(_activeFeature.OffsetAreaDeltaSqMeters, 2, fa)} m²";
            TxtOffsetSummary.Foreground = new SolidColorBrush(Color.FromRgb(253, 186, 116));
        }
        else if (Math.Abs(_activeFeature.OffsetMeters) > 1e-4 && _activeFeature.Points.Count >= 3)
        {
            TxtOffsetSummary.Text = "⚠️ مقدار عقب‌نشینی داخلی از عرض ملک بزرگ‌تر است.";
            TxtOffsetSummary.Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165));
        }
        else
        {
            TxtOffsetSummary.Text = "عدد مثبت = حریم بیرونی، عدد منفی = عقب‌نشینی داخلی";
            TxtOffsetSummary.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
        }

        LstEdges.ItemsSource = null;
        LstEdges.ItemsSource = m.Edges;
    }

    private static bool TryParseDouble(string? text, out double val)
    {
        val = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string norm = PersianTextHelper.ToEnglishDigits(text.Trim()).Replace("،", ".").Replace(",", ".");
        return PersianTextHelper.TryParseFlexibleDouble(norm, out val);
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T target) return target;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    #region قابلیت‌های نسخه 1.9.0 (مدیریت نقشه‌ها، پرده مقایسه DWG، آفلاین، داشبورد، چاپ گروهی، GIS، ویرایش/درگ دایمنشن و پین)

    private void BtnManageMaps_Click(object sender, RoutedEventArgs e)
    {
        var win = new MapProvidersWindow(_appSettings) { Owner = this };
        if (win.ShowDialog() == true)
        {
            SettingsService.Save(_appSettings);
            RebuildSatProviderCombo();
            if (CmbSatProviderToolbar.SelectedItem is ComboBoxItem cbi && cbi.Tag is SatelliteMapProvider p)
            {
                SatelliteMap.Provider = p;
                _printSettings.SatelliteProvider = p;
            }
            SatelliteMap.InvalidateVisual();
            TxtStatusMeasure.Text = "✓ تنظیمات منابع نقشه ماهواره‌ای و لایه‌های سفارشی بروزرسانی شد.";
        }
    }

    private void BtnToggleSwipeOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (_cadModel == null)
        {
            AppDialog.Show("برای استفاده از پرده مقایسه DWG روی ماهواره، ابتدا یک فایل DWG یا DXF باز کنید.",
                "فایل DWG بارگذاری نشده", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _appSettings.EnableDwgSwipeOverlay = !_appSettings.EnableDwgSwipeOverlay;
        SatelliteMap.CadOverlayModel = _cadModel;
        SatelliteMap.EnableDwgSwipeOverlay = _appSettings.EnableDwgSwipeOverlay;
        SatelliteMap.DwgOverlayOpacity = _appSettings.DwgOverlayOpacity;
        UpdateSwipeOverlayButtonStyle();
        if (_appSettings.EnableDwgSwipeOverlay && _currentViewMode == WorkspaceViewMode.CadOnly)
            SetViewMode(WorkspaceViewMode.SplitBoth);
        SatelliteMap.InvalidateVisual();
        TxtStatusMeasure.Text = _appSettings.EnableDwgSwipeOverlay
            ? "🌗 پرده مقایسه DWG فعال شد — خط عمودی آبی وسط نقشه ماهواره‌ای را به چپ و راست بکشید"
            : "پرده مقایسه DWG خاموش شد.";
    }

    private void UpdateSwipeOverlayButtonStyle()
    {
        UpdateLayersMenuHighlight(CadCanvas.ToolMode == CanvasToolMode.LandUseInspector);
    }

    private void BtnOfflineDownload_Click(object sender, RoutedEventArgs e)
    {
        var (minLat, maxLat, minLon, maxLon) = SatelliteMap.GetVisibleGeoBounds();
        var win = new OfflineMapDownloadWindow(SatelliteMap.Provider, minLat, maxLat, minLon, maxLon) { Owner = this };
        win.ShowDialog();
        SatelliteMap.InvalidateVisual();
    }

    private void BtnDashboard_Click(object sender, RoutedEventArgs e)
    {
        var win = new ProjectDashboardWindow(_features.ToList(), _overlaps.Count, _appSettings.UseGroundMeasurements, _appSettings.UsePersianDigits) { Owner = this };
        win.ShowDialog();
    }

    private void BtnBatchPrint_Click(object sender, RoutedEventArgs e)
    {
        if (_features.All(f => f.Points.Count == 0))
        {
            AppDialog.Show("هیچ محدوده‌ای با نقطه ثبت‌شده برای چاپ گروهی وجود ندارد.", "چاپ گروهی", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var win = new BatchPrintWindow(
            _cadModel, _features.ToList(), _printSettings, _appSettings.UsePersianDigits,
            ActiveUtmZone, ActiveIsNorthern, _appSettings.DefaultMapLatitude, _appSettings.DefaultMapLongitude,
            _dimensions.ToList(), _pins.ToList()) { Owner = this };
        win.ShowDialog();
    }

    private void BtnExportGis_Click(object sender, RoutedEventArgs e)
    {
        var list = ResolveFeaturesForExport("GIS (GeoJSON / Shapefile)");
        if (list == null || list.Count == 0) return;

        var dlg = new SaveFileDialog
        {
            Title = "خروجی استاندارد GIS (GeoJSON یا ESRI Shapefile)",
            Filter = "GeoJSON (*.geojson)|*.geojson|ESRI Shapefile (*.shp)|*.shp",
            FileName = $"NegarestanCAD_{DateTime.Now:yyyyMMdd}.geojson"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            string ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            if (ext == ".shp")
                GisExchangeService.ExportShapefile(dlg.FileName, list, _appSettings.UseGroundMeasurements);
            else
                GisExchangeService.ExportGeoJson(dlg.FileName, list, _appSettings.UseGroundMeasurements);

            AppDialog.Show($"خروجی GIS ({list.Count} محدوده) با موفقیت ذخیره شد:\n{dlg.FileName}", "خروجی GIS", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در ساخت فایل GIS:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnDimensionOffsetDragged(string dimId, double newOffset)
    {
        var dim = _dimensions.FirstOrDefault(d => d.Id == dimId);
        if (dim == null) return;
        dim.OffsetDistance = newOffset;
        CadCanvas.InvalidateVisual();
        SatelliteMap.InvalidateVisual();
    }

    private void OnPinDragged(string pinId, double newEasting, double newNorthing)
    {
        var pin = _pins.FirstOrDefault(p => p.Id == pinId);
        if (pin == null) return;
        var geo = CoordinateConverter.UtmToLatLon(newEasting, newNorthing, ActiveUtmZone, ActiveIsNorthern);
        pin.Easting = newEasting;
        pin.Northing = newNorthing;
        pin.Latitude = geo.Latitude;
        pin.Longitude = geo.Longitude;
        CadCanvas.InvalidateVisual();
        SatelliteMap.InvalidateVisual();
    }

    private void EditPinById(string pinId)
    {
        var pin = _pins.FirstOrDefault(p => p.Id == pinId);
        if (pin == null) return;

        var dlg = new Window
        {
            Title = "ویرایش پین / یادداشت نقشه",
            Width = 360, Height = 225, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this,
            FlowDirection = FlowDirection.RightToLeft, FontFamily = App.PersianFontFamily,
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            Foreground = new SolidColorBrush(Color.FromRgb(248, 250, 252))
        };
        var sp = new StackPanel { Margin = new Thickness(14) };
        sp.Children.Add(new TextBlock { Text = "عنوان پین:", FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
        var tbTitle = new TextBox { Text = pin.Title, Margin = new Thickness(0, 0, 0, 8) };
        sp.Children.Add(tbTitle);
        sp.Children.Add(new TextBlock { Text = "یادداشت:", FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
        var tbNote = new TextBox { Text = pin.Note, Margin = new Thickness(0, 0, 0, 12) };
        sp.Children.Add(tbNote);
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var btnOk = new Button { Content = "ذخیره", Width = 85, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var btnCancel = new Button { Content = "انصراف", Width = 75, IsCancel = true };
        btnOk.Click += (_, _) => { dlg.DialogResult = true; dlg.Close(); };
        btnRow.Children.Add(btnOk); btnRow.Children.Add(btnCancel);
        sp.Children.Add(btnRow);
        dlg.Content = sp;
        tbTitle.SelectAll(); tbTitle.Focus();

        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(tbTitle.Text))
        {
            RecordUndoSnapshot();
            pin.Title = tbTitle.Text.Trim();
            pin.Note = tbNote.Text.Trim();
            RefreshMapAndSummaryState();
        }
    }

    #endregion

}
