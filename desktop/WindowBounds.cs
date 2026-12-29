using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Lacr;

internal static partial class WindowBounds
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rectangle { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rectangle Bounds, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rectangle rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X, Y; }
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref uint value, uint size);
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameMargins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref FrameMargins margins);

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public ScreenPoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    internal static void RespectWorkArea(Window window)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
        source?.AddHook(WorkAreaHook);
    }

    // WindowStyle.None can maximize the HWND over the taskbar even when the
    // WebView is inset correctly. Windows expects physical, monitor-relative pixels.
    private static IntPtr WorkAreaHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Windows adjusts the outer sizing border after WM_GETMINMAXINFO.
        // Skip that inflation for this resize only. Restore WS_DLGFRAME at
        // WM_NCCALCSIZE, before DWM samples the caption for the animation.
        // Waiting for WM_WINDOWPOSCHANGED skips the maximize animation.
        const int WM_WINDOWPOSCHANGING=0x46, WM_WINDOWPOSCHANGED=0x47, WM_NCCALCSIZE=0x83;
        if (message is WM_WINDOWPOSCHANGING or WM_WINDOWPOSCHANGED or WM_NCCALCSIZE)
        {
            const int dialogFrame = 0x00400000, noSize = 0x0001;
            int style = GetStyle(hwnd, StyleIndex);
            if (message == WM_WINDOWPOSCHANGING && IsZoomed(hwnd) && (style & dialogFrame) != 0 &&
                lParam != IntPtr.Zero && (Marshal.ReadInt32(lParam, 2 * IntPtr.Size + 16) & noSize) == 0)
                SetStyle(hwnd, StyleIndex, style & ~dialogFrame);
            if (message is WM_NCCALCSIZE or WM_WINDOWPOSCHANGED && style != 0 && (style & dialogFrame) == 0)
                SetStyle(hwnd, StyleIndex, style | dialogFrame);
        }
        const int WM_GETMINMAXINFO = 0x0024;
        if (message != WM_GETMINMAXINFO || lParam == IntPtr.Zero) return IntPtr.Zero;
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref monitor)) return IntPtr.Zero;
        var work = monitor.Work;
        if (work.Right <= work.Left || work.Bottom <= work.Top) return IntPtr.Zero;
        var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        info.MaxPosition.X = work.Left - monitor.Bounds.Left;
        info.MaxPosition.Y = work.Top - monitor.Bounds.Top;
        info.MaxSize.X = work.Right - work.Left;
        info.MaxSize.Y = work.Bottom - work.Top;
        // Handling this message pre-empts WPF's own MinWidth/MinHeight handling.
        if (HwndSource.FromHwnd(hwnd)?.RootVisual is Window window)
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            info.MinTrackSize.X = Math.Min(info.MaxSize.X, (int)Math.Ceiling(window.MinWidth * dpi.DpiScaleX));
            info.MinTrackSize.Y = Math.Min(info.MaxSize.Y, (int)Math.Ceiling(window.MinHeight * dpi.DpiScaleY));
        }
        Marshal.StructureToPtr(info, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }

    internal static int ApplySystemFrame(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return 0;
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        uint rounded = 2, systemColor = 0xffffffff;
        DwmSetWindowAttribute(hwnd, 33, ref rounded, sizeof(uint));
        return DwmSetWindowAttribute(hwnd, 34, ref systemColor, sizeof(uint));
    }

    internal static bool CanUseBackdrop => OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)
        && !SystemParameters.HighContrast && !SystemParameters.IsRemoteSession;

    internal static bool ApplyBackdrop(Window window)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))return false;
        IntPtr hwnd=new WindowInteropHelper(window).Handle;
        const uint systemBackdrop = 38, desktopAcrylic = 3;
        uint none = 1;
        if(!CanUseBackdrop || HwndSource.FromHwnd(hwnd)?.CompositionTarget is not { } target)
        {
            DwmSetWindowAttribute(hwnd,systemBackdrop,ref none,sizeof(uint));
            return false;
        }
        // Extend one continuous material across the native frame and client
        // after the caption style is in place. A title-only frame leaves a seam.
        var margins=new FrameMargins { Left=-1,Right=-1,Top=-1,Bottom=-1 };
        uint material=desktopAcrylic;
        if(DwmExtendFrameIntoClientArea(hwnd,ref margins)!=0 ||
           DwmSetWindowAttribute(hwnd,systemBackdrop,ref material,sizeof(uint))!=0)
        {
            DwmSetWindowAttribute(hwnd,systemBackdrop,ref none,sizeof(uint));
            return false;
        }
        target.BackgroundColor=Colors.Transparent;
        return true;
    }

    internal static int EdgeAt(double x, double y, double width, double height)
    {
        if (x < 0 || y < 0 || x >= width || y >= height) return 0;
        bool left = x < 25, right = x > width-25, top = y < 25, bottom = y > height-25;
        if (top && left) return 13;
        if (top && right) return 14;
        if (bottom && left) return 16;
        if (bottom && right) return 17;
        return x < 7 ? 10 : x > width-7 ? 11 : y < 7 ? 12 : y > height-7 ? 15 : 0;
    }

    internal static void ResizeFromMouse(Window window)
    {
        if (window.WindowState != WindowState.Normal || GetAsyncKeyState(1) >= 0) return;
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (!GetCursorPos(out var pt) || !GetWindowRect(hwnd, out var rect)) return;
        var dpi = VisualTreeHelper.GetDpi(window);
        int edge = EdgeAt((pt.X-rect.Left)/dpi.DpiScaleX, (pt.Y-rect.Top)/dpi.DpiScaleY,
            (rect.Right-rect.Left)/dpi.DpiScaleX, (rect.Bottom-rect.Top)/dpi.DpiScaleY);
        if (edge != 0) BeginDrag(hwnd, edge, pt.X, pt.Y);
    }

    internal static void MoveFromMouse(Window window)
    {
        if (window.WindowState == WindowState.Minimized || GetAsyncKeyState(1) >= 0 || !GetCursorPos(out var pt)) return;
        BeginDrag(new WindowInteropHelper(window).Handle, 2, pt.X, pt.Y);
    }

    internal static void BeginDrag(IntPtr hwnd, int hit, int x, int y)
    {
        ReleaseCapture();
        SendMessage(hwnd, 0x00a1, new IntPtr(hit), new IntPtr((x & 0xffff) | (y << 16)));
    }

    internal static Thickness ContentInset(Window window)
    {
        if (window.WindowState != WindowState.Maximized) return new Thickness(0);
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info) || !GetWindowRect(hwnd, out var rect))
            return new Thickness(0);
        var dpi = VisualTreeHelper.GetDpi(window);
        return new Thickness(
            Math.Max(0, info.Work.Left - rect.Left) / dpi.DpiScaleX,
            Math.Max(0, info.Work.Top - rect.Top) / dpi.DpiScaleY,
            Math.Max(0, rect.Right - info.Work.Right) / dpi.DpiScaleX,
            Math.Max(0, rect.Bottom - info.Work.Bottom) / dpi.DpiScaleY);
    }
}
