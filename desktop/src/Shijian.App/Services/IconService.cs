using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shijian.App.Interop;

namespace Shijian.App.Services;

/// <summary>
/// Shell icons through IShellItemImageFactory, cached per path and requested size.
/// Falls back to SHGetFileInfo for items the shell cannot render as an image. Loading
/// happens on one STA thread so the UI thread never waits on the shell.
/// </summary>
internal sealed class IconService
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const uint ShgfiPidl = 0x000000008;
    private const int IconSize = 64;
    private const int MaxCacheEntries = 96;

    private readonly Dictionary<string, LinkedListNode<(string Key, ImageSource Icon)>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, ImageSource Icon)> _recent = new();
    private readonly Dictionary<string, TaskCompletionSource<ImageSource>> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(string Key, string Path, int Size, TaskCompletionSource<ImageSource> Completion)> _queue = new();
    private readonly object _gate = new();
    private Thread? _worker;

    /// <summary>The icon if it has already been loaded, without touching the shell.</summary>
    public ImageSource? Peek(string path, int size = IconSize)
    {
        if (string.IsNullOrEmpty(path)) return Placeholder;

        lock (_gate)
        {
            return Touch(Key(path, size));
        }
    }

    private static string Key(string path, int size) => $"{size}:{path}";

    private ImageSource? Touch(string key)
    {
        if (!_cache.TryGetValue(key, out var entry)) return null;
        _recent.Remove(entry);
        _recent.AddLast(entry);
        return entry.Value.Icon;
    }

    /// <summary>Neutral glyph shown until the real icon arrives.</summary>
    public static ImageSource Fallback => Placeholder;

    /// <summary>Queues a shell lookup on the icon thread; repeated requests share one load.</summary>
    public Task<ImageSource> GetAsync(string path, int size = IconSize)
    {
        if (string.IsNullOrEmpty(path)) return Task.FromResult<ImageSource>(Placeholder);

        lock (_gate)
        {
            var key = Key(path, size);
            if (Touch(key) is { } cached)
            {
                return Task.FromResult(cached);
            }

            if (_pending.TryGetValue(key, out var running)) return running.Task;

            var completion = new TaskCompletionSource<ImageSource>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[key] = completion;
            _queue.Enqueue((key, path, size, completion));
            EnsureWorker();
            // The worker parks in Monitor.Wait once the queue drains; without a pulse the
            // next icon request (search results, reload after a cache clear) never loads.
            Monitor.Pulse(_gate);
            return completion.Task;
        }
    }

    /// <summary>Drops decoded icons; the launcher reloads them lazily on the next open.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _cache.Clear();
            _recent.Clear();
            _pending.Clear();
            while (_queue.TryDequeue(out var work)) work.Completion.TrySetResult(Placeholder);
        }
    }

    public void CancelQueuedExcept(IReadOnlySet<string> paths)
    {
        lock (_gate)
        {
            for (var count = _queue.Count; count > 0; count--)
            {
                var work = _queue.Dequeue();
                if (paths.Contains(work.Path))
                {
                    _queue.Enqueue(work);
                    continue;
                }

                _pending.Remove(work.Key);
                work.Completion.TrySetCanceled();
            }
        }
    }

    private void EnsureWorker()
    {
        if (_worker is not null) return;

        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "Shijian icons"
        };
        _worker.SetApartmentState(ApartmentState.STA);
        _worker.Start();
    }

    private void WorkerLoop()
    {
        while (true)
        {
            (string Key, string Path, int Size, TaskCompletionSource<ImageSource> Completion) work;

            lock (_gate)
            {
                while (_queue.Count == 0) Monitor.Wait(_gate);
                work = _queue.Dequeue();
            }

            ImageSource icon;
            try
            {
                icon = (ImageSource?)IconDiskCache.Get(work.Path, work.Size, Load) ?? Placeholder;
            }
            catch
            {
                icon = Placeholder;
            }

            lock (_gate)
            {
                // Clear may have invalidated this lookup and queued the same path again.
                if (_pending.TryGetValue(work.Key, out var pending) && pending == work.Completion)
                {
                    _pending.Remove(work.Key);
                    if (_recent.Count == MaxCacheEntries)
                    {
                        _cache.Remove(_recent.First!.Value.Key);
                        _recent.RemoveFirst();
                    }
                    _cache[work.Key] = _recent.AddLast((work.Key, icon));
                }
            }

            work.Completion.TrySetResult(icon);
        }
    }

    /// <summary>
    /// Neutral glyph for entries the shell cannot render (a few UWP apps expose neither a
    /// usable shell icon nor a manifest logo). Drawn once and frozen.
    /// </summary>
    private static readonly ImageSource Placeholder = CreatePlaceholder();

    private static ImageSource CreatePlaceholder()
    {
        var ink = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xA2));
        ink.Freeze();
        var pen = new Pen(ink, 2.5);
        pen.Freeze();

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(null, pen, new RectangleGeometry(new Rect(9, 9, 46, 46), 9, 9)));
        group.Children.Add(new GeometryDrawing(null, pen, new RectangleGeometry(new Rect(9, 30, 46, 0.1))));
        group.Children.Add(new GeometryDrawing(ink, null, new RectangleGeometry(new Rect(17, 17, 8, 6), 1.5, 1.5)));

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static BitmapSource? Load(string path, int pixels)
    {
        if (!path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Path.IsPathRooted(path) && path.Contains('!') && !File.Exists(path))
                path = ShellApps.Prefix + path;
            else if (!File.Exists(path) && !Directory.Exists(path))
                return LoadWithShellIcon(path);
        }

        // The image factory accepts both filesystem paths and Shell parsing names.
        // SHGetFileInfo's string overload only accepts filesystem paths.
        var factory = TryCreateFactory(path);
        if (factory is not null)
        {
            try
            {
                var size = new NativeSize { Width = pixels, Height = pixels };
                var hr = factory.GetImage(size, ImageFlags.IconOnly, out var bitmap);
                if (hr == 0 && bitmap != IntPtr.Zero)
                {
                    try
                    {
                        var source = Imaging.CreateBitmapSourceFromHBitmap(
                            bitmap,
                            IntPtr.Zero,
                            Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions());
                        source.Freeze();
                        return source;
                    }
                    finally
                    {
                        DeleteObject(bitmap);
                    }
                }
            }
            catch
            {
                // Fall through to the classic icon path.
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
        }

        if (path.StartsWith(ShellApps.Prefix, StringComparison.OrdinalIgnoreCase))
        {
            var logo = LoadUwpIcon(path[ShellApps.Prefix.Length..], pixels);
            if (logo is not null) return logo;
        }
        return LoadWithShellIcon(path);
    }

    /// <summary>UWP entries carry an AppUserModelId; their icon lives in the package.</summary>
    private static BitmapSource? LoadUwpIcon(string appUserModelId, int pixels)
    {
        try
        {
            var parts = appUserModelId.Split('!', 2);
            if (parts.Length != 2) return null;

            var manager = new Windows.Management.Deployment.PackageManager();
            var package = manager.FindPackagesForUser("", parts[0]).FirstOrDefault();
            if (package is null) return null;

            var manifestPath = Path.Combine(package.InstalledLocation.Path, "AppxManifest.xml");
            if (!File.Exists(manifestPath)) return null;

            var document = System.Xml.Linq.XDocument.Load(manifestPath);
            var ns = document.Root?.GetDefaultNamespace() ?? System.Xml.Linq.XNamespace.None;
            var applications = document.Descendants(ns + "Application").ToList();
            var application = applications.FirstOrDefault(item => (string?)item.Attribute("Id") == parts[1])
                              ?? applications.FirstOrDefault();
            var visuals = application?.Elements().FirstOrDefault(element => element.Name.LocalName == "VisualElements");
            if (visuals is null) return null;

            var logo = (string?)visuals.Attribute("Square44x44Logo")
                       ?? (string?)visuals.Attribute("Logo")
                       ?? (string?)visuals.Attribute("Square150x150Logo");
            if (string.IsNullOrEmpty(logo)) return null;

            var logoPath = ResolveLogo(package.InstalledLocation.Path, logo);
            if (logoPath is null) return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = pixels;
            image.UriSource = new Uri(logoPath);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveLogo(string installLocation, string relative)
    {
        var exact = Path.Combine(installLocation, relative.Replace('/', '\\'));
        if (File.Exists(exact)) return exact;

        var directory = Path.GetDirectoryName(exact);
        if (directory is null || !Directory.Exists(directory)) return null;

        var baseName = Path.GetFileNameWithoutExtension(exact);
        var extension = Path.GetExtension(exact);
        var candidates = Directory.GetFiles(directory, $"{baseName}*{extension}");
        if (candidates.Length == 0) return null;

        // Prefer the largest raster the manifest's asset family offers.
        return candidates
            .OrderByDescending(name => name.Contains("targetsize-", StringComparison.OrdinalIgnoreCase) ? 2 : 1)
            .ThenByDescending(name => name.Contains("scale-200", StringComparison.OrdinalIgnoreCase) ? 2 : 1)
            .ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
            .First();
    }

    private static IShellItemImageFactory? TryCreateFactory(string path)
    {
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory);
            return factory;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? LoadWithShellIcon(string path)
    {
        var info = new ShFileInfo();
        var size = (uint)Marshal.SizeOf<ShFileInfo>();
        var flags = ShgfiIcon | ShgfiLargeIcon;
        IntPtr result;
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            if (SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _) < 0) return null;
            try { result = SHGetFileInfo(pidl, 0, ref info, size, flags | ShgfiPidl); }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        else
        {
            result = SHGetFileInfo(path, 0, ref info, size, flags);
        }
        if (result == IntPtr.Zero || info.Icon == IntPtr.Zero) return null;

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                info.Icon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            DestroyIcon(info.Icon);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
    }

    [Flags]
    private enum ImageFlags
    {
        IconOnly = 0x4
    }

    [ComImport]
    [Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, ImageFlags flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        string path,
        IntPtr bindContext,
        ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref ShFileInfo info, uint size, uint flags);

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", ExactSpelling = true)]
    private static extern IntPtr SHGetFileInfo(IntPtr pidl, uint attributes, ref ShFileInfo info, uint size, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint mask, out uint attributes);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}




