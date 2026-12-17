using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Shijian.App.Services;

// Direct-mapped disk cache. A collision replaces one slot, never another
// application's icon. Only launcher icons are persisted, not arbitrary searches.
internal static class IconDiskCache
{
    private static readonly string Root = Path.Combine(SettingsStore.LocalDirectory, "icons-v1");

    public static BitmapSource? Get(string target, int pixels, Func<string, int, BitmapSource?> load)
    {
        string? path = null;
        byte[]? key = null;
        try
        {
            var shell = target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
            if (shell || (Path.GetExtension(target).ToLowerInvariant() is ".lnk" or ".exe" or ".url" or ".appref-ms"
                && File.Exists(target)))
            {
                var stamp = shell ? 0 : File.GetLastWriteTimeUtc(target).Ticks;
                key = SHA256.HashData(Encoding.UTF8.GetBytes($"{pixels}:{target.ToUpperInvariant()}"));
                var slot = BitConverter.ToUInt16(key) % 1024;
                path = Path.Combine(Root, $"{slot}.bgra");
                if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(3))
                {
                    using var input = new BinaryReader(File.OpenRead(path));
                    if (input.ReadBytes(key.Length).AsSpan().SequenceEqual(key) && input.ReadInt64() == stamp)
                    {
                        var w = input.ReadInt32();
                        var h = input.ReadInt32();
                        if (w is > 0 and <= 128 && h is > 0 and <= 128)
                        {
                            var data = input.ReadBytes(w * h * 4);
                            if (data.Length == w * h * 4)
                            {
                                var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, data, w * 4);
                                bitmap.Freeze();
                                return bitmap;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }

        var result = load(target, pixels);
        if (path is null || key is null || result is null || result.PixelWidth > 128 || result.PixelHeight > 128) return result;
        try
        {
            var stamp = target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? 0 : File.GetLastWriteTimeUtc(target).Ticks;
            var converted = result.Format == PixelFormats.Pbgra32 ? result
                : new FormatConvertedBitmap(result, PixelFormats.Pbgra32, null, 0);
            var data = new byte[result.PixelWidth * result.PixelHeight * 4];
            converted.CopyPixels(data, result.PixelWidth * 4, 0);
            Directory.CreateDirectory(Root);
            using var output = new BinaryWriter(File.Create(path));
            output.Write(key);
            output.Write(stamp);
            output.Write(result.PixelWidth);
            output.Write(result.PixelHeight);
            output.Write(data);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return result;
    }
}
