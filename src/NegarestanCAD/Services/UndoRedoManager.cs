using System.Collections.ObjectModel;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// مدیریت تاریخچه بازگشت به عقب و جلو (Undo / Redo) برای تمام تغییرات محدوده‌ها، نقاط، دایمنشن‌ها و پین‌ها
/// </summary>
public sealed class UndoRedoManager
{
    private const int MaxHistoryDepth = 50;

    private readonly Stack<WorkspaceSnapshot> _undoStack = new();
    private readonly Stack<WorkspaceSnapshot> _redoStack = new();

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public void PushState(
        IEnumerable<SurveyFeature> features,
        string? activeFeatureId,
        IEnumerable<CadDimensionItem>? dimensions = null,
        IEnumerable<MapAnnotationPin>? pins = null)
    {
        _undoStack.Push(Capture(features, activeFeatureId, dimensions, pins));
        _redoStack.Clear();

        if (_undoStack.Count > MaxHistoryDepth)
        {
            var trimmed = _undoStack.Take(MaxHistoryDepth).Reverse().ToList();
            _undoStack.Clear();
            foreach (var item in trimmed)
                _undoStack.Push(item);
        }
    }

    public WorkspaceSnapshot? Undo(
        IEnumerable<SurveyFeature> currentFeatures,
        string? currentActiveId,
        IEnumerable<CadDimensionItem>? dimensions = null,
        IEnumerable<MapAnnotationPin>? pins = null)
    {
        if (_undoStack.Count == 0) return null;
        _redoStack.Push(Capture(currentFeatures, currentActiveId, dimensions, pins));
        return _undoStack.Pop();
    }

    public WorkspaceSnapshot? Redo(
        IEnumerable<SurveyFeature> currentFeatures,
        string? currentActiveId,
        IEnumerable<CadDimensionItem>? dimensions = null,
        IEnumerable<MapAnnotationPin>? pins = null)
    {
        if (_redoStack.Count == 0) return null;
        _undoStack.Push(Capture(currentFeatures, currentActiveId, dimensions, pins));
        return _redoStack.Pop();
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
    }

    public static WorkspaceSnapshot Capture(
        IEnumerable<SurveyFeature> features,
        string? activeFeatureId,
        IEnumerable<CadDimensionItem>? dimensions = null,
        IEnumerable<MapAnnotationPin>? pins = null)
    {
        var list = new List<SurveyFeature>();
        foreach (var f in features)
        {
            var clone = new SurveyFeature
            {
                Id = f.Id,
                Name = f.Name,
                OwnerName = f.OwnerName,
                PhoneNumber = f.PhoneNumber,
                ParcelNumber = f.ParcelNumber,
                LandUse = f.LandUse,
                GroupName = f.GroupName,
                CaseStatus = f.CaseStatus,
                Attachments = f.Attachments.Select(a => new ParcelAttachment { Id = a.Id, FilePath = a.FilePath, Caption = a.Caption, AddedAtUtc = a.AddedAtUtc }).ToList(),
                Address = f.Address,
                Notes = f.Notes,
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

        var dimClones = (dimensions ?? Enumerable.Empty<CadDimensionItem>())
            .Select(d => new CadDimensionItem
            {
                Id = d.Id, X1 = d.X1, Y1 = d.Y1, X2 = d.X2, Y2 = d.Y2,
                OffsetDistance = d.OffsetDistance, ColorHex = d.ColorHex,
                UtmZone = d.UtmZone, IsNorthernHemisphere = d.IsNorthernHemisphere
            }).ToList();

        var pinClones = (pins ?? Enumerable.Empty<MapAnnotationPin>())
            .Select(p => new MapAnnotationPin
            {
                Id = p.Id, Title = p.Title, Note = p.Note, ColorHex = p.ColorHex,
                Easting = p.Easting, Northing = p.Northing, Latitude = p.Latitude, Longitude = p.Longitude,
                UtmZone = p.UtmZone, IsNorthernHemisphere = p.IsNorthernHemisphere
            }).ToList();

        return new WorkspaceSnapshot(list, activeFeatureId, dimClones, pinClones);
    }
}

public sealed record WorkspaceSnapshot(
    List<SurveyFeature> Features,
    string? ActiveFeatureId,
    List<CadDimensionItem> Dimensions,
    List<MapAnnotationPin> Pins);
