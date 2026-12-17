using System.IO;
using Microsoft.Win32;

namespace Shijian.App.Services;

/// <summary>HKCU Run entry, started with --hidden so it does not pop the panel at login.</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Shijian";

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return;

            if (enabled)
            {
                var executable = ResolveExecutable();
                if (string.IsNullOrEmpty(executable)) return;
                key.SetValue(ValueName, $"\"{executable}\" --hidden");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception exception)
        {
            Log.Write($"autostart: failed: {exception.Message}");
        }
    }

    /// <summary>
    /// Prefer the installed copy: enabling autostart from a build folder used to write that
    /// folder into the Run key, so deleting the build broke login startup.
    /// </summary>
    private static string? ResolveExecutable()
    {
        var current = Path.Combine(AppContext.BaseDirectory, "Shijian.exe");
        var installed = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Shijian", "app", "Shijian.exe");

        try
        {
            if (File.Exists(installed) &&
                (string.IsNullOrEmpty(current) ||
                 !string.Equals(Path.GetFullPath(current), Path.GetFullPath(installed), StringComparison.OrdinalIgnoreCase)))
            {
                return installed;
            }
        }
        catch
        {
            // Fall back to whatever process launched us.
        }

        return current;
    }
}
