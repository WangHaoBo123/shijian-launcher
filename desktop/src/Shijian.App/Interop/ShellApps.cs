using System.Runtime.InteropServices;

namespace Shijian.App.Interop;

internal static class ShellApps
{
    internal const string Prefix = @"shell:AppsFolder\";

    [DllImport("Shijian.Shell.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int LaunchFromDesktop(string path);

    internal static bool TryLaunchShortcut(string path)
    {
        try { return LaunchFromDesktop(path) >= 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    // Asking the Shell for parsing names keeps the same IDs Windows uses to launch
    // apps, including packaged apps with no .lnk in the Start menu.
    internal static IEnumerable<(string Title, string Target)> Enumerate()
    {
        var itemId = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, in itemId, out var folder) < 0)
            yield break;
        try
        {
            var handler = new Guid("94F60519-2850-4924-AA5A-D15E84868039");
            var enumId = typeof(IEnumShellItems).GUID;
            if (folder.BindToHandler(IntPtr.Zero, in handler, in enumId, out var items) < 0) yield break;
            try
            {
                while (items.Next(1, out var item, out _) == 0)
                {
                    try
                    {
                        const uint parentRelativeParsing = 0x80018001;
                        if (item.GetDisplayName(0, out var title) >= 0 &&
                            item.GetDisplayName(parentRelativeParsing, out var target) >= 0 &&
                            !string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(target))
                            yield return (title, target);
                    }
                    finally { Marshal.ReleaseComObject(item); }
                }
            }
            finally { Marshal.ReleaseComObject(items); }
        }
        finally { Marshal.ReleaseComObject(folder); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr context, in Guid handler, in Guid iid, out IEnumShellItems items);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem item, out uint fetched);
    }
}
