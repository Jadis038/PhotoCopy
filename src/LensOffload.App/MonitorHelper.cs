using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace LensOffload.App;

/// <summary>
/// Zero-WinForms dual-monitor placement helper using Win32 EnumDisplayMonitors / GetMonitorInfoW.
/// Prioritizes Monitor 1 (Primary / \\.\DISPLAY1) with accurate per-monitor DPI conversion.
/// </summary>
internal static class MonitorHelper
{
    private const uint MONITORINFOF_PRIMARY = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumDelegate(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumDelegate lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    public sealed record MonitorBounds(int Left, int Top, int Width, int Height, bool IsPrimary, string DeviceName);

    public static List<MonitorBounds> GetAllMonitors()
    {
        var list = new List<MonitorBounds>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(hMon, ref info))
            {
                list.Add(new MonitorBounds(
                    info.rcWork.Left,
                    info.rcWork.Top,
                    info.rcWork.Right - info.rcWork.Left,
                    info.rcWork.Bottom - info.rcWork.Top,
                    (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                    info.szDevice ?? string.Empty));
            }
            return true;
        }, IntPtr.Zero);

        if (list.Count == 0)
        {
            list.Add(new MonitorBounds(0, 0, (int)SystemParameters.PrimaryScreenWidth, (int)SystemParameters.PrimaryScreenHeight, true, "DISPLAY1"));
        }
        return list;
    }

    public static MonitorBounds GetMonitor1()
    {
        var monitors = GetAllMonitors();
        return monitors.FirstOrDefault(m => m.IsPrimary)
               ?? monitors.FirstOrDefault(m => m.DeviceName.EndsWith("DISPLAY1", StringComparison.OrdinalIgnoreCase))
               ?? monitors[0];
    }

    public static void CenterOnMonitor1(Window window)
    {
        var mon = GetMonitor1();
        var (left, top, width, height) = ToDips(window, mon);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = left + Math.Max(0, (width - window.Width) / 2.0);
        window.Top = top + Math.Max(0, (height - window.Height) / 2.0);
    }

    public static void MaximizeOnMonitor1(Window window)
    {
        var mon = GetMonitor1();
        var (left, top, width, height) = ToDips(window, mon);

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.WindowState = WindowState.Normal;
        window.Left = left + 40;
        window.Top = top + 40;
        window.Width = Math.Min(1280, Math.Max(920, width - 80));
        window.Height = Math.Min(820, Math.Max(640, height - 80));
        window.WindowState = WindowState.Maximized;
    }

    private static (double Left, double Top, double Width, double Height) ToDips(Window window, MonitorBounds mon)
    {
        double scaleX = 1.0;
        double scaleY = 1.0;

        var source = PresentationSource.FromVisual(window);
        if (source?.CompositionTarget != null)
        {
            Matrix m = source.CompositionTarget.TransformFromDevice;
            scaleX = m.M11;
            scaleY = m.M22;
        }
        else
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            scaleX = 1.0 / dpi.DpiScaleX;
            scaleY = 1.0 / dpi.DpiScaleY;
        }

        return (mon.Left * scaleX, mon.Top * scaleY, mon.Width * scaleX, mon.Height * scaleY);
    }
}
