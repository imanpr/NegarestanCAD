using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NegarestanCAD.Services;

public readonly record struct LiveGpsFix(double Latitude, double Longitude, double AltitudeMeters, int Satellites, string FixQuality);

/// <summary>
/// دریافت زنده مختصات GPS/RTK (فرمت استاندارد NMEA: GPGGA/GNGGA/GPRMC/GNRMC)
/// پشتیبانی هم‌زمان از پورت سریال COM (از طریق Win32 بدون نیاز به پکیج خارجی) و جریان TCP (بلوتوث/موبایل/RTK)
/// </summary>
public sealed class LiveGpsService : IDisposable
{
    public event Action<LiveGpsFix>? FixReceived;
    public event Action<string>? StatusChanged;

    private CancellationTokenSource? _cts;
    public bool IsRunning => _cts != null && !_cts.IsCancellationRequested;
    public LiveGpsFix? LastFix { get; private set; }

    public void StartComPort(string comPortName, int baudRate = 9600)
    {
        Stop();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => RunComLoop(comPortName, baudRate, ct), ct);
    }

    public void StartTcpStream(string host, int port)
    {
        Stop();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => RunTcpLoopAsync(host, port, ct), ct);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;
        StatusChanged?.Invoke("اتصال GPS قطع شد.");
    }

    public void Dispose() => Stop();

    private async Task RunTcpLoopAsync(string host, int port, CancellationToken ct)
    {
        try
        {
            StatusChanged?.Invoke($"در حال اتصال TCP به {host}:{port}...");
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, ct);
            StatusChanged?.Invoke($"متصل به جریان NMEA روی {host}:{port}");
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                ProcessNmeaLine(line);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusChanged?.Invoke($"خطای اتصال TCP GPS: {ex.Message}"); }
    }

    private void RunComLoop(string comPortName, int baudRate, CancellationToken ct)
    {
        string devicePath = comPortName.StartsWith(@"\\.\") ? comPortName : @"\\.\" + comPortName.Trim().ToUpperInvariant();
        using SafeFileHandle handle = CreateFile(devicePath, 0x80000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            StatusChanged?.Invoke($"امکان باز کردن پورت {comPortName} وجود ندارد (پورت را بررسی کنید).");
            return;
        }

        try
        {
            var dcb = new DCB { DCBlength = (uint)Marshal.SizeOf<DCB>() };
            if (GetCommState(handle, ref dcb))
            {
                dcb.BaudRate = (uint)baudRate;
                dcb.ByteSize = 8;
                dcb.Parity = 0;
                dcb.StopBits = 0;
                SetCommState(handle, ref dcb);
            }
            var timeouts = new COMMTIMEOUTS { ReadIntervalTimeout = 100, ReadTotalTimeoutConstant = 500, ReadTotalTimeoutMultiplier = 10 };
            SetCommTimeouts(handle, ref timeouts);

            StatusChanged?.Invoke($"متصل به گیرنده GPS روی {comPortName} ({baudRate} bps)");
            byte[] buf = new byte[512];
            var lineSb = new StringBuilder();
            while (!ct.IsCancellationRequested)
            {
                if (ReadFile(handle, buf, (uint)buf.Length, out uint read, IntPtr.Zero) && read > 0)
                {
                    string chunk = Encoding.ASCII.GetString(buf, 0, (int)read);
                    foreach (char c in chunk)
                    {
                        if (c == '\n')
                        {
                            ProcessNmeaLine(lineSb.ToString().Trim());
                            lineSb.Clear();
                        }
                        else if (c != '\r')
                        {
                            lineSb.Append(c);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"خطا در خواندن پورت {comPortName}: {ex.Message}");
        }
    }

    public void ProcessNmeaLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("$")) return;
        int star = line.IndexOf('*');
        if (star > 0) line = line[..star];
        var parts = line.Split(',');

        if ((parts[0].EndsWith("GGA") && parts.Length >= 10) &&
            TryParseNmeaCoord(parts[2], parts[3], out double lat) &&
            TryParseNmeaCoord(parts[4], parts[5], out double lon))
        {
            int.TryParse(parts[7], out int sats);
            double.TryParse(parts[9], NumberStyles.Any, CultureInfo.InvariantCulture, out double alt);
            string q = parts[6] switch { "4" => "RTK Fixed", "5" => "RTK Float", "2" => "DGPS", "1" => "GPS Fix", _ => "No Fix" };
            var fix = new LiveGpsFix(lat, lon, alt, sats, q);
            LastFix = fix;
            FixReceived?.Invoke(fix);
        }
        else if ((parts[0].EndsWith("RMC") && parts.Length >= 7 && parts[2] == "A") &&
                 TryParseNmeaCoord(parts[3], parts[4], out double rlat) &&
                 TryParseNmeaCoord(parts[5], parts[6], out double rlon))
        {
            var fix = new LiveGpsFix(rlat, rlon, LastFix?.AltitudeMeters ?? 0, LastFix?.Satellites ?? 0, "GPS Fix");
            LastFix = fix;
            FixReceived?.Invoke(fix);
        }
    }

    private static bool TryParseNmeaCoord(string val, string hemi, out double deg)
    {
        deg = 0;
        if (string.IsNullOrWhiteSpace(val) || val.Length < 4) return false;
        int dot = val.IndexOf('.');
        if (dot < 3) return false;
        int degLen = dot - 2;
        if (!double.TryParse(val[..degLen], NumberStyles.Any, CultureInfo.InvariantCulture, out double d)) return false;
        if (!double.TryParse(val[degLen..], NumberStyles.Any, CultureInfo.InvariantCulture, out double m)) return false;
        deg = d + m / 60.0;
        if (hemi is "S" or "W") deg = -deg;
        return true;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommState(SafeFileHandle hFile, ref DCB lpDCB);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommState(SafeFileHandle hFile, ref DCB lpDCB);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommTimeouts(SafeFileHandle hFile, ref COMMTIMEOUTS lpCommTimeouts);

    [StructLayout(LayoutKind.Sequential)]
    private struct DCB
    {
        public uint DCBlength;
        public uint BaudRate;
        public uint Flags;
        public ushort wReserved;
        public ushort XonLim;
        public ushort XoffLim;
        public byte ByteSize;
        public byte Parity;
        public byte StopBits;
        public sbyte XonChar;
        public sbyte XoffChar;
        public sbyte ErrorChar;
        public sbyte EofChar;
        public sbyte EvtChar;
        public ushort wReserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COMMTIMEOUTS
    {
        public uint ReadIntervalTimeout;
        public uint ReadTotalTimeoutMultiplier;
        public uint ReadTotalTimeoutConstant;
        public uint WriteTotalTimeoutMultiplier;
        public uint WriteTotalTimeoutConstant;
    }
}
