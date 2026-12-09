using System.IO;
using System.Reflection;
using NegarestanCAD.Plugins;

namespace NegarestanCAD.Services;

/// <summary>
/// مدیریت کشف و بارگذاری امن افزونه‌های جانبی (DLL) از پوشه Plugins کنار برنامه
/// </summary>
public static class PluginManagerService
{
    public static string PluginsDirectory => Path.Combine(AppContext.BaseDirectory, "Plugins");

    public static List<INegarestanPlugin> LoadPlugins()
    {
        var loaded = new List<INegarestanPlugin>();
        try
        {
            Directory.CreateDirectory(PluginsDirectory);
            foreach (string dll in Directory.EnumerateFiles(PluginsDirectory, "*.dll"))
            {
                try
                {
                    var asm = Assembly.LoadFrom(dll);
                    foreach (var type in asm.GetTypes())
                    {
                        if (type.IsInterface || type.IsAbstract) continue;
                        if (!typeof(INegarestanPlugin).IsAssignableFrom(type)) continue;
                        if (Activator.CreateInstance(type) is INegarestanPlugin plugin)
                            loaded.Add(plugin);
                    }
                }
                catch { }
            }
        }
        catch { }
        return loaded;
    }
}
