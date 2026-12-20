using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace LensOffload.App;

/// <summary>
/// Zero-WinForms dual-monitor placement helper using Win32 EnumDisplayMonitors / GetMonitorInfoW / SetWindowPos / ShowWindow.
/// Guarantees true Monitor-1 (Primary / \\.\DISPLAY1) fullscreen maximization across any resolution and DPI scaling.
/// </summary>
internal static class MonitorHelper
{
    private const uint MONITORINFOF_PRIMARY = 0x00000001;
    private const int SW_MAXIMIZE = 3;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public sealed record MonitorBounds(
        int WorkLeft, int WorkTop, int WorkWidth, int WorkHeight,
        int FullLeft, int FullTop, int FullWidth, int FullHeight,
        bool IsPrimary, string DeviceName);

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
                    info.rcMonitor.Left,
                    info.rcMonitor.Top,
                    info.rcMonitor.Right - info.rcMonitor.Left,
                    info.rcMonitor.Bottom - info.rcMonitor.Top,
                    (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                    info.szDevice ?? string.Empty));
            }
            return true;
        }, IntPtr.Zero);

        if (list.Count == 0)
        {
            int w = (int)SystemParameters.PrimaryScreenWidth;
            int h = (int)SystemParameters.PrimaryScreenHeight;
            list.Add(new MonitorBounds(0, 0, w, h, 0, 0, w, h, true, "DISPLAY1"));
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

    /// <summary>
    /// Attaches hooks so the window opens cleanly maximized/fullscreen on Monitor 1 matching its exact resolution & DPI.
    /// Works reliably for both ShowDialog() (ModePromptWindow) and Show() (MainWindow).
    /// </summary>
    public static void AttachFullscreenOnMonitor1(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;

        window.SourceInitialized += (_, _) =>
        {
            PlaceWindowOnMonitor1(window);
        };

        window.Loaded += (_, _) =>
        {
            ApplyFullscreenMaximize(window);
            // Re-affirm after WPF first layout/activation pass (guards against ShowDialog / dual-monitor DPI reset)
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (window.IsVisible && window.WindowState != WindowState.Maximized)
                {
                    ApplyFullscreenMaximize(window);
                }
            });
        };
    }

    private static void PlaceWindowOnMonitor1(Window window)
    {
        var mon = GetMonitor1();
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            // Move physical HWND strictly inside Monitor 1 working area so Windows associates it with Monitor 1
            int w = Math.Max(900, mon.WorkWidth);
            int h = Math.Max(620, mon.WorkHeight);
            SetWindowPos(hwnd, IntPtr.Zero, mon.WorkLeft, mon.WorkTop, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
        }
        else
        {
            var (left, top, width, height) = ToDips(window, mon);
            window.Left = left;
            window.Top = top;
            window.Width = width;
            window.Height = height;
        }
    }

    private static void ApplyFullscreenMaximize(Window window)
    {
        var mon = GetMonitor1();
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetWindowPos(hwnd, IntPtr.Zero, mon.WorkLeft, mon.WorkTop, mon.WorkWidth, mon.WorkHeight, SWP_NOZORDER | SWP_SHOWWINDOW);
            ShowWindow(hwnd, SW_MAXIMIZE);
        }
        window.WindowState = WindowState.Maximized;
    }

    public static string GetMonitor1ResolutionLabel()
    {
        var mon = GetMonitor1();
        int count = GetAllMonitors().Count;
        return count > 1
            ? $"双屏优化 · 1号屏全屏 ({mon.FullWidth}×{mon.FullHeight})"
            : $"1号屏全屏 ({mon.FullWidth}×{mon.FullHeight})";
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

        return (mon.WorkLeft * scaleX, mon.WorkTop * scaleY, mon.WorkWidth * scaleX, mon.WorkHeight * scaleY);
    }
}
