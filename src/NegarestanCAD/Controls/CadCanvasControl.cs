using System.Windows.Controls;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Controls;

public enum CanvasToolMode
{
    Pan,
    AddPoint,
    Ruler,
    AngleMeasure,
    PickPolyline,
    Dimension,
    AddPin,
    LandUseInspector,
    BoundaryPick,
    LayerOff,
    LayerIsolate,
    AreaMeasure,
    AddLeader
}

/// <summary>
/// بوم تعاملی ۶۰ فریم نسخه 1.5.0: شاخص فضایی، پشتیبانی ۱۰۰۰+ محدوده با Viewport Culling و LOD،
/// ابزار Dimension اتوکد، پین/یادداشت، یافتن کاربری (هایلایت هم‌رنگ در نقشه و راهنما)، انتخاب قطعه و حریم‌گذاری
/// </summary>
public class CadCanvasControl : FrameworkElement
{
    private CadRenderModel? _cadModel;
    private CadRenderModel? _comparisonCadModel;
    private List<SurveyPoint>? _diffGhostPoints;
    private string _diffGhostLabel = string.Empty;
    private IReadOnlyList<SurveyFeature> _features = Array.Empty<SurveyFeature>();
    private string? _activeFeatureId;
    private IReadOnlyList<FeatureOverlapInfo> _overlaps = Array.Empty<FeatureOverlapInfo>();
    private IReadOnlyList<CadDimensionItem> _dimensions = Array.Empty<CadDimensionItem>();
    private IReadOnlyList<MapAnnotationPin> _pins = Array.Empty<MapAnnotationPin>();
    private HashSet<string> _visibleLayers = new(StringComparer.OrdinalIgnoreCase);

    // تبدیل مختصات جهان (UTM) به صفحه (Screen)
    private double _originX;
    private double _originY;
    private double _scale = 1.0;
    private double _panOffsetX;
    private double _panOffsetY;

    // وضعیت موس، درگ و ابزارها
    private bool _isPanning;
    private Point _lastMouseScreen;
    private Point _currentMouseScreen;
    private bool _hasMousePosition;
    private SnapCandidate? _activeSnap;
    private CadPolylineDrawable? _hoveredPickPolyline;
    private int _draggingPointIndex = -1;

    // ابزار دایمنشن ۳ کلیکی (نقطه ۱ ← نقطه ۲ ← فاصله عمودی خط اندازه)
    private readonly List<WorldPoint> _dimTempPoints = new();

    // هایلایت جستجوی متن DWG
    private WorldPoint? _searchHighlightPoint;
    private string _searchHighlightLabel = string.Empty;

    // هایلایت ابزار یافتن کاربری (هم‌رنگ / هم‌لایه در کل نقشه و راهنمای کناری)
    private LandUseMatchInfo? _landUseHighlight;

    // ابزار خط‌کش و زاویه‌سنج
    private readonly List<WorldPoint> _measurePoints = new();

    // کش تصویری بوم CAD + تایمر Debounce برای زوم و حرکت ۶۰ فریم واقعی
    private RenderTargetBitmap? _cadBitmapCache;
    private bool _cadCacheDirty = true;
    private bool _isDeferringRebuild;
    private double _cacheOriginX, _cacheOriginY, _cachePanX, _cachePanY, _cacheScale = 1.0, _cacheWidth, _cacheHeight;
    private readonly DispatcherTimer _debounceTimer;

    // کش پایدار قلم‌ها و رنگ‌ها
    private readonly Dictionary<ulong, Pen> _penCache = new();
    private readonly Dictionary<ulong, Brush> _fillCache = new();
    private bool _cachedThemeIsDark = true;

    public CanvasToolMode ToolMode { get; set; } = CanvasToolMode.Pan;
    public bool IsDarkBackground { get; set; } = true;
    public bool EnableSnap { get; set; } = true;
    public bool EnableOrtho { get; set; } = false;
    public bool EnablePolarTracking { get; set; } = true;
    public IReadOnlyList<CadLeaderAnnotation> Leaders { get; set; } = Array.Empty<CadLeaderAnnotation>();
    public IReadOnlyList<List<WorldPoint>> CustomOverlapHighlights { get; set; } = Array.Empty<List<WorldPoint>>();
    private WorldPoint? _leaderTempTarget;
    private WorldPoint? _lastGuideStart;
    private WorldPoint? _lastGuideEnd;
    private string _lastGuideLabel = string.Empty;

    public event Action<double, double>? BoundaryPickClicked;
    public event Action<string, bool>? LayerQuickActionRequested;
    public event Action<double, double, double, double>? LeaderCreated;
    public event Action<double, double, int, string?>? SmartContextMenuRequested;
    public bool UseGroundMeasurements { get; set; } = true;
    public bool UsePersianDigits { get; set; } = false;
    public bool ShowEdgeDistances { get; set; } = true;
    public bool ShowInteriorAngles { get; set; } = true;
    public bool ShowCadUnderlay { get; set; } = true;
    public int SelectedPointIndex { get; set; } = -1;
    public IReadOnlyList<GeoreferencedImageOverlay> GeoreferencedOverlays { get; set; } = Array.Empty<GeoreferencedImageOverlay>();
    private readonly Dictionary<string, BitmapImage> _geoOverlayBitmapCache = new(StringComparer.OrdinalIgnoreCase);

    public event Action<double, double, SnapCandidate?>? CursorWorldMoved;
    public event Action<double, double>? PointClickedToAdd;
    public event Action? PointDragStarted;
    public event Action<int, double, double>? PointDragged;
    public event Action<int>? PointSelected;
    public event Action<int, double, double>? EdgeMidpointInsertRequested;
    public event Action<string>? MeasurementUpdated;
    public event Action<double, double, double, double>? PlotWindowSelected;
    public bool IsPlotWindowMode { get; set; }
    private WorldPoint? _liveGpsUtm;
    public void SetLiveGpsLocation(double? utmX, double? utmY)
    {
        _liveGpsUtm = (utmX.HasValue && utmY.HasValue) ? new WorldPoint(utmX.Value, utmY.Value) : null;
        InvalidateVisual();
    }
    private bool _isDrawingPlotRect;
    private Point _plotRectStart;
    private Point _plotRectCurrent;
    public event Action<double, double, double>? ViewportChanged;
    public event Action<IReadOnlyList<WorldPoint>, bool>? PolylinePickedFromDwg;
    public event Action<string>? FeatureSelectedByClick;
    public event Action<double, double, double, double, double>? DimensionCreated;
    public event Action<string?>? DimensionSelected;
    public event Action<string, double>? DimensionOffsetDragged;
    public event Action<string>? DimensionDeleteRequested;
    public event Action? ClearAllDimensionsRequested;
    public event Action<double, double>? PinClickedToAdd;
    public event Action<string?>? PinSelected;
    public event Action<string, double, double>? PinDragged;
    public event Action<string>? PinEditRequested;
    public event Action<string>? PinDeleteRequested;
    public event Action? ClearAllPinsRequested;

    private string? _draggingDimId;
    private string? _draggingPinId;
    public event Action<LandUseMatchInfo>? LandUseInspected;

    public string? SelectedDimensionId { get; set; }
    public string? SelectedPinId { get; set; }

    private Point _rightDownScreen;
    private bool _isRightPanning;
    private bool _rightDragged;

