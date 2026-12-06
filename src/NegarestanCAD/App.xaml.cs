using System.IO;
using System.Windows;
using System.Windows.Media;

namespace NegarestanCAD;

public partial class App : Application
{
    public static FontFamily PersianFontFamily { get; private set; } = new("Vazirmatn, Tahoma, Segoe UI");

    /// <summary>مسیر فایل .cadproj یا .dwg/.dxf که با دبل‌کلیک در ویندوز باز شده است</summary>
    public static string? StartupFilePath { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (Resources["VazirmatnFont"] is FontFamily ff)
            PersianFontFamily = ff;

        if (e.Args != null && e.Args.Length > 0)
        {
            string candidate = e.Args[0].Trim('"');
            if (File.Exists(candidate))
                StartupFilePath = candidate;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                $"خطای غیرمنتظره رخ داد:\n{args.Exception.Message}",
                "نگارستان کَد - خطا",
                MessageBoxButton.OK,
                MessageBoxImage.Error,
                MessageBoxResult.OK,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            args.Handled = true;
        };
    }
}
