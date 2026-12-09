using NegarestanCAD.Models;

namespace NegarestanCAD.Plugins;

/// <summary>
/// بستر ارتباطی میان افزونه‌های خارجی (Plugins) و پروژه فعال نگارستان کَد
/// </summary>
public interface IPluginHostContext
{
    IReadOnlyList<SurveyFeature> Features { get; }
    SurveyFeature? ActiveFeature { get; }
    int ActiveUtmZone { get; }
    bool ActiveIsNorthern { get; }
    void AddFeature(SurveyFeature feature);
    void RefreshWorkspace();
    void ShowInfoMessage(string title, string message);
}

/// <summary>
/// قرارداد استاندارد توسعه افزونه (Plugin) برای نگارستان کَد:
/// کافیست هر DLL شامل کلاسی با پیاده‌سازی این رابط در پوشه Plugins کنار فایل اجرایی قرار گیرد.
/// </summary>
public interface INegarestanPlugin
{
    string Name { get; }
    string Version { get; }
    string Author { get; }
    string Description { get; }
    void Execute(IPluginHostContext context);
}
