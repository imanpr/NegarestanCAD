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
    PickPolyline
}

/// <summary>
/// بوم تعاملی ۶۰ فریم برای نمایش فایل‌های DWG/DXF با شاخص فضایی، چند محدوده همزمان،
/// انتخاب خودکار قطعه از DWG، حریم‌گذاری (Offset)، تشخیص تداخل، Snap، خط‌کش چندنقطه‌ای و زاویه‌سنج
/// </summary>
public class CadCanvasControl : FrameworkElement
{
    private CadRenderModel? _cadModel;
    private IReadOnlyList<SurveyFeature> _features = Array.Empty<SurveyFeature>();
    private string? _activeFeatureId;
    private IReadOnlyList<FeatureOverlapInfo> _overlaps = Array.Empty<FeatureOverlapInfo>();
    private HashSet<string> _visibleLayers = new(StringComparer.OrdinalIgnoreCase);

    // تبدیل مختصات جهان (UTM) به صفحه (Screen) با دقت double
    private double _originX;
    private double _originY;
    private double _scale = 1.0; // پیکسل بر متر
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

    // هایلایت نتیجه جستجوی متن DWG
    private WorldPoint? _searchHighlightPoint;
    private string _searchHighlightLabel = string.Empty;

    // ابزار خط‌کش و زاویه‌سنج
    private readonly List<WorldPoint> _measurePoints = new();

    // کش تصویری بوم CAD + تایمر Debounce برای زوم و حرکت ۶۰ فریم واقعی
    private RenderTargetBitmap? _cadBitmapCache;
    private bool _cadCacheDirty = true;
    private bool _isDeferringRebuild;
    private double _cacheOriginX;
    private double _cacheOriginY;
    private double _cachePanX;
    private double _cachePanY;
    private double _cacheScale = 1.0;
    private double _cacheWidth;
    private double _cacheHeight;
    private readonly DispatcherTimer _debounceTimer;

    // کش پایدار قلم‌ها و رنگ‌ها برای جلوگیری از ساخت آبجکت در هر فریم
    private readonly Dictionary<ulong, Pen> _penCache = new();
    private readonly Dictionary<ulong, Brush> _fillCache = new();
    private bool _cachedThemeIsDark = true;

    public CanvasToolMode ToolMode { get; set; } = CanvasToolMode.Pan;
    public bool IsDarkBackground { get; set; } = true;
    public bool EnableSnap { get; set; } = true;
    public bool UseGroundMeasurements { get; set; } = true;
    public bool UsePersianDigits { get; set; } = false;
    public bool ShowEdgeDistances { get; set; } = true;
    public bool ShowInteriorAngles { get; set; } = true;
    public bool ShowCadUnderlay { get; set; } = true;
    public int SelectedPointIndex { get; set; } = -1;

    public event Action<double, double, SnapCandidate?>? CursorWorldMoved;
    public event Action<double, double>? PointClickedToAdd;
    public event Action? PointDragStarted;
    public event Action<int, double, double>? PointDragged;
    public event Action<string>? MeasurementUpdated;
    public event Action<double, double, double>? ViewportChanged;
    public event Action<IReadOnlyList<WorldPoint>, bool>? PolylinePickedFromDwg;
    public event Action<string>? FeatureSelectedByClick;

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

