using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace Shijian.App.Glass;

/// <summary>
/// Live glass: Windows.Graphics.Capture feeds monitor frames into D3D11, a separable
/// Gaussian runs on the GPU, and only the part of the frame behind the window is read
/// back for WPF. No GDI and no software blur, so the CPU stays close to idle.
/// </summary>
internal sealed class D3DGlass : IDisposable
{
    private const int Divider = 8;

    // Two buffers: one can be copied out while the next is being written.
    private const int BufferCount = 2;

    private static byte[] Shader(string name)
    {
        using var stream = typeof(D3DGlass).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing {name}");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11VertexShader _vertexShader;
    private readonly ID3D11PixelShader _pixelShader;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11RasterizerState _rasterizer;
    private readonly ID3D11Buffer _constants;

    private ID3D11Texture2D? _ping;
    private ID3D11Texture2D? _pong;
    private ID3D11RenderTargetView? _pingRtv;
    private ID3D11RenderTargetView? _pongRtv;
    private ID3D11ShaderResourceView? _pingSrv;
    private ID3D11Texture2D? _staging;

    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private GraphicsCaptureItem? _item;
    private IDirect3DDevice? _captureDevice;
    private SizeInt32 _frameSize;
    private int _textureWidth;
    private int _textureHeight;
    private int _outputWidth;
    private int _outputHeight;
    private int _boxX;
    private int _boxY;
    private IntPtr _hwnd;
    private bool _pendingFrame;
    private readonly object _captureGate = new();
    private volatile bool _regionDirty = true;
    private long _lastProcessedAt;
    private long _processedFrames;
    private bool _disposed;

    /// <summary>Diagnostic: how many frames actually went through the blur.</summary>
    public long ProcessedFrames => Interlocked.Read(ref _processedFrames);

    /// <summary>Raise the capture rate while the window is being dragged.</summary>
    public volatile bool HighRate;

    /// <summary>The crop depends on the window position; call this after a move/resize.</summary>
    public void InvalidateRegion() => _regionDirty = true;

    public D3DGlass()
    {
        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
            out _device,
            out _context).CheckError();

        _vertexShader = _device.CreateVertexShader(Shader("Glass.vs.cso"));
        _pixelShader = _device.CreatePixelShader(Shader("Glass.ps.cso"));

        _sampler = _device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            ComparisonFunc = ComparisonFunction.Never,
            MinLOD = 0,
            MaxLOD = float.MaxValue
        });

        _rasterizer = _device.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            DepthClipEnable = false,
            ScissorEnable = true,
            MultisampleEnable = false,
            AntialiasedLineEnable = false
        });

        _constants = _device.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer, ResourceUsage.Default));
    }

    // The mapped pixels are valid only for the duration of the callback.
    public event Action<IntPtr, int, int, int>? FrameReady;

    public bool Start(IntPtr hwnd)
    {
        try
        {
            var monitor = Interop.NativeMethods.MonitorFromWindow(hwnd, 1);
            if (monitor == IntPtr.Zero) return false;

            _item = CreateItemForMonitor(monitor);
            if (_item is null) return false;

            using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
            _captureDevice = CreateDirect3DDevice(dxgiDevice);
            if (_captureDevice is null) return false;

            _frameSize = _item.Size;
            _hwnd = hwnd;
            _regionDirty = true;
            UpdateOutputRegion(hwnd);
            CreateResources();

            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _captureDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                BufferCount,
                _frameSize);
            Services.Log.Write($"wgc: pool {_frameSize.Width}x{_frameSize.Height}, buffers={BufferCount}");

            _framePool.FrameArrived += OnFrameArrived;
            _session = _framePool.CreateCaptureSession(_item);
            _session.IsCursorCaptureEnabled = false;
            _session.IsBorderRequired = false;
            _session.StartCapture();
            return true;
        }
        catch (Exception exception)
        {
            Services.Log.Write($"wgc: start failed: {exception}");
            Stop();
            return false;
        }
    }

    public void Stop()
    {
        Direct3D11CaptureFramePool? pool;
        lock (_captureGate)
        {
            pool = _framePool;
            _framePool = null;
            _pendingFrame = false;
        }
        try
        {
            if (pool is not null) pool.FrameArrived -= OnFrameArrived;
        }
        catch (Exception exception)
        {
            Services.Log.Write($"wgc: unsubscribe failed: {exception.Message}");
        }

        CloseCaptureResource(_session);
        CloseCaptureResource(pool);
        CloseCaptureResource(_captureDevice);
        _context.ClearState();
        DisposeResources();
        _session = null;
        _item = null;
        _captureDevice = null;
    }

    private static void CloseCaptureResource(IDisposable? resource)
    {
        try
        {
            resource?.Dispose();
        }
        catch (Exception exception)
        {
            Services.Log.Write($"wgc: close failed: {exception.Message}");
        }
    }

    private void UpdateOutputRegion(IntPtr hwnd)
    {
        _textureWidth = Math.Max(32, _frameSize.Width / Divider);
        _textureHeight = Math.Max(32, _frameSize.Height / Divider);

        Interop.NativeMethods.GetWindowRect(hwnd, out var window);
        var monitor = Interop.NativeMethods.MonitorFromWindow(hwnd, 1);
        var info = new Interop.NativeMethods.MonitorInfo { Size = Marshal.SizeOf<Interop.NativeMethods.MonitorInfo>() };
        if (!Interop.NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            _boxX = 0;
            _boxY = 0;
            _outputWidth = _textureWidth;
            _outputHeight = _textureHeight;
            return;
        }

        var scale = (float)_textureWidth / _frameSize.Width;
        _boxX = Math.Max(0, (int)((window.Left - info.Monitor.Left) * scale));
        _boxY = Math.Max(0, (int)((window.Top - info.Monitor.Top) * scale));
        _outputWidth = Math.Min(_textureWidth - _boxX, Math.Max(16, (int)((window.Right - window.Left) * scale)));
        _outputHeight = Math.Min(_textureHeight - _boxY, Math.Max(16, (int)((window.Bottom - window.Top) * scale)));
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        lock (_captureGate)
        {
            if (sender != _framePool || _captureDevice is null) return;
            ProcessFrame(sender);
        }
    }

    private void ProcessFrame(Direct3D11CaptureFramePool sender)
    {
        try
        {
            using var frame = sender.TryGetNextFrame();
            if (frame is null) return;

            // Let the previous copy finish for one frame interval before mapping.
            TryPublishPending();

            // The monitor can deliver 60+ frames per second; 30 is plenty unless the
            // window is being dragged, where a higher rate keeps the glass attached.
            var now = Environment.TickCount64;
            if (now - _lastProcessedAt < (HighRate ? 16 : 33)) return;

            if (frame.ContentSize.Width != _frameSize.Width || frame.ContentSize.Height != _frameSize.Height)
            {
                Services.Log.Write($"wgc: size {_frameSize.Width}x{_frameSize.Height} -> {frame.ContentSize.Width}x{frame.ContentSize.Height}");
                _frameSize = frame.ContentSize;
                _pendingFrame = false;
                UpdateOutputRegion(_hwnd);
                CreateResources();
                sender.Recreate(_captureDevice!, DirectXPixelFormat.B8G8R8A8UIntNormalized, BufferCount, _frameSize);
                return;
            }

            using var texture = GetTexture(frame.Surface);
            if (texture is null) return;

            _lastProcessedAt = now;
            Interlocked.Increment(ref _processedFrames);
            Blur(texture);
        }
        catch (Exception exception)
        {
            Services.Log.Write($"wgc: frame failed: {exception.Message}");
        }
    }

    private void Blur(ID3D11Texture2D source)
    {
        // The crop only changes when the window moves; MainWindow invalidates it.
        if (_regionDirty)
        {
            _regionDirty = false;
            UpdateOutputRegion(_hwnd);
        }
        if (_outputWidth <= 0 || _outputHeight <= 0) return;

        // The frame pool recycles its own textures; a cached view would keep a
        // full-resolution capture texture alive, so the view is made per frame.
        using var sourceView = _device.CreateShaderResourceView(source);

        // A render target must not stay bound as a shader resource, or D3D drops the draw.
        _context.PSSetShaderResource(0, null!);

        _context.OMSetRenderTargets(_pingRtv!);
        _context.UpdateSubresource(new Vector2Step(1.2f / _frameSize.Width, 0), _constants);
        // The vertical pass samples up to 4 * 1.2 texels beyond the crop.
        var top = Math.Max(0, _boxY - 6);
        var bottom = Math.Min(_textureHeight, _boxY + _outputHeight + 6);
        _context.RSSetScissorRect(_boxX, top, _outputWidth, bottom - top);
        Draw(sourceView);

        _context.OMSetRenderTargets(_pongRtv!);
        _context.UpdateSubresource(new Vector2Step(0, 1.2f / _textureHeight), _constants);
        _context.RSSetScissorRect(_boxX, _boxY, _outputWidth, _outputHeight);
        Draw(_pingSrv!);

        EnsureStaging();

        _context.CopySubresourceRegion(_staging!, 0, 0, 0, 0, _pong!, 0, new Box(_boxX, _boxY, 0, _boxX + _outputWidth, _boxY + _outputHeight, 1));
        _context.Flush();

        // The copy is queued for the next frame; see TryPublishPending.
        _pendingFrame = true;
    }

    private void TryPublishPending()
    {
        if (!_pendingFrame || _staging is null) return;

        MappedSubresource box;
        try
        {
            // The copy was queued on the previous frame, so the GPU has had a full
            // interval; a non-blocking map would just throw WAS_STILL_DRAWING at 60 Hz.
            box = _context.Map(_staging, 0u, MapMode.Read);
        }
        catch
        {
            // Device lost or the copy is not ready; try again on the next callback.
            return;
        }

        try
        {
            _pendingFrame = false;
            FrameReady?.Invoke(box.DataPointer, (int)box.RowPitch, _outputWidth, _outputHeight);
        }
        finally
        {
            _context.Unmap(_staging, 0u);
        }
    }

    private void Draw(ID3D11ShaderResourceView source)
    {
        _context.RSSetViewport(new Viewport(0, 0, _textureWidth, _textureHeight, 0, 1));
        _context.RSSetState(_rasterizer);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vertexShader);
        _context.PSSetShader(_pixelShader);
        _context.PSSetShaderResource(0, source);
        _context.PSSetSampler(0, _sampler);
        _context.PSSetConstantBuffer(0, _constants);
        _context.Draw(3, 0);
    }

    private void CreateResources()
    {
        DisposeResources();

        var description = new Texture2DDescription
        {
            Width = (uint)_textureWidth,
            Height = (uint)_textureHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None
        };

        _ping = _device.CreateTexture2D(description);
        _pong = _device.CreateTexture2D(description);
        _pingRtv = _device.CreateRenderTargetView(_ping);
        _pongRtv = _device.CreateRenderTargetView(_pong);
        _pingSrv = _device.CreateShaderResourceView(_ping);

        EnsureStaging();
    }

    private void EnsureStaging()
    {
        var width = Math.Max(16, _outputWidth);
        var height = Math.Max(16, _outputHeight);

        if (_staging is not null &&
            _staging.Description.Width == (uint)width &&
            _staging.Description.Height == (uint)height)
        {
            return;
        }

        _staging?.Dispose();
        _pendingFrame = false;
        _staging = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None
        });
    }

    private void DisposeResources()
    {
        _pingSrv?.Dispose();
        _pingRtv?.Dispose();
        _pongRtv?.Dispose();
        _ping?.Dispose();
        _pong?.Dispose();
        _staging?.Dispose();

        _pingSrv = null;
        _pingRtv = null;
        _pongRtv = null;
        _ping = null;
        _pong = null;
        _staging = null;
    }

    private static ID3D11Texture2D? GetTexture(IDirect3DSurface surface)
    {
        var unknown = surface is IWinRTObject winrt
            ? winrt.NativeObject.GetRef()
            : Marshal.GetIUnknownForObject(surface);

        try
        {
            var accessIid = new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
            var hr = Marshal.QueryInterface(unknown, in accessIid, out var accessPointer);
            if (hr != 0 || accessPointer == IntPtr.Zero) return null;

            try
            {
                var access = (IDirect3DDxgiInterfaceAccess)Marshal.GetObjectForIUnknown(accessPointer);
                var textureIid = typeof(ID3D11Texture2D).GUID;
                var textureHr = access.GetInterface(ref textureIid, out var texturePointer);
                if (textureHr != 0 || texturePointer == IntPtr.Zero)
                {
                    Services.Log.Write($"wgc: GetInterface failed hr=0x{textureHr:X8}");
                    return null;
                }

                return new ID3D11Texture2D(texturePointer);
            }
            finally
            {
                Marshal.Release(accessPointer);
            }
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    private static GraphicsCaptureItem? CreateItemForMonitor(IntPtr monitor)
    {
        var classId = "Windows.Graphics.Capture.GraphicsCaptureItem";
        WindowsCreateString(classId, classId.Length, out var hstring);
        try
        {
            var iid = typeof(IGraphicsCaptureItemInterop).GUID;
            RoGetActivationFactory(hstring, ref iid, out var factory);
            try
            {
                var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factory);
                // IGraphicsCaptureItem: 79C3F95B-31F7-4EC2-A464-632EF5D30760
                var itemIid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
                var hr = interop.CreateForMonitor(monitor, ref itemIid, out var item);
                if (hr != 0 || item == IntPtr.Zero)
                {
                    Services.Log.Write($"wgc: CreateForMonitor hr=0x{hr:X8}");
                    return null;
                }

                try
                {
                    return MarshalInterface<GraphicsCaptureItem>.FromAbi(item);
                }
                finally
                {
                    Marshal.Release(item);
                }
            }
            finally
            {
                Marshal.Release(factory);
            }
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    private static IDirect3DDevice? CreateDirect3DDevice(IDXGIDevice dxgiDevice)
    {
        var result = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var graphicsDevice);
        if (result != 0 || graphicsDevice == IntPtr.Zero) return null;

        try
        {
            return MarshalInterface<IDirect3DDevice>.FromAbi(graphicsDevice);
        }
        finally
        {
            Marshal.Release(graphicsDevice);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Stop();
        _constants.Dispose();
        _rasterizer.Dispose();
        _sampler.Dispose();
        _pixelShader.Dispose();
        _vertexShader.Dispose();
        _context.Dispose();
        _device.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Vector2Step
    {
        public readonly float X;
        public readonly float Y;

        public Vector2Step(float x, float y)
        {
            X = x;
            Y = y;
        }
    }

    [ComImport]
    [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        [PreserveSig]
        int GetInterface(ref Guid iid, out IntPtr result);
    }

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow(IntPtr window, ref Guid iid, out IntPtr result);

        [PreserveSig]
        int CreateForMonitor(IntPtr monitor, ref Guid iid, out IntPtr result);
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
}






