using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NegarestanCAD.Controls;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class MainWindow
{
    private readonly List<CadLeaderAnnotation> _leaders = new();

    private void InitV18StartupFeatures()
    {
        CadCanvas.BoundaryPickClicked += OnBoundaryPickClicked;
        CadCanvas.LayerQuickActionRequested += OnLayerQuickActionRequested;
        CadCanvas.LeaderCreated += OnLeaderCreated;
        CadCanvas.SmartContextMenuRequested += (wx, wy, hitVert, hitLayer) => ShowSmartCanvasContextMenu(CadCanvas, wx, wy, hitVert, hitLayer);
        SatelliteMap.SmartContextMenuRequested += (wx, wy, hitVert) => ShowSmartCanvasContextMenu(SatelliteMap, wx, wy, hitVert, null);

        CadCanvas.EnableOrtho = _appSettings.EnableOrtho;
        CadCanvas.EnablePolarTracking = _appSettings.EnablePolarTracking;
        CadCanvas.Leaders = _leaders;
        MiniCommandBar.Visibility = _appSettings.ShowCommandLine ? Visibility.Visible : Visibility.Collapsed;
        UpdateV18ToggleButtons();
    }

    private void UpdateV18ToggleButtons()
    {
        if (BtnToggleOsnap != null)
            BtnToggleOsnap.Background = CadCanvas.EnableSnap ? new SolidColorBrush(Color.FromRgb(14, 116, 144)) : new SolidColorBrush(Color.FromRgb(30, 41, 59));
        if (BtnToggleOrtho != null)
            BtnToggleOrtho.Background = CadCanvas.EnableOrtho ? new SolidColorBrush(Color.FromRgb(21, 128, 61)) : new SolidColorBrush(Color.FromRgb(30, 41, 59));
        if (BtnTogglePolar != null)
            BtnTogglePolar.Background = CadCanvas.EnablePolarTracking ? new SolidColorBrush(Color.FromRgb(180, 83, 9)) : new SolidColorBrush(Color.FromRgb(30, 41, 59));
    }

    #region منوی راست‌کلیک هوشمند و پویا (Smart Context-Aware Right-Click Menu)

    private void ShowSmartCanvasContextMenu(FrameworkElement targetControl, double worldX, double worldY, int hitVertexIdx, string? hitDwgLayer)
    {
        var menu = new ContextMenu
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = App.PersianFontFamily,
            PlacementTarget = targetControl,
            Style = Application.Current.TryFindResource("ModernContextMenuStyle") as Style
        };
        MenuItem MakeSectionTitle(string title) => new MenuItem { Header = title, IsEnabled = false };

        bool hasActiveParcel = !_isFeatureSelectionCleared && _activeFeature != null && _activeFeature.Points.Count >= 3;
        string jamHere = JamDeedPlacementService.BuildJamCode(worldX, worldY, ActiveUtmZone);

        // --- بخش ۱: پیشنهادهای هوشمند بر اساس نقطه کلیک‌شده و وضعیت فعلی پروژه ---
        if (hitVertexIdx >= 0 && _activeFeature != null && hitVertexIdx < _activeFeature.Points.Count)
        {
            var pt = _activeFeature.Points[hitVertexIdx];
            menu.Items.Add(MakeDropdownItem($"🗑️ حذف گوشه {pt.Label} از محدوده فعال", () =>
            {
                if (_activeFeature == null || hitVertexIdx >= _activeFeature.Points.Count) return;
                RecordUndoSnapshot();
                _activeFeature.Points.RemoveAt(hitVertexIdx);
                for (int ri = 0; ri < _activeFeature.Points.Count; ri++) _activeFeature.Points[ri].Label = GeometryCalculator.IndexToAlphabetLabel(ri);
                RecalculateAndRefresh(recalculateAllFeatures: false);
            }));
            menu.Items.Add(MakeDropdownItem($"📋 کپی مختصات UTM و کد جام گوشه {pt.Label}", () =>
            {
                string jamPt = JamDeedPlacementService.BuildJamCode(pt.Easting, pt.Northing, pt.UtmZone);
                AppDialog.TryCopyToClipboard($"X={pt.Easting:F3}, Y={pt.Northing:F3} | JAM={jamPt}");
                TxtStatusMeasure.Text = $"✓ مختصات و کد جام گوشه {pt.Label} کپی شد.";
            }));
            menu.Items.Add(new Separator());
        }

        if (!string.IsNullOrWhiteSpace(hitDwgLayer))
        {
            menu.Items.Add(MakeSectionTitle($"پیشنهاد هوشمند — لایه «{hitDwgLayer}»"));
            menu.Items.Add(MakeDropdownItem($"✨ استخراج خودکار مرز قطعه در این نقطه (BO)", () => OnBoundaryPickClicked(worldX, worldY)));
            menu.Items.Add(MakeDropdownItem($"👁️‍🗨️ خاموش کردن لایه «{hitDwgLayer}» (LAYOFF)", () => OnLayerQuickActionRequested(hitDwgLayer, false)));
            menu.Items.Add(MakeDropdownItem($"🎯 ایزوله کردن فقط لایه «{hitDwgLayer}» (LAYISO)", () => OnLayerQuickActionRequested(hitDwgLayer, true)));
            menu.Items.Add(new Separator());
        }

        if (hasActiveParcel && _activeFeature != null)
        {
            menu.Items.Add(MakeSectionTitle($"ابزارهای محدوده فعال ({_activeFeature.EffectiveOwnerName})"));
            menu.Items.Add(MakeDropdownItem($"🚧 بررسی تداخل با معبر و اصلاحی ({_activeFeature.EffectiveOwnerName})", () => BtnStreetEncroachment_Click(this, new RoutedEventArgs())));
            menu.Items.Add(MakeDropdownItem("⚠️ بررسی معارض و همپوشانی با سایر املاک", () => OpenAdvancedToolsWindow(0)));
            menu.Items.Add(MakeDropdownItem("🏢 تحلیل بَرِ معبر و ترسیم پاکات ساختمانی مجاز", () => OpenAdvancedToolsWindow(1)));
            menu.Items.Add(MakeDropdownItem("📐 ابزارهای اتوکد (تجمیع، تفریق، چرخش، تنظیم مساحت)", () => OpenAdvancedToolsWindow(2)));
            menu.Items.Add(MakeDropdownItem("📄 خروجی شیت استاندارد DXF (شمیم + جدول UTM)", () => BtnExportShamimDxf_Click(this, new RoutedEventArgs())));
            menu.Items.Add(MakeDropdownItem("📝 فرم Word پاسخ استعلام کاربری و وضعیت تعریض", () => BtnExportLandUseInquiry_Click(this, new RoutedEventArgs())));
            menu.Items.Add(MakeDropdownItem("📜 حدود اربعه رسمی، عرض گذر و تطبیق سند", () => BtnLegalBoundaries_Click(this, new RoutedEventArgs())));
            menu.Items.Add(MakeDropdownItem("📱 QR بازدید میدانی و بسته شهریار", () => BtnQrAndShahryar_Click(this, new RoutedEventArgs())));
            menu.Items.Add(new Separator());
        }

        // --- بخش ۲: ابزارهای دسترسی سریع ثابت ---
        menu.Items.Add(MakeSectionTitle("ابزارهای سریع و تنظیمات ترسیم"));
        menu.Items.Add(MakeDropdownItem("📜 جانمایی سند تک‌برگ در این نقطه (کد جام / ۴ و ۵ ضلعی)", () => OpenSingleLeafDeedWindow(worldX, worldY)));
        menu.Items.Add(MakeDropdownItem("📏 اندازه‌گیری سریع فاصله (DI)", () => SetToolMode(CanvasToolMode.Ruler)));
        menu.Items.Add(MakeDropdownItem("📐 مساحت‌سنجی سریع موقت (AA)", () => SetToolMode(CanvasToolMode.AreaMeasure)));
        menu.Items.Add(MakeDropdownItem("💬 افزودن یادداشت و فلش راهنما (Leader)", () => SetToolMode(CanvasToolMode.AddLeader)));
        menu.Items.Add(MakeDropdownItem($"📋 کپی مختصات و کد جام این نقطه ({worldX:F1}, {worldY:F1})", () =>
        {
            AppDialog.TryCopyToClipboard($"X={worldX:F3}, Y={worldY:F3} | Zone={ActiveUtmZone}N | JAM={jamHere}");
            TxtStatusMeasure.Text = $"✓ مختصات و کد جام ({jamHere}) در کلیپ‌بورد کپی شد.";
        }));
        menu.Items.Add(new Separator());

        menu.Items.Add(MakeDropdownItem("🧲 چسبندگی مغناطیسی OSNAP (F3)", ToggleOsnapMode, CadCanvas.EnableSnap));
        menu.Items.Add(MakeDropdownItem("📐 قفل عمود Ortho (F8)", ToggleOrthoMode, CadCanvas.EnableOrtho));
        menu.Items.Add(MakeDropdownItem("🧭 خطوط راهنمای زاویه‌ای Polar (F10)", TogglePolarTracking, CadCanvas.EnablePolarTracking));
        if (_cadModel != null)
            menu.Items.Add(MakeDropdownItem("👁️ نمایش همه لایه‌های DWG (LAYON)", () => BtnLayerAllOn_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MakeDropdownItem("🔍 زوم کل نقشه (Home)", () => CadCanvas.ZoomToExtents()));

        menu.IsOpen = true;
    }

    #endregion

    #region جانمایی سند تک‌برگ (کد جام) و پنجره ابزارهای تحلیلی/هندسی

    private void BtnSingleLeafDeed_Click(object sender, RoutedEventArgs e)
    {
        double? initX = _activeFeature?.Points.Count > 0 ? _activeFeature.Metrics.CentroidX : null;
        double? initY = _activeFeature?.Points.Count > 0 ? _activeFeature.Metrics.CentroidY : null;
        OpenSingleLeafDeedWindow(initX, initY);
    }

    private void OpenSingleLeafDeedWindow(double? initialX, double? initialY)
    {
        var win = new SingleLeafDeedWindow(_cadModel, ActiveUtmZone, ActiveIsNorthern, initialX, initialY) { Owner = this };
        if (win.ShowDialog() != true || win.ResultPolygon == null || win.ResultPolygon.Count < 3)
            return;

        CreateFeatureFromWorldPolygon(
            win.ResultPolygon,
            win.ResultOwnerName,
            SurveyFeature.PickPaletteColor(_features.Count),
            parcelNumber: win.ResultParcelNumber,
            notes: win.ResultNote,
            utmZoneOverride: win.ResultUtmZone);
    }

    private void BtnOverlapDetector_Click(object sender, RoutedEventArgs e) => OpenAdvancedToolsWindow(0);
    private void BtnFrontageAndFootprint_Click(object sender, RoutedEventArgs e) => OpenAdvancedToolsWindow(1);
    private void BtnCadTransformTools_Click(object sender, RoutedEventArgs e) => OpenAdvancedToolsWindow(2);

    private void OpenAdvancedToolsWindow(int initialTabIndex)
    {
        if (_isFeatureSelectionCleared || _activeFeature == null || !_activeFeature.IsClosedPolygon || _activeFeature.Points.Count < 3)
        {
            AppDialog.Show("ابتدا یک محدوده بسته (حداقل ۳ نقطه) را انتخاب کنید.", "انتخاب محدوده", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var win = new ParcelOverlapAndFootprintWindow(_activeFeature, _features, _cadModel, initialTabIndex) { Owner = this };
        if (win.ShowDialog() != true) return;

        if (win.HighlightOverlapPolygons != null)
        {
            CadCanvas.CustomOverlapHighlights = win.HighlightOverlapPolygons;
            CadCanvas.InvalidateVisual();
            TxtStatusMeasure.Text = $"🔴 {win.HighlightOverlapPolygons.Count} محدوده تداخل/معارض با هاشور قرمز روی نقشه نمایش داده شد.";
        }

        if (win.NewFeaturePolygonToAdd != null && win.NewFeaturePolygonToAdd.Count >= 3)
        {
            CreateFeatureFromWorldPolygon(
                win.NewFeaturePolygonToAdd,
                win.NewFeatureNameToAdd ?? "محدوده جدید",
                win.NewFeatureColorToAdd ?? SurveyFeature.PickPaletteColor(_features.Count));
        }

        if (win.ReplaceActivePoints != null && win.ReplaceActivePoints.Count >= 3 && _activeFeature != null)
        {
            RecordUndoSnapshot();
            _activeFeature.Points.Clear();
            int zone = ActiveUtmZone;
            bool north = ActiveIsNorthern;
            for (int i = 0; i < win.ReplaceActivePoints.Count; i++)
            {
                var wp = win.ReplaceActivePoints[i];
                var (lat, lon) = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, zone, north);
                _activeFeature.Points.Add(new SurveyPoint
                {
                    Label = GeometryCalculator.IndexToAlphabetLabel(i),
                    Easting = wp.X,
                    Northing = wp.Y,
                    Latitude = lat,
                    Longitude = lon,
                    UtmZone = zone,
                    IsNorthernHemisphere = north
                });
            }
            RecalculateAndRefresh(recalculateAllFeatures: true);
            TxtStatusMeasure.Text = "✓ تغییرات هندسی با موفقیت روی محدوده فعال اعمال شد (با Ctrl+Z قابل بازگشت است).";
        }
    }

    private void CreateFeatureFromWorldPolygon(
        IReadOnlyList<WorldPoint> polygon,
        string name,
        string colorHex,
        string? parcelNumber = null,
        string? notes = null,
        int? utmZoneOverride = null)
    {
        RecordUndoSnapshot();
        int zone = utmZoneOverride ?? ActiveUtmZone;
        bool north = ActiveIsNorthern;

        var feat = new SurveyFeature
        {
            Name = name,
            OwnerName = name,
            ParcelNumber = parcelNumber ?? string.Empty,
            Notes = notes ?? string.Empty,
            ColorHex = colorHex,
            IsVisible = true,
            IsClosedPolygon = true
        };

        for (int i = 0; i < polygon.Count; i++)
        {
            var wp = polygon[i];
            var (lat, lon) = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, zone, north);
            feat.Points.Add(new SurveyPoint
            {
                Label = GeometryCalculator.IndexToAlphabetLabel(i),
                Easting = Math.Round(wp.X, 3),
                Northing = Math.Round(wp.Y, 3),
                Latitude = lat,
                Longitude = lon,
                UtmZone = zone,
                IsNorthernHemisphere = north
            });
        }

        _features.Add(feat);
        _activeFeature = feat;
        _isFeatureSelectionCleared = false;
        RefreshFeatureFilter();
        _isUpdatingFeatureUi = true;
        LstFeatures.SelectedItem = feat;
        _isUpdatingFeatureUi = false;
        SyncActiveFeatureEditors();
        RecalculateAndRefresh(recalculateAllFeatures: true);
        CadCanvas.ZoomToFeature(feat);
        SyncSatelliteToFeature(feat);
    }

    private void SyncSatelliteToFeature(SurveyFeature feat)
    {
        if (feat.Points.Count == 0) return;
        SatelliteMap.ZoomToFeature(feat, raiseEvent: false);
    }

    #endregion

    #region ابزارهای اتوکد: BO، LAYOFF/LAYISO/LAYON، Leader، Ortho/Polar/OSNAP و خط فرمان

    private void BtnToolBoundaryPick_Click(object sender, RoutedEventArgs e)
    {
        SetToolMode(CanvasToolMode.BoundaryPick);
        TxtStatusMeasure.Text = "✨ دستور BO فعال شد: یک بار داخل هر قطعه در نقشه DWG کلیک کنید تا مرز بسته آن به محدوده UTM تبدیل شود.";
    }

    private void BtnToolAreaMeasure_Click(object sender, RoutedEventArgs e)
    {
        CadCanvas.ClearMeasurements();
        SetToolMode(CanvasToolMode.AreaMeasure);
        TxtStatusMeasure.Text = "📐 مساحت‌سنجی سریع (AA): گوشه‌ها را کلیک کنید (دابل‌کلیک = پاک‌سازی).";
    }

    private void BtnToolAddLeader_Click(object sender, RoutedEventArgs e)
    {
        SetToolMode(CanvasToolMode.AddLeader);
        TxtStatusMeasure.Text = "💬 یادداشت فلش‌دار (Leader): ابتدا روی نقطه هدف و سپس روی محل متن کلیک کنید.";
    }

    private void BtnToolLayerOff_Click(object sender, RoutedEventArgs e)
    {
        SetToolMode(CanvasToolMode.LayerOff);
        TxtStatusMeasure.Text = "👁️‍🗨️ دستور LAYOFF: روی هر خط یا هاشور در DWG کلیک کنید تا لایه آن خاموش شود.";
    }

    private void BtnToolLayerIsolate_Click(object sender, RoutedEventArgs e)
    {
        SetToolMode(CanvasToolMode.LayerIsolate);
        TxtStatusMeasure.Text = "🎯 دستور LAYISO: روی هر المان در DWG کلیک کنید تا فقط همان لایه باقی بماند.";
    }

    private void BtnLayerAllOn_Click(object sender, RoutedEventArgs e)
    {
        if (_cadModel == null) return;
        foreach (var layer in _cadModel.Layers)
            layer.IsVisible = true;
        CadCanvas.RefreshVisibleLayers();
        TxtStatusMeasure.Text = "✓ همه لایه‌های فایل DWG مجدداً روشن شدند (LAYON).";
    }

    private void OnBoundaryPickClicked(double x, double y)
    {
        if (_cadModel == null)
        {
            AppDialog.Show("ابتدا یک فایل DWG یا DXF بارگذاری کنید.", "دستور BO", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var vis = _cadModel.Layers.Where(l => l.IsVisible).Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = CadToolsService.FindEnclosingDwgBoundary(_cadModel, vis, x, y);
        if (!found.HasValue)
        {
            TxtStatusMeasure.Text = "⚠️ در نقطه کلیک‌شده، مرز بسته‌ای داخل لایه‌های روشن DWG یافت نشد.";
            return;
        }

        var (boundary, layerName, area) = found.Value;
        CreateFeatureFromWorldPolygon(
            boundary,
            $"قطعه BO ({layerName})",
            SurveyFeature.PickPaletteColor(_features.Count),
            notes: $"استخراج خودکار با دستور BO از لایه {layerName} — مساحت {area:F2} m²");
        TxtStatusMeasure.Text = $"✅ مرز بسته قطعه ({boundary.Count} گوشه، {area:F2} m²) از لایه «{layerName}» استخراج شد.";
    }

    private void OnLayerQuickActionRequested(string layerName, bool isIsolate)
    {
        if (_cadModel == null) return;
        if (isIsolate)
        {
            foreach (var l in _cadModel.Layers)
                l.IsVisible = string.Equals(l.Name, layerName, StringComparison.OrdinalIgnoreCase);
            TxtStatusMeasure.Text = $"🎯 لایه «{layerName}» ایزوله شد (برای بازگشت: LAYON).";
        }
        else
        {
            var target = _cadModel.Layers.FirstOrDefault(l => string.Equals(l.Name, layerName, StringComparison.OrdinalIgnoreCase));
            if (target != null) target.IsVisible = false;
            TxtStatusMeasure.Text = $"👁️‍🗨️ لایه «{layerName}» خاموش شد (برای بازگشت: LAYON).";
        }
        CadCanvas.RefreshVisibleLayers();
    }

    private void OnLeaderCreated(double tx, double ty, double lx, double ly)
    {
        var promptWin = new Window
        {
            Title = "ثبت یادداشت فلش‌دار روی نقشه (Leader)",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            Foreground = Brushes.White,
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = App.PersianFontFamily,
            ResizeMode = ResizeMode.NoResize
        };
        var sp = new StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(new TextBlock
        {
            Text = "متن توضیح روی نقشه (مثلاً: دیوار مخروبه، تیر برق، چاه آب، عرض گذر ۱۲ متر):",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            Margin = new Thickness(0, 0, 0, 10),
            TextWrapping = TextWrapping.Wrap
        });
        var tb = new TextBox { Text = "یادداشت فنی", Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 14) };
        sp.Children.Add(tb);
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var btnOk = new Button
        {
            Content = "✓ ثبت یادداشت روی نقشه",
            IsDefault = true,
            Padding = new Thickness(16, 7, 16, 7),
            Margin = new Thickness(0, 0, 8, 0),
            Style = Application.Current.TryFindResource("PrimaryButtonStyle") as Style
        };
        btnOk.Click += (_, _) => { promptWin.DialogResult = true; promptWin.Close(); };
        var btnCancel = new Button { Content = "انصراف", IsCancel = true, Padding = new Thickness(16, 7, 16, 7) };
        btnRow.Children.Add(btnOk);
        btnRow.Children.Add(btnCancel);
        sp.Children.Add(btnRow);
        promptWin.Content = sp;
        tb.SelectAll();
        tb.Focus();

        if (promptWin.ShowDialog() == true && !string.IsNullOrWhiteSpace(tb.Text))
        {
            _leaders.Add(new CadLeaderAnnotation
            {
                TargetX = tx,
                TargetY = ty,
                LabelX = lx,
                LabelY = ly,
                Text = tb.Text.Trim()
            });
            CadCanvas.Leaders = _leaders;
            CadCanvas.InvalidateVisual();
            MarkDirty();
            TxtStatusMeasure.Text = $"✓ یادداشت فلش‌دار «{tb.Text.Trim()}» روی نقشه ثبت شد.";
        }
    }

    private void BtnToggleOsnap_Click(object sender, RoutedEventArgs e) => ToggleOsnapMode();
    private void BtnToggleOrtho_Click(object sender, RoutedEventArgs e) => ToggleOrthoMode();
    private void BtnTogglePolar_Click(object sender, RoutedEventArgs e) => TogglePolarTracking();

    private void ToggleOsnapMode()
    {
        CadCanvas.EnableSnap = !CadCanvas.EnableSnap;
        _appSettings.EnableSnap = CadCanvas.EnableSnap;
        UpdateV18ToggleButtons();
        TxtStatusMeasure.Text = CadCanvas.EnableSnap ? "🧲 چسبندگی مغناطیسی OSNAP روشن شد (F3)." : "چسبندگی مغناطیسی OSNAP خاموش شد.";
    }

    private void ToggleOrthoMode()
    {
        CadCanvas.EnableOrtho = !CadCanvas.EnableOrtho;
        _appSettings.EnableOrtho = CadCanvas.EnableOrtho;
        UpdateV18ToggleButtons();
        TxtStatusMeasure.Text = CadCanvas.EnableOrtho ? "📐 حالت قفل عمود Ortho روشن شد (F8)." : "حالت عمود Ortho خاموش شد.";
    }

    private void TogglePolarTracking()
    {
        CadCanvas.EnablePolarTracking = !CadCanvas.EnablePolarTracking;
        _appSettings.EnablePolarTracking = CadCanvas.EnablePolarTracking;
        UpdateV18ToggleButtons();
        TxtStatusMeasure.Text = CadCanvas.EnablePolarTracking ? "🧭 خطوط راهنمای زاویه‌ای Polar روشن شد (F10)." : "خطوط راهنمای Polar خاموش شد.";
    }

    private void ToggleMiniCommandLine()
    {
        bool vis = MiniCommandBar.Visibility != Visibility.Visible;
        MiniCommandBar.Visibility = vis ? Visibility.Visible : Visibility.Collapsed;
        _appSettings.ShowCommandLine = vis;
        if (vis) TxtCadCommand.Focus();
    }

    private void TxtCadCommand_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ExecuteCadCommand(TxtCadCommand.Text);
            TxtCadCommand.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            TxtCadCommand.Clear();
            CadCanvas.Focus();
            e.Handled = true;
        }
    }

    private void BtnRunCadCommand_Click(object sender, RoutedEventArgs e)
    {
        ExecuteCadCommand(TxtCadCommand.Text);
        TxtCadCommand.Clear();
    }

    private void ExecuteCadCommand(string? rawCmd)
    {
        if (string.IsNullOrWhiteSpace(rawCmd)) return;
        string trimmed = rawCmd.Trim();

        // 1. بررسی ورودی پویا (@Length<Angle یا @dX,dY یا X,Y)
        WorldPoint? lastPt = _activeFeature?.Points.Count > 0
            ? new WorldPoint(_activeFeature.Points[^1].Easting, _activeFeature.Points[^1].Northing)
            : null;
        if (CadToolsService.TryParseDynamicInput(trimmed, lastPt, out var nextPt, out string desc))
        {
            if (_activeFeature == null || _isFeatureSelectionCleared)
                CreateNewFeature(focusNameBox: false);
            CadCanvas_PointClickedToAdd(nextPt.X, nextPt.Y);
            TxtStatusMeasure.Text = $"✓ {desc}";
            return;
        }

        string cmd = trimmed.ToUpperInvariant();
        switch (cmd)
        {
            case "BO": case "BOUNDARY": BtnToolBoundaryPick_Click(this, new RoutedEventArgs()); break;
            case "L": case "PL": case "PLINE": SetToolMode(CanvasToolMode.AddPoint); TxtStatusMeasure.Text = "📍 حالت ثبت نقطه (L/PL) فعال شد. می‌توانید @طول<زاویه وارد کنید."; break;
            case "DI": case "DIST": SetToolMode(CanvasToolMode.Ruler); TxtStatusMeasure.Text = "📏 خط‌کش اندازه‌گیری فاصله (DI) فعال شد."; break;
            case "AA": case "AREA": BtnToolAreaMeasure_Click(this, new RoutedEventArgs()); break;
            case "LAYOFF": BtnToolLayerOff_Click(this, new RoutedEventArgs()); break;
            case "LAYISO": BtnToolLayerIsolate_Click(this, new RoutedEventArgs()); break;
            case "LAYON": BtnLayerAllOn_Click(this, new RoutedEventArgs()); break;
            case "OSNAP": case "F3": ToggleOsnapMode(); break;
            case "ORTHO": case "F8": ToggleOrthoMode(); break;
            case "POLAR": case "F10": TogglePolarTracking(); break;
            case "M": case "MOVE": case "RO": case "ROTATE": case "SC": case "SCALE": OpenAdvancedToolsWindow(2); break;
            case "OVERLAP": OpenAdvancedToolsWindow(0); break;
            case "FOOTPRINT": case "FRONTAGE": OpenAdvancedToolsWindow(1); break;
            case "JAM": case "DEED": BtnSingleLeafDeed_Click(this, new RoutedEventArgs()); break;
            case "DXF": BtnExportShamimDxf_Click(this, new RoutedEventArgs()); break;
            case "LEADER": case "LE": case "NOTE": BtnToolAddLeader_Click(this, new RoutedEventArgs()); break;
            case "Z": case "ZE": CadCanvas.ZoomToExtents(); TxtStatusMeasure.Text = "🔍 زوم کل نقشه (ZE) انجام شد."; break;
            case "ID":
                TxtStatusMeasure.Text = $"ℹ️ مختصات فعلی در نوار وضعیت نمایش داده می‌شود. برای کپی کد جام روی نقشه راست‌کلیک کنید.";
                break;
            case "LEGAL": BtnLegalBoundaries_Click(this, new RoutedEventArgs()); break;
            case "DEEDCHECK": BtnDeedCompare_Click(this, new RoutedEventArgs()); break;
            case "STATION": case "CHAINAGE": BtnRoadStationing_Click(this, new RoutedEventArgs()); break;
            case "CALIBRATE": case "BLOCK": BtnDwgCalibrationAndBlock_Click(this, new RoutedEventArgs()); break;
            case "HISTORY": case "TIMELINE": BtnParcelTimeline_Click(this, new RoutedEventArgs()); break;
            case "QR": case "SHAHRYAR": BtnQrAndShahryar_Click(this, new RoutedEventArgs()); break;
            case "PRESENT": case "F11": TogglePresentationMode(); break;
            case "HELP": case "?":
                AppDialog.Show(
                    "دستورات خط فرمان سریع نگارستان کد v1.9.0:\n\n" +
                    "• BO : استخراج خودکار مرز قطعه با یک کلیک داخل DWG\n" +
                    "• L / PL : ثبت نقطه | @20<90 : نقطه با طول ۲۰ متر و زاویه ۹۰° | @10,5 : نسبی\n" +
                    "• DI : فاصله‌سنجی سریع | AA : مساحت‌سنجی سریع موقت\n" +
                    "• LAYOFF / LAYISO / LAYON : خاموش، ایزوله و روشن کردن لایه‌های DWG\n" +
                    "• M / RO / SC : جابه‌جایی، چرخش، مقیاس و تنظیم دقیق مساحت\n" +
                    "• JAM : جانمایی سند تک‌برگ (کد جام) | OVERLAP : تشخیص معارض | FOOTPRINT : پاکات ساختمانی\n" +
                    "• LEADER : یادداشت فلش‌دار | DXF : خروجی شیت شمیم | ZE : زوم کل نقشه",
                    "راهنمای خط فرمان اتوکد", MessageBoxButton.OK, MessageBoxImage.Information);
                break;
            default:
                TxtStatusMeasure.Text = $"⚠️ دستور «{trimmed}» ناشناخته است. برای مشاهده لیست دستورات، کلمه HELP را وارد کنید.";
                break;
        }
    }

    #endregion

    #region خروجی شیت DXF شمیم و فرم Word پاسخ استعلام کاربری

    private void BtnExportShamimDxf_Click(object sender, RoutedEventArgs e)
    {
        if (_isFeatureSelectionCleared || _activeFeature == null || _activeFeature.Points.Count < 2)
        {
            AppDialog.Show("ابتدا یک محدوده فعال انتخاب کنید.", "خروجی شیت استاندارد DXF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dlg = new SaveFileDialog
        {
            Title = "ذخیره شیت استاندارد DXF (شمیم / نظام مهندسی با جدول UTM)",
            Filter = "فایل اتوکد (*.dxf)|*.dxf",
            FileName = $"Shamim_Sheet_{_activeFeature.Name}.dxf"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            DxfExportService.ExportShamimSheetDxf(dlg.FileName, _activeFeature, _appSettings.UseGroundMeasurements, ActiveUtmZone, _leaders);
            AppDialog.Show("شیت استاندارد DXF شامل مرز پلاک، نام نقاط، طول اضلاع، کد جام، جدول مختصات UTM و یادداشت‌های فلش‌دار با موفقیت ذخیره شد.", "خروجی موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در ساخت فایل DXF:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnExportLandUseInquiry_Click(object sender, RoutedEventArgs e)
    {
        if (_isFeatureSelectionCleared || _activeFeature == null || _activeFeature.Points.Count < 2)
        {
            AppDialog.Show("ابتدا یک محدوده انتخاب کنید.", "پاسخ استعلام کاربری", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dlg = new SaveFileDialog
        {
            Title = "ذخیره فرم رسمی Word «پاسخ استعلام کاربری و وضعیت تعریض»",
            Filter = "Word Document (*.docx)|*.docx",
            FileName = $"پاسخ_استعلام_کاربری_{_activeFeature.Name}.docx"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var settings = BuildSyncedPrintSettings();
            WordReportService.ExportLandUseInquiryDocx(dlg.FileName, _activeFeature, settings, _appSettings.UsePersianDigits, _cadModel, _features);
            AppDialog.Show("فرم رسمی پاسخ استعلام کاربری و وضعیت تعریض با موفقیت در قالب Word ذخیره شد.", "خروجی موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppDialog.Show($"خطا در تولید فرم پاسخ استعلام:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    #endregion
}