    public void SetCadModel(CadRenderModel? model)
    {
        _cadModel = model;
        _hoveredPickPolyline = null;
        _searchHighlightPoint = null;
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
        IReadOnlyList<FeatureOverlapInfo>? overlaps = null)
    {
        _features = features ?? Array.Empty<SurveyFeature>();
        _activeFeatureId = activeFeatureId;
        _overlaps = overlaps ?? Array.Empty<FeatureOverlapInfo>();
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

        if (xs.Count == 0)
        {
            InvalidateVisual();
            return;
        }

        xs.Sort();
        ys.Sort();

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
        if (allPts.Count == 0)
        {
            ZoomToExtents();
            return;
        }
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

        if (_cadBitmapCache != null)
            ScheduleDeferredCadRebuild();
        else
            InvalidateCadCache();

        if (raiseEvent)
            RaiseViewportChanged();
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

        // زوم آنی ۶۰ فریم با کش تصویر و بازسازی تیز ۸۵ میلی‌ثانیه پس از توقف اسکرول
        if (_cadBitmapCache != null)
            ScheduleDeferredCadRebuild();
        else
            InvalidateCadCache();

        RaiseViewportChanged();
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        Point pos = e.GetPosition(this);

        // حالت انتخاب خودکار قطعه از روی DWG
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

        // بررسی کلیک روی یکی از نقاط محدوده فعال برای درگ مستقیم
        if (e.ChangedButton == MouseButton.Left &&
            (ToolMode == CanvasToolMode.Pan || ToolMode == CanvasToolMode.AddPoint))
        {
            int hitIdx = FindActiveFeaturePointAt(pos, 14.0);
            if (hitIdx >= 0)
            {
                PointDragStarted?.Invoke();
                _draggingPointIndex = hitIdx;
                SelectedPointIndex = hitIdx;
                CaptureMouse();
                Cursor = Cursors.SizeAll;
                InvalidateVisual();
                e.Handled = true;
                return;
            }
        }

        // کلیک دبل‌کلیک در حالت Pan روی یک محدوده غیرفعال -> فعال‌سازی آن محدوده
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2 && ToolMode == CanvasToolMode.Pan)
        {
            var wp = ScreenToWorld(pos);
            foreach (var f in _features)
            {
                if (!f.IsVisible || f.Id == _activeFeatureId || !f.IsClosedPolygon || f.Points.Count < 3) continue;
                if (GeometryAnalysisService.PointInPolygon(wp.X, wp.Y, f.Points))
                {
                    FeatureSelectedByClick?.Invoke(f.Id);
                    e.Handled = true;
                    return;
                }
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
                PointClickedToAdd?.Invoke(target.X, target.Y);
            }
            else if (ToolMode == CanvasToolMode.Ruler)
            {
                if (e.ClickCount == 2)
                {
                    ClearMeasurements();
                    return;
                }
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

        if (_isPanning)
        {
            _panOffsetX += (pos.X - _lastMouseScreen.X);
            _panOffsetY += (pos.Y - _lastMouseScreen.Y);
            _lastMouseScreen = pos;
            InvalidateVisual();
            RaiseViewportChanged();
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

        Cursor = (ToolMode == CanvasToolMode.Pan || ToolMode == CanvasToolMode.AddPoint) && FindActiveFeaturePointAt(pos, 14.0) >= 0
            ? Cursors.SizeAll
            : Cursors.Cross;

        _activeSnap = EnableSnap ? FindNearestSnap(pos, 14.0) : null;
        WorldPoint world = _activeSnap.HasValue
            ? new WorldPoint(_activeSnap.Value.X, _activeSnap.Value.Y)
            : ScreenToWorld(pos);

        CursorWorldMoved?.Invoke(world.X, world.Y, _activeSnap);

        if (EnableSnap || _measurePoints.Count > 0)
            InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);

        if (_draggingPointIndex >= 0)
        {
            _draggingPointIndex = -1;
            ReleaseMouseCapture();
            Cursor = Cursors.Cross;
            return;
        }

        if (_isPanning)
        {
            _isPanning = false;
            ReleaseMouseCapture();
            Cursor = Cursors.Cross;
            InvalidateCadCache();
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

    private WorldPoint GetSnappedOrRawWorld(Point screenPos)
    {
        if (EnableSnap)
        {
            var snap = FindNearestSnap(screenPos, 14.0);
            if (snap.HasValue)
                return new WorldPoint(snap.Value.X, snap.Value.Y);
        }
        return ScreenToWorld(screenPos);
    }

    private SnapCandidate? FindNearestSnap(Point screenPos, double tolerancePx, int excludeActiveIndex = -1)
    {
        double bestDistSq = tolerancePx * tolerancePx;
        SnapCandidate? best = null;

        // اولویت اول: نقاط تمام محدوده‌های روشن (به‌جز نقطه‌ای که الان در حال درگ است)
        foreach (var feat in _features)
        {
            if (!feat.IsVisible) continue;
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

        // اولویت دوم: نقاط Snap نقشه DWG با جستجوی آنی در Spatial Grid
        if (_cadModel != null && ShowCadUnderlay && _cadModel.SnapPoints.Count > 0)
        {
            double tolWorld = tolerancePx / _scale;
            WorldPoint mw = ScreenToWorld(screenPos);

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
                    if (d2 < bestDistSq)
                    {
                        bestDistSq = d2;
                        best = cand;
                    }
                }
            }
            else
            {
                foreach (var cand in _cadModel.SnapPoints)
                {
                    if (Math.Abs(cand.X - mw.X) > tolWorld || Math.Abs(cand.Y - mw.Y) > tolWorld) continue;
                    if (!_visibleLayers.Contains(cand.LayerName)) continue;

                    Point sp = WorldToScreen(cand.X, cand.Y);
                    double d2 = (sp.X - screenPos.X) * (sp.X - screenPos.X) + (sp.Y - screenPos.Y) * (sp.Y - screenPos.Y);
                    if (d2 < bestDistSq)
                    {
                        bestDistSq = d2;
                        best = cand;
                    }
                }
            }
        }

        return best;
    }

    private CadPolylineDrawable? FindNearestDwgPolyline(Point screenPos, double tolerancePx)
    {
        if (_cadModel == null || !ShowCadUnderlay || _cadModel.Polylines.Count == 0)
            return null;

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
                mw.Y < poly.MinY - tolWorld || mw.Y > poly.MaxY + tolWorld)
                return;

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

            // اولویت ملایم به پلی‌لاین‌های بسته (قطعات ملک)
            double score = poly.IsClosed && poly.Points.Count >= 3 ? minDistPx * 0.85 : minDistPx;
            if (minDistPx <= tolerancePx && score < bestScore)
            {
                bestScore = score;
                bestPoly = poly;
            }
        }

        if (candidateIndices != null)
        {
            for (int i = 0; i < candidateIndices.Count; i++)
                Evaluate(_cadModel.Polylines[candidateIndices[i]]);
        }
        else
        {
            for (int i = 0; i < _cadModel.Polylines.Count; i++)
                Evaluate(_cadModel.Polylines[i]);
        }

        return bestPoly;
    }

