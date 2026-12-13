using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NegarestanCAD.Models;

public readonly record struct RgbColor(byte R, byte G, byte B);

public readonly record struct WorldPoint(double X, double Y);

public enum CadLinePattern
{
    Solid,
    Dashed,
    DashDot,
    Dotted
}

public enum CadTextAlign
{
    Left,
    Center,
    Right
}

public enum SnapPointKind
{
    Endpoint,
    Midpoint,
    Center,
    Vertex
}

public readonly record struct SnapCandidate(double X, double Y, SnapPointKind Kind, string LayerName);

public class CadPolylineDrawable
{
    public string LayerName { get; set; } = "0";
    public RgbColor Color { get; set; } = new(220, 220, 220);
    public bool IsDefaultWhite { get; set; }
    public bool IsClosed { get; set; }
    public bool IsFilled { get; set; }
    public List<WorldPoint> Points { get; set; } = new();
    public double WorldWidth { get; set; }
    public CadLinePattern LinePattern { get; set; } = CadLinePattern.Solid;

    // کادر محاط پیش‌محاسبه‌شده برای حذف سریع المان‌های خارج کادر و انتخاب قطعه (Pick Polyline)
    public double MinX { get; set; }
    public double MinY { get; set; }
    public double MaxX { get; set; }
    public double MaxY { get; set; }

    public void ComputeBounds()
    {
        if (Points.Count == 0) return;
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        for (int i = 0; i < Points.Count; i++)
        {
            var p = Points[i];
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY;
    }
}

public class CadHatchDrawable
{
    public string LayerName { get; set; } = "0";
    public RgbColor Color { get; set; } = new(220, 220, 220);
    public bool IsDefaultWhite { get; set; }
    public bool IsSolid { get; set; } = true;
    public List<List<WorldPoint>> Loops { get; set; } = new();

    public double MinX { get; set; }
    public double MinY { get; set; }
    public double MaxX { get; set; }
    public double MaxY { get; set; }

    public void ComputeBounds()
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        bool any = false;
        foreach (var loop in Loops)
        {
            for (int i = 0; i < loop.Count; i++)
            {
                var p = loop[i];
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
                any = true;
            }
        }
        if (any) { MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY; }
    }
}

public class CadCircleDrawable
{
    public string LayerName { get; set; } = "0";
    public RgbColor Color { get; set; } = new(220, 220, 220);
    public bool IsDefaultWhite { get; set; }
    public double CenterX { get; set; }
    public double CenterY { get; set; }
    public double Radius { get; set; }
}

public class CadTextDrawable
{
    public string LayerName { get; set; } = "0";
    public RgbColor Color { get; set; } = new(220, 220, 220);
    public bool IsDefaultWhite { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Height { get; set; } = 1.0;
    public double RotationDegrees { get; set; }
    public string RawText { get; set; } = string.Empty;
    public string CleanedText { get; set; } = string.Empty;
    public CadTextAlign HorizontalAlign { get; set; } = CadTextAlign.Left;
}

public class CadLayerItem : INotifyPropertyChanged
{
    private bool _isVisible = true;

    public string Name { get; set; } = "0";
    public RgbColor Color { get; set; } = new(220, 220, 220);
    public int EntityCount { get; set; }
    public bool DefaultIsVisible { get; set; } = true;

