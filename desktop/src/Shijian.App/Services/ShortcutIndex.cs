using System.IO;
using System.IO.Enumeration;
using Shijian.App.Interop;
using Shijian.App.Models;

namespace Shijian.App.Services;

/// <summary>
/// Combines filesystem shortcuts, Windows apps and virtual system folders off the UI thread.
/// </summary>
internal sealed class ShortcutIndex
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lnk", ".url", ".appref-ms"
    };

    private static readonly HashSet<string> UninstallerNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "unins000.exe", "unins001.exe", "uninstall.exe", "uninstaller.exe"
    };

    private static readonly string[] UninstallerPrefixes =
    {
        "uninstall", "unins", "remove", "卸载", "卸載", "移除"
    };

    public static IReadOnlyList<string> Roots()
    {
        var roots = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Start Menu", "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Microsoft", "Windows", "Start Menu", "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
        };

        var publicDesktop = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
        if (Directory.Exists(publicDesktop)) roots.Add(publicDesktop);

        return roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public IReadOnlyList<LauncherCommand> Scan(IReadOnlyList<string>? folders = null, CancellationToken token = default)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var commands = new List<LauncherCommand>();

        foreach (var root in Roots().Concat(folders ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var custom = folders?.Contains(root, StringComparer.OrdinalIgnoreCase) == true;
            foreach (var (file, kind) in EnumerateEntries(root, custom, token))
            {
                if (!targets.Add(file)) continue;
                var extension = Path.GetExtension(file);
                var title = kind == CommandKind.Folder ? Path.GetFileName(file) : CleanName(file);
                if (string.IsNullOrWhiteSpace(title)) continue;
                if (kind != CommandKind.Folder && IsLikelyUninstaller(file, title)) continue;
                if (kind == CommandKind.Shortcut && !custom) seen.Add(Normalize(title));

                commands.Add(new LauncherCommand
                {
                    Id = CommandIds.Encode(kind, file),
                    Title = title,
                    Subtitle = file,
                    Keywords = new[] { title, Path.GetDirectoryName(file) ?? "", extension.TrimStart('.') },
                    Kind = kind,
                    Target = file
                });
            }
        }

        foreach (var (title, target, alias) in new[]
        {
            ("回收站", "shell:RecycleBinFolder", "Recycle Bin"),
            ("此电脑", "shell:MyComputerFolder", "This PC 我的电脑"),
            ("控制面板", "shell:ControlPanelFolder", "Control Panel"),
            ("网络", "shell:NetworkPlacesFolder", "Network")
        })
        {
            commands.Add(new LauncherCommand
            {
                Id = CommandIds.Encode(CommandKind.System, target),
                Kind = CommandKind.System, Title = title, Target = target,
                Subtitle = "Windows 系统", Keywords = new[] { alias }
            });
        }

        foreach (var (title, target) in ShellApps.Enumerate())
        {
            token.ThrowIfCancellationRequested();
            // A packaged app and a desktop shortcut can share a title but launch different apps.
            if (!target.Contains('!') && seen.Contains(Normalize(title))) continue;
            if (IsUninstallerName(title)) continue;
            commands.Add(new LauncherCommand
            {
                Id = CommandIds.Encode(CommandKind.StartApp, target),
                Kind = CommandKind.StartApp, Title = title, Target = target,
                Subtitle = "Windows 应用", Keywords = new[] { target }
            });
        }

        return commands
            .OrderBy(command => command.Title, StringComparer.Create(
                System.Globalization.CultureInfo.GetCultureInfo("zh-CN"), true))
            .ToArray();
    }

    /// <summary>
    /// Walks the tree one directory at a time so a single protected or vanishing folder
    /// only skips itself instead of failing the whole index.
    /// </summary>
    internal static IEnumerable<(string Path, CommandKind Kind)> EnumerateEntries(
        string root, bool custom, CancellationToken token = default)
    {
        if (!Path.IsPathFullyQualified(root)) yield break;
        var pending = new Stack<string>();
        pending.Push(root);
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            var top = custom && directory == root;
            // Filter names directly in the directory buffer. A large tools tree
            // may contain many thousands of files and only a few shortcuts.
            (string Path, CommandKind Kind)[] entries;
            try
            {
                entries = new FileSystemEnumerable<(string, CommandKind)>(directory,
                    static (ref FileSystemEntry entry) => (entry.ToFullPath(),
                        entry.IsDirectory ? CommandKind.Folder :
                        entry.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                            ? CommandKind.File : CommandKind.Shortcut), options)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) => entry.IsDirectory ||
                        Extensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Path.GetExtension(entry.FileName)) ||
                        (top && entry.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                }.ToArray();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { continue; }

            foreach (var entry in entries)
            {
                if (entry.Kind == CommandKind.Folder)
                {
                    pending.Push(entry.Path);
                    if (!top) continue;
                }
                yield return entry;
            }
        }
    }

    public static string CleanName(string filePath)
    {
        var name = Path.GetFileNameWithoutExtension(filePath);
        return name
            .Replace(" - Shortcut", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" - 快捷方式", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    public static bool IsLikelyUninstaller(string filePath, string title)
    {
        var extension = Path.GetExtension(filePath);
        var fileName = Path.GetFileName(filePath);

        if (UninstallerNames.Contains(fileName)) return true;
        if (!Extensions.Contains(extension) &&
            !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return false;

        var display = (string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(filePath) : title)
            .Trim()
            .ToLowerInvariant();

        return IsUninstallerName(fileName) || IsUninstallerName(display);
    }

    private static bool IsUninstallerName(string name) => UninstallerPrefixes.Any(prefix =>
        name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string title) => title.Replace('\u3000', ' ').Trim();
}