    private static double DistancePointToSegment(Point p, Point a, Point b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-9)
            return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0.0, 1.0);
        double projX = a.X + t * dx;
        double projY = a.Y + t * dy;
        return Math.Sqrt((p.X - projX) * (p.X - projX) + (p.Y - projY) * (p.Y - projY));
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
            if (d2 < bestDistSq)
            {
                bestDistSq = d2;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private void UpdateMeasurementText()
    {
        if (ToolMode == CanvasToolMode.Ruler && _measurePoints.Count >= 2)
        {
            double totalDist = 0;
            double lastDist = 0;
            double lastAz = 0;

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
                $"خط‌کش چندنقطه‌ای ({_measurePoints.Count} نقطه): مجموع = {PersianTextHelper.FormatNumber(totalDist, 2, UsePersianDigits)} متر | آخرین ضلع = {PersianTextHelper.FormatNumber(lastDist, 2, UsePersianDigits)} متر | آزیموت = {PersianTextHelper.FormatPlainNumber(lastAz, 1, UsePersianDigits)}°  (Esc = پاک‌سازی)");
        }
        else if (ToolMode == CanvasToolMode.AngleMeasure && _measurePoints.Count == 3)
        {
            var a = _measurePoints[0];
            var v = _measurePoints[1];
            var b = _measurePoints[2];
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
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        // 1. پس‌زمینه بوم CAD
        var bgBrush = IsDarkBackground
            ? new SolidColorBrush(Color.FromRgb(18, 22, 29))
            : new SolidColorBrush(Color.FromRgb(248, 250, 252));
        dc.DrawRectangle(bgBrush, null, new Rect(0, 0, w, h));

        DrawSubtleGrid(dc, w, h);

        // 2. رندر نقشه DWG/DXF با کش هوشمند ۶۰ فریم (حرکت و زوم آنی بدون تاخیر)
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
                if (_cadCacheDirty || _cadBitmapCache == null)
                    RebuildCadBitmapCache(w, h);

                if (_cadBitmapCache != null)
                    dc.DrawImage(_cadBitmapCache, new Rect(0, 0, w, h));
            }
        }

        // 2.5 هایلایت قطعه زیر موس در حالت انتخاب از DWG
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
                new Pen(new SolidColorBrush(Color.FromRgb(250, 204, 21)), 3.2),
                geo);
        }

        // 3. رندر چند محدوده / مسیر، نام مالک، حریم/عقب‌نشینی و نواحی تداخل
        RenderAllSurveyFeatures(dc);

        // 3.5 هایلایت نتیجه جستجوی متن DWG
        if (_searchHighlightPoint.HasValue)
        {
            Point sp = WorldToScreen(_searchHighlightPoint.Value.X, _searchHighlightPoint.Value.Y);
            var ringPen = new Pen(new SolidColorBrush(Color.FromRgb(250, 204, 21)), 2.5);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(55, 250, 204, 21)), ringPen, sp, 18, 18);
            dc.DrawEllipse(Brushes.OrangeRed, new Pen(Brushes.White, 1.5), sp, 4.5, 4.5);
            if (!string.IsNullOrWhiteSpace(_searchHighlightLabel))
                DrawBadge(dc, new Point(sp.X, sp.Y - 26), $"🔍 {_searchHighlightLabel}", Color.FromArgb(235, 180, 83, 9), Colors.White, 11.5, FontWeights.Bold);
        }

        // 4. رندر ابزار خط‌کش / زاویه‌سنج
        RenderMeasurementOverlay(dc);

        // 5. نشانگر Object Snap زنده
        if (_activeSnap.HasValue)
            RenderSnapIndicator(dc, _activeSnap.Value);

        // 6. پیام راهنما در صورت خالی بودن صفحه
        bool anyPoints = _features.Any(f => f.Points.Count > 0);
        if ((_cadModel == null || !_cadModel.HasGeometry) && !anyPoints)
        {
            var hintColor = IsDarkBackground ? Color.FromRgb(140, 155, 175) : Color.FromRgb(100, 116, 139);
            var ft = CreateFormattedText("برای شروع، یک فایل DWG / DXF باز کنید یا مختصات UTM / Lat-Lon وارد نمایید", 14, hintColor, FontWeights.Medium);
            dc.DrawText(ft, new Point((w - ft.Width) * 0.5, (h - ft.Height) * 0.5));
        }
    }

    private void RebuildCadBitmapCache(double w, double h)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        int pxW = Math.Max(1, (int)Math.Ceiling(w * dpi.DpiScaleX));
        int pxH = Math.Max(1, (int)Math.Ceiling(h * dpi.DpiScaleY));

        var dv = new DrawingVisual();
        using (var vdc = dv.RenderOpen())
        {
            RenderCadEntities(vdc, w, h);
        }

        var rtb = new RenderTargetBitmap(pxW, pxH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();

        _cadBitmapCache = rtb;
        _cacheOriginX = _originX;
        _cacheOriginY = _originY;
        _cachePanX = _panOffsetX;
        _cachePanY = _panOffsetY;
        _cacheScale = _scale;
        _cacheWidth = w;
        _cacheHeight = h;
        _cadCacheDirty = false;
    }

    private void DrawSubtleGrid(DrawingContext dc, double w, double h)
    {
        var gridColor = IsDarkBackground ? Color.FromArgb(26, 148, 163, 184) : Color.FromArgb(30, 100, 116, 139);
        var pen = new Pen(new SolidColorBrush(gridColor), 0.7);
        pen.Freeze();

        double stepPx = 60.0;
        for (double x = _panOffsetX % stepPx; x < w; x += stepPx)
            dc.DrawLine(pen, new Point(x, 0), new Point(x, h));
        for (double y = _panOffsetY % stepPx; y < h; y += stepPx)
            dc.DrawLine(pen, new Point(0, y), new Point(w, y));
    }

    private Pen GetCachedPen(RgbColor rgb, bool isDefaultWhite, CadLinePattern pattern = CadLinePattern.Solid)
    {
        if (_cachedThemeIsDark != IsDarkBackground)
        {
            _penCache.Clear();
            _fillCache.Clear();
            _cachedThemeIsDark = IsDarkBackground;
        }

        Color c = ResolveThemeColor(rgb, isDefaultWhite);
        ulong key = ((ulong)pattern << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        if (!_penCache.TryGetValue(key, out var pen))
        {
            var brush = new SolidColorBrush(c);
            brush.Freeze();
            pen = new Pen(brush, 1.0);
            if (pattern == CadLinePattern.Dashed)
                pen.DashStyle = new DashStyle(new double[] { 6, 4 }, 0);
            else if (pattern == CadLinePattern.DashDot)
                pen.DashStyle = new DashStyle(new double[] { 8, 3, 2, 3 }, 0);
            else if (pattern == CadLinePattern.Dotted)
                pen.DashStyle = new DashStyle(new double[] { 1.5, 3 }, 0);
            pen.Freeze();
            _penCache[key] = pen;
        }
        return pen;
    }

    private Brush GetCachedFillBrush(RgbColor rgb, bool isDefaultWhite, bool isSolid = true)
    {
        if (_cachedThemeIsDark != IsDarkBackground)
        {
            _penCache.Clear();
            _fillCache.Clear();
            _cachedThemeIsDark = IsDarkBackground;
        }

        Color c = ResolveThemeColor(rgb, isDefaultWhite);
        ulong key = ((ulong)(isSolid ? 1 : 0) << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        if (!_fillCache.TryGetValue(key, out var brush))
        {
            if (isSolid)
            {
                brush = new SolidColorBrush(Color.FromArgb(230, c.R, c.G, c.B));
            }
            else
            {
                var dg = new DrawingGroup();
                dg.Children.Add(new GeometryDrawing(
                    new SolidColorBrush(Color.FromArgb(105, c.R, c.G, c.B)), null,
                    new RectangleGeometry(new Rect(0, 0, 8, 8))));
                dg.Children.Add(new GeometryDrawing(
                    null, new Pen(new SolidColorBrush(Color.FromArgb(215, c.R, c.G, c.B)), 1.0),
                    new LineGeometry(new Point(0, 8), new Point(8, 0))));
                dg.Freeze();

                brush = new DrawingBrush(dg)
                {
                    TileMode = TileMode.Tile,
                    Viewport = new Rect(0, 0, 8, 8),
                    ViewportUnits = BrushMappingMode.Absolute
                };
            }
            brush.Freeze();
            _fillCache[key] = brush;
        }
        return brush;
    }

    private void RenderCadEntities(DrawingContext dc, double w, double h)
    {
        if (_cadModel == null) return;

        // محدوده جهان در کادر فعلی صفحه برای حذف آنی المان‌های خارج کادر
        WorldPoint tl = ScreenToWorld(new Point(-40, -40));
        WorldPoint br = ScreenToWorld(new Point(w + 40, h + 40));
        double viewMinX = Math.Min(tl.X, br.X);
        double viewMaxX = Math.Max(tl.X, br.X);
        double viewMinY = Math.Min(tl.Y, br.Y);
        double viewMaxY = Math.Max(tl.Y, br.Y);
        double minWorldLod = 1.1 / Math.Max(1e-9, _scale); // حذف جزئیات زیر 1.1 پیکسل (LOD)

        // 1. هاشورها (با Spatial Grid)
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
                    for (int i = 0; i < loop.Count; i++)
                        sPts[i] = WorldToScreen(loop[i].X, loop[i].Y);

                    ctx.BeginFigure(sPts[0], isFilled: true, isClosed: true);
                    ctx.PolyLineTo(sPts.Skip(1).ToArray(), isStroked: false, isSmoothJoin: false);
                    hasLoop = true;
                }
            }
            if (!hasLoop) continue;
            geo.Freeze();
            dc.DrawGeometry(GetCachedFillBrush(hatch.Color, hatch.IsDefaultWhite, hatch.IsSolid), null, geo);
        }

        // 2. خطوط و پلی‌لاین‌ها (با Spatial Grid + LOD در ۲ گذر: پرشده زیر خطوط)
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

                // حذف سریع خارج کادر و جزئیات زیر 1 پیکسل
                if (poly.MaxX < viewMinX || poly.MinX > viewMaxX || poly.MaxY < viewMinY || poly.MinY > viewMaxY) continue;
                if ((poly.MaxX - poly.MinX) < minWorldLod && (poly.MaxY - poly.MinY) < minWorldLod) continue;

                int nPts = poly.Points.Count;
                if (nPts == 2 && !poly.IsFilled && poly.WorldWidth <= 0)
                {
                    Point p0 = WorldToScreen(poly.Points[0].X, poly.Points[0].Y);
                    Point p1 = WorldToScreen(poly.Points[1].X, poly.Points[1].Y);
                    dc.DrawLine(GetCachedPen(poly.Color, poly.IsDefaultWhite, poly.LinePattern), p0, p1);
                    continue;
                }

                var screenPts = new Point[nPts];
                for (int i = 0; i < nPts; i++)
                    screenPts[i] = WorldToScreen(poly.Points[i].X, poly.Points[i].Y);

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
                        StartLineCap = PenLineCap.Round,
                        EndLineCap = PenLineCap.Round,
                        LineJoin = PenLineJoin.Round
                    };
                    widePen.Freeze();
                    dc.DrawGeometry(null, widePen, geo);
                }
                else
                    dc.DrawGeometry(null, GetCachedPen(poly.Color, poly.IsDefaultWhite, poly.LinePattern), geo);
            }
        }

        // 3. دایره‌ها
        for (int i = 0; i < _cadModel.Circles.Count; i++)
        {
            var circle = _cadModel.Circles[i];
            if (!_visibleLayers.Contains(circle.LayerName)) continue;
            if (circle.CenterX + circle.Radius < viewMinX || circle.CenterX - circle.Radius > viewMaxX ||
                circle.CenterY + circle.Radius < viewMinY || circle.CenterY - circle.Radius > viewMaxY) continue;
            double r = circle.Radius * _scale;
            if (r < 0.7) continue;
            Point c = WorldToScreen(circle.CenterX, circle.CenterY);
            dc.DrawEllipse(null, GetCachedPen(circle.Color, circle.IsDefaultWhite), c, r, r);
        }

        // 4. متون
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
            {
                dc.DrawText(ft, new Point(drawX, p.Y - ft.Height));
            }
        }
    }

    private void RenderAllSurveyFeatures(DrawingContext dc)
    {
        if (_features.Count == 0) return;

        // ابتدا محدوده‌های غیرفعال و در نهایت محدوده فعال (تا همیشه روی بقیه دیده شود)
        var ordered = _features
            .Where(f => f.IsVisible && f.Points.Count > 0)
            .OrderBy(f => f.Id == _activeFeatureId ? 1 : 0)
            .ToList();

        foreach (var feat in ordered)
        {
            bool isActive = feat.Id == _activeFeatureId;
            Color featColor = ParseHexColor(feat.ColorHex, Color.FromRgb(56, 189, 248));
            var metrics = feat.Metrics;

            // الف) رسم حریم / عقب‌نشینی (Offset / Buffer) در زیر محدوده اصلی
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

            // ب) چندضلعی یا مسیر اصلی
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

            // ج) برچسب طول اضلاع و زوایای داخلی (فقط برای محدوده فعال جهت جلوگیری از شلوغی)
            if (isActive && ShowEdgeDistances && metrics.Edges.Count > 0)
            {
                foreach (var edge in metrics.Edges)
                {
                    Point mid = WorldToScreen(edge.MidX, edge.MidY);
                    double len = UseGroundMeasurements ? edge.GroundLengthMeters : edge.PlanarLengthMeters;
                    string label = $"{PersianTextHelper.FormatNumber(len, 2, UsePersianDigits)} m";
                    DrawBadge(dc, mid, label, Color.FromArgb(225, 15, 23, 42), Color.FromRgb(250, 204, 21), 11.5);
                }
            }

            if (isActive && ShowInteriorAngles && metrics.CornerAngles.Count > 0)
            {
                foreach (var ca in metrics.CornerAngles)
                {
                    Point p = WorldToScreen(ca.X, ca.Y);
                    string angTxt = $"{PersianTextHelper.FormatPlainNumber(ca.InteriorAngleDegrees, 1, UsePersianDigits)}°";
                    DrawBadge(dc, new Point(p.X, p.Y + 20), angTxt, Color.FromArgb(190, 30, 41, 59), Color.FromRgb(167, 243, 208), 10);
                }
            }

            // د) برچسب نام مالک + مساحت یا طول مسیر در مرکز هر محدوده
            if (feat.Points.Count >= 2)
            {
                Point center = WorldToScreen(metrics.CentroidX, metrics.CentroidY);
                string badgeText;
                if (metrics.IsPolygonClosed)
                {
                    double area = UseGroundMeasurements ? metrics.GroundAreaSqMeters : metrics.PlanarAreaSqMeters;
                    badgeText = $"{feat.Name} | {PersianTextHelper.FormatNumber(area, 2, UsePersianDigits)} m²";
                }
                else
                {
                    double len = UseGroundMeasurements ? metrics.GroundPerimeterMeters : metrics.PlanarPerimeterMeters;
                    badgeText = $"{feat.Name} | {PersianTextHelper.FormatNumber(len, 2, UsePersianDigits)} m";
                }

                Color badgeBg = Color.FromArgb(isActive ? (byte)238 : (byte)205, (byte)(featColor.R * 0.45), (byte)(featColor.G * 0.45), (byte)(featColor.B * 0.45));
                DrawBadge(dc, center, badgeText, badgeBg, Colors.White, isActive ? 12.5 : 11.0, FontWeights.Bold, featColor);
            }

            // هـ) نقاط گوشه
            for (int i = 0; i < feat.Points.Count; i++)
            {
                Point sp = screenPts[i];
                if (isActive)
                {
                    bool isSelected = i == SelectedPointIndex;
                    double r = isSelected ? 7.5 : 5.5;
                    var markerFill = isSelected ? Brushes.OrangeRed : new SolidColorBrush(Color.FromRgb(244, 63, 94));
                    dc.DrawEllipse(markerFill, new Pen(Brushes.White, 2.0), sp, r, r);

                    DrawBadge(dc, new Point(sp.X + 18, sp.Y - 18), feat.Points[i].Label,
                        isSelected ? Color.FromRgb(234, 88, 12) : Color.FromRgb(30, 41, 59),
                        Colors.White, 12.0, FontWeights.Bold);
                }
                else
                {
                    dc.DrawEllipse(new SolidColorBrush(featColor), new Pen(Brushes.White, 1.2), sp, 3.8, 3.8);
                }
            }
        }

        // و) رندر نواحی همپوشانی (تداخل املاک) با هاشور قرمز هشدار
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
                dc.DrawGeometry(hatchBrush, redPen, geo);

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
        dg.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromArgb(85, 220, 38, 38)), null,
            new RectangleGeometry(new Rect(0, 0, 8, 8))));
        dg.Children.Add(new GeometryDrawing(
            null, new Pen(new SolidColorBrush(Color.FromArgb(220, 248, 113, 113)), 1.3),
            new LineGeometry(new Point(0, 8), new Point(8, 0))));
        dg.Freeze();
        var br = new DrawingBrush(dg)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 8, 8),
            ViewportUnits = BrushMappingMode.Absolute
        };
        br.Freeze();
        return br;
    }

    private static Color ParseHexColor(string? hex, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex))
                return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch { }
        return fallback;
    }

    private void RenderMeasurementOverlay(DrawingContext dc)
    {
        if (_measurePoints.Count == 0) return;

        var pen = new Pen(new SolidColorBrush(Color.FromRgb(34, 197, 94)), 2.2)
        {
            DashStyle = DashStyles.Dash
        };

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
            case SnapPointKind.Center:
                dc.DrawEllipse(null, pen, sp, 7, 7);
                break;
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
            default:
                dc.DrawRectangle(null, pen, new Rect(sp.X - 6, sp.Y - 6, 12, 12));
                break;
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
        if (isDefaultWhite)
            return IsDarkBackground ? Color.FromRgb(235, 240, 248) : Color.FromRgb(20, 24, 31);

        if (!IsDarkBackground && rgb.R > 225 && rgb.G > 225 && rgb.B > 225)
            return Color.FromRgb(40, 48, 60);

        return Color.FromRgb(rgb.R, rgb.G, rgb.B);
    }
}
