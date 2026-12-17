using System.Windows;
using Shijian.App.Interop;

namespace Shijian.App.Interop;

internal static class WindowActivation
{
    /// <summary>
    /// A background process cannot activate its own window by calling Show() alone; the
    /// foreground thread owns the input queue. Attach to it briefly, like the Electron
    /// build's windows-focus.cjs does.
    /// </summary>
    public static void Activate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        if (NativeMethods.GetForegroundWindow() == hwnd) return;

        NativeMethods.SetForegroundWindow(hwnd);
        if (NativeMethods.GetForegroundWindow() == hwnd) return;

        var foreground = NativeMethods.GetForegroundWindow();
        var foregroundThread = NativeMethods.GetWindowThreadProcessId(foreground, IntPtr.Zero);
        var currentThread = NativeMethods.GetCurrentThreadId();
        if (foregroundThread == 0 || foregroundThread == currentThread) return;
        if (!NativeMethods.AttachThreadInput(currentThread, foregroundThread, true)) return;

        try
        {
            NativeMethods.SetForegroundWindow(hwnd);
        }
        finally
        {
            NativeMethods.AttachThreadInput(currentThread, foregroundThread, false);
        }
    }

    public static Rect CursorWorkArea()
    {
        NativeMethods.GetCursorPos(out var point);
        var monitor = NativeMethods.MonitorFromPoint(point, 2); // MONITOR_DEFAULTTONEAREST
        var info = new NativeMethods.MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MonitorInfo>() };

        if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            var fallback = SystemParameters.WorkArea;
            return new Rect(fallback.X, fallback.Y, fallback.Width, fallback.Height);
        }

        var work = info.Work;
        return new Rect(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
    }
}