    public CadCanvasControl()
    {
        FlowDirection = FlowDirection.LeftToRight;
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Cross;

        _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            _isDeferringRebuild = false;
            _cadCacheDirty = true;
            InvalidateVisual();
        };
    }

    private SurveyFeature? ActiveFeature =>
        _features.FirstOrDefault(f => f.Id == _activeFeatureId) ?? _features.FirstOrDefault();

    public void InvalidateCadCache()
    {
        _debounceTimer.Stop();
        _isDeferringRebuild = false;
        _cadCacheDirty = true;
        InvalidateVisual();
    }

    private void ScheduleDeferredCadRebuild()
    {
        _isDeferringRebuild = true;
        _cadCacheDirty = true;
        _debounceTimer.Stop();
        _debounceTimer.Start();
        InvalidateVisual();
    }

    public bool HasComparisonCadModel => _comparisonCadModel != null;

    public void SetComparisonCadModel(CadRenderModel? model)
    {
        _comparisonCadModel = model;
        InvalidateVisual();
    }

    public void SetDiffGhostPolygon(IReadOnlyList<SurveyPoint>? pts, string? label = null)
    {
        _diffGhostPoints = pts != null && pts.Count >= 2 ? pts.ToList() : null;
        _diffGhostLabel = label ?? string.Empty;
        InvalidateVisual();
    }

    public void SetCadModel(CadRenderModel? model)
    {
        _cadModel = model;
        _hoveredPickPolyline = null;
        _searchHighlightPoint = null;
        _landUseHighlight = null;
        RefreshVisibleLayers();
        if (model != null && model.HasGeometry)
            ZoomToExtents();
        else
            InvalidateVisual();
    }

    public void RefreshVisibleLayers()
    {
        _visibleLayers = _cadModel == null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : _cadModel.Layers.Where(l => l.IsVisible).Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        InvalidateCadCache();
    }

    public void SetSurveyFeatures(
        IReadOnlyList<SurveyFeature> features,
        string? activeFeatureId,
        IReadOnlyList<FeatureOverlapInfo>? overlaps = null,
        IReadOnlyList<CadDimensionItem>? dimensions = null,
        IReadOnlyList<MapAnnotationPin>? pins = null)
    {
        _features = features ?? Array.Empty<SurveyFeature>();
        _activeFeatureId = activeFeatureId;
        _overlaps = overlaps ?? Array.Empty<FeatureOverlapInfo>();
        if (dimensions != null) _dimensions = dimensions;
        if (pins != null) _pins = pins;
        InvalidateVisual();
    }

    public void ClearLandUseHighlight()
    {
        if (_landUseHighlight == null) return;
        _landUseHighlight = null;
        InvalidateVisual();
    }

    public void HighlightSearchPoint(double x, double y, string label)
    {
        _searchHighlightPoint = new WorldPoint(x, y);
        _searchHighlightLabel = label;
        ZoomToWorldPoint(x, y, 55.0);
    }

    public void ClearSearchHighlight()
    {
        _searchHighlightPoint = null;
        _searchHighlightLabel = string.Empty;
        InvalidateVisual();
    }

    public void ClearMeasurements()
    {
        _measurePoints.Clear();
        _dimTempPoints.Clear();
        _hoveredPickPolyline = null;
        MeasurementUpdated?.Invoke(string.Empty);
        InvalidateVisual();
    }

    public void ZoomToWorldPoint(double x, double y, double spanMeters = 60.0)
    {
        double half = Math.Max(5.0, spanMeters * 0.5);
        FitBounds(x - half, y - half, x + half, y + half);
    }

    public void ZoomToExtents()
    {
        var xs = new List<double>();
        var ys = new List<double>();

        if (_cadModel != null && ShowCadUnderlay)
        {
            foreach (var poly in _cadModel.Polylines)
            {
                if (poly.IsFilled || poly.Points.Count == 0 || !_visibleLayers.Contains(poly.LayerName)) continue;
                xs.Add(poly.Points[0].X);
                ys.Add(poly.Points[0].Y);
                if (poly.Points.Count > 1)
                {
                    xs.Add(poly.Points[^1].X);
                    ys.Add(poly.Points[^1].Y);
                }
            }
        }

        foreach (var feat in _features.Where(f => f.IsVisible))
        {
            foreach (var p in feat.Points)
            {
                xs.Add(p.Easting);
                ys.Add(p.Northing);
            }
        }

        if (xs.Count == 0) { InvalidateVisual(); return; }

        xs.Sort(); ys.Sort();

        double minX, maxX, minY, maxY;
        if (xs.Count >= 40)
        {
            double q1x = xs[(int)(xs.Count * 0.05)], q3x = xs[(int)(xs.Count * 0.95)];
            double q1y = ys[(int)(ys.Count * 0.05)], q3y = ys[(int)(ys.Count * 0.95)];
            double iqrX = Math.Max(10.0, q3x - q1x);
            double iqrY = Math.Max(10.0, q3y - q1y);
            double loX = q1x - 3.0 * iqrX, hiX = q3x + 3.0 * iqrX;
            double loY = q1y - 3.0 * iqrY, hiY = q3y + 3.0 * iqrY;

            var fx = xs.Where(v => v >= loX && v <= hiX).ToList();
            var fy = ys.Where(v => v >= loY && v <= hiY).ToList();

            minX = fx.Count > 0 ? fx[0] : xs[0];
            maxX = fx.Count > 0 ? fx[^1] : xs[^1];
            minY = fy.Count > 0 ? fy[0] : ys[0];
            maxY = fy.Count > 0 ? fy[^1] : ys[^1];
        }
        else
        {
            minX = xs[0]; maxX = xs[^1];
            minY = ys[0]; maxY = ys[^1];
        }

        FitBounds(minX, minY, maxX, maxY);
    }

    public void ZoomToFeature(SurveyFeature? feature)
    {
        if (feature == null || feature.Points.Count == 0)
        {
            ZoomToAllVisibleFeatures();
            return;
        }
        ZoomToPointsList(feature.Points);
    }

    public void ZoomToAllVisibleFeatures()
    {
        var allPts = _features.Where(f => f.IsVisible).SelectMany(f => f.Points).ToList();
        if (allPts.Count == 0) { ZoomToExtents(); return; }
        ZoomToPointsList(allPts);
    }

    private void ZoomToPointsList(IReadOnlyList<SurveyPoint> pts)
    {
        if (pts.Count == 0) return;
        double minX = pts.Min(p => p.Easting);
        double minY = pts.Min(p => p.Northing);
        double maxX = pts.Max(p => p.Easting);
        double maxY = pts.Max(p => p.Northing);

        if (Math.Abs(maxX - minX) < 1e-6 && Math.Abs(maxY - minY) < 1e-6)
        {
            minX -= 25; maxX += 25;
            minY -= 25; maxY += 25;
        }
        FitBounds(minX, minY, maxX, maxY);
    }

    private void FitBounds(double minX, double minY, double maxX, double maxY)
    {
        double w = ActualWidth > 10 ? ActualWidth : 800;
        double h = ActualHeight > 10 ? ActualHeight : 600;
        double spanX = Math.Max(1.0, maxX - minX);
        double spanY = Math.Max(1.0, maxY - minY);

        _originX = (minX + maxX) * 0.5;
        _originY = (minY + maxY) * 0.5;
        _scale = Math.Min((w * 0.84) / spanX, (h * 0.84) / spanY);
        _panOffsetX = w * 0.5;
        _panOffsetY = h * 0.5;

        InvalidateCadCache();
        RaiseViewportChanged();
    }

    public (double utmX, double utmY, double metersPerPixel) GetViewportCenterAndMetersPerPixel()
    {
        double w = ActualWidth > 10 ? ActualWidth : 800;
        double h = ActualHeight > 10 ? ActualHeight : 600;
        WorldPoint center = ScreenToWorld(new Point(w * 0.5, h * 0.5));
        double mpp = _scale > 1e-9 ? (1.0 / _scale) : 1.0;
        return (center.X, center.Y, mpp);
    }

    public void SetViewByCenterAndMetersPerPixel(double utmX, double utmY, double metersPerPixel, bool raiseEvent = false)
    {
        double w = ActualWidth > 10 ? ActualWidth : 800;
        double h = ActualHeight > 10 ? ActualHeight : 600;
        double newScale = Math.Clamp(1.0 / Math.Max(1e-6, metersPerPixel), 1e-5, 1e6);

        _originX = utmX;
        _originY = utmY;
        _scale = newScale;
        _panOffsetX = w * 0.5;
        _panOffsetY = h * 0.5;

        if (_cadBitmapCache != null) ScheduleDeferredCadRebuild();
        else InvalidateCadCache();

        if (raiseEvent) RaiseViewportChanged();
    }

    private void RaiseViewportChanged()
    {
        var (cx, cy, mpp) = GetViewportCenterAndMetersPerPixel();
        ViewportChanged?.Invoke(cx, cy, mpp);
    }

    public Point WorldToScreen(double wx, double wy)
    {
        double sx = (wx - _originX) * _scale + _panOffsetX;
        double sy = -(wy - _originY) * _scale + _panOffsetY;
        return new Point(sx, sy);
    }

    public WorldPoint ScreenToWorld(Point sp)
    {
        double wx = (sp.X - _panOffsetX) / _scale + _originX;
        double wy = -((sp.Y - _panOffsetY) / _scale) + _originY;
        return new WorldPoint(wx, wy);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Point mousePos = e.GetPosition(this);
        WorldPoint worldBefore = ScreenToWorld(mousePos);

        double factor = e.Delta > 0 ? 1.22 : (1.0 / 1.22);
        _scale = Math.Clamp(_scale * factor, 1e-5, 1e6);

        _panOffsetX = mousePos.X - (worldBefore.X - _originX) * _scale;
        _panOffsetY = mousePos.Y + (worldBefore.Y - _originY) * _scale;

        if (_cadBitmapCache != null) ScheduleDeferredCadRebuild();
        else InvalidateCadCache();

        RaiseViewportChanged();
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        Point pos = e.GetPosition(this);
        if (IsPlotWindowMode && e.ChangedButton == MouseButton.Left)
        {
            _isDrawingPlotRect = true;
            _plotRectStart = pos;
            _plotRectCurrent = pos;
            CaptureMouse();
            Cursor = Cursors.Cross;
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        // ابزار یافتن کاربری با کلیک روی هاشور یا قطعه
        if (e.ChangedButton == MouseButton.Left && ToolMode == CanvasToolMode.LandUseInspector)
        {
            InspectLandUseAt(pos);
            e.Handled = true;
            return;
        }

        // ابزار انتخاب قطعه از DWG
        if (e.ChangedButton == MouseButton.Left && ToolMode == CanvasToolMode.PickPolyline)
        {
            var picked = _hoveredPickPolyline ?? FindNearestDwgPolyline(pos, 12.0);
            if (picked != null && picked.Points.Count >= 2)
            {
                PolylinePickedFromDwg?.Invoke(picked.Points, picked.IsClosed);
                e.Handled = true;
                return;
            }
        }

        // درگ مستقیم نقاط محدوده فعال
        if (e.ChangedButton == MouseButton.Left &&
            (ToolMode == CanvasToolMode.Pan || ToolMode == CanvasToolMode.AddPoint))
        {
            int hitIdx = FindActiveFeaturePointAt(pos, 14.0);
            if (hitIdx >= 0)
            {
                PointDragStarted?.Invoke();
                _draggingPointIndex = hitIdx;
                SelectedPointIndex = hitIdx;
                PointSelected?.Invoke(hitIdx);
                CaptureMouse();
                Cursor = Cursors.SizeAll;
                InvalidateVisual();
                e.Handled = true;
                return;
            }
        }

        // Shift + کلیک روی ضلع محدوده فعال برای درج نقطه میانی جدید
        if (e.ChangedButton == MouseButton.Left && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            int edgeIdx = FindActiveFeatureEdgeAt(pos, 12.0, out WorldPoint proj);
            if (edgeIdx >= 0)
            {
                EdgeMidpointInsertRequested?.Invoke(edgeIdx, proj.X, proj.Y);
                e.Handled = true;
                return;
            }
        }

        // دبل‌کلیک در حالت Pan روی محدوده غیرفعال برای فعال‌سازی
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2 && ToolMode == CanvasToolMode.Pan)
        {
            var wp = ScreenToWorld(pos);
            foreach (var f in _features)
            {
                if (!f.IsVisible || f.Id == _activeFeatureId || !f.IsClosedPolygon || f.Points.Count < 3) continue;
                if (f.HasBounds && (wp.X < f.MinX || wp.X > f.MaxX || wp.Y < f.MinY || wp.Y > f.MaxY)) continue;
                if (GeometryAnalysisService.PointInPolygon(wp.X, wp.Y, f.Points))
                {
                    FeatureSelectedByClick?.Invoke(f.Id);
                    e.Handled = true;
                    return;
                }
            }
        }

        // دبل‌کلیک روی پین در حالت جابجایی برای ویرایش عنوان/یادداشت
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2 && ToolMode == CanvasToolMode.Pan)
        {
            var hitPinDbl = FindPinAt(pos);
            if (hitPinDbl != null)
            {
                PinEditRequested?.Invoke(hitPinDbl.Id);
                e.Handled = true;
                return;
            }
        }

        // انتخاب و درگ دایمنشن یا پین با کلیک چپ در حالت جابجایی
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 1 && ToolMode == CanvasToolMode.Pan)
        {
            var hitDim = FindDimensionAt(pos);
            if (hitDim != null)
            {
                SelectedDimensionId = hitDim.Id;
                SelectedPinId = null;
                _draggingDimId = hitDim.Id;
                PointDragStarted?.Invoke();
                CaptureMouse();
                Cursor = Cursors.SizeAll;
                DimensionSelected?.Invoke(hitDim.Id);
                PinSelected?.Invoke(null);
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            var hitPin = FindPinAt(pos);
            if (hitPin != null)
            {
                SelectedPinId = hitPin.Id;
                SelectedDimensionId = null;
                _draggingPinId = hitPin.Id;
                PointDragStarted?.Invoke();
                CaptureMouse();
                Cursor = Cursors.SizeAll;
                PinSelected?.Invoke(hitPin.Id);
                DimensionSelected?.Invoke(null);
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            if (SelectedDimensionId != null || SelectedPinId != null)
            {
                SelectedDimensionId = null;
                SelectedPinId = null;
                DimensionSelected?.Invoke(null);
                PinSelected?.Invoke(null);
                InvalidateVisual();
            }
        }

        if (e.ChangedButton == MouseButton.Middle ||
            e.ChangedButton == MouseButton.Right ||
            (e.ChangedButton == MouseButton.Left && ToolMode == CanvasToolMode.Pan))
        {
            if (e.ChangedButton == MouseButton.Middle && e.ClickCount == 2)
            {
                ZoomToExtents();
                return;
            }
            _isPanning = true;
            _isRightPanning = e.ChangedButton == MouseButton.Right;
            _rightDownScreen = pos;
            _rightDragged = false;
            _lastMouseScreen = pos;
            CaptureMouse();
            Cursor = Cursors.Hand;
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Left)
        {
            WorldPoint target = GetSnappedOrRawWorld(pos);

            if (ToolMode == CanvasToolMode.AddPoint)
            {
                target = ApplyOrthoOrPolarConstraint(target);
                PointClickedToAdd?.Invoke(target.X, target.Y);
            }
            else if (ToolMode == CanvasToolMode.BoundaryPick)
            {
                BoundaryPickClicked?.Invoke(target.X, target.Y);
            }
            else if (ToolMode == CanvasToolMode.LayerOff || ToolMode == CanvasToolMode.LayerIsolate)
            {
                double tol = 10.0 / Math.Max(1e-9, _scale);
                var hitLayer = CadToolsService.HitTestDwgLayerAt(_cadModel, _visibleLayers, target.X, target.Y, tol);
                if (!string.IsNullOrWhiteSpace(hitLayer))
                    LayerQuickActionRequested?.Invoke(hitLayer, ToolMode == CanvasToolMode.LayerIsolate);
                else
                    MeasurementUpdated?.Invoke("روی یک خط یا هاشور از نقشه DWG کلیک کنید...");
            }
            else if (ToolMode == CanvasToolMode.AddLeader)
            {
                if (!_leaderTempTarget.HasValue)
                {
                    _leaderTempTarget = target;
                    MeasurementUpdated?.Invoke("یادداشت فلش‌دار: محل قرارگیری کادر متن را کلیک کنید...");
                    InvalidateVisual();
                }
                else
                {
                    var p1 = _leaderTempTarget.Value;
                    _leaderTempTarget = null;
                    LeaderCreated?.Invoke(p1.X, p1.Y, target.X, target.Y);
                    InvalidateVisual();
                }
            }
            else if (ToolMode == CanvasToolMode.AreaMeasure)
            {
                if (e.ClickCount == 2) { ClearMeasurements(); return; }
                _measurePoints.Add(target);
                if (_measurePoints.Count >= 3)
                {
                    double area = Math.Abs(GeometryAnalysisService.SignedArea(_measurePoints));
                    double perim = 0;
                    for (int i = 0; i < _measurePoints.Count; i++)
                    {
                        var a = _measurePoints[i]; var b = _measurePoints[(i + 1) % _measurePoints.Count];
                        perim += Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                    }
                    MeasurementUpdated?.Invoke($"مساحت موقت ({_measurePoints.Count} نقطه): {area:F2} m²  |  محیط: {perim:F2} m  (دابل‌کلیک = پاک‌سازی)");
                }
                else
                {
                    MeasurementUpdated?.Invoke($"مساحت‌سنجی موقت: {_measurePoints.Count} نقطه ثبت شد (حداقل ۳ نقطه کلیک کنید)...");
                }
                InvalidateVisual();
            }
            else if (ToolMode == CanvasToolMode.AddPin)
            {
                PinClickedToAdd?.Invoke(target.X, target.Y);
            }
            else if (ToolMode == CanvasToolMode.Dimension)
            {
                if (_dimTempPoints.Count < 2)
                {
                    _dimTempPoints.Add(target);
                    if (_dimTempPoints.Count == 1)
                        MeasurementUpdated?.Invoke("دایمنشن: نقطه دوم را کلیک کنید...");
                    else
                        MeasurementUpdated?.Invoke("دایمنشن: با حرکت موس فاصله خط اندازه را تنظیم و کلیک سوم را بزنید...");
                    InvalidateVisual();
                }
                else
                {
                    var p1 = _dimTempPoints[0];
                    var p2 = _dimTempPoints[1];
                    double offset = ComputeSignedOffset(p1, p2, target);
                    _dimTempPoints.Clear();
                    MeasurementUpdated?.Invoke(string.Empty);
                    DimensionCreated?.Invoke(p1.X, p1.Y, p2.X, p2.Y, offset);
                    InvalidateVisual();
                }
            }
            else if (ToolMode == CanvasToolMode.Ruler)
            {
                if (e.ClickCount == 2) { ClearMeasurements(); return; }
                _measurePoints.Add(target);
                UpdateMeasurementText();
                InvalidateVisual();
            }
            else if (ToolMode == CanvasToolMode.AngleMeasure)
            {
                if (_measurePoints.Count >= 3) _measurePoints.Clear();
                _measurePoints.Add(target);
                UpdateMeasurementText();
                InvalidateVisual();
            }
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point pos = e.GetPosition(this);
        _currentMouseScreen = pos;
        _hasMousePosition = true;

        if (_isDrawingPlotRect)
        {
            _plotRectCurrent = pos;
            InvalidateVisual();
            return;
        }

        if (_isPanning)
        {
            if (_isRightPanning && !_rightDragged &&
                (Math.Abs(pos.X - _rightDownScreen.X) > 4.0 || Math.Abs(pos.Y - _rightDownScreen.Y) > 4.0))
            {
                _rightDragged = true;
            }
            _panOffsetX += (pos.X - _lastMouseScreen.X);
            _panOffsetY += (pos.Y - _lastMouseScreen.Y);
            _lastMouseScreen = pos;
            InvalidateVisual();
            RaiseViewportChanged();
            return;
        }

        if (_draggingDimId != null)
        {
            var dim = _dimensions.FirstOrDefault(d => d.Id == _draggingDimId);
            if (dim != null)
            {
                var wp = ScreenToWorld(pos);
                double newOff = ComputeSignedOffset(new WorldPoint(dim.X1, dim.Y1), new WorldPoint(dim.X2, dim.Y2), wp);
                DimensionOffsetDragged?.Invoke(_draggingDimId, newOff);
                InvalidateVisual();
            }
            return;
        }

        if (_draggingPinId != null)
        {
            var wp = ScreenToWorld(pos);
            PinDragged?.Invoke(_draggingPinId, wp.X, wp.Y);
            InvalidateVisual();
            return;
        }

        if (_draggingPointIndex >= 0)
        {
            _activeSnap = EnableSnap ? FindNearestSnap(pos, 14.0, _draggingPointIndex) : null;
            WorldPoint target = _activeSnap.HasValue
                ? new WorldPoint(_activeSnap.Value.X, _activeSnap.Value.Y)
                : ScreenToWorld(pos);

            PointDragged?.Invoke(_draggingPointIndex, target.X, target.Y);
            CursorWorldMoved?.Invoke(target.X, target.Y, _activeSnap);
            return;
        }

        if (ToolMode == CanvasToolMode.PickPolyline)
        {
            var hovered = FindNearestDwgPolyline(pos, 12.0);
            if (!ReferenceEquals(hovered, _hoveredPickPolyline))
            {
                _hoveredPickPolyline = hovered;
                InvalidateVisual();
            }
            Cursor = hovered != null ? Cursors.Hand : Cursors.Cross;
            WorldPoint mw = ScreenToWorld(pos);
            CursorWorldMoved?.Invoke(mw.X, mw.Y, null);
            return;
        }

        if (ToolMode == CanvasToolMode.LandUseInspector)
        {
            Cursor = Cursors.Hand;
            WorldPoint mw = ScreenToWorld(pos);
            CursorWorldMoved?.Invoke(mw.X, mw.Y, null);
            return;
        }

        Cursor = (ToolMode == CanvasToolMode.Pan || ToolMode == CanvasToolMode.AddPoint) && FindActiveFeaturePointAt(pos, 14.0) >= 0
            ? Cursors.SizeAll
            : Cursors.Cross;

        _activeSnap = EnableSnap ? FindNearestSnap(pos, 14.0) : null;
        WorldPoint world = _activeSnap.HasValue
            ? new WorldPoint(_activeSnap.Value.X, _activeSnap.Value.Y)
            : ScreenToWorld(pos);

        CursorWorldMoved?.Invoke(world.X, world.Y, _activeSnap);

        if (EnableSnap || _measurePoints.Count > 0 || _dimTempPoints.Count > 0)
            InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_isDrawingPlotRect && e.ChangedButton == MouseButton.Left)
        {
            _isDrawingPlotRect = false;
            IsPlotWindowMode = false;
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;
            var p1 = ScreenToWorld(_plotRectStart);
            var p2 = ScreenToWorld(_plotRectCurrent);
            InvalidateVisual();
            if (Math.Abs(_plotRectCurrent.X - _plotRectStart.X) > 12 && Math.Abs(_plotRectCurrent.Y - _plotRectStart.Y) > 12)
            {
                PlotWindowSelected?.Invoke(
                    Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y),
                    Math.Max(p1.X, p2.X), Math.Max(p1.Y, p2.Y));
            }
            e.Handled = true;
            return;
        }

        if (_draggingDimId != null || _draggingPinId != null)
        {
            _draggingDimId = null;
            _draggingPinId = null;
            ReleaseMouseCapture();
            Cursor = Cursors.Cross;
            return;
        }

        if (_draggingPointIndex >= 0)
        {
            _draggingPointIndex = -1;
            ReleaseMouseCapture();
            Cursor = Cursors.Cross;
            return;
        }

        if (_isPanning)
        {
            bool wasRightClick = _isRightPanning && !_rightDragged && e.ChangedButton == MouseButton.Right;
            _isPanning = false;
            _isRightPanning = false;
            ReleaseMouseCapture();
            Cursor = Cursors.Cross;
            InvalidateCadCache();

            if (wasRightClick)
            {
                TryShowAnnotationContextMenu(e.GetPosition(this));
            }
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateCadCache();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hasMousePosition = false;
        _activeSnap = null;
        _hoveredPickPolyline = null;
        InvalidateVisual();
    }

    private void InspectLandUseAt(Point screenPos)
    {
        if (_cadModel == null || !ShowCadUnderlay) return;
        WorldPoint wp = ScreenToWorld(screenPos);
        double tolWorld = 10.0 / Math.Max(1e-9, _scale);

        CadHatchDrawable? matchedHatch = null;
        var hIndices = _cadModel.SpatialGrid?.QueryHatches(wp.X - tolWorld, wp.Y - tolWorld, wp.X + tolWorld, wp.Y + tolWorld);
        int hCount = hIndices?.Count ?? _cadModel.Hatches.Count;

        // انتخاب کوچک‌ترین هاشور شامل نقطه کلیک‌شده (تا قطعه دقیق به‌جای پس‌زمینه بزرگ انتخاب شود)
        double bestArea = double.PositiveInfinity;
        for (int i = 0; i < hCount; i++)
        {
            var h = _cadModel.Hatches[hIndices != null ? hIndices[i] : i];
            if (!_visibleLayers.Contains(h.LayerName) || h.Loops.Count == 0) continue;
            if (wp.X < h.MinX || wp.X > h.MaxX || wp.Y < h.MinY || wp.Y > h.MaxY) continue;

            foreach (var loop in h.Loops)
            {
                if (loop.Count >= 3 && GeometryAnalysisService.PointInWorldPolygon(wp.X, wp.Y, loop))
                {
                    double a = Math.Abs(GeometryAnalysisService.SignedArea(loop));
                    if (a < bestArea)
                    {
                        bestArea = a;
                        matchedHatch = h;
                    }
                    break;
                }
            }
        }

        string targetLayer;
        RgbColor targetColor;
        bool isSolid = true;

        if (matchedHatch != null)
        {
            targetLayer = matchedHatch.LayerName;
            targetColor = matchedHatch.Color;
            isSolid = matchedHatch.IsSolid;
        }
        else
        {
            var poly = FindNearestDwgPolyline(screenPos, 12.0);
            if (poly == null)
            {
                _landUseHighlight = null;
                InvalidateVisual();
                return;
            }
            targetLayer = poly.LayerName;
            targetColor = poly.Color;
        }

        int matches = 0;
        foreach (var h in _cadModel.Hatches)
        {
            if (_visibleLayers.Contains(h.LayerName) && IsMatchingLandUseColor(h.Color, targetColor))
                matches++;
        }

        _landUseHighlight = new LandUseMatchInfo
        {
            LayerName = targetLayer,
            Color = targetColor,
            IsSolidHatch = isSolid,
            MatchCount = matches,
            SuggestedLabel = targetLayer
        };

        LandUseInspected?.Invoke(_landUseHighlight);
        InvalidateVisual();
    }

    private static bool IsMatchingLandUseColor(RgbColor a, RgbColor b)
        => Math.Abs(a.R - b.R) <= 14 && Math.Abs(a.G - b.G) <= 14 && Math.Abs(a.B - b.B) <= 14;

    private static double ComputeSignedOffset(WorldPoint p1, WorldPoint p2, WorldPoint p3)
    {
        double dx = p2.X - p1.X, dy = p2.Y - p1.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-9) return 2.0;
        double nx = -dy / len, ny = dx / len;
        return (p3.X - p1.X) * nx + (p3.Y - p1.Y) * ny;
    }

    private WorldPoint GetSnappedOrRawWorld(Point screenPos)
    {
        if (EnableSnap)
        {
            var snap = FindNearestSnap(screenPos, 14.0);
            if (snap.HasValue) return new WorldPoint(snap.Value.X, snap.Value.Y);
        }
        return ScreenToWorld(screenPos);
    }

    private SnapCandidate? FindNearestSnap(Point screenPos, double tolerancePx, int excludeActiveIndex = -1)
    {
        double bestDistSq = tolerancePx * tolerancePx;
        SnapCandidate? best = null;
        double tolWorld = tolerancePx / Math.Max(1e-9, _scale);
        WorldPoint mw = ScreenToWorld(screenPos);

        foreach (var feat in _features)
        {
            if (!feat.IsVisible) continue;
            if (feat.HasBounds && (mw.X < feat.MinX - tolWorld || mw.X > feat.MaxX + tolWorld ||
                                   mw.Y < feat.MinY - tolWorld || mw.Y > feat.MaxY + tolWorld))
                continue;

            bool isActive = feat.Id == _activeFeatureId;
            for (int i = 0; i < feat.Points.Count; i++)
            {
                if (isActive && i == excludeActiveIndex) continue;
                var pt = feat.Points[i];
                Point sp = WorldToScreen(pt.Easting, pt.Northing);
                double d2 = (sp.X - screenPos.X) * (sp.X - screenPos.X) + (sp.Y - screenPos.Y) * (sp.Y - screenPos.Y);
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    best = new SnapCandidate(pt.Easting, pt.Northing, SnapPointKind.Endpoint, feat.Name);
                }
            }
        }

        if (_cadModel != null && ShowCadUnderlay && _cadModel.SnapPoints.Count > 0)
        {
            if (_cadModel.SpatialGrid != null)
            {
                var candidates = _cadModel.SpatialGrid.QuerySnapPoints(
                    mw.X - tolWorld, mw.Y - tolWorld, mw.X + tolWorld, mw.Y + tolWorld);
                for (int i = 0; i < candidates.Count; i++)
                {
                    var cand = _cadModel.SnapPoints[candidates[i]];
                    if (Math.Abs(cand.X - mw.X) > tolWorld || Math.Abs(cand.Y - mw.Y) > tolWorld) continue;
                    if (!_visibleLayers.Contains(cand.LayerName)) continue;

                    Point sp = WorldToScreen(cand.X, cand.Y);
                    double d2 = (sp.X - screenPos.X) * (sp.X - screenPos.X) + (sp.Y - screenPos.Y) * (sp.Y - screenPos.Y);
                    if (d2 < bestDistSq) { bestDistSq = d2; best = cand; }
                }
            }
        }

        return best;
    }

    private CadPolylineDrawable? FindNearestDwgPolyline(Point screenPos, double tolerancePx)
    {
        if (_cadModel == null || !ShowCadUnderlay || _cadModel.Polylines.Count == 0) return null;

        double tolWorld = tolerancePx / _scale;
        WorldPoint mw = ScreenToWorld(screenPos);
        List<int>? candidateIndices = _cadModel.SpatialGrid?.QueryPolylines(
            mw.X - tolWorld, mw.Y - tolWorld, mw.X + tolWorld, mw.Y + tolWorld);

        double bestScore = tolerancePx;
        CadPolylineDrawable? bestPoly = null;

        void Evaluate(CadPolylineDrawable poly)
        {
            if (poly.IsFilled || poly.Points.Count < 2 || !_visibleLayers.Contains(poly.LayerName)) return;
            if (mw.X < poly.MinX - tolWorld || mw.X > poly.MaxX + tolWorld ||
                mw.Y < poly.MinY - tolWorld || mw.Y > poly.MaxY + tolWorld) return;

            int count = poly.Points.Count;
            int segCount = poly.IsClosed ? count : count - 1;
            double minDistPx = double.PositiveInfinity;

            for (int i = 0; i < segCount; i++)
            {
                Point p1 = WorldToScreen(poly.Points[i].X, poly.Points[i].Y);
                Point p2 = WorldToScreen(poly.Points[(i + 1) % count].X, poly.Points[(i + 1) % count].Y);
                double d = DistancePointToSegment(screenPos, p1, p2);
                if (d < minDistPx) minDistPx = d;
            }

            double score = poly.IsClosed && poly.Points.Count >= 3 ? minDistPx * 0.85 : minDistPx;
            if (minDistPx <= tolerancePx && score < bestScore)
            {
                bestScore = score;
                bestPoly = poly;
            }
        }

        if (candidateIndices != null)
            for (int i = 0; i < candidateIndices.Count; i++) Evaluate(_cadModel.Polylines[candidateIndices[i]]);
        else
            for (int i = 0; i < _cadModel.Polylines.Count; i++) Evaluate(_cadModel.Polylines[i]);

        return bestPoly;
    }

    private static double DistancePointToSegment(Point p, Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-9) return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0.0, 1.0);
        double projX = a.X + t * dx, projY = a.Y + t * dy;
        return Math.Sqrt((p.X - projX) * (p.X - projX) + (p.Y - projY) * (p.Y - projY));
    }


    private int FindActiveFeatureEdgeAt(Point screenPos, double thresholdPx, out WorldPoint projected)
    {
        projected = default;
        var active = _features.FirstOrDefault(f => f.Id == _activeFeatureId);
        if (active == null || active.IsLocked || active.Points.Count < 2) return -1;
        int n = active.Points.Count;
        int segs = active.IsClosedPolygon ? n : n - 1;
        double bestDist = thresholdPx;
        int bestIdx = -1;
        for (int i = 0; i < segs; i++)
        {
            var a = WorldToScreen(active.Points[i].Easting, active.Points[i].Northing);
            var b = WorldToScreen(active.Points[(i + 1) % n].Easting, active.Points[(i + 1) % n].Northing);
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double lenSq = dx * dx + dy * dy;
            if (lenSq < 16) continue;
            double t = Math.Clamp(((screenPos.X - a.X) * dx + (screenPos.Y - a.Y) * dy) / lenSq, 0.08, 0.92);
            double px = a.X + t * dx, py = a.Y + t * dy;
            double d = Math.Sqrt((screenPos.X - px) * (screenPos.X - px) + (screenPos.Y - py) * (screenPos.Y - py));
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx = i;
                projected = new WorldPoint(
                    active.Points[i].Easting + t * (active.Points[(i + 1) % n].Easting - active.Points[i].Easting),
                    active.Points[i].Northing + t * (active.Points[(i + 1) % n].Northing - active.Points[i].Northing));
            }
        }
        return bestIdx;
    }

    private int FindActiveFeaturePointAt(Point screenPos, double hitRadiusPx)
    {
        var active = ActiveFeature;
        if (active == null || !active.IsVisible) return -1;

        double bestDistSq = hitRadiusPx * hitRadiusPx;
        int bestIdx = -1;
        for (int i = 0; i < active.Points.Count; i++)
        {
            Point sp = WorldToScreen(active.Points[i].Easting, active.Points[i].Northing);
            double d2 = (sp.X - screenPos.X) * (sp.X - screenPos.X) + (sp.Y - screenPos.Y) * (sp.Y - screenPos.Y);
            if (d2 < bestDistSq) { bestDistSq = d2; bestIdx = i; }
        }
        return bestIdx;
    }

    private void UpdateMeasurementText()
    {
        if (ToolMode == CanvasToolMode.Ruler && _measurePoints.Count >= 2)
        {
            double totalDist = 0, lastDist = 0, lastAz = 0;
            for (int i = 0; i < _measurePoints.Count - 1; i++)
            {
                double dx = _measurePoints[i + 1].X - _measurePoints[i].X;
                double dy = _measurePoints[i + 1].Y - _measurePoints[i].Y;
                lastDist = Math.Sqrt(dx * dx + dy * dy);
                totalDist += lastDist;
                lastAz = Math.Atan2(dx, dy) * 180.0 / Math.PI;
                if (lastAz < 0) lastAz += 360.0;
            }
            MeasurementUpdated?.Invoke(
                $"خط‌کش چندنقطه‌ای ({_measurePoints.Count} نقطه): مجموع = {PersianTextHelper.FormatNumber(totalDist, 2, UsePersianDigits)} متر | آخرین ضلع = {PersianTextHelper.FormatNumber(lastDist, 2, UsePersianDigits)} متر | آزیموت = {PersianTextHelper.FormatPlainNumber(lastAz, 1, UsePersianDigits)}°");
        }
        else if (ToolMode == CanvasToolMode.AngleMeasure && _measurePoints.Count == 3)
        {
            var a = _measurePoints[0]; var v = _measurePoints[1]; var b = _measurePoints[2];
            double v1x = a.X - v.X, v1y = a.Y - v.Y;
            double v2x = b.X - v.X, v2y = b.Y - v.Y;
            double l1 = Math.Sqrt(v1x * v1x + v1y * v1y);
            double l2 = Math.Sqrt(v2x * v2x + v2y * v2y);
            if (l1 > 1e-9 && l2 > 1e-9)
            {
                double dot = Math.Clamp((v1x * v2x + v1y * v2y) / (l1 * l2), -1.0, 1.0);
                double deg = Math.Acos(dot) * 180.0 / Math.PI;
                MeasurementUpdated?.Invoke($"زاویه‌سنج: زاویه = {PersianTextHelper.FormatPlainNumber(deg, 2, UsePersianDigits)}°");
            }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var bgBrush = IsDarkBackground
            ? new SolidColorBrush(Color.FromRgb(18, 22, 29))
            : new SolidColorBrush(Color.FromRgb(248, 250, 252));
        dc.DrawRectangle(bgBrush, null, new Rect(0, 0, w, h));

        DrawSubtleGrid(dc, w, h);

        // 1. نقشه DWG با کش ۶۰ فریم
        if (_cadModel != null && ShowCadUnderlay)
        {
            if ((_isPanning || _isDeferringRebuild) && _cadBitmapCache != null && _cacheScale > 1e-9)
            {
                Point curOriginScreen = WorldToScreen(_cacheOriginX, _cacheOriginY);
                double sRatio = _scale / _cacheScale;
                double drawX = curOriginScreen.X - _cachePanX * sRatio;
                double drawY = curOriginScreen.Y - _cachePanY * sRatio;
                dc.DrawImage(_cadBitmapCache, new Rect(drawX, drawY, _cacheWidth * sRatio, _cacheHeight * sRatio));
            }
            else
            {
                if (_cadCacheDirty || _cadBitmapCache == null) RebuildCadBitmapCache(w, h);
                if (_cadBitmapCache != null) dc.DrawImage(_cadBitmapCache, new Rect(0, 0, w, h));
            }
        }

        // 2. هایلایت ابزار یافتن کاربری (کم‌رنگ کردن بقیه نقشه + برجسته‌سازی تمام قطعات هم‌رنگ در کل نقشه و راهنمای کناری)
        if (_landUseHighlight != null && _cadModel != null && ShowCadUnderlay)
        {
            RenderLandUseHighlight(dc, w, h, _landUseHighlight);
        }

        // 3. هایلایت قطعه زیر موس در حالت Pick Polyline
        if (ToolMode == CanvasToolMode.PickPolyline && _hoveredPickPolyline != null && _hoveredPickPolyline.Points.Count >= 2)
        {
            var sPts = _hoveredPickPolyline.Points.Select(p => WorldToScreen(p.X, p.Y)).ToList();
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(sPts[0], isFilled: _hoveredPickPolyline.IsClosed, isClosed: _hoveredPickPolyline.IsClosed);
                ctx.PolyLineTo(sPts.Skip(1).ToList(), true, true);
            }
            geo.Freeze();
            dc.DrawGeometry(
                _hoveredPickPolyline.IsClosed ? new SolidColorBrush(Color.FromArgb(65, 250, 204, 21)) : null,
                new Pen(new SolidColorBrush(Color.FromRgb(250, 204, 21)), 3.2), geo);
        }

        // 3.5 نقشه DWG دوم (مقایسه دوتایی با رنگ نارنجی-قرمز)
        if (_comparisonCadModel != null && _comparisonCadModel.HasGeometry)
        {
            var cmpPen = new Pen(new SolidColorBrush(Color.FromArgb(190, 249, 115, 22)), 1.35);
            cmpPen.Freeze();
            foreach (var pl in _comparisonCadModel.Polylines)
            {
                if (pl.Points.Count < 2) continue;
                var sp = pl.Points.Select(p => WorldToScreen(p.X, p.Y)).ToList();
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(sp[0], false, pl.IsClosed);
                    ctx.PolyLineTo(sp.Skip(1).ToList(), true, false);
                }
                geo.Freeze();
                dc.DrawGeometry(null, cmpPen, geo);
            }
        }

        // 4. محدوده‌ها و مالکین (با Viewport Culling + LOD برای مقیاس ۱۰۰۰+ محدوده)
        RenderGeoreferencedOverlaysOnCad(dc);
        RenderAllSurveyFeatures(dc, w, h);

        // 4.5 مقایسه بصری تاریخچه ملک (خط‌چین نارنجی نسخه قبلی)
        if (_diffGhostPoints != null && _diffGhostPoints.Count >= 2)
        {
            var gPts = _diffGhostPoints.Select(p => WorldToScreen(p.Easting, p.Northing)).ToList();
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(gPts[0], true, true);
                ctx.PolyLineTo(gPts.Skip(1).ToList(), true, true);
            }
            geo.Freeze();
            var dashPen = new Pen(new SolidColorBrush(Color.FromRgb(251, 146, 60)), 2.4) { DashStyle = DashStyles.Dash };
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(35, 251, 146, 60)), dashPen, geo);
        }

        // 5. دایمنشن‌های مهندسی (دائمی + پیش‌نمایش زنده)
        RenderDimensions(dc);
        RenderV18Overlays(dc);
        if (_liveGpsUtm.HasValue)
        {
            var gp = WorldToScreen(_liveGpsUtm.Value.X, _liveGpsUtm.Value.Y);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(60, 56, 189, 248)), null, gp, 16, 16);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(14, 165, 233)), new Pen(Brushes.White, 2.2), gp, 6.5, 6.5);
        }

        if (_isDrawingPlotRect)
        {
            var r = new Rect(_plotRectStart, _plotRectCurrent);
            var plotFill = new SolidColorBrush(Color.FromArgb(40, 56, 189, 248));
            var plotPen = new Pen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), 2.0) { DashStyle = DashStyles.Dash };
            dc.DrawRectangle(plotFill, plotPen, r);
        }

        // 6. پین‌ها و یادداشت‌های نقشه
        RenderPins(dc);

        // 7. هایلایت نتیجه جستجوی متن DWG
        if (_searchHighlightPoint.HasValue)
        {
            Point sp = WorldToScreen(_searchHighlightPoint.Value.X, _searchHighlightPoint.Value.Y);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(55, 250, 204, 21)),
                new Pen(new SolidColorBrush(Color.FromRgb(250, 204, 21)), 2.5), sp, 18, 18);
            dc.DrawEllipse(Brushes.OrangeRed, new Pen(Brushes.White, 1.5), sp, 4.5, 4.5);
            if (!string.IsNullOrWhiteSpace(_searchHighlightLabel))
                DrawBadge(dc, new Point(sp.X, sp.Y - 26), $"🔍 {_searchHighlightLabel}", Color.FromArgb(235, 180, 83, 9), Colors.White, 11.5, FontWeights.Bold);
        }

        RenderMeasurementOverlay(dc);
        if (_activeSnap.HasValue) RenderSnapIndicator(dc, _activeSnap.Value);

        bool anyPoints = _features.Any(f => f.Points.Count > 0);
        if ((_cadModel == null || !_cadModel.HasGeometry) && !anyPoints && _pins.Count == 0)
        {
            var hintColor = IsDarkBackground ? Color.FromRgb(140, 155, 175) : Color.FromRgb(100, 116, 139);
            var ft = CreateFormattedText("برای شروع، یک فایل DWG / DXF باز کنید یا مختصات UTM / Lat-Lon وارد نمایید", 14, hintColor, FontWeights.Medium);
            dc.DrawText(ft, new Point((w - ft.Width) * 0.5, (h - ft.Height) * 0.5));
        }
    }

    private void RenderLandUseHighlight(DrawingContext dc, double w, double h, LandUseMatchInfo info)
    {
        // پرده ملایم برای برجسته‌شدن قطعات هم‌کاربری و کادر راهنمای کناری
        dc.DrawRectangle(new SolidColorBrush(IsDarkBackground ? Color.FromArgb(145, 8, 12, 20) : Color.FromArgb(150, 255, 255, 255)),
            null, new Rect(0, 0, w, h));

        WorldPoint tl = ScreenToWorld(new Point(-30, -30));
        WorldPoint br = ScreenToWorld(new Point(w + 30, h + 30));
        double vMinX = Math.Min(tl.X, br.X), vMaxX = Math.Max(tl.X, br.X);
        double vMinY = Math.Min(tl.Y, br.Y), vMaxY = Math.Max(tl.Y, br.Y);

        var fillBrush = new SolidColorBrush(Color.FromArgb(235, info.Color.R, info.Color.G, info.Color.B));
        fillBrush.Freeze();
        var glowPen = new Pen(new SolidColorBrush(Color.FromRgb(250, 204, 21)), 2.2);
        glowPen.Freeze();

        var hIndices = _cadModel!.SpatialGrid?.QueryHatches(vMinX, vMinY, vMaxX, vMaxY);
        int hCount = hIndices?.Count ?? _cadModel.Hatches.Count;

        for (int i = 0; i < hCount; i++)
        {
            var hatch = _cadModel.Hatches[hIndices != null ? hIndices[i] : i];
            if (!_visibleLayers.Contains(hatch.LayerName) || hatch.Loops.Count == 0) continue;
            if (!IsMatchingLandUseColor(hatch.Color, info.Color)) continue;
            if (hatch.MaxX < vMinX || hatch.MinX > vMaxX || hatch.MaxY < vMinY || hatch.MinY > vMaxY) continue;

            var geo = new StreamGeometry { FillRule = FillRule.EvenOdd };
            bool hasLoop = false;
            using (var ctx = geo.Open())
            {
                foreach (var loop in hatch.Loops)
                {
                    if (loop.Count < 3) continue;
                    var sPts = new Point[loop.Count];
                    for (int k = 0; k < loop.Count; k++) sPts[k] = WorldToScreen(loop[k].X, loop[k].Y);
                    ctx.BeginFigure(sPts[0], true, true);
                    ctx.PolyLineTo(sPts.Skip(1).ToArray(), true, false);
                    hasLoop = true;
                }
            }
            if (!hasLoop) continue;
            geo.Freeze();
            dc.DrawGeometry(fillBrush, glowPen, geo);
        }
    }

    private void RenderDimensions(DrawingContext dc)
    {
        foreach (var d in _dimensions)
        {
            bool isSel = d.Id == SelectedDimensionId;
            Color dimColor = isSel ? Color.FromRgb(239, 68, 68) : ParseHexColor(d.ColorHex, Color.FromRgb(34, 197, 94));
            DrawSingleDimension(dc, new WorldPoint(d.X1, d.Y1), new WorldPoint(d.X2, d.Y2), d.OffsetDistance, dimColor, isSel);
        }

        if (ToolMode == CanvasToolMode.Dimension && _dimTempPoints.Count >= 1 && _hasMousePosition)
        {
            WorldPoint cur = _activeSnap.HasValue ? new WorldPoint(_activeSnap.Value.X, _activeSnap.Value.Y) : ScreenToWorld(_currentMouseScreen);
            if (_dimTempPoints.Count == 1)
            {
                Point p1 = WorldToScreen(_dimTempPoints[0].X, _dimTempPoints[0].Y);
                Point p2 = WorldToScreen(cur.X, cur.Y);
                var dashed = new Pen(Brushes.LimeGreen, 1.8) { DashStyle = DashStyles.Dash };
                dc.DrawLine(dashed, p1, p2);
            }
            else if (_dimTempPoints.Count == 2)
            {
                double off = ComputeSignedOffset(_dimTempPoints[0], _dimTempPoints[1], cur);
                DrawSingleDimension(dc, _dimTempPoints[0], _dimTempPoints[1], off, Color.FromRgb(250, 204, 21));
            }
        }
    }

    private void DrawSingleDimension(DrawingContext dc, WorldPoint p1, WorldPoint p2, double offsetWorld, Color color, bool isSelected = false)
    {
        double dx = p2.X - p1.X, dy = p2.Y - p1.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 1e-6) return;

        double nx = -dy / dist, ny = dx / dist;
        var o1 = new WorldPoint(p1.X + nx * offsetWorld, p1.Y + ny * offsetWorld);
        var o2 = new WorldPoint(p2.X + nx * offsetWorld, p2.Y + ny * offsetWorld);

        Point sp1 = WorldToScreen(p1.X, p1.Y);
        Point sp2 = WorldToScreen(p2.X, p2.Y);
        Point so1 = WorldToScreen(o1.X, o1.Y);
        Point so2 = WorldToScreen(o2.X, o2.Y);

        var extPen = new Pen(new SolidColorBrush(Color.FromArgb(180, color.R, color.G, color.B)), 1.2) { DashStyle = DashStyles.Dot };
        var mainPen = new Pen(new SolidColorBrush(color), isSelected ? 3.2 : 2.0);
        dc.DrawLine(extPen, sp1, so1);
        dc.DrawLine(extPen, sp2, so2);
        dc.DrawLine(mainPen, so1, so2);

        // تیک‌های مهندسی دو سر خط اندازه
        dc.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.White, 1.0), so1, 3.5, 3.5);
        dc.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.White, 1.0), so2, 3.5, 3.5);

        Point mid = new((so1.X + so2.X) * 0.5, (so1.Y + so2.Y) * 0.5);
        DrawBadge(dc, mid, $"{PersianTextHelper.FormatNumber(dist, 2, UsePersianDigits)} m",
            Color.FromArgb(230, 15, 23, 42), color, 11.0, FontWeights.Bold, color);
    }

    private void RenderPins(DrawingContext dc)
    {
        foreach (var pin in _pins)
        {
            Point sp = WorldToScreen(pin.Easting, pin.Northing);
            bool isSel = pin.Id == SelectedPinId;
            Color c = isSel ? Color.FromRgb(239, 68, 68) : ParseHexColor(pin.ColorHex, Color.FromRgb(245, 158, 11));
            if (isSel)
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(65, 239, 68, 68)), new Pen(new SolidColorBrush(c), 2.0), sp, 11.5, 11.5);
            dc.DrawEllipse(new SolidColorBrush(c), new Pen(Brushes.White, 2.0), sp, 6.5, 6.5);
            string label = string.IsNullOrWhiteSpace(pin.Note) ? $"📌 {pin.Title}" : $"📌 {pin.Title} — {pin.Note}";
            DrawBadge(dc, new Point(sp.X, sp.Y - 22), label, Color.FromArgb(230, 30, 41, 59), Colors.White, 11.0, FontWeights.SemiBold, c);
        }
    }

    private CadDimensionItem? FindDimensionAt(Point screenPos, double hitTolerancePx = 12.0)
    {
        for (int i = _dimensions.Count - 1; i >= 0; i--)
        {
            var d = _dimensions[i];
            double dx = d.X2 - d.X1, dy = d.Y2 - d.Y1;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 1e-6) continue;
            double nx = -dy / dist, ny = dx / dist;
            Point sp1 = WorldToScreen(d.X1, d.Y1);
            Point sp2 = WorldToScreen(d.X2, d.Y2);
            Point so1 = WorldToScreen(d.X1 + nx * d.OffsetDistance, d.Y1 + ny * d.OffsetDistance);
            Point so2 = WorldToScreen(d.X2 + nx * d.OffsetDistance, d.Y2 + ny * d.OffsetDistance);
            Point mid = new((so1.X + so2.X) * 0.5, (so1.Y + so2.Y) * 0.5);

            if ((Math.Abs(screenPos.X - mid.X) <= 38.0 && Math.Abs(screenPos.Y - mid.Y) <= 16.0) ||
                DistPointToSegmentScreen(screenPos, so1, so2) <= hitTolerancePx ||
                DistPointToSegmentScreen(screenPos, sp1, so1) <= 9.0 ||
                DistPointToSegmentScreen(screenPos, sp2, so2) <= 9.0)
                return d;
        }
        return null;
    }

    private MapAnnotationPin? FindPinAt(Point screenPos)
    {
        for (int i = _pins.Count - 1; i >= 0; i--)
        {
            var pin = _pins[i];
            Point sp = WorldToScreen(pin.Easting, pin.Northing);
            double d2 = (screenPos.X - sp.X) * (screenPos.X - sp.X) + (screenPos.Y - sp.Y) * (screenPos.Y - sp.Y);
            if (d2 <= 16.0 * 16.0 || (Math.Abs(screenPos.X - sp.X) <= 64.0 && Math.Abs(screenPos.Y - (sp.Y - 22.0)) <= 16.0))
                return pin;
        }
        return null;
    }

    private static double DistPointToSegmentScreen(Point p, Point a, Point b)
    {
        double vx = b.X - a.X, vy = b.Y - a.Y;
        double lenSq = vx * vx + vy * vy;
        if (lenSq < 1e-9) return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
        double t = Math.Clamp(((p.X - a.X) * vx + (p.Y - a.Y) * vy) / lenSq, 0.0, 1.0);
        double px = a.X + t * vx, py = a.Y + t * vy;
        return Math.Sqrt((p.X - px) * (p.X - px) + (p.Y - py) * (p.Y - py));
    }

    private void TryShowAnnotationContextMenu(Point screenPos)
    {
        var hitDim = FindDimensionAt(screenPos);
        if (hitDim != null)
        {
            SelectedDimensionId = hitDim.Id;
            SelectedPinId = null;
            DimensionSelected?.Invoke(hitDim.Id);
            PinSelected?.Invoke(null);
            InvalidateVisual();

            var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft, FontFamily = App.PersianFontFamily };
            var miDel = new MenuItem { Header = $"🗑️ حذف این دایمنشن ({PersianTextHelper.FormatNumber(hitDim.PlanarDistance, 2, UsePersianDigits)} متر)" };
            miDel.Click += (_, _) => DimensionDeleteRequested?.Invoke(hitDim.Id);
            menu.Items.Add(miDel);

            if (_dimensions.Count > 1)
            {
                menu.Items.Add(new Separator());
                var miAll = new MenuItem { Header = $"🧹 حذف همه دایمنشن‌ها ({_dimensions.Count} عدد)" };
                miAll.Click += (_, _) => ClearAllDimensionsRequested?.Invoke();
                menu.Items.Add(miAll);
            }

            menu.PlacementTarget = this;
            menu.IsOpen = true;
            return;
        }

        var hitPin = FindPinAt(screenPos);
        if (hitPin != null)
        {
            SelectedPinId = hitPin.Id;
            SelectedDimensionId = null;
            PinSelected?.Invoke(hitPin.Id);
            DimensionSelected?.Invoke(null);
            InvalidateVisual();

            var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft, FontFamily = App.PersianFontFamily };
            var miDel = new MenuItem { Header = $"🗑️ حذف این پین («{hitPin.Title}»)" };
            miDel.Click += (_, _) => PinDeleteRequested?.Invoke(hitPin.Id);
            menu.Items.Add(miDel);

            if (_pins.Count > 1)
            {
                menu.Items.Add(new Separator());
                var miAll = new MenuItem { Header = $"🧹 حذف همه پین‌ها ({_pins.Count} عدد)" };
                miAll.Click += (_, _) => ClearAllPinsRequested?.Invoke();
                menu.Items.Add(miAll);
            }

            menu.PlacementTarget = this;
            menu.IsOpen = true;
            return;
        }

        // منوی راست‌کلیک هوشمند و پویا بر اساس وضعیت فعلی پروژه
        WorldPoint wp = ScreenToWorld(screenPos);
        int hitVert = -1;
        var active = _features.FirstOrDefault(f => f.Id == _activeFeatureId);
        if (active != null)
        {
            for (int i = 0; i < active.Points.Count; i++)
            {
                var sp = WorldToScreen(active.Points[i].Easting, active.Points[i].Northing);
                if ((sp - screenPos).Length <= 11.0) { hitVert = i; break; }
            }
        }
        double tolW = 10.0 / Math.Max(1e-9, _scale);
        string? hitLayer = _cadModel != null && ShowCadUnderlay
            ? CadToolsService.HitTestDwgLayerAt(_cadModel, _visibleLayers, wp.X, wp.Y, tolW)
            : null;
        SmartContextMenuRequested?.Invoke(wp.X, wp.Y, hitVert, hitLayer);
    }

    private WorldPoint ApplyOrthoOrPolarConstraint(WorldPoint raw)
    {
        _lastGuideStart = null;
        _lastGuideEnd = null;
        _lastGuideLabel = string.Empty;

        var active = _features.FirstOrDefault(f => f.Id == _activeFeatureId);
        if (active == null || active.Points.Count == 0) return raw;
        var prev = active.Points[^1];
        double dx = raw.X - prev.Easting;
        double dy = raw.Y - prev.Northing;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 0.05) return raw;

        if (EnableOrtho)
        {
            WorldPoint snapped = Math.Abs(dx) >= Math.Abs(dy)
                ? new WorldPoint(raw.X, prev.Northing)
                : new WorldPoint(prev.Easting, raw.Y);
            _lastGuideStart = new WorldPoint(prev.Easting, prev.Northing);
            _lastGuideEnd = snapped;
            _lastGuideLabel = $"Ortho: {dist:F2}m";
            return snapped;
        }

        if (EnablePolarTracking)
        {
            double angDeg = Math.Atan2(dy, dx) * 180.0 / Math.PI;
            double nearest15 = Math.Round(angDeg / 15.0) * 15.0;
            if (Math.Abs(angDeg - nearest15) <= 4.0)
            {
                double rad = nearest15 * Math.PI / 180.0;
                var snapped = new WorldPoint(prev.Easting + dist * Math.Cos(rad), prev.Northing + dist * Math.Sin(rad));
                _lastGuideStart = new WorldPoint(prev.Easting, prev.Northing);
                _lastGuideEnd = snapped;
                _lastGuideLabel = $"Polar {nearest15:0}° | {dist:F2}m";
                return snapped;
            }
        }

        return raw;
    }

    private void RenderV18Overlays(DrawingContext dc)
    {
        // 1. هاشور قرمز محدوده‌های تداخل / معارض
        if (CustomOverlapHighlights != null && CustomOverlapHighlights.Count > 0)
        {
            var redPen = new Pen(new SolidColorBrush(Color.FromRgb(239, 68, 68)), 2.2) { DashStyle = DashStyles.Dash };
            var redFill = new SolidColorBrush(Color.FromArgb(95, 239, 68, 68));
            foreach (var poly in CustomOverlapHighlights)
            {
                if (poly.Count < 3) continue;
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    var p0 = WorldToScreen(poly[0].X, poly[0].Y);
                    ctx.BeginFigure(p0, true, true);
                    for (int i = 1; i < poly.Count; i++)
                        ctx.LineTo(WorldToScreen(poly[i].X, poly[i].Y), true, true);
                }
                geo.Freeze();
                dc.DrawGeometry(redFill, redPen, geo);
            }
        }

        // 2. مساحت‌سنجی سریع موقت (AA)
        if (ToolMode == CanvasToolMode.AreaMeasure && _measurePoints.Count >= 2)
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(WorldToScreen(_measurePoints[0].X, _measurePoints[0].Y), _measurePoints.Count >= 3, _measurePoints.Count >= 3);
                for (int i = 1; i < _measurePoints.Count; i++)
                    ctx.LineTo(WorldToScreen(_measurePoints[i].X, _measurePoints[i].Y), true, true);
            }
            geo.Freeze();
            dc.DrawGeometry(
                new SolidColorBrush(Color.FromArgb(65, 16, 185, 129)),
                new Pen(new SolidColorBrush(Color.FromRgb(52, 211, 153)), 2.0) { DashStyle = DashStyles.Dash },
                geo);
        }

        // 3. پیش‌نمایش خط راهنمای Ortho / Polar در حالت ثبت نقطه
        if (ToolMode == CanvasToolMode.AddPoint && _hasMousePosition && (EnableOrtho || EnablePolarTracking))
        {
            var curW = ScreenToWorld(_currentMouseScreen);
            ApplyOrthoOrPolarConstraint(curW);
            if (_lastGuideStart.HasValue && _lastGuideEnd.HasValue)
            {
                var p1 = WorldToScreen(_lastGuideStart.Value.X, _lastGuideStart.Value.Y);
                var p2 = WorldToScreen(_lastGuideEnd.Value.X, _lastGuideEnd.Value.Y);
                var guidePen = new Pen(new SolidColorBrush(Color.FromRgb(74, 222, 128)), 1.4) { DashStyle = DashStyles.Dot };
                dc.DrawLine(guidePen, p1, p2);
            }
        }

        // 4. پیش‌نمایش فلش یادداشت در حال ترسیم
        if (ToolMode == CanvasToolMode.AddLeader && _leaderTempTarget.HasValue && _hasMousePosition)
        {
            var p1 = WorldToScreen(_leaderTempTarget.Value.X, _leaderTempTarget.Value.Y);
            dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), 1.8) { DashStyle = DashStyles.Dash }, p1, _currentMouseScreen);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(56, 189, 248)), null, p1, 4, 4);
        }

        // 5. رندر یادداشت‌های فلش‌دار دائمی (Leader / Callout)
        if (Leaders != null && Leaders.Count > 0)
        {
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var typeface = new Typeface(App.PersianFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            foreach (var ld in Leaders)
            {
                Color c = Color.FromRgb(56, 189, 248);
                try { c = (Color)ColorConverter.ConvertFromString(ld.ColorHex); } catch { }
                var brush = new SolidColorBrush(c);
                var pen = new Pen(brush, 1.8);

                var spTarget = WorldToScreen(ld.TargetX, ld.TargetY);
                var spLabel = WorldToScreen(ld.LabelX, ld.LabelY);
                dc.DrawLine(pen, spTarget, spLabel);
                dc.DrawEllipse(brush, new Pen(Brushes.White, 1.2), spTarget, 4.2, 4.2);

                var ft = new FormattedText(ld.Text, System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.RightToLeft, typeface, 11.5, Brushes.White, dpi);
                double bw = ft.Width + 14;
                double bh = ft.Height + 8;
                var box = new Rect(spLabel.X - bw / 2.0, spLabel.Y - bh / 2.0, bw, bh);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(225, 15, 23, 42)), new Pen(brush, 1.2), box, 5, 5);
                dc.DrawText(ft, new Point(box.Right - 7, box.Top + 4));
            }
        }
    }

    private void RebuildCadBitmapCache(double w, double h)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        int pxW = Math.Max(1, (int)Math.Ceiling(w * dpi.DpiScaleX));
        int pxH = Math.Max(1, (int)Math.Ceiling(h * dpi.DpiScaleY));

        var dv = new DrawingVisual();
        using (var vdc = dv.RenderOpen()) RenderCadEntities(vdc, w, h);

        var rtb = new RenderTargetBitmap(pxW, pxH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();

        _cadBitmapCache = rtb;
        _cacheOriginX = _originX; _cacheOriginY = _originY;
        _cachePanX = _panOffsetX; _cachePanY = _panOffsetY;
        _cacheScale = _scale; _cacheWidth = w; _cacheHeight = h;
        _cadCacheDirty = false;
    }

    private void DrawSubtleGrid(DrawingContext dc, double w, double h)
    {
        var gridColor = IsDarkBackground ? Color.FromArgb(26, 148, 163, 184) : Color.FromArgb(30, 100, 116, 139);
        var pen = new Pen(new SolidColorBrush(gridColor), 0.7);
        pen.Freeze();
        double stepPx = 60.0;
        for (double x = _panOffsetX % stepPx; x < w; x += stepPx) dc.DrawLine(pen, new Point(x, 0), new Point(x, h));
        for (double y = _panOffsetY % stepPx; y < h; y += stepPx) dc.DrawLine(pen, new Point(0, y), new Point(w, y));
    }

    private Pen GetCachedPen(RgbColor rgb, bool isDefaultWhite, CadLinePattern pattern = CadLinePattern.Solid)
    {
        if (_cachedThemeIsDark != IsDarkBackground) { _penCache.Clear(); _fillCache.Clear(); _cachedThemeIsDark = IsDarkBackground; }
        Color c = ResolveThemeColor(rgb, isDefaultWhite);
        ulong key = ((ulong)pattern << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        if (!_penCache.TryGetValue(key, out var pen))
        {
            var brush = new SolidColorBrush(c); brush.Freeze();
            pen = new Pen(brush, 1.0);
            if (pattern == CadLinePattern.Dashed) pen.DashStyle = new DashStyle(new double[] { 6, 4 }, 0);
            else if (pattern == CadLinePattern.DashDot) pen.DashStyle = new DashStyle(new double[] { 8, 3, 2, 3 }, 0);
            else if (pattern == CadLinePattern.Dotted) pen.DashStyle = new DashStyle(new double[] { 1.5, 3 }, 0);
            pen.Freeze();
            _penCache[key] = pen;
        }
        return pen;
    }

    private Brush GetCachedFillBrush(RgbColor rgb, bool isDefaultWhite, bool isSolid = true)
    {
        if (_cachedThemeIsDark != IsDarkBackground) { _penCache.Clear(); _fillCache.Clear(); _cachedThemeIsDark = IsDarkBackground; }
        Color c = ResolveThemeColor(rgb, isDefaultWhite);
        ulong key = ((ulong)(isSolid ? 1 : 0) << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        if (!_fillCache.TryGetValue(key, out var brush))
        {
            if (isSolid) brush = new SolidColorBrush(Color.FromArgb(230, c.R, c.G, c.B));
            else
            {
                var dg = new DrawingGroup();
                dg.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb(105, c.R, c.G, c.B)), null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
                dg.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromArgb(215, c.R, c.G, c.B)), 1.0), new LineGeometry(new Point(0, 8), new Point(8, 0))));
                dg.Freeze();
                brush = new DrawingBrush(dg) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute };
            }
            brush.Freeze();
            _fillCache[key] = brush;
        }
        return brush;
    }

    private void RenderCadEntities(DrawingContext dc, double w, double h)
    {
        if (_cadModel == null) return;
        WorldPoint tl = ScreenToWorld(new Point(-40, -40));
        WorldPoint br = ScreenToWorld(new Point(w + 40, h + 40));
        double viewMinX = Math.Min(tl.X, br.X), viewMaxX = Math.Max(tl.X, br.X);
        double viewMinY = Math.Min(tl.Y, br.Y), viewMaxY = Math.Max(tl.Y, br.Y);
        double minWorldLod = 1.1 / Math.Max(1e-9, _scale);

        List<int>? hatchIndices = _cadModel.SpatialGrid?.QueryHatches(viewMinX, viewMinY, viewMaxX, viewMaxY);
        int hCount = hatchIndices?.Count ?? _cadModel.Hatches.Count;
        for (int idx = 0; idx < hCount; idx++)
        {
            var hatch = _cadModel.Hatches[hatchIndices != null ? hatchIndices[idx] : idx];
            if (!_visibleLayers.Contains(hatch.LayerName) || hatch.Loops.Count == 0) continue;
            if (hatch.MaxX < viewMinX || hatch.MinX > viewMaxX || hatch.MaxY < viewMinY || hatch.MinY > viewMaxY) continue;
            if ((hatch.MaxX - hatch.MinX) < minWorldLod && (hatch.MaxY - hatch.MinY) < minWorldLod) continue;

            var geo = new StreamGeometry { FillRule = FillRule.EvenOdd };
            bool hasLoop = false;
            using (var ctx = geo.Open())
            {
                foreach (var loop in hatch.Loops)
                {
                    if (loop.Count < 3) continue;
                    var sPts = new Point[loop.Count];
                    for (int i = 0; i < loop.Count; i++) sPts[i] = WorldToScreen(loop[i].X, loop[i].Y);
                    ctx.BeginFigure(sPts[0], isFilled: true, isClosed: true);
                    ctx.PolyLineTo(sPts.Skip(1).ToArray(), isStroked: false, isSmoothJoin: false);
                    hasLoop = true;
                }
            }
            if (!hasLoop) continue;
            geo.Freeze();
            dc.DrawGeometry(GetCachedFillBrush(hatch.Color, hatch.IsDefaultWhite, hatch.IsSolid), null, geo);
        }

        List<int>? polyIndices = _cadModel.SpatialGrid?.QueryPolylines(viewMinX, viewMinY, viewMaxX, viewMaxY);
        int pCount = polyIndices?.Count ?? _cadModel.Polylines.Count;
        for (int pass = 0; pass < 2; pass++)
        {
            bool drawFilledPass = (pass == 0);
            for (int idx = 0; idx < pCount; idx++)
            {
                var poly = _cadModel.Polylines[polyIndices != null ? polyIndices[idx] : idx];
                if (poly.IsFilled != drawFilledPass) continue;
                if (poly.Points.Count < 2 || !_visibleLayers.Contains(poly.LayerName)) continue;
                if (poly.MaxX < viewMinX || poly.MinX > viewMaxX || poly.MaxY < viewMinY || poly.MinY > viewMaxY) continue;
                if ((poly.MaxX - poly.MinX) < minWorldLod && (poly.MaxY - poly.MinY) < minWorldLod) continue;

                int nPts = poly.Points.Count;
                if (nPts == 2 && !poly.IsFilled && poly.WorldWidth <= 0)
                {
                    dc.DrawLine(GetCachedPen(poly.Color, poly.IsDefaultWhite, poly.LinePattern),
                        WorldToScreen(poly.Points[0].X, poly.Points[0].Y),
                        WorldToScreen(poly.Points[1].X, poly.Points[1].Y));
                    continue;
                }

                var screenPts = new Point[nPts];
                for (int i = 0; i < nPts; i++) screenPts[i] = WorldToScreen(poly.Points[i].X, poly.Points[i].Y);

                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(screenPts[0], isFilled: poly.IsFilled, isClosed: poly.IsClosed || poly.IsFilled);
                    ctx.PolyLineTo(screenPts.Skip(1).ToArray(), !poly.IsFilled, false);
                }
                geo.Freeze();

                if (poly.IsFilled)
                    dc.DrawGeometry(GetCachedFillBrush(poly.Color, poly.IsDefaultWhite), null, geo);
                else if (poly.WorldWidth > 0)
                {
                    double pxWidth = Math.Clamp(poly.WorldWidth * _scale, 1.0, 80.0);
                    Color c = ResolveThemeColor(poly.Color, poly.IsDefaultWhite);
                    var widePen = new Pen(new SolidColorBrush(Color.FromArgb(220, c.R, c.G, c.B)), pxWidth)
                    {
                        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
                    };
                    widePen.Freeze();
                    dc.DrawGeometry(null, widePen, geo);
                }
                else
                    dc.DrawGeometry(null, GetCachedPen(poly.Color, poly.IsDefaultWhite, poly.LinePattern), geo);
            }
        }

        for (int i = 0; i < _cadModel.Circles.Count; i++)
        {
            var circle = _cadModel.Circles[i];
            if (!_visibleLayers.Contains(circle.LayerName)) continue;
            if (circle.CenterX + circle.Radius < viewMinX || circle.CenterX - circle.Radius > viewMaxX ||
                circle.CenterY + circle.Radius < viewMinY || circle.CenterY - circle.Radius > viewMaxY) continue;
            double r = circle.Radius * _scale;
            if (r < 0.7) continue;
            dc.DrawEllipse(null, GetCachedPen(circle.Color, circle.IsDefaultWhite), WorldToScreen(circle.CenterX, circle.CenterY), r, r);
        }

        for (int i = 0; i < _cadModel.Texts.Count; i++)
        {
            var txt = _cadModel.Texts[i];
            if (!_visibleLayers.Contains(txt.LayerName) || string.IsNullOrWhiteSpace(txt.CleanedText)) continue;
            double pxHeight = txt.Height * _scale;
            if (pxHeight < 5.0) continue;
            if (txt.X < viewMinX || txt.X > viewMaxX || txt.Y < viewMinY || txt.Y > viewMaxY) continue;

            Point p = WorldToScreen(txt.X, txt.Y);
            Color c = ResolveThemeColor(txt.Color, txt.IsDefaultWhite);
            var ft = CreateFormattedText(txt.CleanedText, Math.Clamp(pxHeight, 7.0, 48.0), c, FontWeights.Normal);
            double drawX = txt.HorizontalAlign switch
            {
                CadTextAlign.Right => p.X - ft.Width,
                CadTextAlign.Center => p.X - ft.Width * 0.5,
                _ => p.X
            };

            if (Math.Abs(txt.RotationDegrees) > 0.5)
            {
                dc.PushTransform(new RotateTransform(-txt.RotationDegrees, p.X, p.Y));
                dc.DrawText(ft, new Point(drawX, p.Y - ft.Height));
                dc.Pop();
            }
            else
                dc.DrawText(ft, new Point(drawX, p.Y - ft.Height));
        }
    }

    private void RenderAllSurveyFeatures(DrawingContext dc, double w, double h)
    {
        if (_features.Count == 0) return;

        WorldPoint tl = ScreenToWorld(new Point(-50, -50));
        WorldPoint br = ScreenToWorld(new Point(w + 50, h + 50));
        double viewMinX = Math.Min(tl.X, br.X), viewMaxX = Math.Max(tl.X, br.X);
        double viewMinY = Math.Min(tl.Y, br.Y), viewMaxY = Math.Max(tl.Y, br.Y);

        var ordered = _features
            .Where(f => f.IsVisible && f.Points.Count > 0)
            .OrderBy(f => f.Id == _activeFeatureId ? 1 : 0)
            .ToList();

        foreach (var feat in ordered)
        {
            bool isActive = feat.Id == _activeFeatureId;

            // حذف آنی محدوده‌های خارج از کادر فعلی (Viewport Culling برای ۱۰۰۰+ محدوده)
            if (!isActive && feat.HasBounds &&
                (feat.MaxX < viewMinX || feat.MinX > viewMaxX || feat.MaxY < viewMinY || feat.MinY > viewMaxY))
                continue;

            Color featColor = ParseHexColor(feat.ColorHex, Color.FromRgb(56, 189, 248));
            var metrics = feat.Metrics;

            if (feat.OffsetPolygon.Count >= 3)
            {
                var offScreen = feat.OffsetPolygon.Select(wp => WorldToScreen(wp.X, wp.Y)).ToList();
                var offGeo = new StreamGeometry();
                using (var ctx = offGeo.Open())
                {
                    ctx.BeginFigure(offScreen[0], isFilled: true, isClosed: true);
                    ctx.PolyLineTo(offScreen.Skip(1).ToList(), true, true);
                }
                offGeo.Freeze();

                Color offColor = feat.OffsetMeters >= 0 ? Color.FromRgb(251, 146, 60) : Color.FromRgb(236, 72, 153);
                var offFill = new SolidColorBrush(Color.FromArgb(isActive ? (byte)32 : (byte)20, offColor.R, offColor.G, offColor.B));
                var offPen = new Pen(new SolidColorBrush(offColor), isActive ? 2.0 : 1.4) { DashStyle = DashStyles.Dash };
                offPen.Freeze();
                dc.DrawGeometry(offFill, offPen, offGeo);
            }

            var screenPts = feat.Points.Select(p => WorldToScreen(p.Easting, p.Northing)).ToList();

            if (screenPts.Count >= 2)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(screenPts[0], isFilled: metrics.IsPolygonClosed, isClosed: metrics.IsPolygonClosed);
                    ctx.PolyLineTo(screenPts.Skip(1).ToList(), true, true);
                }
                geo.Freeze();

                Color strokeColor = metrics.HasSelfIntersection ? Color.FromRgb(239, 68, 68) : featColor;
                Brush? fill = metrics.IsPolygonClosed
                    ? new SolidColorBrush(Color.FromArgb(isActive ? (byte)52 : (byte)32, strokeColor.R, strokeColor.G, strokeColor.B))
                    : null;
                var pen = new Pen(new SolidColorBrush(strokeColor), isActive ? 2.8 : 2.0);
                pen.Freeze();
                dc.DrawGeometry(fill, pen, geo);
            }

            if (isActive && ShowEdgeDistances && metrics.Edges.Count > 0)
            {
                foreach (var edge in metrics.Edges)
                {
                    Point mid = WorldToScreen(edge.MidX, edge.MidY);
                    double len = UseGroundMeasurements ? edge.GroundLengthMeters : edge.PlanarLengthMeters;
                    DrawBadge(dc, mid, $"{PersianTextHelper.FormatNumber(len, 2, UsePersianDigits)} m",
                        Color.FromArgb(225, 15, 23, 42), Color.FromRgb(250, 204, 21), 11.5);
                }
            }

            if (isActive && ShowInteriorAngles && metrics.CornerAngles.Count > 0)
            {
                foreach (var ca in metrics.CornerAngles)
                {
                    Point p = WorldToScreen(ca.X, ca.Y);
                    DrawBadge(dc, new Point(p.X, p.Y + 20), $"{PersianTextHelper.FormatPlainNumber(ca.InteriorAngleDegrees, 1, UsePersianDigits)}°",
                        Color.FromArgb(190, 30, 41, 59), Color.FromRgb(167, 243, 208), 10);
                }
            }

            // نمایش نام مالک + مساحت (با LOD برای جلوگیری از شلوغی هنگام زوم‌آوت روی ۱۰۰۰ ملک)
            double pxSpan = feat.HasBounds ? Math.Max(feat.MaxX - feat.MinX, feat.MaxY - feat.MinY) * _scale : 100.0;
            if (feat.Points.Count >= 2 && (isActive || pxSpan >= 28.0))
            {
                Point center = WorldToScreen(metrics.CentroidX, metrics.CentroidY);
                string ownerTitle = feat.EffectiveOwnerName;
                string badgeText = metrics.IsPolygonClosed
                    ? $"{ownerTitle} | {PersianTextHelper.FormatNumber(UseGroundMeasurements ? metrics.GroundAreaSqMeters : metrics.PlanarAreaSqMeters, 2, UsePersianDigits)} m²"
                    : $"{ownerTitle} | {PersianTextHelper.FormatNumber(UseGroundMeasurements ? metrics.GroundPerimeterMeters : metrics.PlanarPerimeterMeters, 2, UsePersianDigits)} m";

                Color badgeBg = Color.FromArgb(isActive ? (byte)238 : (byte)200, (byte)(featColor.R * 0.45), (byte)(featColor.G * 0.45), (byte)(featColor.B * 0.45));
                DrawBadge(dc, center, badgeText, badgeBg, Colors.White, isActive ? 12.5 : 10.5, FontWeights.Bold, featColor);
            }

            if (isActive)
            {
                for (int i = 0; i < feat.Points.Count; i++)
                {
                    Point sp = screenPts[i];
                    bool isSelected = i == SelectedPointIndex;
                    double r = isSelected ? 7.5 : 5.5;
                    dc.DrawEllipse(isSelected ? Brushes.OrangeRed : new SolidColorBrush(Color.FromRgb(244, 63, 94)),
                        new Pen(Brushes.White, 2.0), sp, r, r);

                    DrawBadge(dc, new Point(sp.X + 18, sp.Y - 18), feat.Points[i].Label,
                        isSelected ? Color.FromRgb(234, 88, 12) : Color.FromRgb(30, 41, 59),
                        Colors.White, 12.0, FontWeights.Bold);
                }
            }
            else if (pxSpan >= 20.0)
            {
                var dotBrush = new SolidColorBrush(featColor); dotBrush.Freeze();
                var dotPen = new Pen(Brushes.White, 1.0); dotPen.Freeze();
                for (int i = 0; i < screenPts.Count; i++)
                    dc.DrawEllipse(dotBrush, dotPen, screenPts[i], 3.2, 3.2);
            }
        }

        if (_overlaps.Count > 0)
        {
            var hatchBrush = CreateRedOverlapHatchBrush();
            var redPen = new Pen(new SolidColorBrush(Color.FromRgb(239, 68, 68)), 2.2);
            redPen.Freeze();

            foreach (var ov in _overlaps)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    foreach (var poly in ov.OverlapPolygons)
                    {
                        if (poly.Count < 3) continue;
                        var pts = poly.Select(p => WorldToScreen(p.X, p.Y)).ToList();
                        ctx.BeginFigure(pts[0], isFilled: true, isClosed: true);
                        ctx.PolyLineTo(pts.Skip(1).ToList(), true, false);
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(hatchBrush, null, geo);

                Point ovCenter = WorldToScreen(ov.CentroidX, ov.CentroidY);
                DrawBadge(dc, ovCenter,
                    $"⚠️ تداخل: {PersianTextHelper.FormatNumber(ov.OverlapAreaSqMeters, 2, UsePersianDigits)} m²",
                    Color.FromArgb(240, 153, 27, 27), Colors.White, 11.0, FontWeights.Bold, Color.FromRgb(252, 165, 165));
            }
        }
    }

    private static Brush CreateRedOverlapHatchBrush()
    {
        var dg = new DrawingGroup();
        dg.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb(85, 220, 38, 38)), null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
        dg.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromArgb(220, 248, 113, 113)), 1.3), new LineGeometry(new Point(0, 8), new Point(8, 0))));
        dg.Freeze();
        var br = new DrawingBrush(dg) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute };
        br.Freeze();
        return br;
    }

    private static Color ParseHexColor(string? hex, Color fallback)
    {
        try { if (!string.IsNullOrWhiteSpace(hex)) return (Color)ColorConverter.ConvertFromString(hex); }
        catch { }
        return fallback;
    }

    private void RenderMeasurementOverlay(DrawingContext dc)
    {
        if (_measurePoints.Count == 0) return;
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(34, 197, 94)), 2.2) { DashStyle = DashStyles.Dash };
        var screenPts = _measurePoints.Select(p => WorldToScreen(p.X, p.Y)).ToList();

        for (int i = 0; i < screenPts.Count - 1; i++)
        {
            dc.DrawLine(pen, screenPts[i], screenPts[i + 1]);
            if (ToolMode == CanvasToolMode.Ruler)
            {
                double dx = _measurePoints[i + 1].X - _measurePoints[i].X;
                double dy = _measurePoints[i + 1].Y - _measurePoints[i].Y;
                double segLen = Math.Sqrt(dx * dx + dy * dy);
                var mid = new Point((screenPts[i].X + screenPts[i + 1].X) * 0.5, (screenPts[i].Y + screenPts[i + 1].Y) * 0.5);
                DrawBadge(dc, mid, $"{PersianTextHelper.FormatNumber(segLen, 2, UsePersianDigits)} m",
                    Color.FromArgb(220, 6, 78, 59), Color.FromRgb(167, 243, 208), 10.5);
            }
        }

        if (_hasMousePosition &&
            ((ToolMode == CanvasToolMode.Ruler && _measurePoints.Count >= 1) ||
             (ToolMode == CanvasToolMode.AngleMeasure && _measurePoints.Count is 1 or 2)))
        {
            Point liveEnd = _activeSnap.HasValue ? WorldToScreen(_activeSnap.Value.X, _activeSnap.Value.Y) : _currentMouseScreen;
            dc.DrawLine(pen, screenPts[^1], liveEnd);
        }

        foreach (var sp in screenPts)
            dc.DrawEllipse(Brushes.LimeGreen, new Pen(Brushes.White, 1.5), sp, 4.5, 4.5);
    }

    private void RenderSnapIndicator(DrawingContext dc, SnapCandidate snap)
    {
        Point sp = WorldToScreen(snap.X, snap.Y);
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(250, 204, 21)), 2.0);
        switch (snap.Kind)
        {
            case SnapPointKind.Center: dc.DrawEllipse(null, pen, sp, 7, 7); break;
            case SnapPointKind.Midpoint:
                var tri = new StreamGeometry();
                using (var ctx = tri.Open())
                {
                    ctx.BeginFigure(new Point(sp.X, sp.Y - 7), false, true);
                    ctx.LineTo(new Point(sp.X - 7, sp.Y + 6), true, false);
                    ctx.LineTo(new Point(sp.X + 7, sp.Y + 6), true, false);
                }
                tri.Freeze();
                dc.DrawGeometry(null, pen, tri);
                break;
            default: dc.DrawRectangle(null, pen, new Rect(sp.X - 6, sp.Y - 6, 12, 12)); break;
        }
    }

    private void DrawBadge(DrawingContext dc, Point center, string text, Color bg, Color fg, double fontSize, FontWeight? weight = null, Color? borderColor = null)
    {
        var ft = CreateFormattedText(text, fontSize, fg, weight ?? FontWeights.SemiBold);
        double padX = 6, padY = 2.5;
        var rect = new Rect(center.X - ft.Width * 0.5 - padX, center.Y - ft.Height * 0.5 - padY,
                            ft.Width + padX * 2, ft.Height + padY * 2);
        var bCol = borderColor ?? Color.FromArgb(95, 255, 255, 255);
        dc.DrawRoundedRectangle(new SolidColorBrush(bg), new Pen(new SolidColorBrush(bCol), 1.0), rect, 4, 4);
        dc.DrawText(ft, new Point(rect.X + padX, rect.Y + padY));
    }

    private FormattedText CreateFormattedText(string text, double fontSize, Color color, FontWeight weight)
    {
        var typeface = new Typeface(App.PersianFontFamily, FontStyles.Normal, weight, FontStretches.Normal);
        return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, fontSize,
            new SolidColorBrush(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    private Color ResolveThemeColor(RgbColor rgb, bool isDefaultWhite)
    {
        if (isDefaultWhite) return IsDarkBackground ? Color.FromRgb(235, 240, 248) : Color.FromRgb(20, 24, 31);
        if (!IsDarkBackground && rgb.R > 225 && rgb.G > 225 && rgb.B > 225) return Color.FromRgb(40, 48, 60);
        return Color.FromRgb(rgb.R, rgb.G, rgb.B);
    }

    private void RenderGeoreferencedOverlaysOnCad(DrawingContext dc)
    {
        if (GeoreferencedOverlays == null || GeoreferencedOverlays.Count == 0) return;
        foreach (var ov in GeoreferencedOverlays)
        {
            if (!ov.IsVisible || ov.ImagePixelWidth <= 0 || ov.ImagePixelHeight <= 0 || string.IsNullOrWhiteSpace(ov.ImagePath))
                continue;
            if (!_geoOverlayBitmapCache.TryGetValue(ov.ImagePath, out var bmp))
            {
                if (!System.IO.File.Exists(ov.ImagePath)) continue;
                try
                {
                    bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(ov.ImagePath, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    _geoOverlayBitmapCache[ov.ImagePath] = bmp;
                }
                catch { continue; }
            }

            var (e00, n00) = GeoreferenceService.PixelToUtm(ov, 0, 0);
            var (e10, n10) = GeoreferenceService.PixelToUtm(ov, ov.ImagePixelWidth, 0);
            var (e01, n01) = GeoreferenceService.PixelToUtm(ov, 0, ov.ImagePixelHeight);

            Point s00 = WorldToScreen(e00, n00);
            Point s10 = WorldToScreen(e10, n10);
            Point s01 = WorldToScreen(e01, n01);

            double m11 = (s10.X - s00.X) / ov.ImagePixelWidth;
            double m12 = (s10.Y - s00.Y) / ov.ImagePixelWidth;
            double m21 = (s01.X - s00.X) / ov.ImagePixelHeight;
            double m22 = (s01.Y - s00.Y) / ov.ImagePixelHeight;

            dc.PushOpacity(Math.Clamp(ov.Opacity, 0.05, 1.0));
            dc.PushTransform(new MatrixTransform(new Matrix(m11, m12, m21, m22, s00.X, s00.Y)));
            dc.DrawImage(bmp, new Rect(0, 0, ov.ImagePixelWidth, ov.ImagePixelHeight));
            dc.Pop();
            dc.Pop();
        }
    }
}
