namespace NegarestanCAD.Models;

public enum PaperSizeOption
{
    A4,
    A3
}

public enum PaperOrientationOption
{
    Landscape,
    Portrait
}

public enum SatelliteMapProvider
{
    GoogleHybrid,
    GoogleSatellite,
    EsriWorldImagery,
    EsriWayback,
    BingAerial,
    BingHybrid,
    YandexSatellite,
    OpenTopoMap,
    OpenStreetMap,
    MapboxSatellite,
    NeshanMap,
    CustomXyz
}

public enum WorkspaceViewMode
{
    CadOnly,
    SatelliteOnly,
    SplitBoth
}

public enum PrintMapMode
{
    BothSideBySide,
    CadOnly,
    SatelliteOnly
}

/// <summary>تعریف لایه نقشه سفارشی (عکس هوایی پهپاد / سرور داخلی XYZ)</summary>
public class CustomMapProviderItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "لایه سفارشی (پهپاد / XYZ)";
    /// <summary>قالب آدرس شامل {z} و {x} و {y} (مثلاً https://tiles.example.com/{z}/{x}/{y}.png)</summary>
    public string UrlTemplate { get; set; } = string.Empty;
    public int MaxZoom { get; set; } = 20;
    public string Attribution { get; set; } = "Custom Imagery";
    public bool IsEnabled { get; set; } = true;
}

public class PrintSettings
{
    public PaperSizeOption PaperSize { get; set; } = PaperSizeOption.A4;
    public PaperOrientationOption Orientation { get; set; } = PaperOrientationOption.Landscape;
    public PrintMapMode MapMode { get; set; } = PrintMapMode.BothSideBySide;
    public SatelliteMapProvider SatelliteProvider { get; set; } = SatelliteMapProvider.GoogleHybrid;

    public string ProjectTitle { get; set; } = "نقشه تفکیکی و تعیین محدوده UTM";
    public string OwnerName { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public string ParcelNumber { get; set; } = string.Empty;
    public string LandUse { get; set; } = string.Empty;
    public string LocationAddress { get; set; } = string.Empty;
    public string EngineerOrCompany { get; set; } = "شهرداری بریس";
    public string EngineerLicenseNumber { get; set; } = string.Empty;
    public string LogoPath { get; set; } = string.Empty;
    public string CustomDateShamsi { get; set; } = string.Empty;
    public string ScaleLabelOverride { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;

    public bool IncludeDwgUnderlay { get; set; } = true;
    public bool GrayscaleDwgUnderlay { get; set; } = false;
    public bool ShowEdgeDistances { get; set; } = true;
    public bool ShowInteriorAngles { get; set; } = true;
    public bool ShowCoordinatesTable { get; set; } = true;
    public bool ShowEdgesTable { get; set; } = true;
    public bool UseGroundArea { get; set; } = true;

    public bool PrintAllVisibleFeatures { get; set; } = false;
    public bool ShowFeatureOwnerNames { get; set; } = true;
    public bool ShowOffsetBuffers { get; set; } = true;
    public bool ShowDimensions { get; set; } = true;
    public bool ShowPins { get; set; } = true;

    // امکانات نسخه 1.6.0
    public bool ShowQrCode { get; set; } = true;
    public bool ShowGeoJsonQrCode { get; set; } = false;
    public bool ShowAttachmentsPage { get; set; } = false;
    /// <summary>ضریب وسعت دید / زوم اوت نقشه در چاپ (1.0 = استاندارد، 2.0 تا 6.0 = نمایش محدوده بیشتر اطراف ملک)</summary>
    public double PrintZoomOutFactor { get; set; } = 1.0;
}

public class AppSettings
{
    public bool IsDarkCanvas { get; set; } = true;
    public bool UsePersianDigits { get; set; } = false;
    public bool UseGroundMeasurements { get; set; } = true;
    public bool FixLegacyPersianShx { get; set; } = true;
    public bool EnableSnap { get; set; } = true;
    public bool ShowInteriorAngles { get; set; } = true;
    public bool ShowEdgeDistances { get; set; } = true;
    public int DefaultUtmZone { get; set; } = 41;
    public bool DefaultIsNorthern { get; set; } = true;
    public int CoordinateDecimals { get; set; } = 3;

    // تنظیمات پایدار
    public string DefaultOrganizationName { get; set; } = "شهرداری بریس";
    public string DefaultLicenseNumber { get; set; } = string.Empty;
    public string DefaultLogoPath { get; set; } = string.Empty;
    public string DefaultStartupCadPath { get; set; } = string.Empty;

    public WorkspaceViewMode DefaultViewMode { get; set; } = WorkspaceViewMode.SplitBoth;
    public SatelliteMapProvider DefaultSatelliteProvider { get; set; } = SatelliteMapProvider.GoogleHybrid;
    public bool SyncCadAndSatellite { get; set; } = true;

    // مختصات پیش‌فرض شروع نقشه ماهواره‌ای (بریس)
    public double DefaultMapLatitude { get; set; } = 25.135843248135032;
    public double DefaultMapLongitude { get; set; } = 61.18867633933179;
    public double DefaultMapZoom { get; set; } = 16.0;

    // تنظیمات مدیریتی نسخه 1.5.0
    public int AutoSaveIntervalMinutes { get; set; } = 5;
    public bool EnableAutoOverlapDetection { get; set; } = true;
    public bool DefaultExportAllVisible { get; set; } = false;
    public List<string> RecentProjects { get; set; } = new();

    // مدیریت نقشه‌های ماهواره‌ای و لایه‌های سفارشی نسخه 1.6.0
    public string EsriWaybackReleaseId { get; set; } = "64776"; // 2024 default release
    public string MapboxApiKey { get; set; } = string.Empty;
    public string NeshanApiKey { get; set; } = string.Empty;
    public string ActiveCustomMapId { get; set; } = string.Empty;
    public List<CustomMapProviderItem> CustomMapProviders { get; set; } = new();
    public List<string> DisabledProviders { get; set; } = new();
    public bool EnableDwgSwipeOverlay { get; set; } = false;
    public double DwgOverlayOpacity { get; set; } = 0.72;
}

public class ProjectDocument
{
    public string FormatVersion { get; set; } = "1.6";
    public string ProjectName { get; set; } = "پروژه بدون عنوان";
    public string? LinkedCadFilePath { get; set; }
    public int UtmZone { get; set; } = 41;
    public bool IsNorthernHemisphere { get; set; } = true;
    public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;

    // سازگاری کامل با فایل‌های نسخه 1.0 تا 1.3
    public List<SurveyPoint> Points { get; set; } = new();
    public bool IsClosedPolygon { get; set; } = true;

    // داده‌های کامل نسخه 1.4 تا 1.6
    public List<SurveyFeature> Features { get; set; } = new();
    public string? ActiveFeatureId { get; set; }
    public List<CadDimensionItem> Dimensions { get; set; } = new();
    public List<MapAnnotationPin> Pins { get; set; } = new();

    public PrintSettings PrintSettings { get; set; } = new();
    public AppSettings AppSettings { get; set; } = new();
}
