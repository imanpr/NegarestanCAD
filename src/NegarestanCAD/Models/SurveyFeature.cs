using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace NegarestanCAD.Models;

/// <summary>پیوست تصویر یا مدرک برای هر ملک/محدوده</summary>
public class ParcelAttachment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FilePath { get; set; } = string.Empty;
    public string Caption { get; set; } = string.Empty;
    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// یک محدوده (پلیگون بسته) یا مسیر (خط باز) مستقل با مشخصات کامل مالک، پلاک ثبتی، کاربری، گروه/محله، وضعیت پرونده، پیوست‌ها، رنگ و حریم/اصلاحی
/// </summary>
/// <summary>سابقه بازدید میدانی / پرونده کمیسیون ماده ۱۰۰</summary>
public class InspectionRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DateShamsi { get; set; } = string.Empty;
    public string Stage { get; set; } = "بازدید اولیه";
    public string ViolationSummary { get; set; } = string.Empty;
    public string PhotoPath { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string DisplayLine => $"[{DateShamsi}] {Stage}" + (string.IsNullOrWhiteSpace(ViolationSummary) ? "" : $" — {ViolationSummary}");
}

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

    public static readonly string[] StandardCaseStatuses =
    {
        "نامشخص",
        "در دست بررسی",
        "دارای پروانه",
        "تخلف ساختمانی",
        "در مسیر تعریض / اصلاحی",
        "تملک / توافق‌شده",
        "تکمیل‌شده"
    };

    private string _name = "محدوده 1";
    private string _ownerName = string.Empty;
    private string _phoneNumber = string.Empty;
    private string _parcelNumber = string.Empty;
    private string _landUse = string.Empty;
    private string _groupName = string.Empty;
    private string _caseStatus = "نامشخص";
    private string _address = string.Empty;
    private string _notes = string.Empty;
    private string _colorHex = "#38BDF8";
    private bool _isVisible = true;
    private bool _isClosedPolygon = true;
    private double _offsetMeters;
    private bool _isActive;
    private bool _isLocked;
    private string _createdAtShamsi = Services.PersianTextHelper.GetTodayShamsiCompact();
    private bool _isProtectedZone;
    private double _protectedBufferMeters = 20.0;
    private string _summaryText = "0 نقطه";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => _name;
        set
        {
            if (_name != value)
            {
                _name = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(EffectiveOwnerName));
                OnPropertyChanged(nameof(DisplaySubtitle));
            }
        }
    }

    public string OwnerName
    {
        get => _ownerName;
        set
        {
            if (_ownerName != value)
            {
                _ownerName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(EffectiveOwnerName));
                OnPropertyChanged(nameof(DisplaySubtitle));
            }
        }
    }

    public string PhoneNumber
    {
        get => _phoneNumber;
        set { if (_phoneNumber != value) { _phoneNumber = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplaySubtitle)); } }
    }

    public string ParcelNumber
    {
        get => _parcelNumber;
        set { if (_parcelNumber != value) { _parcelNumber = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplaySubtitle)); } }
    }

    public string LandUse
    {
        get => _landUse;
        set { if (_landUse != value) { _landUse = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplaySubtitle)); } }
    }

    /// <summary>محله، بلوک یا پوشه دسته‌بندی محدوده‌ها</summary>
    public string GroupName
    {
        get => _groupName;
        set { if (_groupName != value) { _groupName = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplaySubtitle)); } }
    }

    /// <summary>وضعیت پرونده شهرسازی / املاک</summary>
    public string CaseStatus
    {
        get => _caseStatus;
        set { if (_caseStatus != value) { _caseStatus = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplaySubtitle)); } }
    }

    public string Address
    {
        get => _address;
        set { if (_address != value) { _address = value; OnPropertyChanged(); } }
    }

    public string Notes
    {
        get => _notes;
        set { if (_notes != value) { _notes = value; OnPropertyChanged(); } }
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

    /// <summary>مقدار حریم یا عقب‌نشینی به متر (مثبت = حریم بیرونی، منفی = عقب‌نشینی/اصلاحی داخلی، صفر = غیرفعال)</summary>
    public double OffsetMeters
    {
        get => _offsetMeters;
        set { if (Math.Abs(_offsetMeters - value) > 1e-9) { _offsetMeters = value; OnPropertyChanged(); } }
    }

    public ObservableCollection<SurveyPoint> Points { get; set; } = new();

    /// <summary>فهرست تصاویر بازدید میدانی و مدارک پیوست‌شده به این ملک</summary>
    public List<ParcelAttachment> Attachments { get; set; } = new();
    public List<InspectionRecord> InspectionHistory { get; set; } = new();
    public List<ParcelVersionSnapshot> VersionHistory { get; set; } = new();
    /// <summary>قفل کردن محدوده برای جلوگیری از ویرایش ناخواسته نقاط پس از تأیید نهایی</summary>
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public string CreatedAtShamsi
    {
        get => _createdAtShamsi;
        set { if (_createdAtShamsi != value) { _createdAtShamsi = value ?? string.Empty; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayTitleWithDate)); } }
    }

    public bool IsProtectedZone
    {
        get => _isProtectedZone;
        set { if (_isProtectedZone != value) { _isProtectedZone = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplaySubtitle)); } }
    }

    public double ProtectedBufferMeters
    {
        get => _protectedBufferMeters;
        set { if (Math.Abs(_protectedBufferMeters - value) > 1e-6) { _protectedBufferMeters = Math.Max(0, value); OnPropertyChanged(); OnPropertyChanged(nameof(DisplaySubtitle)); } }
    }

    [JsonIgnore]
    public string DisplayTitleWithDate =>
        string.IsNullOrWhiteSpace(CreatedAtShamsi) ? Name : $"{CreatedAtShamsi} - {Name}";

    [JsonIgnore] public string EffectiveOwnerName => string.IsNullOrWhiteSpace(OwnerName) ? Name : OwnerName;
    [JsonIgnore] public PolygonMetrics Metrics { get; set; } = new();
    [JsonIgnore] public List<WorldPoint> OffsetPolygon { get; set; } = new();
    [JsonIgnore] public double OffsetAreaSqMeters { get; set; }
    [JsonIgnore] public double OffsetAreaDeltaSqMeters { get; set; }

    /// <summary>مساحت در مسیر تعریض / اصلاحی (در حالت عقب‌نشینی منفی)</summary>
    public double ManualStreetDeductionSqMeters { get; set; }
    public double AllowedOccupancyPercent { get; set; } = 60.0;
    public int AllowedFloors { get; set; } = 2;

    [JsonIgnore] public double ReformAreaSqMeters =>
        ManualStreetDeductionSqMeters > 0.01
            ? ManualStreetDeductionSqMeters
            : (OffsetMeters < -1e-6 && OffsetPolygon.Count >= 3 ? Math.Abs(OffsetAreaDeltaSqMeters) : 0);

    [JsonIgnore] public double NetRemainingAreaSqMeters =>
        ManualStreetDeductionSqMeters > 0.01
            ? Math.Max(0, Metrics.GroundAreaSqMeters - ManualStreetDeductionSqMeters)
            : (OffsetMeters < -1e-6 && OffsetPolygon.Count >= 3 ? OffsetAreaSqMeters : Metrics.GroundAreaSqMeters);

    // کش کادر محاط (AABB) برای رندر و تحلیل فوق‌سریع روی ۱۰۰۰+ محدوده
    [JsonIgnore] public double MinX { get; private set; }
    [JsonIgnore] public double MinY { get; private set; }
    [JsonIgnore] public double MaxX { get; private set; }
    [JsonIgnore] public double MaxY { get; private set; }
    [JsonIgnore] public bool HasBounds { get; private set; }

    public void UpdateBounds()
    {
        if (Points.Count == 0)
        {
            HasBounds = false;
            return;
        }
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        for (int i = 0; i < Points.Count; i++)
        {
            var p = Points[i];
            if (p.Easting < minX) minX = p.Easting;
            if (p.Northing < minY) minY = p.Northing;
            if (p.Easting > maxX) maxX = p.Easting;
            if (p.Northing > maxY) maxY = p.Northing;
        }
        MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY;
        HasBounds = true;
    }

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
        set { if (_summaryText != value) { _summaryText = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplaySubtitle)); } }
    }

    [JsonIgnore]
    public string DisplaySubtitle
    {
        get
        {
            var parts = new List<string>();
            if (IsLocked) parts.Add("🔒 قفل");
            if (IsProtectedZone) parts.Add($"⚡ حریم {ProtectedBufferMeters:0.#}م");
            if (!string.IsNullOrWhiteSpace(GroupName)) parts.Add($"📁 {GroupName}");
            if (!string.IsNullOrWhiteSpace(ParcelNumber)) parts.Add($"پلاک {ParcelNumber}");
            if (!string.IsNullOrWhiteSpace(LandUse)) parts.Add(LandUse);
            if (!string.IsNullOrWhiteSpace(CaseStatus) && CaseStatus != "نامشخص") parts.Add($"[{CaseStatus}]");
            parts.Add(SummaryText);
            return string.Join(" | ", parts);
        }
    }

    [JsonIgnore]
    public bool IsLocked
    {
        get => _isLocked;
        set { if (_isLocked != value) { _isLocked = value; OnPropertyChanged(); OnPropertyChanged(nameof(LockBadge)); OnPropertyChanged(nameof(DisplaySubtitle)); } }
    }

    [JsonIgnore]
    public string LockBadge => IsLocked ? "🔒 " : string.Empty;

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

