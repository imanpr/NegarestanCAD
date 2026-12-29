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

public enum GisServerType
{
    Wms,
    Wfs,
    ArcGisRest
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

/// <summary>اتصال به سرور GIS سازمانی (WMS / WFS / ArcGIS REST)</summary>
public class GisServerConnection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "سرور GIS سازمانی";
    public GisServerType ServerType { get; set; } = GisServerType.Wms;
    public string BaseUrl { get; set; } = string.Empty;
    public string LayerName { get; set; } = string.Empty;
    public string ApiKeyOrToken { get; set; } = string.Empty;
    public double Opacity { get; set; } = 0.72;
    public bool IsEnabled { get; set; } = true;

    public string DisplayLine => $"[{ServerType}] {Name} — {(string.IsNullOrWhiteSpace(LayerName) ? BaseUrl : LayerName)}";
}

/// <summary>نقطه کنترل برای ژئورفرنس نقشه اسکن‌شده یا عکس هوایی</summary>
public class GeoreferencedControlPoint
{
    public double PixelX { get; set; }
    public double PixelY { get; set; }
    public double Easting { get; set; }
    public double Northing { get; set; }
    public string Label { get; set; } = "GCP";
}

/// <summary>لایه تصویر ژئورفرنس‌شده (نقشه اسکن‌شده یا عکس هوایی قدیمی منطبق بر UTM)</summary>
public class GeoreferencedImageOverlay
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "نقشه اسکن‌شده";
    public string ImagePath { get; set; } = string.Empty;
    public double Opacity { get; set; } = 0.65;
    public bool IsVisible { get; set; } = true;
    public List<GeoreferencedControlPoint> ControlPoints { get; set; } = new();

    // ضرایب تبدیل آفین (پیکسل به UTM): E = A*px + B*py + C , N = D*px + E*py + F
    public double AffineA { get; set; }
    public double AffineB { get; set; }
    public double AffineC { get; set; }
    public double AffineD { get; set; }
    public double AffineE { get; set; }
    public double AffineF { get; set; }
    public int ImagePixelWidth { get; set; }
    public int ImagePixelHeight { get; set; }
    public double RmsErrorMeters { get; set; }
}

