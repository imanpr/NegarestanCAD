using System.Collections.ObjectModel;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// مدیریت تاریخچه بازگشت به عقب و جلو (Undo / Redo) برای تمام تغییرات محدوده‌ها و نقاط
/// </summary>
public sealed class UndoRedoManager
{
    private const int MaxHistoryDepth = 50;

    private readonly Stack<WorkspaceSnapshot> _undoStack = new();
    private readonly Stack<WorkspaceSnapshot> _redoStack = new();

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public void PushState(IEnumerable<SurveyFeature> features, string? activeFeatureId)
    {
        _undoStack.Push(Capture(features, activeFeatureId));
        _redoStack.Clear();

        if (_undoStack.Count > MaxHistoryDepth)
        {
            var trimmed = _undoStack.Take(MaxHistoryDepth).Reverse().ToList();
            _undoStack.Clear();
            foreach (var item in trimmed)
                _undoStack.Push(item);
        }
    }

    public WorkspaceSnapshot? Undo(IEnumerable<SurveyFeature> currentFeatures, string? currentActiveId)
    {
        if (_undoStack.Count == 0) return null;
        _redoStack.Push(Capture(currentFeatures, currentActiveId));
        return _undoStack.Pop();
    }

    public WorkspaceSnapshot? Redo(IEnumerable<SurveyFeature> currentFeatures, string? currentActiveId)
    {
        if (_redoStack.Count == 0) return null;
        _undoStack.Push(Capture(currentFeatures, currentActiveId));
        return _redoStack.Pop();
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
    }

    public static WorkspaceSnapshot Capture(IEnumerable<SurveyFeature> features, string? activeFeatureId)
    {
        var list = new List<SurveyFeature>();
        foreach (var f in features)
        {
            var clone = new SurveyFeature
            {
                Id = f.Id,
                Name = f.Name,
                ColorHex = f.ColorHex,
                IsVisible = f.IsVisible,
                IsClosedPolygon = f.IsClosedPolygon,
                OffsetMeters = f.OffsetMeters,
                Points = new ObservableCollection<SurveyPoint>(
                    f.Points.Select(p => new SurveyPoint
                    {
                        OrderIndex = p.OrderIndex,
                        Label = p.Label,
                        Easting = p.Easting,
                        Northing = p.Northing,
                        Latitude = p.Latitude,
                        Longitude = p.Longitude,
                        UtmZone = p.UtmZone,
                        IsNorthernHemisphere = p.IsNorthernHemisphere,
                        Description = p.Description
                    }))
            };
            list.Add(clone);
        }

        return new WorkspaceSnapshot(list, activeFeatureId);
    }
}

public sealed record WorkspaceSnapshot(List<SurveyFeature> Features, string? ActiveFeatureId);
