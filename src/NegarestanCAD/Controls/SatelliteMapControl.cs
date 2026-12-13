using System.Windows.Controls;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Controls;

/// <summary>
/// کنترل بومی نقشه ماهواره‌ای نسخه 1.5.0 با زوم دیجیتال نرم تا 22 (روی تایل‌های موجود Esri/Google)،
/// Viewport Culling برای ۱۰۰۰+ محدوده، رندر دایمنشن‌ها، پین‌های یادداشت و تداخل املاک
/// </summary>
public class SatelliteMapControl : FrameworkElement
{
    private const double MaxDigitalZoom = 22.0;

    private double _centerLat = 25.135843248135032;
    private double _centerLon = 61.18867633933179;
    private double _zoom = 16.0;

    private IReadOnlyList<SurveyFeature> _features = Array.Empty<SurveyFeature>();
    private string? _activeFeatureId;
    private IReadOnlyList<FeatureOverlapInfo> _overlaps = Array.Empty<FeatureOverlapInfo>();
    private IReadOnlyList<CadDimensionItem> _dimensions = Array.Empty<CadDimensionItem>();
    private IReadOnlyList<MapAnnotationPin> _pins = Array.Empty<MapAnnotationPin>();
    private readonly List<GeoCoordinate> _measurePoints = new();
    private readonly List<WorldPoint> _dimTempPoints = new();

    private bool _isPanning;
    private int _draggingPointIndex = -1;
    private Point _lastMouseScreen;
    private Point _currentMouseScreen;
    private bool _hasMousePosition;
    private bool _tileRefreshPending;

    public SatelliteMapProvider Provider { get; set; } = SatelliteMapProvider.GoogleHybrid;
    public CanvasToolMode ToolMode { get; set; } = CanvasToolMode.Pan;
    public bool UseGroundMeasurements { get; set; } = true;
    public bool UsePersianDigits { get; set; } = false;
    public bool ShowEdgeDistances { get; set; } = true;
    public bool ShowInteriorAngles { get; set; } = true;
    public int SelectedPointIndex { get; set; } = -1;
    public int ActiveUtmZone { get; set; } = 41;
    public bool ActiveIsNorthern { get; set; } = true;

    public double CenterLat => _centerLat;
    public double CenterLon => _centerLon;
    public double Zoom => _zoom;

    public event Action<double, double, double>? ViewportChanged;
    public event Action<double, double>? CursorGeoMoved;
    public event Action<double, double>? PointClickedToAdd;
    public event Action? PointDragStarted;
    public event Action<int, double, double>? PointDragged;
    public event Action<int>? PointSelected;
    public event Action<double, double, int>? SmartContextMenuRequested;
    public event Action<int, double, double>? EdgeMidpointInsertRequested;
    public event Action<string>? MeasurementUpdated;
    public event Action<double, double, double, double>? PlotWindowSelected;
    public bool IsPlotWindowMode { get; set; }
    private (double Lat, double Lon)? _liveGpsGeo;
    public void SetLiveGpsLocation(double? lat, double? lon)
    {
        _liveGpsGeo = (lat.HasValue && lon.HasValue) ? (lat.Value, lon.Value) : null;
        InvalidateVisual();
    }
    private bool _isDrawingPlotRect;
    private Point _plotRectStart;
    private Point _plotRectCurrent;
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

    public CadRenderModel? CadOverlayModel { get; set; }
    public bool EnableDwgSwipeOverlay { get; set; }
    public double DwgOverlayOpacity { get; set; } = 0.72;
    public double SwipeSplitRatio { get; set; } = 0.55;

    // امکانات نسخه 1.7.0: اسلایدر مقایسه زمانی ماهواره، لایه WMS و تصاویر ژئورفرنس‌شده
    public bool EnableTemporalSwipe { get; set; }
    public string TemporalWaybackReleaseId { get; set; } = "13161";
    public string TemporalCompareLabel { get; set; } = "آرشیو ۲۰۱۸";
    public BitmapImage? WmsOverlayImage { get; set; }
    public (double minLat, double maxLat, double minLon, double maxLon) WmsOverlayBounds { get; set; }
    public double WmsOverlayOpacity { get; set; } = 0.72;
    public IReadOnlyList<GeoreferencedImageOverlay> GeoreferencedOverlays { get; set; } = Array.Empty<GeoreferencedImageOverlay>();
    private readonly Dictionary<string, BitmapImage> _geoOverlayBitmapCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _isDraggingSwipeHandle;
    private string? _draggingDimId;
    private string? _draggingPinId;

    public (double minLat, double maxLat, double minLon, double maxLon) GetVisibleGeoBounds()
    {
        double w = ActualWidth > 10 ? ActualWidth : 800;
        double h = ActualHeight > 10 ? ActualHeight : 600;
        var tl = ScreenToGeo(new Point(0, 0));
        var br = ScreenToGeo(new Point(w, h));
        return (Math.Min(tl.Latitude, br.Latitude), Math.Max(tl.Latitude, br.Latitude),
                Math.Min(tl.Longitude, br.Longitude), Math.Max(tl.Longitude, br.Longitude));
    }

    public string? SelectedDimensionId { get; set; }
    public string? SelectedPinId { get; set; }

    private Point _rightDownScreen;
    private bool _isRightPanning;
    private bool _rightDragged;

    public SatelliteMapControl()
    {
        FlowDirection = FlowDirection.LeftToRight;
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Cross;
    }

    private SurveyFeature? ActiveFeature =>
        _features.FirstOrDefault(f => f.Id == _activeFeatureId) ?? _features.FirstOrDefault();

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

    public void ClearMeasurements()
    {
        _measurePoints.Clear();
        _dimTempPoints.Clear();
        MeasurementUpdated?.Invoke(string.Empty);
        InvalidateVisual();
    }

    public void SetView(double lat, double lon, double zoom, bool raiseEvent = false)
    {
        _centerLat = Math.Clamp(lat, -85.0, 85.0);
        _centerLon = Math.Clamp(lon, -180.0, 180.0);
        _zoom = Math.Clamp(zoom, 2.0, MaxDigitalZoom);
        InvalidateVisual();

        if (raiseEvent) RaiseViewportChanged();
    }

    public void SetViewByCenterAndMetersPerPixel(double lat, double lon, double metersPerPixel, bool raiseEvent = false)
    {
        double targetZoom = SatelliteTileService.ZoomFromMetersPerPixel(lat, metersPerPixel);
        SetView(lat, lon, targetZoom, raiseEvent);
    }

    public void ZoomToFeature(SurveyFeature? feature, bool raiseEvent = true)
    {
        if (feature == null || feature.Points.Count == 0)
        {
            ZoomToAllVisibleFeatures(raiseEvent);
            return;
        }
        ZoomToPointsList(feature.Points, raiseEvent);
    }

