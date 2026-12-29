using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Lacr;

internal static partial class WindowBounds
{
    private const int StyleIndex = -16, Caption = 0x00c00000, ThickFrame = 0x00040000,
        SystemMenu = 0x00080000, MaxBox = 0x00010000, MinBox = 0x00020000;
    private const int FrameStyle = Caption | ThickFrame | MinBox | MaxBox;
    private const uint WmSysCommand = 0x0112, ScRestore = 0xf120, ScMaximize = 0xf030, ScMinimize = 0xf020;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetStyle(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetStyle(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostCommand(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    // WS_SYSMENU would paint a second set of buttons. Preserve the normal
    // keyboard shortcuts even without that style.
    private static IntPtr ShortcutHook(IntPtr hwnd, int msg, IntPtr key, IntPtr flags, ref bool handled)
    {
        if (msg != 0x104 || (flags.ToInt64() & 0x20000000) == 0) return IntPtr.Zero;
        if (key != (IntPtr)0x73 && key != (IntPtr)0x20) return IntPtr.Zero;
        handled = true;
        if ((flags.ToInt64() & 0x40000000) != 0) return IntPtr.Zero;
        if (key == (IntPtr)0x73)
            PostCommand(hwnd, WmSysCommand, (IntPtr)0xf060, IntPtr.Zero);
        else if (HwndSource.FromHwnd(hwnd)?.RootVisual is Window window)
            SystemCommands.ShowSystemMenu(window, window.PointToScreen(new Point(8, 32)));
        return IntPtr.Zero;
    }

    // Use the compositor for transitions. Keep the native caption and sizing
    // styles, but hide the extra set of caption buttons under the Mica surface.
    internal static void UseNativeTransitions(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(ShortcutHook);
        int style = GetStyle(hwnd, StyleIndex);
        int next = (style | FrameStyle) & ~SystemMenu;
        if (style == 0 || style == next) return;
        if (SetStyle(hwnd, StyleIndex, next) == 0) return;
        // SWP_FRAMECHANGED, no move, size, z-order or activation change.
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x37);
    }

    internal static void ToggleMaximized(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        SendMessage(hwnd, WmSysCommand, (IntPtr)(IsZoomed(hwnd) ? ScRestore : ScMaximize), IntPtr.Zero);
    }

    internal static void Minimize(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        SendMessage(hwnd, WmSysCommand, (IntPtr)ScMinimize, IntPtr.Zero);
    }
}