/// <summary>پین / یادداشت متنی روی نقشه (بدون نیاز به پلیگون)</summary>
public class MapAnnotationPin
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "نقطه یادداشت";
    public string Note { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#F59E0B";
    public double Easting { get; set; }
    public double Northing { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public int UtmZone { get; set; } = 41;
    public bool IsNorthernHemisphere { get; set; } = true;
}

/// <summary>اندازه‌گذاری مهندسی دائمی شبیه DIMALIGNED اتوکد (قابل چاپ، درگ و خروجی DXF)</summary>
public class CadDimensionItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    /// <summary>فاصله عمودی خط اندازه از خط واصل دو نقطه به متر (مثبت = سمت چپ، منفی = سمت راست)</summary>
    public double OffsetDistance { get; set; } = 4.0;
    public string ColorHex { get; set; } = "#22C55E";
    public int UtmZone { get; set; } = 41;
    public bool IsNorthernHemisphere { get; set; } = true;

    [JsonIgnore]
    public double PlanarDistance => Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1));
}

/// <summary>نتیجه ابزار یافتن کاربری از روی رنگ و لایه در نقشه DWG</summary>
public class LandUseMatchInfo
{
    public string LayerName { get; set; } = string.Empty;
    public RgbColor Color { get; set; }
    public bool IsSolidHatch { get; set; } = true;
    public int MatchCount { get; set; }
    public string SuggestedLabel { get; set; } = string.Empty;
    public string ColorHex => $"#{Color.R:X2}{Color.G:X2}{Color.B:X2}";
}

/// <summary>یادداشت و فلش راهنما روی نقشه (Leader / Callout — قابل چاپ رسمی و خروجی DXF)</summary>
public class CadLeaderAnnotation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double TargetX { get; set; }
    public double TargetY { get; set; }
    public double LabelX { get; set; }
    public double LabelY { get; set; }
    public string Text { get; set; } = "یادداشت";
    public string ColorHex { get; set; } = "#38BDF8";
}

/// <summary>نسخه ثبت‌شده از هندسه ملک در تاریخچه تغییرات (Parcel Timeline — نسخه 1.9.0)</summary>
public class ParcelVersionSnapshot
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string TimestampShamsi { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public double AreaSqMeters { get; set; }
    public int PointCount { get; set; }
    public List<SurveyPoint> Points { get; set; } = new();
}