    public void ZoomToAllVisibleFeatures(bool raiseEvent = true)
    {
        var allPts = _features.Where(f => f.IsVisible).SelectMany(f => f.Points).ToList();
        if (allPts.Count == 0) return;
        ZoomToPointsList(allPts, raiseEvent);
    }

    private void ZoomToPointsList(IReadOnlyList<SurveyPoint> pts, bool raiseEvent)
    {
        if (pts.Count == 0) return;
        double minLat = pts.Min(p => p.Latitude), maxLat = pts.Max(p => p.Latitude);
        double minLon = pts.Min(p => p.Longitude), maxLon = pts.Max(p => p.Longitude);
        double cLat = (minLat + maxLat) * 0.5, cLon = (minLon + maxLon) * 0.5;
        double w = ActualWidth > 20 ? ActualWidth : 700;
        double h = ActualHeight > 20 ? ActualHeight : 500;

        if (Math.Abs(maxLat - minLat) < 1e-6 && Math.Abs(maxLon - minLon) < 1e-6)
        {
            SetView(cLat, cLon, 18.0, raiseEvent);
            return;
        }

        double latSpanMeters = Math.Max(20.0, (maxLat - minLat) * 111320.0);
        double lonSpanMeters = Math.Max(20.0, (maxLon - minLon) * 111320.0 * Math.Cos(cLat * Math.PI / 180.0));
        double mpp = Math.Max(lonSpanMeters / (w * 0.78), latSpanMeters / (h * 0.78));
        SetViewByCenterAndMetersPerPixel(cLat, cLon, mpp, raiseEvent);
    }

    public Point GeoToScreen(double lat, double lon)
    {
        double w = ActualWidth > 1 ? ActualWidth : 600;
        double h = ActualHeight > 1 ? ActualHeight : 500;
        var (cpx, cpy) = SatelliteTileService.LatLonToWorldPixels(_centerLat, _centerLon, _zoom);
        var (px, py) = SatelliteTileService.LatLonToWorldPixels(lat, lon, _zoom);
        return new Point(w * 0.5 + (px - cpx), h * 0.5 + (py - cpy));
    }

    public GeoCoordinate ScreenToGeo(Point sp)
    {
        double w = ActualWidth > 1 ? ActualWidth : 600;
        double h = ActualHeight > 1 ? ActualHeight : 500;
        var (cpx, cpy) = SatelliteTileService.LatLonToWorldPixels(_centerLat, _centerLon, _zoom);
        double px = cpx + (sp.X - w * 0.5);
        double py = cpy + (sp.Y - h * 0.5);
        var (lat, lon) = SatelliteTileService.WorldPixelsToLatLon(px, py, _zoom);
        return new GeoCoordinate(lat, lon);
    }