    public string ColorHex => $"#{Color.R:X2}{Color.G:X2}{Color.B:X2}";

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible != value)
            {
                _isVisible = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>
/// شاخص فضایی شبکه‌ای (Spatial Grid) برای رندر فوق‌سریع و OSNAP آنی روی فایل‌های DWG با صدها هزار المان
/// </summary>
public sealed class CadSpatialGrid
{
    public const int GridDim = 64;
    private readonly double _minX, _minY, _cellW, _cellH;
    private readonly List<int>?[] _polyCells = new List<int>[GridDim * GridDim];
    private readonly List<int>?[] _hatchCells = new List<int>[GridDim * GridDim];
    private readonly List<int>?[] _snapCells = new List<int>[GridDim * GridDim];
    private readonly List<int> _largePolys = new();
    private readonly List<int> _largeHatches = new();

    public CadSpatialGrid(CadRenderModel model, double minX, double minY, double maxX, double maxY)
    {
        _minX = minX;
        _minY = minY;
        double spanX = Math.Max(1.0, maxX - minX);
        double spanY = Math.Max(1.0, maxY - minY);
        _cellW = spanX / GridDim;
        _cellH = spanY / GridDim;

        for (int i = 0; i < model.Polylines.Count; i++)
        {
            var p = model.Polylines[i];
            if (p.Points.Count == 0) continue;
            p.ComputeBounds();
            InsertRect(_polyCells, _largePolys, i, p.MinX, p.MinY, p.MaxX, p.MaxY);
        }

        for (int i = 0; i < model.Hatches.Count; i++)
        {
            var h = model.Hatches[i];
            if (h.Loops.Count == 0) continue;
            h.ComputeBounds();
            InsertRect(_hatchCells, _largeHatches, i, h.MinX, h.MinY, h.MaxX, h.MaxY);
        }

        for (int i = 0; i < model.SnapPoints.Count; i++)
        {
            var s = model.SnapPoints[i];
            int cx = Math.Clamp((int)((s.X - _minX) / _cellW), 0, GridDim - 1);
            int cy = Math.Clamp((int)((s.Y - _minY) / _cellH), 0, GridDim - 1);
            int idx = cy * GridDim + cx;
            (_snapCells[idx] ??= new List<int>()).Add(i);
        }
    }

    private void InsertRect(List<int>?[] cells, List<int> largeList, int index, double minX, double minY, double maxX, double maxY)
    {
        int x0 = Math.Clamp((int)((minX - _minX) / _cellW), 0, GridDim - 1);
        int x1 = Math.Clamp((int)((maxX - _minX) / _cellW), 0, GridDim - 1);
        int y0 = Math.Clamp((int)((minY - _minY) / _cellH), 0, GridDim - 1);
        int y1 = Math.Clamp((int)((maxY - _minY) / _cellH), 0, GridDim - 1);

        int cellCount = (x1 - x0 + 1) * (y1 - y0 + 1);
        if (cellCount > 24)
        {
            largeList.Add(index);
            return;
        }

        for (int cy = y0; cy <= y1; cy++)
        {
            int row = cy * GridDim;
            for (int cx = x0; cx <= x1; cx++)
            {
                (cells[row + cx] ??= new List<int>()).Add(index);
            }
        }
    }

    public List<int> QueryPolylines(double minX, double minY, double maxX, double maxY)
        => QueryCells(_polyCells, _largePolys, minX, minY, maxX, maxY);

    public List<int> QueryHatches(double minX, double minY, double maxX, double maxY)
        => QueryCells(_hatchCells, _largeHatches, minX, minY, maxX, maxY);

    public List<int> QuerySnapPoints(double minX, double minY, double maxX, double maxY)
    {
        var result = new List<int>();
        int x0 = Math.Clamp((int)((minX - _minX) / _cellW), 0, GridDim - 1);
        int x1 = Math.Clamp((int)((maxX - _minX) / _cellW), 0, GridDim - 1);
        int y0 = Math.Clamp((int)((minY - _minY) / _cellH), 0, GridDim - 1);
        int y1 = Math.Clamp((int)((maxY - _minY) / _cellH), 0, GridDim - 1);

        for (int cy = y0; cy <= y1; cy++)
        {
            int row = cy * GridDim;
            for (int cx = x0; cx <= x1; cx++)
            {
                var list = _snapCells[row + cx];
                if (list != null)
                    result.AddRange(list);
            }
        }
        return result;
    }

    private List<int> QueryCells(List<int>?[] cells, List<int> largeList, double minX, double minY, double maxX, double maxY)
    {
        int x0 = Math.Clamp((int)((minX - _minX) / _cellW), 0, GridDim - 1);
        int x1 = Math.Clamp((int)((maxX - _minX) / _cellW), 0, GridDim - 1);
        int y0 = Math.Clamp((int)((minY - _minY) / _cellH), 0, GridDim - 1);
        int y1 = Math.Clamp((int)((maxY - _minY) / _cellH), 0, GridDim - 1);

        var seen = new HashSet<int>();
        var result = new List<int>(largeList.Count + 64);

        for (int i = 0; i < largeList.Count; i++)
        {
            if (seen.Add(largeList[i]))
                result.Add(largeList[i]);
        }

        for (int cy = y0; cy <= y1; cy++)
        {
            int row = cy * GridDim;
            for (int cx = x0; cx <= x1; cx++)
            {
                var list = cells[row + cx];
                if (list == null) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    if (seen.Add(list[i]))
                        result.Add(list[i]);
                }
            }
        }
        return result;
    }
}

public class CadRenderModel
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public List<CadPolylineDrawable> Polylines { get; set; } = new();
    public List<CadCircleDrawable> Circles { get; set; } = new();
    public List<CadTextDrawable> Texts { get; set; } = new();
    public List<CadLayerItem> Layers { get; set; } = new();
    public List<SnapCandidate> SnapPoints { get; set; } = new();
    public List<CadHatchDrawable> Hatches { get; set; } = new();

    public CadSpatialGrid? SpatialGrid { get; set; }

    public double MinX { get; set; }
    public double MinY { get; set; }
    public double MaxX { get; set; }
    public double MaxY { get; set; }
    public bool HasGeometry { get; set; }
    public int TotalEntityCount { get; set; }
}
