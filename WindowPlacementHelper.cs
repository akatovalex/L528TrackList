using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace L528TrackList;

public static class WindowPlacementHelper
{
    private const uint MonitorDefaultToNull = 0x00000000;
    private const uint MonitorDefaultToPrimary = 0x00000001;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    public static void RestorePosition(Window window, AppSettings settings)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        var dpi = VisualTreeHelper.GetDpi(window);
        int defaultWidthPx = Math.Max(440, (int)Math.Round(window.Width * dpi.DpiScaleX));
        int defaultHeightPx = Math.Max(360, (int)Math.Round(window.Height * dpi.DpiScaleY));

        if (settings.WindowLeftPx is int left &&
            settings.WindowTopPx is int top &&
            settings.WindowWidthPx is int width &&
            settings.WindowHeightPx is int height &&
            width >= 380 && height >= 280)
        {
            var centerPt = new POINT { X = left + width / 2, Y = top + Math.Min(height / 2, 40) };
            var hMon = MonitorFromPoint(centerPt, MonitorDefaultToNull);
            if (hMon != IntPtr.Zero)
            {
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfoW(hMon, ref mi))
                {
                    var work = mi.rcWork;
                    int clampedW = Math.Min(width, work.Width);
                    int clampedH = Math.Min(height, work.Height);
                    int clampedX = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - clampedW));
                    int clampedY = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - clampedH));

                    SetWindowPos(hwnd, IntPtr.Zero, clampedX, clampedY, clampedW, clampedH, SwpNoZOrder | SwpNoActivate);
                    return;
                }
            }
        }

        CenterOnPrimaryMonitor(hwnd, defaultWidthPx, defaultHeightPx);
    }

    public static void SavePosition(Window window, AppSettings settings)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || window.WindowState != WindowState.Normal)
            return;

        if (GetWindowRect(hwnd, out var rect) && rect.Width >= 380 && rect.Height >= 280)
        {
            settings.WindowLeftPx = rect.Left;
            settings.WindowTopPx = rect.Top;
            settings.WindowWidthPx = rect.Width;
            settings.WindowHeightPx = rect.Height;
        }
    }

    public static void FitHeightToContent(Window window, double desiredHeightDip)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || window.WindowState != WindowState.Normal)
            return;

        if (!GetWindowRect(hwnd, out var rect))
            return;

        var hMon = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMon == IntPtr.Zero || !GetMonitorInfoW(hMon, ref mi))
            return;

        var dpi = VisualTreeHelper.GetDpi(window);
        int minHeightPx = (int)Math.Round(window.MinHeight * dpi.DpiScaleY);
        int desiredPx = (int)Math.Round(desiredHeightDip * dpi.DpiScaleY);

        var work = mi.rcWork;
        int maxHeightPx = Math.Max(minHeightPx, work.Height - 12);
        int targetHeightPx = Math.Clamp(desiredPx, minHeightPx, maxHeightPx);

        int targetTopPx = rect.Top;
        if (targetTopPx + targetHeightPx > work.Bottom)
            targetTopPx = Math.Max(work.Top, work.Bottom - targetHeightPx);

        if (targetTopPx < work.Top)
            targetTopPx = work.Top;

        SetWindowPos(hwnd, IntPtr.Zero, rect.Left, targetTopPx, rect.Width, targetHeightPx, SwpNoZOrder | SwpNoActivate);
    }

    private static void CenterOnPrimaryMonitor(IntPtr hwnd, int widthPx, int heightPx)
    {
        var hMon = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MonitorDefaultToPrimary);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMon == IntPtr.Zero || !GetMonitorInfoW(hMon, ref mi))
            return;

        var work = mi.rcWork;
        int w = Math.Min(widthPx, work.Width);
        int h = Math.Min(heightPx, work.Height);
        int x = work.Left + (work.Width - w) / 2;
        int y = work.Top + (work.Height - h) / 2;
        SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, SwpNoZOrder | SwpNoActivate);
    }
}