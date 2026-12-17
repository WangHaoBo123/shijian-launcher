using System.IO;

namespace Shijian.App.Glass;

/// <summary>Writes a 32-bit top-down BMP; only used by the SHIJIAN_GLASS_DUMP diagnostic.</summary>
internal static class BmpWriter
{
    public static void Write(string path, byte[] bgra, int width, int height)
    {
        var stride = width * 4;
        var size = 54 + stride * height;

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var writer = new BinaryWriter(stream);

        writer.Write((byte)'B');
        writer.Write((byte)'M');
        writer.Write(size);
        writer.Write(0);
        writer.Write(54);

        writer.Write(40);
        writer.Write(width);
        writer.Write(-height);
        writer.Write((short)1);
        writer.Write((short)32);
        writer.Write(0);
        writer.Write(stride * height);
        writer.Write(2835);
        writer.Write(2835);
        writer.Write(0);
        writer.Write(0);

        writer.Write(bgra, 0, stride * height);
    }
}