    private void RaiseViewportChanged()
    {
        double mpp = SatelliteTileService.MetersPerPixel(_centerLat, _zoom);
        ViewportChanged?.Invoke(_centerLat, _centerLon, mpp);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Point mousePos = e.GetPosition(this);
        var geoBefore = ScreenToGeo(mousePos);

        double deltaZoom = e.Delta > 0 ? 0.35 : -0.35;
        _zoom = Math.Clamp(_zoom + deltaZoom, 2.0, MaxDigitalZoom);

        double w = ActualWidth > 1 ? ActualWidth : 600;
        double h = ActualHeight > 1 ? ActualHeight : 500;
        var (gpx, gpy) = SatelliteTileService.LatLonToWorldPixels(geoBefore.Latitude, geoBefore.Longitude, _zoom);
        double newCenterPx = gpx - (mousePos.X - w * 0.5);
        double newCenterPy = gpy - (mousePos.Y - h * 0.5);
        var (newLat, newLon) = SatelliteTileService.WorldPixelsToLatLon(newCenterPx, newCenterPy, _zoom);
        _centerLat = newLat;
        _centerLon = newLon;

        InvalidateVisual();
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

        if (e.ChangedButton == MouseButton.Left &&
            (ToolMode == CanvasToolMode.Pan || ToolMode == CanvasToolMode.AddPoint))
        {
            var activeFeat = _features.FirstOrDefault(f => f.Id == _activeFeatureId);
        int hitIdx = (activeFeat != null && !activeFeat.IsLocked) ? FindActiveFeaturePointAt(pos, 14.0) : -1;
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

        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2 && ToolMode == CanvasToolMode.Pan)
        {
            var g = ScreenToGeo(pos);
            var utm = CoordinateConverter.LatLonToUtm(g.Latitude, g.Longitude, ActiveUtmZone);
            foreach (var f in _features)
            {
                if (!f.IsVisible || f.Id == _activeFeatureId || !f.IsClosedPolygon || f.Points.Count < 3) continue;
                if (f.HasBounds && (utm.Easting < f.MinX || utm.Easting > f.MaxX || utm.Northing < f.MinY || utm.Northing > f.MaxY)) continue;
                if (GeometryAnalysisService.PointInPolygon(utm.Easting, utm.Northing, f.Points))
                {
                    FeatureSelectedByClick?.Invoke(f.Id);
                    e.Handled = true;
                    return;
                }
            }
        }

        if (e.ChangedButton == MouseButton.Left && ((EnableDwgSwipeOverlay && CadOverlayModel != null) || EnableTemporalSwipe))
        {
            double dividerX = ActualWidth * SwipeSplitRatio;
            if (Math.Abs(pos.X - dividerX) <= 14.0)
            {
                _isDraggingSwipeHandle = true;
                CaptureMouse();
                Cursor = Cursors.SizeWE;
                e.Handled = true;
                return;
            }
        }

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
            (e.ChangedButton == MouseButton.Left &&
             (ToolMode == CanvasToolMode.Pan || ToolMode == CanvasToolMode.PickPolyline || ToolMode == CanvasToolMode.LandUseInspector)))
        {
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
            var geo = ScreenToGeo(pos);
            if (ToolMode == CanvasToolMode.AddPoint)
            {
                PointClickedToAdd?.Invoke(geo.Latitude, geo.Longitude);
            }
            else if (ToolMode == CanvasToolMode.AddPin)
            {
                PinClickedToAdd?.Invoke(geo.Latitude, geo.Longitude);
            }
            else if (ToolMode == CanvasToolMode.Dimension)
            {
                var utm = CoordinateConverter.LatLonToUtm(geo.Latitude, geo.Longitude, ActiveUtmZone);
                var wp = new WorldPoint(utm.Easting, utm.Northing);
                if (_dimTempPoints.Count < 2)
                {
                    _dimTempPoints.Add(wp);
                    MeasurementUpdated?.Invoke(_dimTempPoints.Count == 1
                        ? "دایمنشن ماهواره: نقطه دوم را کلیک کنید..."
                        : "دایمنشن ماهواره: فاصله خط اندازه را تنظیم و کلیک سوم را بزنید...");
                    InvalidateVisual();
                }
                else
                {
                    var p1 = _dimTempPoints[0]; var p2 = _dimTempPoints[1];
                    double dx = p2.X - p1.X, dy = p2.Y - p1.Y;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    double off = len > 1e-6 ? ((wp.X - p1.X) * (-dy / len) + (wp.Y - p1.Y) * (dx / len)) : 3.0;
                    _dimTempPoints.Clear();
                    MeasurementUpdated?.Invoke(string.Empty);
                    DimensionCreated?.Invoke(p1.X, p1.Y, p2.X, p2.Y, off);
                    InvalidateVisual();
                }
            }
            else if (ToolMode == CanvasToolMode.Ruler)
            {
                if (e.ClickCount == 2) { ClearMeasurements(); return; }
                _measurePoints.Add(geo);
                UpdateMeasurementText();
                InvalidateVisual();
            }
            else if (ToolMode == CanvasToolMode.AngleMeasure)
            {
                if (_measurePoints.Count >= 3) _measurePoints.Clear();
                _measurePoints.Add(geo);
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

        if (_isDraggingSwipeHandle)
        {
            if (ActualWidth > 20)
                SwipeSplitRatio = Math.Clamp(pos.X / ActualWidth, 0.04, 0.96);
            InvalidateVisual();
            return;
        }

        if (_draggingDimId != null)
        {
            var dim = _dimensions.FirstOrDefault(d => d.Id == _draggingDimId);
            if (dim != null)
            {
                var g = ScreenToGeo(pos);
                var u = CoordinateConverter.LatLonToUtm(g.Latitude, g.Longitude, ActiveUtmZone);
                double dx = dim.X2 - dim.X1, dy = dim.Y2 - dim.Y1;
                double len = Math.Sqrt(dx * dx + dy * dy);
                double off = len > 1e-6 ? ((u.Easting - dim.X1) * (-dy / len) + (u.Northing - dim.Y1) * (dx / len)) : 3.0;
                DimensionOffsetDragged?.Invoke(_draggingDimId, off);
                InvalidateVisual();
            }
            return;
        }

        if (_draggingPinId != null)
        {
            var g = ScreenToGeo(pos);
            var u = CoordinateConverter.LatLonToUtm(g.Latitude, g.Longitude, ActiveUtmZone);
            PinDragged?.Invoke(_draggingPinId, u.Easting, u.Northing);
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
            double dx = pos.X - _lastMouseScreen.X;
            double dy = pos.Y - _lastMouseScreen.Y;
            _lastMouseScreen = pos;

            var (cpx, cpy) = SatelliteTileService.LatLonToWorldPixels(_centerLat, _centerLon, _zoom);
            var (newLat, newLon) = SatelliteTileService.WorldPixelsToLatLon(cpx - dx, cpy - dy, _zoom);
            _centerLat = newLat;
            _centerLon = newLon;

            InvalidateVisual();
            RaiseViewportChanged();
            return;
        }

        if (_draggingPointIndex >= 0)
        {
            var geo = ScreenToGeo(pos);
            PointDragged?.Invoke(_draggingPointIndex, geo.Latitude, geo.Longitude);
            CursorGeoMoved?.Invoke(geo.Latitude, geo.Longitude);
            return;
        }

        Cursor = (ToolMode == CanvasToolMode.Pan || ToolMode == CanvasToolMode.AddPoint) && FindActiveFeaturePointAt(pos, 14.0) >= 0
            ? Cursors.SizeAll
            : Cursors.Cross;

        var curGeo = ScreenToGeo(pos);
        CursorGeoMoved?.Invoke(curGeo.Latitude, curGeo.Longitude);

        if (_measurePoints.Count > 0 || _dimTempPoints.Count > 0)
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
            var g1 = ScreenToGeo(_plotRectStart);
            var g2 = ScreenToGeo(_plotRectCurrent);
            var u1 = CoordinateConverter.LatLonToUtm(g1.Latitude, g1.Longitude, ActiveUtmZone);
            var u2 = CoordinateConverter.LatLonToUtm(g2.Latitude, g2.Longitude, ActiveUtmZone);
            InvalidateVisual();
            if (Math.Abs(_plotRectCurrent.X - _plotRectStart.X) > 12 && Math.Abs(_plotRectCurrent.Y - _plotRectStart.Y) > 12)
            {
                PlotWindowSelected?.Invoke(
                    Math.Min(u1.Easting, u2.Easting), Math.Min(u1.Northing, u2.Northing),
                    Math.Max(u1.Easting, u2.Easting), Math.Max(u1.Northing, u2.Northing));
            }
            e.Handled = true;
            return;
        }
        if (_isDraggingSwipeHandle || _draggingDimId != null || _draggingPinId != null)
        {
            _isDraggingSwipeHandle = false;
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

            if (wasRightClick)
            {
                TryShowAnnotationContextMenu(e.GetPosition(this));
            }
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hasMousePosition = false;
        InvalidateVisual();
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
            var a = GeoToScreen(active.Points[i].Latitude, active.Points[i].Longitude);
            var b = GeoToScreen(active.Points[(i + 1) % n].Latitude, active.Points[(i + 1) % n].Longitude);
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
            Point sp = GeoToScreen(active.Points[i].Latitude, active.Points[i].Longitude);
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
                var u1 = CoordinateConverter.LatLonToUtm(_measurePoints[i].Latitude, _measurePoints[i].Longitude, ActiveUtmZone);
                var u2 = CoordinateConverter.LatLonToUtm(_measurePoints[i + 1].Latitude, _measurePoints[i + 1].Longitude, ActiveUtmZone);
                double dx = u2.Easting - u1.Easting, dy = u2.Northing - u1.Northing;
                lastDist = Math.Sqrt(dx * dx + dy * dy);
                totalDist += lastDist;
                lastAz = Math.Atan2(dx, dy) * 180.0 / Math.PI;
                if (lastAz < 0) lastAz += 360.0;
            }
            MeasurementUpdated?.Invoke(
                $"خط‌کش چندنقطه‌ای ماهواره ({_measurePoints.Count} نقطه): مجموع = {PersianTextHelper.FormatNumber(totalDist, 2, UsePersianDigits)} متر | آخرین ضلع = {PersianTextHelper.FormatNumber(lastDist, 2, UsePersianDigits)} متر");
        }
        else if (ToolMode == CanvasToolMode.AngleMeasure && _measurePoints.Count == 3)
        {
            var a = CoordinateConverter.LatLonToUtm(_measurePoints[0].Latitude, _measurePoints[0].Longitude, ActiveUtmZone);
            var v = CoordinateConverter.LatLonToUtm(_measurePoints[1].Latitude, _measurePoints[1].Longitude, ActiveUtmZone);
            var b = CoordinateConverter.LatLonToUtm(_measurePoints[2].Latitude, _measurePoints[2].Longitude, ActiveUtmZone);
            double v1x = a.Easting - v.Easting, v1y = a.Northing - v.Northing;
            double v2x = b.Easting - v.Easting, v2y = b.Northing - v.Northing;
            double l1 = Math.Sqrt(v1x * v1x + v1y * v1y), l2 = Math.Sqrt(v2x * v2x + v2y * v2y);
            if (l1 > 1e-9 && l2 > 1e-9)
            {
                double dot = Math.Clamp((v1x * v2x + v1y * v2y) / (l1 * l2), -1.0, 1.0);
                double deg = Math.Acos(dot) * 180.0 / Math.PI;
                MeasurementUpdated?.Invoke($"زاویه‌سنج ماهواره: زاویه = {PersianTextHelper.FormatPlainNumber(deg, 2, UsePersianDigits)}°");
            }
        }
    }

    private void RequestTileRepaint()
    {
        if (_tileRefreshPending) return;
        _tileRefreshPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _tileRefreshPending = false;
            InvalidateVisual();
        }, System.Windows.Threading.DispatcherPriority.Render);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(15, 23, 42)), null, new Rect(0, 0, w, h));

        int maxZ = SatelliteTileService.GetMaxZoom(Provider);
        int tileZ = Math.Clamp((int)Math.Floor(_zoom), 2, maxZ);
        double zoomScale = Math.Pow(2.0, _zoom - tileZ);
        double tileScreenSize = 256.0 * zoomScale;

        var (cpx, cpy) = SatelliteTileService.LatLonToWorldPixels(_centerLat, _centerLon, tileZ);
        int minTx = (int)Math.Floor((cpx - (w * 0.5) / zoomScale) / 256.0);
        int maxTx = (int)Math.Floor((cpx + (w * 0.5) / zoomScale) / 256.0);
        int minTy = (int)Math.Floor((cpy - (h * 0.5) / zoomScale) / 256.0);
        int maxTy = (int)Math.Floor((cpy + (h * 0.5) / zoomScale) / 256.0);
        int maxIdx = 1 << tileZ;

        for (int tx = minTx; tx <= maxTx; tx++)
        {
            for (int ty = minTy; ty <= maxTy; ty++)
            {
                if (ty < 0 || ty >= maxIdx) continue;
                int wrappedX = ((tx % maxIdx) + maxIdx) % maxIdx;
                double sx = w * 0.5 + (tx * 256.0 - cpx) * zoomScale;
                double sy = h * 0.5 + (ty * 256.0 - cpy) * zoomScale;
                var tileRect = new Rect(Math.Floor(sx), Math.Floor(sy), Math.Ceiling(tileScreenSize) + 0.8, Math.Ceiling(tileScreenSize) + 0.8);

                var bmp = SatelliteTileService.TryGetTile(Provider, tileZ, wrappedX, ty, RequestTileRepaint);
                if (bmp != null)
                {
                    dc.DrawImage(bmp, tileRect);
                }
                else
                {
                    // Fallback هوشمند و پویا از تایل والد (تا ۴ سطح پایین‌تر برای یافتن بالاترین زوم واقعی موجود در هر منطقه)
                    bool drawnFallback = false;
                    for (int deltaZ = 1; deltaZ <= 4 && tileZ - deltaZ >= 2; deltaZ++)
                    {
                        int factor = 1 << deltaZ;
                        var parentBmp = SatelliteTileService.TryGetTile(Provider, tileZ - deltaZ, wrappedX / factor, ty / factor, RequestTileRepaint);
                        if (parentBmp != null)
                        {
                            int rx = wrappedX % factor;
                            int ry = ty % factor;
                            dc.PushClip(new RectangleGeometry(tileRect));
                            var expanded = new Rect(
                                tileRect.X - rx * tileRect.Width,
                                tileRect.Y - ry * tileRect.Height,
                                tileRect.Width * factor,
                                tileRect.Height * factor);
                            dc.DrawImage(parentBmp, expanded);
                            dc.Pop();
                            drawnFallback = true;
                            break;
                        }
                    }

                    if (!drawnFallback)
                    {
                        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(22, 32, 48)),
                            new Pen(new SolidColorBrush(Color.FromArgb(40, 148, 163, 184)), 0.5), tileRect);
                    }
                }
            }
        }

        if (EnableTemporalSwipe)
            RenderTemporalWaybackSwipe(dc, w, h, tileZ, zoomScale, tileScreenSize, cpx, cpy, minTx, maxTx, minTy, maxTy, maxIdx);

        RenderGeoreferencedOverlays(dc);
        RenderWmsOverlay(dc);

        if (EnableDwgSwipeOverlay && CadOverlayModel != null)
            RenderDwgSwipeOverlay(dc, w, h);

        RenderAllSurveyOverlays(dc, w, h);
        RenderDimensions(dc);
        if (_liveGpsGeo.HasValue)
        {
            var gp = GeoToScreen(_liveGpsGeo.Value.Lat, _liveGpsGeo.Value.Lon);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(70, 56, 189, 248)), null, gp, 16, 16);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(14, 165, 233)), new Pen(Brushes.White, 2.2), gp, 6.5, 6.5);
        }

        if (_isDrawingPlotRect)
        {
            var r = new Rect(_plotRectStart, _plotRectCurrent);
            var plotFill = new SolidColorBrush(Color.FromArgb(40, 56, 189, 248));
            var plotPen = new Pen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), 2.0) { DashStyle = DashStyles.Dash };
            dc.DrawRectangle(plotFill, plotPen, r);
        }

        RenderPins(dc);
        RenderMeasureOverlay(dc);

        string digitalTag = _zoom > maxZ + 0.1 ? " (Digital)" : string.Empty;
        string info = $"{SatelliteTileService.GetAttributionText(Provider)}  |  Zoom {_zoom:F1}{digitalTag}";
        var ft = CreateFormattedText(info, 10, Color.FromRgb(226, 232, 240), FontWeights.Normal);
        var infoRect = new Rect(w - ft.Width - 18, h - ft.Height - 10, ft.Width + 12, ft.Height + 6);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(180, 15, 23, 42)), null, infoRect, 4, 4);
        dc.DrawText(ft, new Point(infoRect.X + 6, infoRect.Y + 3));
    }

    private void RenderDwgSwipeOverlay(DrawingContext dc, double w, double h)
    {
        if (CadOverlayModel == null) return;
        double splitX = w * Math.Clamp(SwipeSplitRatio, 0.04, 0.96);

        var tlGeo = ScreenToGeo(new Point(0, 0));
        var brGeo = ScreenToGeo(new Point(splitX, h));
        var u1 = CoordinateConverter.LatLonToUtm(tlGeo.Latitude, tlGeo.Longitude, ActiveUtmZone);
        var u2 = CoordinateConverter.LatLonToUtm(brGeo.Latitude, brGeo.Longitude, ActiveUtmZone);
        double minX = Math.Min(u1.Easting, u2.Easting) - 20;
        double maxX = Math.Max(u1.Easting, u2.Easting) + 20;
        double minY = Math.Min(u1.Northing, u2.Northing) - 20;
        double maxY = Math.Max(u1.Northing, u2.Northing) + 20;

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, splitX, h)));
        dc.PushOpacity(Math.Clamp(DwgOverlayOpacity, 0.15, 1.0));
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(95, 15, 23, 42)), null, new Rect(0, 0, splitX, h));

        int drawn = 0;
        var polyIdxs = CadOverlayModel.SpatialGrid?.QueryPolylines(minX, minY, maxX, maxY);
        int pCount = polyIdxs?.Count ?? CadOverlayModel.Polylines.Count;
        for (int i = 0; i < pCount && drawn < 8000; i++)
        {
            var pl = CadOverlayModel.Polylines[polyIdxs != null ? polyIdxs[i] : i];
            if (pl.Points.Count < 2) continue;
            if (pl.MaxX < minX || pl.MinX > maxX || pl.MaxY < minY || pl.MinY > maxY) continue;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                var g0 = CoordinateConverter.UtmToLatLon(pl.Points[0].X, pl.Points[0].Y, ActiveUtmZone, ActiveIsNorthern);
                ctx.BeginFigure(GeoToScreen(g0.Latitude, g0.Longitude), false, pl.IsClosed);
                var rest = new List<Point>(pl.Points.Count - 1);
                for (int k = 1; k < pl.Points.Count; k++)
                {
                    var gk = CoordinateConverter.UtmToLatLon(pl.Points[k].X, pl.Points[k].Y, ActiveUtmZone, ActiveIsNorthern);
                    rest.Add(GeoToScreen(gk.Latitude, gk.Longitude));
                }
                ctx.PolyLineTo(rest, true, true);
            }
            geo.Freeze();
            Color col = pl.IsDefaultWhite ? Color.FromRgb(56, 189, 248) : Color.FromRgb(pl.Color.R, pl.Color.G, pl.Color.B);
            var pen = new Pen(new SolidColorBrush(col), 1.4);
            pen.Freeze();
            dc.DrawGeometry(null, pen, geo);
            drawn++;
        }

        dc.Pop();
        dc.Pop();

        var divPen = new Pen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), 2.5);
        dc.DrawLine(divPen, new Point(splitX, 0), new Point(splitX, h));
        Point handle = new(splitX, h * 0.5);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(14, 165, 233)), new Pen(Brushes.White, 2.0), handle, 15, 15);
        DrawBadge(dc, handle, "◀ ▶", Colors.Transparent, Colors.White, 10.5, FontWeights.Bold, null);
        DrawBadge(dc, new Point(Math.Max(55, splitX - 58), 18), "طرح DWG", Color.FromArgb(220, 14, 165, 233), Colors.White, 10.0, FontWeights.Bold, null);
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
            var g = ScreenToGeo(_currentMouseScreen);
            var u = CoordinateConverter.LatLonToUtm(g.Latitude, g.Longitude, ActiveUtmZone);
            var cur = new WorldPoint(u.Easting, u.Northing);
            if (_dimTempPoints.Count == 1)
            {
                var g1 = CoordinateConverter.UtmToLatLon(_dimTempPoints[0].X, _dimTempPoints[0].Y, ActiveUtmZone, ActiveIsNorthern);
                dc.DrawLine(new Pen(Brushes.LimeGreen, 1.8) { DashStyle = DashStyles.Dash }, GeoToScreen(g1.Latitude, g1.Longitude), _currentMouseScreen);
            }
            else if (_dimTempPoints.Count == 2)
            {
                var p1 = _dimTempPoints[0]; var p2 = _dimTempPoints[1];
                double dx = p2.X - p1.X, dy = p2.Y - p1.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                double off = len > 1e-6 ? ((cur.X - p1.X) * (-dy / len) + (cur.Y - p1.Y) * (dx / len)) : 3.0;
                DrawSingleDimension(dc, p1, p2, off, Color.FromRgb(250, 204, 21));
            }
        }
    }

    private void DrawSingleDimension(DrawingContext dc, WorldPoint p1, WorldPoint p2, double offsetWorld, Color color, bool isSelected = false)
    {
        double dx = p2.X - p1.X, dy = p2.Y - p1.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 1e-6) return;

        double nx = -dy / dist, ny = dx / dist;
        var g1 = CoordinateConverter.UtmToLatLon(p1.X, p1.Y, ActiveUtmZone, ActiveIsNorthern);
        var g2 = CoordinateConverter.UtmToLatLon(p2.X, p2.Y, ActiveUtmZone, ActiveIsNorthern);
        var go1 = CoordinateConverter.UtmToLatLon(p1.X + nx * offsetWorld, p1.Y + ny * offsetWorld, ActiveUtmZone, ActiveIsNorthern);
        var go2 = CoordinateConverter.UtmToLatLon(p2.X + nx * offsetWorld, p2.Y + ny * offsetWorld, ActiveUtmZone, ActiveIsNorthern);

        Point sp1 = GeoToScreen(g1.Latitude, g1.Longitude), sp2 = GeoToScreen(g2.Latitude, g2.Longitude);
        Point so1 = GeoToScreen(go1.Latitude, go1.Longitude), so2 = GeoToScreen(go2.Latitude, go2.Longitude);

        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(180, color.R, color.G, color.B)), 1.2) { DashStyle = DashStyles.Dot }, sp1, so1);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(180, color.R, color.G, color.B)), 1.2) { DashStyle = DashStyles.Dot }, sp2, so2);
        dc.DrawLine(new Pen(new SolidColorBrush(color), isSelected ? 3.2 : 2.0), so1, so2);
        dc.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.White, 1.0), so1, 3.5, 3.5);
        dc.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.White, 1.0), so2, 3.5, 3.5);

        DrawBadge(dc, new Point((so1.X + so2.X) * 0.5, (so1.Y + so2.Y) * 0.5),
            $"{PersianTextHelper.FormatNumber(dist, 2, UsePersianDigits)} m",
            Color.FromArgb(230, 15, 23, 42), color, 10.5, FontWeights.Bold, color);
    }

    private void RenderPins(DrawingContext dc)
    {
        foreach (var pin in _pins)
        {
            Point sp = GeoToScreen(pin.Latitude, pin.Longitude);
            bool isSel = pin.Id == SelectedPinId;
            Color c = isSel ? Color.FromRgb(239, 68, 68) : ParseHexColor(pin.ColorHex, Color.FromRgb(245, 158, 11));
            if (isSel)
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(65, 239, 68, 68)), new Pen(new SolidColorBrush(c), 2.0), sp, 11.5, 11.5);
            dc.DrawEllipse(new SolidColorBrush(c), new Pen(Brushes.White, 2.0), sp, 6.0, 6.0);
            string label = string.IsNullOrWhiteSpace(pin.Note) ? $"📌 {pin.Title}" : $"📌 {pin.Title} — {pin.Note}";
            DrawBadge(dc, new Point(sp.X, sp.Y - 22), label, Color.FromArgb(230, 30, 41, 59), Colors.White, 10.5, FontWeights.SemiBold, c);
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
            var g1 = CoordinateConverter.UtmToLatLon(d.X1, d.Y1, ActiveUtmZone, ActiveIsNorthern);
            var g2 = CoordinateConverter.UtmToLatLon(d.X2, d.Y2, ActiveUtmZone, ActiveIsNorthern);
            var go1 = CoordinateConverter.UtmToLatLon(d.X1 + nx * d.OffsetDistance, d.Y1 + ny * d.OffsetDistance, ActiveUtmZone, ActiveIsNorthern);
            var go2 = CoordinateConverter.UtmToLatLon(d.X2 + nx * d.OffsetDistance, d.Y2 + ny * d.OffsetDistance, ActiveUtmZone, ActiveIsNorthern);
            Point sp1 = GeoToScreen(g1.Latitude, g1.Longitude), sp2 = GeoToScreen(g2.Latitude, g2.Longitude);
            Point so1 = GeoToScreen(go1.Latitude, go1.Longitude), so2 = GeoToScreen(go2.Latitude, go2.Longitude);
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
            Point sp = GeoToScreen(pin.Latitude, pin.Longitude);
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

        var geo = ScreenToGeo(screenPos);
        var utm = CoordinateConverter.LatLonToUtm(geo.Latitude, geo.Longitude, ActiveUtmZone);
        int hitVert = -1;
        var active = _features.FirstOrDefault(f => f.Id == _activeFeatureId);
        if (active != null)
        {
            for (int i = 0; i < active.Points.Count; i++)
            {
                var sp = GeoToScreen(active.Points[i].Latitude, active.Points[i].Longitude);
                if ((sp - screenPos).Length <= 11.0) { hitVert = i; break; }
            }
        }
        SmartContextMenuRequested?.Invoke(utm.Easting, utm.Northing, hitVert);
    }

    private void RenderAllSurveyOverlays(DrawingContext dc, double w, double h)
    {
        if (_features.Count == 0) return;

        var tlGeo = ScreenToGeo(new Point(-40, -40));
        var brGeo = ScreenToGeo(new Point(w + 40, h + 40));
        double minLat = Math.Min(tlGeo.Latitude, brGeo.Latitude), maxLat = Math.Max(tlGeo.Latitude, brGeo.Latitude);
        double minLon = Math.Min(tlGeo.Longitude, brGeo.Longitude), maxLon = Math.Max(tlGeo.Longitude, brGeo.Longitude);
        double mpp = SatelliteTileService.MetersPerPixel(_centerLat, _zoom);

        var ordered = _features
            .Where(f => f.IsVisible && f.Points.Count > 0)
            .OrderBy(f => f.Id == _activeFeatureId ? 1 : 0)
            .ToList();

        foreach (var feat in ordered)
        {
            bool isActive = feat.Id == _activeFeatureId;

            if (!isActive && feat.Points.Count > 0)
            {
                var p0 = feat.Points[0];
                if (p0.Latitude < minLat - 0.05 || p0.Latitude > maxLat + 0.05 ||
                    p0.Longitude < minLon - 0.05 || p0.Longitude > maxLon + 0.05)
                    continue;
            }

            Color featColor = ParseHexColor(feat.ColorHex, Color.FromRgb(250, 204, 21));
            var metrics = feat.Metrics;

            if (feat.OffsetPolygon.Count >= 3)
            {
                var offPts = feat.OffsetPolygon.Select(wp =>
                {
                    var g = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, ActiveUtmZone, ActiveIsNorthern);
                    return GeoToScreen(g.Latitude, g.Longitude);
                }).ToList();
                var offGeo = new StreamGeometry();
                using (var ctx = offGeo.Open())
                {
                    ctx.BeginFigure(offPts[0], isFilled: true, isClosed: true);
                    ctx.PolyLineTo(offPts.Skip(1).ToList(), true, true);
                }
                offGeo.Freeze();
                Color offColor = feat.OffsetMeters >= 0 ? Color.FromRgb(251, 146, 60) : Color.FromRgb(236, 72, 153);
                var offPen = new Pen(new SolidColorBrush(offColor), isActive ? 2.0 : 1.4) { DashStyle = DashStyles.Dash };
                offPen.Freeze();
                dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(35, offColor.R, offColor.G, offColor.B)), offPen, offGeo);
            }

            var screenPts = feat.Points.Select(p => GeoToScreen(p.Latitude, p.Longitude)).ToList();

            if (screenPts.Count >= 2)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(screenPts[0], isFilled: metrics.IsPolygonClosed, isClosed: metrics.IsPolygonClosed);
                    ctx.PolyLineTo(screenPts.Skip(1).ToList(), true, true);
                }
                geo.Freeze();

                Color stroke = metrics.HasSelfIntersection ? Color.FromRgb(248, 113, 113) : featColor;
                Brush? fill = metrics.IsPolygonClosed
                    ? new SolidColorBrush(Color.FromArgb(isActive ? (byte)55 : (byte)35, stroke.R, stroke.G, stroke.B))
                    : null;
                var pen = new Pen(new SolidColorBrush(stroke), isActive ? 2.8 : 2.0);
                pen.Freeze();
                dc.DrawGeometry(fill, pen, geo);
            }

            if (isActive && ShowEdgeDistances && metrics.Edges.Count > 0)
            {
                foreach (var edge in metrics.Edges)
                {
                    var midGeo = CoordinateConverter.UtmToLatLon(edge.MidX, edge.MidY, ActiveUtmZone, ActiveIsNorthern);
                    double len = UseGroundMeasurements ? edge.GroundLengthMeters : edge.PlanarLengthMeters;
                    DrawBadge(dc, GeoToScreen(midGeo.Latitude, midGeo.Longitude),
                        $"{PersianTextHelper.FormatNumber(len, 2, UsePersianDigits)} m",
                        Color.FromArgb(220, 15, 23, 42), Color.FromRgb(250, 204, 21), 11);
                }
            }

            double pxSpan = feat.HasBounds ? Math.Max(feat.MaxX - feat.MinX, feat.MaxY - feat.MinY) / Math.Max(1e-6, mpp) : 100.0;
            if (feat.Points.Count >= 2 && (isActive || pxSpan >= 28.0))
            {
                var cGeo = CoordinateConverter.UtmToLatLon(metrics.CentroidX, metrics.CentroidY, ActiveUtmZone, ActiveIsNorthern);
                string ownerTitle = feat.EffectiveOwnerName;
                string badgeText = metrics.IsPolygonClosed
                    ? $"{ownerTitle} | {PersianTextHelper.FormatNumber(UseGroundMeasurements ? metrics.GroundAreaSqMeters : metrics.PlanarAreaSqMeters, 2, UsePersianDigits)} m²"
                    : $"{ownerTitle} | {PersianTextHelper.FormatNumber(UseGroundMeasurements ? metrics.GroundPerimeterMeters : metrics.PlanarPerimeterMeters, 2, UsePersianDigits)} m";
                Color badgeBg = Color.FromArgb(isActive ? (byte)235 : (byte)200, (byte)(featColor.R * 0.42), (byte)(featColor.G * 0.42), (byte)(featColor.B * 0.42));
                DrawBadge(dc, GeoToScreen(cGeo.Latitude, cGeo.Longitude), badgeText, badgeBg, Colors.White, isActive ? 12.0 : 10.5, FontWeights.Bold, featColor);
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
                    DrawBadge(dc, new Point(sp.X + 16, sp.Y - 16), feat.Points[i].Label,
                        isSelected ? Color.FromRgb(234, 88, 12) : Color.FromRgb(15, 23, 42),
                        Colors.White, 12, FontWeights.Bold);
                }
            }
        }

        if (_overlaps.Count > 0)
        {
            var redPen = new Pen(new SolidColorBrush(Color.FromRgb(239, 68, 68)), 2.2); redPen.Freeze();
            var redFill = new SolidColorBrush(Color.FromArgb(110, 220, 38, 38)); redFill.Freeze();

            foreach (var ov in _overlaps)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    foreach (var poly in ov.OverlapPolygons)
                    {
                        if (poly.Count < 3) continue;
                        var pts = poly.Select(p =>
                        {
                            var g = CoordinateConverter.UtmToLatLon(p.X, p.Y, ActiveUtmZone, ActiveIsNorthern);
                            return GeoToScreen(g.Latitude, g.Longitude);
                        }).ToList();
                        ctx.BeginFigure(pts[0], isFilled: true, isClosed: true);
                        ctx.PolyLineTo(pts.Skip(1).ToList(), true, false);
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(redFill, redPen, geo);

                var cg = CoordinateConverter.UtmToLatLon(ov.CentroidX, ov.CentroidY, ActiveUtmZone, ActiveIsNorthern);
                DrawBadge(dc, GeoToScreen(cg.Latitude, cg.Longitude),
                    $"⚠️ تداخل: {PersianTextHelper.FormatNumber(ov.OverlapAreaSqMeters, 2, UsePersianDigits)} m²",
                    Color.FromArgb(240, 153, 27, 27), Colors.White, 10.5, FontWeights.Bold, Color.FromRgb(252, 165, 165));
            }
        }
    }

    private static Color ParseHexColor(string? hex, Color fallback)
    {
        try { if (!string.IsNullOrWhiteSpace(hex)) return (Color)ColorConverter.ConvertFromString(hex); }
        catch { }
        return fallback;
    }

    private void RenderMeasureOverlay(DrawingContext dc)
    {
        if (_measurePoints.Count == 0) return;
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(34, 197, 94)), 2.2) { DashStyle = DashStyles.Dash };
        var screenPts = _measurePoints.Select(p => GeoToScreen(p.Latitude, p.Longitude)).ToList();

        for (int i = 0; i < screenPts.Count - 1; i++)
        {
            dc.DrawLine(pen, screenPts[i], screenPts[i + 1]);
            if (ToolMode == CanvasToolMode.Ruler)
            {
                var u1 = CoordinateConverter.LatLonToUtm(_measurePoints[i].Latitude, _measurePoints[i].Longitude, ActiveUtmZone);
                var u2 = CoordinateConverter.LatLonToUtm(_measurePoints[i + 1].Latitude, _measurePoints[i + 1].Longitude, ActiveUtmZone);
                double segLen = Math.Sqrt(Math.Pow(u2.Easting - u1.Easting, 2) + Math.Pow(u2.Northing - u1.Northing, 2));
                var mid = new Point((screenPts[i].X + screenPts[i + 1].X) * 0.5, (screenPts[i].Y + screenPts[i + 1].Y) * 0.5);
                DrawBadge(dc, mid, $"{PersianTextHelper.FormatNumber(segLen, 2, UsePersianDigits)} m",
                    Color.FromArgb(220, 6, 78, 59), Color.FromRgb(167, 243, 208), 10.5);
            }
        }

        if (_hasMousePosition &&
            ((ToolMode == CanvasToolMode.Ruler && _measurePoints.Count >= 1) ||
             (ToolMode == CanvasToolMode.AngleMeasure && _measurePoints.Count is 1 or 2)))
            dc.DrawLine(pen, screenPts[^1], _currentMouseScreen);

        foreach (var sp in screenPts)
            dc.DrawEllipse(Brushes.LimeGreen, new Pen(Brushes.White, 1.5), sp, 4.5, 4.5);
    }

    private void DrawBadge(DrawingContext dc, Point center, string text, Color bg, Color fg, double fontSize, FontWeight? weight = null, Color? borderColor = null)
    {
        var ft = CreateFormattedText(text, fontSize, fg, weight ?? FontWeights.SemiBold);
        double padX = 6, padY = 2.5;
        var rect = new Rect(center.X - ft.Width * 0.5 - padX, center.Y - ft.Height * 0.5 - padY,
                            ft.Width + padX * 2, ft.Height + padY * 2);
        var bCol = borderColor ?? Color.FromArgb(110, 255, 255, 255);
        dc.DrawRoundedRectangle(new SolidColorBrush(bg), new Pen(new SolidColorBrush(bCol), 0.9), rect, 4, 4);
        dc.DrawText(ft, new Point(rect.X + padX, rect.Y + padY));
    }

    private FormattedText CreateFormattedText(string text, double fontSize, Color color, FontWeight weight)
    {
        var typeface = new Typeface(App.PersianFontFamily, FontStyles.Normal, weight, FontStretches.Normal);
        return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, fontSize,
            new SolidColorBrush(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    private void RenderTemporalWaybackSwipe(
        DrawingContext dc, double w, double h,
        int tileZ, double zoomScale, double tileScreenSize,
        double cpx, double cpy, int minTx, int maxTx, int minTy, int maxTy, int maxIdx)
    {
        double splitX = w * Math.Clamp(SwipeSplitRatio, 0.04, 0.96);
        int wbZ = Math.Min(tileZ, 20);
        double wbScale = Math.Pow(2.0, _zoom - wbZ);
        double wbTileSize = 256.0 * wbScale;
        var (wcpx, wcpy) = SatelliteTileService.LatLonToWorldPixels(_centerLat, _centerLon, wbZ);
        int wMinTx = (int)Math.Floor((wcpx - (w * 0.5) / wbScale) / 256.0);
        int wMaxTx = (int)Math.Floor((wcpx + (w * 0.5) / wbScale) / 256.0);
        int wMinTy = (int)Math.Floor((wcpy - (h * 0.5) / wbScale) / 256.0);
        int wMaxTy = (int)Math.Floor((wcpy + (h * 0.5) / wbScale) / 256.0);
        int wMaxIdx = 1 << wbZ;

        dc.PushClip(new RectangleGeometry(new Rect(splitX, 0, Math.Max(0, w - splitX), h)));
        for (int tx = wMinTx; tx <= wMaxTx; tx++)
        {
            for (int ty = wMinTy; ty <= wMaxTy; ty++)
            {
                if (ty < 0 || ty >= wMaxIdx) continue;
                int wrappedX = ((tx % wMaxIdx) + wMaxIdx) % wMaxIdx;
                double sx = w * 0.5 + (tx * 256.0 - wcpx) * wbScale;
                double sy = h * 0.5 + (ty * 256.0 - wcpy) * wbScale;
                var rect = new Rect(Math.Floor(sx), Math.Floor(sy), Math.Ceiling(wbTileSize) + 0.8, Math.Ceiling(wbTileSize) + 0.8);
                var bmp = SatelliteTileService.TryGetWaybackTile(TemporalWaybackReleaseId, wbZ, wrappedX, ty, RequestTileRepaint);
                if (bmp != null) dc.DrawImage(bmp, rect);
            }
        }
        dc.Pop();

        // خط جداکننده و دستگیره مقایسه زمانی
        var linePen = new Pen(new SolidColorBrush(Color.FromRgb(251, 191, 36)), 2.5);
        dc.DrawLine(linePen, new Point(splitX, 0), new Point(splitX, h));
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(15, 23, 42)), linePen, new Point(splitX, h * 0.5), 14, 14);
        var arrows = CreateFormattedText("◀▶", 9.5, Color.FromRgb(251, 191, 36), FontWeights.Bold);
        dc.DrawText(arrows, new Point(splitX - arrows.Width * 0.5, h * 0.5 - arrows.Height * 0.5));

        var badgeOld = CreateFormattedText($"🕰️ {TemporalCompareLabel}", 10.5, Color.FromRgb(254, 240, 138), FontWeights.Bold);
        var rOld = new Rect(Math.Min(w - badgeOld.Width - 20, splitX + 12), 42, badgeOld.Width + 14, badgeOld.Height + 6);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(215, 15, 23, 42)), new Pen(new SolidColorBrush(Color.FromRgb(251, 191, 36)), 1), rOld, 5, 5);
        dc.DrawText(badgeOld, new Point(rOld.X + 7, rOld.Y + 3));
    }

    private void RenderWmsOverlay(DrawingContext dc)
    {
        if (WmsOverlayImage == null) return;
        var b = WmsOverlayBounds;
        if (b.maxLat <= b.minLat || b.maxLon <= b.minLon) return;
        Point tl = GeoToScreen(b.maxLat, b.minLon);
        Point br = GeoToScreen(b.minLat, b.maxLon);
        var rect = new Rect(Math.Min(tl.X, br.X), Math.Min(tl.Y, br.Y), Math.Abs(br.X - tl.X), Math.Abs(br.Y - tl.Y));
        if (rect.Width < 2 || rect.Height < 2) return;
        dc.PushOpacity(Math.Clamp(WmsOverlayOpacity, 0.1, 1.0));
        dc.DrawImage(WmsOverlayImage, rect);
        dc.Pop();
    }

    private void RenderGeoreferencedOverlays(DrawingContext dc)
    {
        if (GeoreferencedOverlays == null || GeoreferencedOverlays.Count == 0) return;
        foreach (var ov in GeoreferencedOverlays)
        {
            if (!ov.IsVisible || ov.ImagePixelWidth <= 0 || ov.ImagePixelHeight <= 0 || string.IsNullOrWhiteSpace(ov.ImagePath))
                continue;
            var bmp = GetCachedOverlayBitmap(ov.ImagePath);
            if (bmp == null) continue;

            var (e00, n00) = GeoreferenceService.PixelToUtm(ov, 0, 0);
            var (e10, n10) = GeoreferenceService.PixelToUtm(ov, ov.ImagePixelWidth, 0);
            var (e01, n01) = GeoreferenceService.PixelToUtm(ov, 0, ov.ImagePixelHeight);

            var g00 = CoordinateConverter.UtmToLatLon(e00, n00, ActiveUtmZone, ActiveIsNorthern);
            var g10 = CoordinateConverter.UtmToLatLon(e10, n10, ActiveUtmZone, ActiveIsNorthern);
            var g01 = CoordinateConverter.UtmToLatLon(e01, n01, ActiveUtmZone, ActiveIsNorthern);

            Point s00 = GeoToScreen(g00.Latitude, g00.Longitude);
            Point s10 = GeoToScreen(g10.Latitude, g10.Longitude);
            Point s01 = GeoToScreen(g01.Latitude, g01.Longitude);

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

    private BitmapImage? GetCachedOverlayBitmap(string path)
    {
        if (_geoOverlayBitmapCache.TryGetValue(path, out var bmp)) return bmp;
        if (!System.IO.File.Exists(path)) return null;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(path, UriKind.Absolute);
            bi.EndInit();
            bi.Freeze();
            _geoOverlayBitmapCache[path] = bi;
            return bi;
        }
        catch { return null; }
    }
}
