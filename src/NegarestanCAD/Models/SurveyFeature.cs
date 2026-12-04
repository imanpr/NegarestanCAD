using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace NegarestanCAD.Models;

/// <summary>
/// یک محدوده (پلیگون بسته) یا مسیر (خط باز) مستقل با نام مالک، رنگ، وضعیت نمایش و حریم/عقب‌نشینی
/// </summary>
public class SurveyFeature : INotifyPropertyChanged
{
    public static readonly string[] DefaultColorPalette =
    {
        "#38BDF8", // آبی آسمانی
        "#F59E0B", // نارنجی طلایی
        "#10B981", // سبز زمردی
        "#A855F7", // بنفش
        "#F43F5E", // قرمز گلبهی
        "#06B6D4", // فیروزه‌ای
        "#EAB308", // زرد
        "#EC4899", // سرخابی
        "#84CC16", // سبز لیمویی
        "#FB923C"  // نارنجی روشن
    };

    private string _name = "محدوده 1";
    private string _colorHex = "#38BDF8";
    private bool _isVisible = true;
    private bool _isClosedPolygon = true;
    private double _offsetMeters;
    private bool _isActive;
    private string _summaryText = "0 نقطه";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => _name;
        set { if (_name != value) { _name = value; OnPropertyChanged(); } }
    }

    public string ColorHex
    {
        get => _colorHex;
        set { if (_colorHex != value) { _colorHex = value; OnPropertyChanged(); } }
    }

    public bool IsVisible
    {
        get => _isVisible;
        set { if (_isVisible != value) { _isVisible = value; OnPropertyChanged(); } }
    }

    public bool IsClosedPolygon
    {
        get => _isClosedPolygon;
        set
        {
            if (_isClosedPolygon != value)
            {
                _isClosedPolygon = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TypeBadge));
            }
        }
    }

    /// <summary>مقدار حریم یا عقب‌نشینی به متر (مثبت = حریم بیرونی، منفی = عقب‌نشینی داخلی، صفر = غیرفعال)</summary>
    public double OffsetMeters
    {
        get => _offsetMeters;
        set { if (Math.Abs(_offsetMeters - value) > 1e-9) { _offsetMeters = value; OnPropertyChanged(); } }
    }

    public ObservableCollection<SurveyPoint> Points { get; set; } = new();

    [JsonIgnore]
    public PolygonMetrics Metrics { get; set; } = new();

    [JsonIgnore]
    public List<WorldPoint> OffsetPolygon { get; set; } = new();

    [JsonIgnore]
    public double OffsetAreaSqMeters { get; set; }

    [JsonIgnore]
    public double OffsetAreaDeltaSqMeters { get; set; }

    [JsonIgnore]
    public bool IsActive
    {
        get => _isActive;
        set { if (_isActive != value) { _isActive = value; OnPropertyChanged(); } }
    }

    [JsonIgnore]
    public string SummaryText
    {
        get => _summaryText;
        set { if (_summaryText != value) { _summaryText = value; OnPropertyChanged(); } }
    }

    [JsonIgnore]
    public string TypeBadge => IsClosedPolygon ? "محدوده" : "مسیر";

    public static string PickPaletteColor(int index)
        => DefaultColorPalette[Math.Abs(index) % DefaultColorPalette.Length];

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>نتیجه تشخیص همپوشانی (تداخل) بین دو محدوده بسته</summary>
public class FeatureOverlapInfo
{
    public string FeatureAId { get; set; } = string.Empty;
    public string FeatureAName { get; set; } = string.Empty;
    public string FeatureBId { get; set; } = string.Empty;
    public string FeatureBName { get; set; } = string.Empty;
    public double OverlapAreaSqMeters { get; set; }
    public double CentroidX { get; set; }
    public double CentroidY { get; set; }
    public List<List<WorldPoint>> OverlapPolygons { get; set; } = new();
}

/// <summary>نتیجه جستجوی متن داخل فایل DWG/DXF</summary>
public class CadTextSearchResult
{
    public string Text { get; set; } = string.Empty;
    public string LayerName { get; set; } = string.Empty;
    public double X { get; set; }
    public double Y { get; set; }
    public double Height { get; set; }
    public string DisplayLine => $"{Text}  [{LayerName}]";
}
