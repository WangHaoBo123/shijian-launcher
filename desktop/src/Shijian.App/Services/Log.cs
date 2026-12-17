using System.IO;

namespace Shijian.App.Services;

internal static class Log
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(SettingsStore.LocalDirectory, "desktop.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes)
                {
                    // One generation is enough: a crash report never needs weeks of history.
                    File.Move(FilePath, FilePath + ".1", overwrite: true);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never break the launcher.
        }
    }
}
