using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using Shijian.App.Interop;
using Windows.System;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace Shijian.App.Glass;

// Composition visuals on the WPF HWND cover its controls, even with isTopmost=false.
// Give the brush its own non-activating window immediately below the panel.
internal sealed class CompositionGlass : IDisposable
{
    private const int UseHostBackdrop = 17;
    private static DispatcherQueueController? _queue;
    private readonly nint _hwnd;
    private readonly nint _background;
    private bool _shown;
    private readonly Compositor _compositor;
    private readonly DesktopWindowTarget _target;
    private readonly SpriteVisual _visual;
    private readonly CompositionBackdropBrush _brush;

    public CompositionGlass(nint hwnd)
    {
        _hwnd = hwnd;
        if (DispatcherQueue.GetForCurrentThread() is null)
        {
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new() { Size = 12, Thread = 2 }, out var ptr));
            try { _queue = MarshalInterface<DispatcherQueueController>.FromAbi(ptr); }
            finally { Marshal.Release(ptr); }
        }
        const int toolNoActivate = 0x08000080, noRedirection = 0x00200000, topmost = 8;
        _background = CreateWindowEx(toolNoActivate | noRedirection | topmost, "Static", null,
            0x80000000, 0, 0, 0, 0, 0, 0, 0, 0);
        if (_background == 0) throw new System.ComponentModel.Win32Exception();
        try
        {
            var enabled = 1;
            Marshal.ThrowExceptionForHR(NativeMethods.DwmSetWindowAttribute(_background, UseHostBackdrop, ref enabled, sizeof(int)));
            var corner = NativeMethods.DwmWindowCornerRound;
            NativeMethods.DwmSetWindowAttribute(_background, NativeMethods.DwmwaWindowCornerPreference, ref corner, sizeof(int));
            _compositor = new Compositor();
            _compositor.As<IDesktopInterop>().CreateDesktopWindowTarget(_background, false, out var raw);
            try { _target = MarshalInterface<DesktopWindowTarget>.FromAbi(raw); }
            finally { Marshal.Release(raw); }
            _brush = _compositor.CreateHostBackdropBrush();
            _visual = _compositor.CreateSpriteVisual();
            _visual.RelativeSizeAdjustment = Vector2.One;
            _visual.Brush = _brush;
            var margins = new Margins { Left = -1 };
            Marshal.ThrowExceptionForHR(DwmExtendFrameIntoClientArea(hwnd, ref margins));
            HwndSource.FromHwnd(hwnd)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
        }
        catch
        {
            _visual?.Dispose();
            _brush?.Dispose();
            _target?.Dispose();
            _compositor?.Dispose();
            DestroyWindow(_background);
            throw;
        }
    }

    public void Follow()
    {
        if (!_shown) return;
        NativeMethods.GetWindowRect(_hwnd, out var rect);
        SetWindowPos(_background, _hwnd, rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, 0x50);
    }

    public void Show()
    {
        _target.Root = _visual;
        _shown = true;
        Follow();
    }

    public void Hide()
    {
        if (!_shown) return;
        _shown = false;
        ShowWindow(_background, 0);
        _target.Root = null;
    }

    public void Dispose()
    {
        Hide();
        _visual.Dispose();
        _brush.Dispose();
        _target.Dispose();
        _compositor.Dispose();
        DestroyWindow(_background);
        var margins = new Margins();
        DwmExtendFrameIntoClientArea(_hwnd, ref margins);
        if (HwndSource.FromHwnd(_hwnd)?.CompositionTarget is { } target) target.BackgroundColor = Colors.Black;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Options { public int Size, Thread, Apartment; }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(Options options, out nint controller);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(int exStyle, string name, string? title, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, int flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins margins);

    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopInterop
    {
        void CreateDesktopWindowTarget(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost, out nint result);
    }
}
