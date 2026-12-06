using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;

namespace NegarestanCAD;

public partial class App : Application
{
    private const string MutexName = "Local\\NegarestanCAD_SingleInstance_Mutex";
    private const string PipeName = "NegarestanCAD_SingleInstance_Pipe";

    private Mutex? _instanceMutex;
    private CancellationTokenSource? _pipeCts;

    public static FontFamily PersianFontFamily { get; private set; } = new("Vazirmatn, Tahoma, Segoe UI");

    /// <summary>مسیر فایل .cadproj یا .dwg/.dxf که با دبل‌کلیک در ویندوز باز شده است</summary>
    public static string? StartupFilePath { get; private set; }

    /// <summary>هنگامی که کاربر مجدداً روی آیکون برنامه یا فایل دیگری دبل‌کلیک کند، به پنجره باز فعلی اطلاع داده می‌شود</summary>
    public static event Action<string?>? ExternalLaunchReceived;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args != null && e.Args.Length > 0)
        {
            string candidate = e.Args[0].Trim('"');
            if (File.Exists(candidate))
                StartupFilePath = candidate;
        }

        bool createdNew;
        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out createdNew);
        }
        catch
        {
            createdNew = true;
        }

        if (!createdNew)
        {
            // برنامه از قبل باز است: پیام فعال‌سازی (و مسیر فایل احتمالی) را به پنجره باز بفرست و این نمونه اضافه را ببند
            NotifyRunningInstance(StartupFilePath);
            Shutdown(0);
            return;
        }

        base.OnStartup(e);

        if (Resources["VazirmatnFont"] is FontFamily ff)
            PersianFontFamily = ff;

        StartSingleInstancePipeServer();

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

    private static void NotifyRunningInstance(string? filePath)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
            writer.WriteLine(string.IsNullOrWhiteSpace(filePath) ? "ACTIVATE" : filePath);
        }
        catch { }
    }

    private void StartSingleInstancePipeServer()
    {
        _pipeCts = new CancellationTokenSource();
        var ct = _pipeCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string? msg = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(msg))
                    {
                        string? path = msg == "ACTIVATE" ? null : msg.Trim();
                        Dispatcher.BeginInvoke(() => ExternalLaunchReceived?.Invoke(path));
                    }
                }
                catch (OperationCanceledException) { break; }
                catch { await Task.Delay(250, ct).ConfigureAwait(false); }
            }
        }, ct);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _pipeCts?.Cancel(); } catch { }
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        try { _instanceMutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
