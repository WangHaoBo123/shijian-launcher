using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shijian.App.Glass;
using Shijian.App.Interop;
using Shijian.App.Services;

namespace Shijian.App;

public partial class MainWindow
{
    private static readonly bool NoGlass = Environment.GetEnvironmentVariable("SHIJIAN_NO_GLASS") == "1";

    private D3DGlass? _glass;
    private CompositionGlass? _composition;
    private bool _useComposition = Environment.GetEnvironmentVariable("SHIJIAN_COMPOSITION") != "0"
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SHIJIAN_GLASS_DUMP"));
    private WriteableBitmap? _backdrop;
    private DispatcherTimer? _trimTimer;
    private DispatcherTimer? _releaseTimer;
    private bool _glassRunning;
    private bool _glassUnavailable;

    // Only the newest captured frame matters; intermediate ones are dropped while the UI
    // thread is busy instead of queueing one dispatcher job per frame.
    private readonly object _frameGate = new();
    private GlassFrame? _latestFrame;
    private GlassFrame? _spareFrame;

    private sealed record GlassFrame(byte[] Pixels, int Width, int Height);

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) StartGlass();
        else
        {
            CancelSearch();
            _noticeTimer?.Stop();
            if (_rows.Count > 0) _rows.Clear();
            _icons.CancelQueuedExcept(EmptyPaths);
            StopGlass();
        }
    }

    private DispatcherTimer? _diagTimer;

    private void StartDiagnostics()
    {
        if (Environment.GetEnvironmentVariable("SHIJIAN_DIAG") != "1") return;

        var lastFrames = 0L;
        _diagTimer = new DispatcherTimer(
            TimeSpan.FromSeconds(5),
            DispatcherPriority.Background,
            (_, _) =>
            {
                using var process = System.Diagnostics.Process.GetCurrentProcess();
                process.Refresh();
                var frames = _glass?.ProcessedFrames ?? 0;
                Log.Write(
                    $"diag: gc={GC.GetTotalMemory(false) / 1048576.0:F1}MB " +
                    $"private={process.PrivateMemorySize64 / 1048576.0:F1}MB " +
                    $"ws={process.WorkingSet64 / 1048576.0:F1}MB " +
                    $"frames={frames - lastFrames} " +
                    $"gen0={GC.CollectionCount(0)} gen2={GC.CollectionCount(2)}");
                lastFrames = frames;
            },
            Dispatcher);
        _diagTimer.Start();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ButtonState != System.Windows.Input.MouseButtonState.Pressed) return;

        if (_glass is not null) _glass.HighRate = true;
        try
        {
            DragMove();
        }
        finally
        {
            if (_glass is not null) _glass.HighRate = false;
            _glass?.InvalidateRegion();
        }
    }

    /// <summary>
    /// The D3D device and the capture session cost about 50 MB while they exist, so they
    /// are created on the first summon and released again once the panel has stayed hidden.
    /// </summary>
    private D3DGlass? EnsureGlass()
    {
        if (_glass is not null) return _glass;
        if (_glassUnavailable || NoGlass || !_settings.Glass) return null;

        try
        {
            _glass = new D3DGlass();
            _glass.FrameReady += OnGlassFrame;
            return _glass;
        }
        catch (Exception exception)
        {
            _glassUnavailable = true;
            Log.Write($"wgc: init failed: {exception.Message}");
            return null;
        }
    }

    private void StartGlass()
    {
        _trimTimer?.Stop();
        _releaseTimer?.Stop();
        if (_glassRunning || !_settings.Glass || NoGlass) return;

        if (_useComposition)
        {
            try
            {
                _composition ??= new CompositionGlass(_handle);
                _composition.Show();
                _glassRunning = true;
                return;
            }
            catch (Exception e)
            {
                Log.Write($"composition: {e}");
                _useComposition = false;
                _composition?.Dispose();
                _composition = null;
            }
        }

        var glass = EnsureGlass();
        if (glass is null) return;
        if (_handle == IntPtr.Zero) _handle = new WindowInteropHelper(this).Handle;

        // The capture must not see our own window, otherwise the glass mirrors itself.
        NativeMethods.SetWindowDisplayAffinity(_handle, NativeMethods.WdaExcludeFromCapture);
        _glassRunning = glass.Start(_handle);
        if (!_glassRunning)
        {
            NativeMethods.SetWindowDisplayAffinity(_handle, 0);
            Log.Write("wgc: glass unavailable, keeping the solid background.");
        }
    }

    private void StopGlass()
    {
        _composition?.Hide();
        _glass?.Stop();
        lock (_frameGate) _latestFrame = null;
        if (_glassRunning)
        {
            _glassRunning = false;
            if (_glass is not null) NativeMethods.SetWindowDisplayAffinity(_handle, 0);
        }

        ScheduleTrim();
        ScheduleGlassRelease();
    }

    private void ReleaseGlassDevice()
    {
        _releaseTimer?.Stop();
        _glassRunning = false;
        lock (_frameGate)
        {
            _latestFrame = null;
            _spareFrame = null;
        }

        _composition?.Dispose();
        _composition = null;
        if (_glass is null) return;

        _glass.FrameReady -= OnGlassFrame;
        _glass.Dispose();
        _glass = null;
        Log.Write("glass: device released");
    }

    private void ScheduleGlassRelease()
    {
        _releaseTimer ??= new DispatcherTimer(
            TimeSpan.FromSeconds(30),
            DispatcherPriority.Background,
            (_, _) =>
            {
                _releaseTimer!.Stop();
                if (IsVisible) return;
                if (((App)Application.Current).Resident is { } resident)
                {
                    if (resident.CanRetire()) Close();
                    else ScheduleGlassRelease();
                    return;
                }
                ReleaseGlassDevice();
                ReleaseCaches();
                CollectUnderMemoryPressure();
                ScheduleTrim();
            },
            Dispatcher);

        _releaseTimer.Stop();
        _releaseTimer.Start();
    }

    private void ReleaseCaches()
    {
        // Bitmaps and cached search results are the parts that can actually be handed
        // back while the panel is away; the index itself is cheap and stays.
        _dragSource = null;
        _icons.Clear();
        _everything.ClearCache();
        _pinnedRows.Clear();
        _rows.Clear();
        _backdrop = null;
        Backdrop.Source = null;
        Log.Write("memory: caches released");
    }

    /// <summary>
    /// Five seconds after the panel goes away, hand the pages back to Windows. The next
    /// open faults them in again, which is why it waits instead of trimming at once.
    /// </summary>
    private void ScheduleTrim()
    {
        _trimTimer ??= new DispatcherTimer(
            TimeSpan.FromSeconds(5),
            DispatcherPriority.Background,
            (_, _) =>
            {
                _trimTimer!.Stop();
                if (IsVisible) return;
                NativeMethods.TrimWorkingSet();
                Log.Write("memory: working set trimmed");
            },
            Dispatcher);

        _trimTimer.Stop();
        _trimTimer.Start();
    }

    private static void CollectUnderMemoryPressure()
    {
        if (NativeMethods.IsUnderMemoryPressure())
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
        }
    }

    private void OnGlassFrame(IntPtr source, int pitch, int width, int height)
    {
        lock (_frameGate)
        {
            var queueRender = _latestFrame is null;
            var frame = _latestFrame;
            if (frame is null)
            {
                frame = _spareFrame;
                _spareFrame = null;
            }
            var stride = checked(width * 4);
            if (frame is null || frame.Width != width || frame.Height != height)
                frame = new GlassFrame(new byte[checked(stride * height)], width, height);

            for (var y = 0; y < height; y++)
                Marshal.Copy(IntPtr.Add(source, y * pitch), frame.Pixels, y * stride, stride);

            _latestFrame = frame;
            if (queueRender) Dispatcher.BeginInvoke(DispatcherPriority.Render, ApplyLatestFrame);
        }
    }

    private void ApplyLatestFrame()
    {
        GlassFrame? frame;
        lock (_frameGate)
        {
            frame = _latestFrame;
            _latestFrame = null;
        }
        if (frame is null) return;

        try
        {
            DrawFrame(frame);
        }
        finally
        {
            lock (_frameGate) _spareFrame = frame;
        }
    }

    private void DrawFrame(GlassFrame frame)
    {
        var dump = Environment.GetEnvironmentVariable("SHIJIAN_GLASS_DUMP");
        if (!string.IsNullOrEmpty(dump))
        {
            try
            {
                BmpWriter.Write(dump, frame.Pixels, frame.Width, frame.Height);
            }
            catch
            {
                // Diagnostic only.
            }
        }

        if (_backdrop is null || _backdrop.PixelWidth != frame.Width || _backdrop.PixelHeight != frame.Height)
        {
            _backdrop = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null);
        }
        if (Backdrop.Source != _backdrop) Backdrop.Source = _backdrop;

        _backdrop.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Pixels, frame.Width * 4, 0);
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelSearch();
        _everything.Dispose();
        StopGlass();
        _trimTimer?.Stop();
        _releaseTimer?.Stop();
        ReleaseGlassDevice();
        base.OnClosed(e);
    }
}