/// <summary>قالب چاپ ذخیره‌شده برای کاربری‌های اداری (استعلام ثبت، پروانه، ماده ۱۰۰)</summary>
public class PrintTemplatePreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "قالب پیش‌فرض";
    public string ProjectTitle { get; set; } = "نقشه تفکیکی و تعیین محدوده UTM";
    public string SignatureTitle1 { get; set; } = "نقشه‌بردار / کارشناس فنی";
    public string SignatureName1 { get; set; } = string.Empty;
    public string SignatureTitle2 { get; set; } = "مسئول واحد شهرسازی";
    public string SignatureName2 { get; set; } = string.Empty;
    public string SignatureTitle3 { get; set; } = "شهردار / مدیر مجموعه";
    public string SignatureName3 { get; set; } = string.Empty;
    public string ReportFontName { get; set; } = "B Nazanin";
    public int ReportLogoWidthMm { get; set; } = 24;
    public string ReportLogoPosition { get; set; } = "Right"; // Right, Center, Left
    public bool ShowParcelAnalysisInPrint { get; set; } = true;

    // چاپ کادر دلخواه (Plot Window بدون نیاز به انتخاب محدوده)
    [System.Text.Json.Serialization.JsonIgnore] public bool HasCustomPlotBounds { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double PlotMinX { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double PlotMinY { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double PlotMaxX { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double PlotMaxY { get; set; }
    public string DefaultNotes { get; set; } = string.Empty;
    public PaperSizeOption PaperSize { get; set; } = PaperSizeOption.A4;
    public PaperOrientationOption Orientation { get; set; } = PaperOrientationOption.Landscape;
    public PrintMapMode MapMode { get; set; } = PrintMapMode.BothSideBySide;
}

/// <summary>تنظیمات تبدیل داتوم و هماهنگی با سامانه شمیم / ITRF / ED50</summary>
/// <summary>نشانک مکانی ذخیره شده برای پرش سریع به ناحیه مشخص</summary>
/// <summary>تنظیمات ضرایب محاسبه عوارض شهرداری</summary>
public class MunicipalFeeSettings
{
    public double RegionalValueP { get; set; } = 1500000;
    public double PermitMultiplier { get; set; } = 1.5;
    public double ExcessDensityMultiplier { get; set; } = 3.0;
    public double ViolationMultiplier { get; set; } = 4.0;
}

public class SpatialBookmark
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "نشانک مکانی";
    public double CenterEasting { get; set; }
    public double CenterNorthing { get; set; }
    public double ViewSpanMeters { get; set; } = 250.0;
    public int UtmZone { get; set; } = 41;
    public bool IsNorthern { get; set; } = true;
}

public class DatumShiftSettings
{
    public string PresetName { get; set; } = "WGS84";
    public double DeltaX { get; set; }
    public double DeltaY { get; set; }
    public double DeltaZ { get; set; }
    public double DeltaEastingMeters { get; set; }
    public double DeltaNorthingMeters { get; set; }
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

    // امکانات نسخه 1.7.0 — ردیف امضاهای رسمی قابل سفارشی‌سازی
    public bool ShowSignatureBlock { get; set; } = true;
    public string SignatureTitle1 { get; set; } = "نقشه‌بردار / کارشناس فنی";
    public string SignatureName1 { get; set; } = string.Empty;
    public string SignatureTitle2 { get; set; } = "مسئول واحد شهرسازی";
    public string SignatureName2 { get; set; } = string.Empty;
    public string SignatureTitle3 { get; set; } = "شهردار / مدیر مجموعه";
    public string SignatureName3 { get; set; } = string.Empty;
    public string ReportFontName { get; set; } = "B Nazanin";
    public int ReportLogoWidthMm { get; set; } = 24;
    public string ReportLogoPosition { get; set; } = "Right";
    public bool ShowParcelAnalysisInPrint { get; set; } = true;
    // شخصی‌سازی پیشرفته برچسب‌ها و چیدمان نقشه در چاپ رسمی (v1.9.0)
    public bool ShowVertexLabelsOnMap { get; set; } = true;
    public bool ShowUtmCoordsOnMap { get; set; } = false;
    public bool FullWidthMapLayout { get; set; } = false;
    public double PrintLabelScale { get; set; } = 0.85;
    public double PrintLabelOffsetPx { get; set; } = 15.0;
    public string WatermarkText { get; set; } = string.Empty;
    public string TrackingCode { get; set; } = string.Empty;

    // چاپ کادر دلخواه (Plot Window بدون نیاز به انتخاب محدوده)
    [System.Text.Json.Serialization.JsonIgnore] public bool HasCustomPlotBounds { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double PlotMinX { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double PlotMinY { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double PlotMaxX { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double PlotMaxY { get; set; }
}

public class AppSettings
{
    public bool IsDarkCanvas { get; set; } = true;
    public bool UsePersianDigits { get; set; } = false;
    public bool UseGroundMeasurements { get; set; } = true;
    public bool FixLegacyPersianShx { get; set; } = true;
    public bool EnableSnap { get; set; } = true;
    public bool EnableOrtho { get; set; } = false;
    public bool EnablePolarTracking { get; set; } = true;
    public bool ShowCommandLine { get; set; } = true;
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

    // تنظیمات یکپارچه امضاکنندگان، فونت و فرمت لوگوی گزارش‌های رسمی (نسخه 1.9.0)
    public string DefaultSignatureTitle1 { get; set; } = "نقشه‌بردار / کارشناس فنی";
    public string DefaultSignatureName1 { get; set; } = string.Empty;
    public string DefaultSignatureTitle2 { get; set; } = "مسئول واحد شهرسازی";
    public string DefaultSignatureName2 { get; set; } = string.Empty;
    public string DefaultSignatureTitle3 { get; set; } = "شهردار / مدیر مجموعه";
    public string DefaultSignatureName3 { get; set; } = string.Empty;
    public string DefaultReportFont { get; set; } = "B Nazanin";
    public int DefaultReportLogoWidthMm { get; set; } = 24;
    public string DefaultReportLogoPosition { get; set; } = "Right";
    public bool AutoSaveVersionOnEdit { get; set; } = true;
    public bool AutoFillFeatureMetadataOnExport { get; set; } = true;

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

    // امکانات نسخه 1.7.0
    public bool CheckUpdatesOnStartup { get; set; } = true;
    public string TemporalCompareWaybackId { get; set; } = "13161"; // آرشیو 2018 برای مقایسه با امروز
    public List<GisServerConnection> GisServerConnections { get; set; } = new();
    public List<PrintTemplatePreset> PrintTemplates { get; set; } = new();
    public DatumShiftSettings DatumShift { get; set; } = new();
    public string SharedTeamDbPath { get; set; } = string.Empty;
    public List<SpatialBookmark> SpatialBookmarks { get; set; } = new();
    public string VisionApiKey { get; set; } = string.Empty;
    public string AiProvider { get; set; } = "OpenRouter"; // OpenRouter, Groq, AvalAI, GitHubModels, Ollama, GoogleAI
    public string AiBaseUrl { get; set; } = "https://openrouter.ai/api/v1";
    public string AiModelName { get; set; } = "openrouter/free";
    public List<LayerVisibilityPreset> LayerPresets { get; set; } = new();
    public MunicipalFeeSettings MunicipalFees { get; set; } = new();
}

public class ProjectDocument
{
    public string FormatVersion { get; set; } = "1.9";
    public string ProjectName { get; set; } = "پروژه بدون عنوان";
    public string? LinkedCadFilePath { get; set; }
    public WorkspaceViewMode? SavedViewMode { get; set; }
    public int UtmZone { get; set; } = 41;
    public bool IsNorthernHemisphere { get; set; } = true;
    public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;

    // سازگاری کامل با فایل‌های نسخه 1.0 تا 1.3
    public List<SurveyPoint> Points { get; set; } = new();
    public bool IsClosedPolygon { get; set; } = true;

    // داده‌های کامل نسخه 1.4 تا 1.7
    public List<SurveyFeature> Features { get; set; } = new();
    public string? ActiveFeatureId { get; set; }
    public List<CadDimensionItem> Dimensions { get; set; } = new();
    public List<MapAnnotationPin> Pins { get; set; } = new();
    public List<CadLeaderAnnotation> Leaders { get; set; } = new();
    public List<GeoreferencedImageOverlay> GeoreferencedOverlays { get; set; } = new();

    public PrintSettings PrintSettings { get; set; } = new();
    public AppSettings AppSettings { get; set; } = new();
}

public class LayerVisibilityPreset
{
    public string Name { get; set; } = string.Empty;
    public List<string> VisibleLayers { get; set; } = new();
}
