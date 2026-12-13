using System.Windows;
using NegarestanCAD.Views;

namespace NegarestanCAD.Services;

/// <summary>
/// جایگزین مدرن، تیره و کاملاً فارسی (RTL) برای MessageBox پیش‌فرض ویندوز
/// </summary>
public static class AppDialog
{
    public static MessageBoxResult Show(
        string message,
        string title = "نگارستان کد",
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.Information)
    {
        if (Application.Current == null)
            return MessageBox.Show(message, title, buttons, icon);

        if (!Application.Current.Dispatcher.CheckAccess())
            return Application.Current.Dispatcher.Invoke(() => Show(message, title, buttons, icon));

        try
        {
            var dlg = new AppMessageBoxWindow(message, title, buttons, icon);
            var activeOwner = Application.Current.Windows
                .OfType<Window>()
                .FirstOrDefault(w => w.IsActive && w.IsVisible)
                ?? Application.Current.MainWindow;

            if (activeOwner != null && activeOwner.IsVisible && activeOwner != dlg)
            {
                dlg.Owner = activeOwner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            dlg.ShowDialog();
            return dlg.Result;
        }
        catch
        {
            return MessageBox.Show(message, title, buttons, icon);
        }
    }

    public static MessageBoxResult Show(
        Window owner,
        string message,
        string title = "نگارستان کد",
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.Information)
    {
        return Show(message, title, buttons, icon);
    }

    public static MessageBoxResult Show(
        string message,
        string title,
        MessageBoxButton buttons,
        MessageBoxImage icon,
        MessageBoxResult defaultResult,
        MessageBoxOptions options = MessageBoxOptions.None)
    {
        return Show(message, title, buttons, icon);
    }

    /// <summary>کپی ایمن در کلیپ‌بورد ویندوز با تکرار خودکار برای جلوگیری از خطای OpenClipboard Failed</summary>
    public static bool TryCopyToClipboard(string text)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch
            {
                System.Threading.Thread.Sleep(30);
            }
        }
        return false;
    }
}
