using System.Windows;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class MainWindow
{
    private readonly Stack<Helmert2DParams> _appliedCadCalibrations = new();
    private ThematicColorMode _thematicMode = ThematicColorMode.DefaultManual;
    private readonly Dictionary<string, string> _savedManualFeatureColors = new(StringComparer.Ordinal);
    private bool _isPresentationMode;
    private GridLength _prePresentRightWidth = new(415);
    private GridLength _prePresentLeftWidth = new(255);
    private bool _prePresentLeftCollapsed;

    private void OpenV19SmartTools(int initialTabIndex)
    {
        if (!EnsureFeatureEditable()) return;

        (double MinX, double MinY, double MaxX, double MaxY)? cadBounds = null;
        if (_cadModel != null && _cadModel.HasGeometry && CadCanvas.ActualWidth > 10 && CadCanvas.ActualHeight > 10)
        {
            var p1 = CadCanvas.ScreenToWorld(new Point(0, 0));
            var p2 = CadCanvas.ScreenToWorld(new Point(CadCanvas.ActualWidth, CadCanvas.ActualHeight));
            cadBounds = (Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y), Math.Max(p1.X, p2.X), Math.Max(p1.Y, p2.Y));
        }

        var win = new V19SmartToolsWindow(
            _activeFeature,
            _features,
            _cadModel,
            _appSettings.UseGroundMeasurements,
            ActiveUtmZone,
            ActiveIsNorthern,
            initialTabIndex,
            cadBounds,
            onApplyCalibration: ApplyDwgCalibrationFromV19,
            onRevertCalibration: RevertDwgCalibrationFromV19)
        { Owner = this };

        win.ShowDialog();

        bool needsRefresh = false;
        if (win.ExtractedBlockFeatures.Count > 0)
        {
            RecordUndoSnapshot();
            foreach (var f in win.ExtractedBlockFeatures)
                _features.Add(f);
            SetActiveFeature(win.ExtractedBlockFeatures[^1], refreshFilter: true, recalculate: false);
            needsRefresh = true;
            TxtStatusMeasure.Text = $"✓ تعداد {win.ExtractedBlockFeatures.Count} پلاک از بلوک DWG استخراج و به پروژه اضافه شد.";
        }

        if (win.RestoredVersionPoints != null && win.RestoredVersionPoints.Count > 0)
        {
            RecordUndoSnapshot();
            _activeFeature.Points.Clear();
            foreach (var p in win.RestoredVersionPoints)
                _activeFeature.Points.Add(p);
            GeometryCalculator.ReindexAndRelabel(_activeFeature.Points);
            needsRefresh = true;
            TxtStatusMeasure.Text = $"↩ نسخه انتخاب‌شده از تاریخچه روی «{_activeFeature.Name}» بازیابی شد.";
        }

        if (win.FeatureNotesUpdated || win.VersionsModified)
        {
            MarkDirty();
            needsRefresh = true;
        }

        if (needsRefresh)
        {
            SyncActiveFeatureEditors();
            RecalculateAndRefresh(recalculateAllFeatures: true);
        }
    }

    private void ApplyDwgCalibrationFromV19(Helmert2DParams p)
    {
        if (_cadModel == null) return;
        V19EngineeringService.ApplyTransformToCadModel(_cadModel, p);
        _appliedCadCalibrations.Push(p);
        SatelliteMap.CadOverlayModel = _cadModel;
        CadCanvas.InvalidateVisual();
        SatelliteMap.InvalidateVisual();
        TxtStatusMeasure.Text = $"✓ کالیبراسیون DWG اعمال شد (ΔX={p.ShiftX:+0.00;-0.00}م | ΔY={p.ShiftY:+0.00;-0.00}م | چرخش={p.RotationDegrees:0.00}°)";
    }

    private void RevertDwgCalibrationFromV19()
    {
        if (_cadModel == null || _appliedCadCalibrations.Count == 0) return;
        while (_appliedCadCalibrations.Count > 0)
        {
            var inv = V19EngineeringService.InvertHelmert2D(_appliedCadCalibrations.Pop());
            V19EngineeringService.ApplyTransformToCadModel(_cadModel, inv);
        }
        SatelliteMap.CadOverlayModel = _cadModel;
        CadCanvas.InvalidateVisual();
        SatelliteMap.InvalidateVisual();
        TxtStatusMeasure.Text = "↩ نقشه DWG به مختصات اولیه بازگردانده شد.";
    }

    private void SetThematicColorMode(ThematicColorMode mode)
    {
        if (mode == _thematicMode) return;

        if (_thematicMode == ThematicColorMode.DefaultManual && mode != ThematicColorMode.DefaultManual)
        {
            _savedManualFeatureColors.Clear();
            foreach (var f in _features)
                _savedManualFeatureColors[f.Id] = f.ColorHex;
        }

        _thematicMode = mode;

        if (mode == ThematicColorMode.DefaultManual)
        {
            foreach (var f in _features)
            {
                if (_savedManualFeatureColors.TryGetValue(f.Id, out string? orig))
                    f.ColorHex = orig;
            }
            if (ThematicLegendBar != null) ThematicLegendBar.Visibility = Visibility.Collapsed;
            TxtStatusMeasure.Text = "🎨 رنگ‌بندی محدوده‌ها به حالت عادی (دستی) بازگشت.";
        }
        else
        {
            foreach (var f in _features)
            {
                if (!_savedManualFeatureColors.ContainsKey(f.Id))
                    _savedManualFeatureColors[f.Id] = f.ColorHex;
                f.ColorHex = V19EngineeringService.GetThematicColor(f, mode);
            }
            if (ThematicLegendBar != null && TxtThematicLegend != null)
            {
                TxtThematicLegend.Text = mode == ThematicColorMode.ByLandUse
                    ? "🎨 نقشه موضوعی کاربری: 🟡 مسکونی | 🔴 تجاری/مختلط | 🟢 فضای سبز | 🔵 آموزشی/اداری | 🟣 صنعتی | ⚪ معبر"
                    : "🎨 نقشه موضوعی وضعیت پرونده: 🟢 تأیید/صادرشده | 🔴 معارض/تداخل | 🟠 در انتظار بازدید | 🔵 در دست بررسی";
                ThematicLegendBar.Visibility = Visibility.Visible;
            }
            TxtStatusMeasure.Text = mode == ThematicColorMode.ByLandUse
                ? "🎨 رنگ‌بندی موضوعی بر اساس «کاربری» فعال شد."
                : "🎨 رنگ‌بندی موضوعی بر اساس «وضعیت پرونده» فعال شد.";
        }

        SyncActiveFeatureEditors();
        RecalculateAndRefresh(recalculateAllFeatures: false);
    }

    private void BtnCloseThematicLegend_Click(object sender, RoutedEventArgs e)
        => SetThematicColorMode(ThematicColorMode.DefaultManual);

    private void TogglePresentationMode()
    {
        _isPresentationMode = !_isPresentationMode;

        if (_isPresentationMode)
        {
            _prePresentRightWidth = ColRightPanel.Width;
            _prePresentLeftWidth = ColLeftPanel.Width;
            _prePresentLeftCollapsed = _isLeftPanelCollapsed;

            TopToolbarBorder.Visibility = Visibility.Collapsed;
            BottomStatusBorder.Visibility = Visibility.Collapsed;
            ColRightPanel.MinWidth = 0;
            ColRightPanel.Width = new GridLength(0);
            ColRightSplitter.Width = new GridLength(0);
            ColLeftPanel.MinWidth = 0;
            ColLeftPanel.Width = new GridLength(0);
            ColLeftSplitter.Width = new GridLength(0);
            BtnExitPresentationMode.Visibility = Visibility.Visible;
        }
        else
        {
            TopToolbarBorder.Visibility = Visibility.Visible;
            BottomStatusBorder.Visibility = Visibility.Visible;
            ColRightPanel.MinWidth = 355;
            ColRightPanel.Width = _prePresentRightWidth.Value > 100 ? _prePresentRightWidth : new GridLength(415);
            ColRightSplitter.Width = new GridLength(4);
            if (!_prePresentLeftCollapsed)
            {
                ColLeftPanel.MinWidth = 205;
                ColLeftPanel.Width = _prePresentLeftWidth.Value > 100 ? _prePresentLeftWidth : new GridLength(255);
                ColLeftSplitter.Width = new GridLength(4);
            }
            BtnExitPresentationMode.Visibility = Visibility.Collapsed;
        }
    }

    private void BtnExitPresentationMode_Click(object sender, RoutedEventArgs e)
    {
        if (_isPresentationMode) TogglePresentationMode();
    }

    /// <summary>
    /// ذخیره خودکار نسخه پشتیبان در تاریخچه تغییرات ملک (Parcel Timeline) پیش از عملیات‌های هندسی
    /// </summary>
    private void AutoSnapshotFeature(SurveyFeature? feature, string reason)
    {
        if (!_appSettings.AutoSaveVersionOnEdit || feature == null || feature.Points.Count < 2)
            return;

        feature.VersionHistory ??= new List<ParcelVersionSnapshot>();
        double area = _appSettings.UseGroundMeasurements ? feature.Metrics.GroundAreaSqMeters : feature.Metrics.PlanarAreaSqMeters;
        feature.VersionHistory.Insert(0, new ParcelVersionSnapshot
        {
            TimestampShamsi = $"{PersianTextHelper.GetTodayShamsi(_appSettings.UsePersianDigits)} {DateTime.Now:HH:mm}",
            Label = $"خودکار — {reason}",
            AreaSqMeters = Math.Round(area, 2),
            PointCount = feature.Points.Count,
            Points = feature.Points.Select(p => new SurveyPoint
            {
                OrderIndex = p.OrderIndex,
                Label = p.Label,
                Easting = p.Easting,
                Northing = p.Northing,
                Latitude = p.Latitude,
                Longitude = p.Longitude,
                UtmZone = p.UtmZone,
                IsNorthernHemisphere = p.IsNorthernHemisphere
            }).ToList()
        });

        if (feature.VersionHistory.Count > 25)
            feature.VersionHistory.RemoveRange(25, feature.VersionHistory.Count - 25);
    }

    private void BtnLegalBoundaries_Click(object sender, RoutedEventArgs e) => OpenV19SmartTools(0);
    private void BtnDeedCompare_Click(object sender, RoutedEventArgs e) => OpenV19SmartTools(1);
    private void BtnRoadStationing_Click(object sender, RoutedEventArgs e) => OpenV19SmartTools(2);
    private void BtnDwgCalibrationAndBlock_Click(object sender, RoutedEventArgs e) => OpenV19SmartTools(3);
    private void BtnParcelTimeline_Click(object sender, RoutedEventArgs e) => OpenV19SmartTools(4);
    private void BtnQrAndShahryar_Click(object sender, RoutedEventArgs e) => OpenV19SmartTools(5);

    private void OpenV19ProTools(int initialTabIndex)
    {
        var win = new V19ProToolsWindow(
            _activeFeature,
            _features,
            _printSettings,
            _appSettings.UseGroundMeasurements,
            _appSettings.UsePersianDigits,
            ActiveUtmZone,
            ActiveIsNorthern,
            initialTabIndex,
            onVisualDiffRequested: (pts, lbl) =>
            {
                CadCanvas.SetDiffGhostPolygon(pts, lbl);
                TxtStatusMeasure.Text = pts != null
                    ? $"🕒 نمایش خط‌چین مقایسه تاریخچه فعال شد: {lbl}"
                    : "نمایش خط‌چین مقایسه تاریخچه غیرفعال شد.";
            })
        { Owner = this };

        win.ShowDialog();

        if (!string.IsNullOrWhiteSpace(win.ProjectPathToOpen))
        {
            _ = LoadProjectFromPathAsync(win.ProjectPathToOpen);
            return;
        }

        bool changed = false;
        if (win.UpdatedActivePoints != null && win.UpdatedActivePoints.Count >= 2 && EnsureFeatureEditable())
        {
            RecordUndoSnapshot();
            _activeFeature.Points.Clear();
            foreach (var p in win.UpdatedActivePoints)
                _activeFeature.Points.Add(p);
            changed = true;
        }

        if (win.AddedFeatures.Count > 0)
        {
            RecordUndoSnapshot();
            foreach (var f in win.AddedFeatures)
                _features.Add(f);
            SetActiveFeature(win.AddedFeatures[^1], refreshFilter: true, recalculate: false);
            changed = true;
        }

        if (win.ActiveNotesUpdated)
        {
            MarkDirty();
            changed = true;
        }

        if (changed)
        {
            SyncActiveFeatureEditors();
            RecalculateAndRefresh(recalculateAllFeatures: true);
        }
    }

    private async void BtnCompareSecondDwg_Click()
    {
        if (CadCanvas.HasComparisonCadModel)
        {
            var clearAns = AppDialog.Show("نقشه DWG دوم جهت مقایسه روی صفحه فعال است.\nآیا می‌خواهید آن را پاک کنید یا نقشه جدیدی جایگزین نمایید؟\n\n(بله = پاک کردن مقایسه | خیر = انتخاب فایل جدید)",
                "مقایسه دو نقشه DWG", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (clearAns == MessageBoxResult.Cancel) return;
            if (clearAns == MessageBoxResult.Yes)
            {
                CadCanvas.SetComparisonCadModel(null);
                TxtStatusMeasure.Text = "لایه مقایسه DWG دوم پاک شد.";
                return;
            }
        }

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "انتخاب نقشه DWG/DXF دوم جهت مقایسه روی نقشه فعلی",
            Filter = "فایل‌های اتوکد (*.dwg;*.dxf)|*.dwg;*.dxf"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            TxtStatusMeasure.Text = "در حال بارگذاری نقشه DWG دوم جهت مقایسه...";
            var model = await Task.Run(() => CadFileService.LoadCadFile(dlg.FileName));
            CadCanvas.SetComparisonCadModel(model);
            TxtStatusMeasure.Text = $"✓ مقایسه DWG فعال شد (خطوط نارنجی): {System.IO.Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در باز کردن نقشه دوم:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
