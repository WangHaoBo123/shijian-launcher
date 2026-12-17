using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Shijian.App.Models;

namespace Shijian.App.Services;

public enum EverythingStatus
{
    Unknown,
    Ok,
    NotInstalled,
    ClientUnavailable
}

/// <summary>Everything (es.exe) file search, same flags and filtering as the Electron build.</summary>
internal sealed class EverythingSearch : IDisposable
{
    internal const int MaxResults = 32;

    private static readonly HashSet<string> ShortcutExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lnk", ".url", ".appref-ms"
    };

    private static readonly string[] NoisyFragments =
    {
        "\\.git\\", "\\node_modules\\", "\\appdata\\local\\packages\\", "\\appdata\\local\\temp\\",
        "\\appdata\\local\\microsoft\\windows\\inetcache\\",
        "\\appdata\\local\\microsoft\\windows\\temporary internet files\\",
        "\\windows\\winsxs\\", "\\windows\\system32\\", "\\windows\\servicing\\",
        "\\program files\\windowsapps\\"
    };

    private ConcurrentDictionary<string, IReadOnlyList<LauncherCommand>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private string? _esPath;
    private readonly SemaphoreSlim _clientGate = new(1);
    private Process? _ownedClient;
    private Timer? _idleTimer;
    private long _releaseAt;
    private const int IdleMilliseconds = 5000;

    /// <summary>Why the last query produced no file results, if it did.</summary>
    public EverythingStatus Status { get; private set; } = EverythingStatus.Unknown;

    public string EsPath => _esPath ??= FindEs();

    public void ClearCache() => Interlocked.Exchange(ref _cache, new(StringComparer.OrdinalIgnoreCase));

    internal static string? AbsolutePath(string query)
    {
        var path = query.Length >= 2 && query[0] == '"' && query[^1] == '"' ? query[1..^1] : query;
        return Path.IsPathFullyQualified(path) && !path.Contains('"') ? path : null;
    }

    public async Task<IReadOnlyList<LauncherCommand>> SearchAsync(string query, CancellationToken cancellationToken = default,
        bool allowEverything = false)
    {
        var normalized = query.Trim();
        if (normalized.Length == 0) return Array.Empty<LauncherCommand>();

        if (AbsolutePath(normalized) is { } path)
        {
            var direct = await Task.Run(() => ResolveExistingPath(path), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (direct is not null)
            {
                Status = EverythingStatus.Ok;
                return new[] { direct };
            }
        }

        if (!allowEverything) return Array.Empty<LauncherCommand>();
        await _clientGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await QueryAsync(normalized, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (_ownedClient is not null) ScheduleRelease();
            _clientGate.Release();
        }
    }

    private async Task<IReadOnlyList<LauncherCommand>> QueryAsync(string normalized, CancellationToken cancellationToken)
    {
        // A refresh can replace the cache while es.exe is running.
        var cache = Volatile.Read(ref _cache);
        if (cache.TryGetValue(normalized, out var cached))
        {
            Status = EverythingStatus.Ok;
            return cached;
        }

        var path = EsPath;
        if (string.IsNullOrEmpty(path))
        {
            Status = EverythingStatus.NotInstalled;
            return Array.Empty<LauncherCommand>();
        }

        var exportPath = Path.Combine(Path.GetTempPath(), $"shijian-{Guid.NewGuid():N}.json");

        try
        {
            var succeeded = await RunAsync(path, exportPath, normalized, cancellationToken).ConfigureAwait(false);
            for (var attempt = 0; !succeeded && attempt < 8; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!EnsureClient()) break;
                await Task.Delay(400, cancellationToken).ConfigureAwait(false);
                succeeded = await RunAsync(path, exportPath, normalized, cancellationToken).ConfigureAwait(false);
            }

            if (!succeeded)
            {
                Status = EverythingStatus.ClientUnavailable;
                return Array.Empty<LauncherCommand>();
            }

            var commands = ParseExport(exportPath);
            Status = EverythingStatus.Ok;
            if (cache.Count >= 16) cache.Clear();
            cache[normalized] = commands;
            return commands;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            Status = EverythingStatus.ClientUnavailable;
            return Array.Empty<LauncherCommand>();
        }
        finally
        {
            try
            {
                File.Delete(exportPath);
            }
            catch
            {
                // Temp file cleanup is best effort.
            }
        }
    }

    private const string IpcWindowClass = "EVERYTHING_TASKBAR_NOTIFICATION";

    private bool EnsureClient()
    {
        if (FindWindow(IpcWindowClass, null) != IntPtr.Zero) return true;
        if (_ownedClient is { HasExited: false }) return true;
        _ownedClient?.Dispose();
        _ownedClient = null;

        var executable = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Everything", "Everything.exe");
        if (!File.Exists(executable)) return false;

        _ownedClient = Process.Start(new ProcessStartInfo(executable, "-first-instance -startup")
            { UseShellExecute = false, CreateNoWindow = true });
        return _ownedClient is not null;
    }

    private void ScheduleRelease()
    {
        _releaseAt = Environment.TickCount64 + IdleMilliseconds;
        _idleTimer ??= new Timer(state => _ = ReleaseIfIdleAsync(), null, Timeout.Infinite, Timeout.Infinite);
        _idleTimer.Change(IdleMilliseconds, Timeout.Infinite);
    }

    private async Task ReleaseIfIdleAsync()
    {
        await _clientGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_idleTimer is null || _ownedClient is null) return;
            var remaining = _releaseAt - Environment.TickCount64;
            if (remaining > 0)
            {
                _idleTimer.Change(remaining, Timeout.Infinite);
                return;
            }
            await CloseOwnedClientAsync().ConfigureAwait(false);
            if (_ownedClient is not null) ScheduleRelease();
        }
        finally { _clientGate.Release(); }
    }

    private async Task CloseOwnedClientAsync()
    {
        var client = _ownedClient;
        if (client is null) return;
        try
        {
            // A query can be cancelled before Everything has created its IPC window.
            for (var i = 0; i < 50 && !client.HasExited; i++)
            {
                client.Refresh();
                if (client.MainWindowHandle != IntPtr.Zero) break; // User opened the client.
                var hwnd = FindWindow(IpcWindowClass, null);
                GetWindowThreadProcessId(hwnd, out var pid);
                if (hwnd != IntPtr.Zero && pid == client.Id)
                {
                    // Everything SDK: WM_USER / EVERYTHING_IPC_EXIT saves and closes this instance.
                    if (!PostMessage(hwnd, 0x0400, 4, 0)) return;
                    await client.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    break;
                }
                await Task.Delay(100).ConfigureAwait(false);
            }
            if (!client.HasExited && client.MainWindowHandle == IntPtr.Zero) return;
            client.Dispose();
            _ownedClient = null;
        }
        catch (Exception error)
        {
            Log.Write($"everything: release failed: {error.Message}");
        }
    }

    public void Dispose()
    {
        _clientGate.Wait();
        try
        {
            _idleTimer?.Dispose();
            _idleTimer = null;
            CloseOwnedClientAsync().GetAwaiter().GetResult();
        }
        finally { _clientGate.Release(); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? windowName);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, nuint wParam, nint lParam);

    private static async Task<bool> RunAsync(string esPath, string exportPath, string query, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(esPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in new[]
                 {
                     "-utf8-bom", "-export-json", exportPath, "-n", "96", "-json",
                     "-full-path-and-name", "-name", "-path-column", "-timeout", "1500", "-search", query
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        cancellationToken.ThrowIfCancellationRequested();
        if (!process.Start()) return false;

        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Already gone.
            }

            // A cancelled query belongs to a newer keystroke; only a timeout is a failure.
            if (cancellationToken.IsCancellationRequested) throw;
            return false;
        }

        return process.ExitCode == 0 && File.Exists(exportPath);
    }

    internal static IReadOnlyList<LauncherCommand> ParseExport(string exportPath)
    {
        using var stream = File.OpenRead(exportPath);
        using var document = JsonDocument.Parse(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<LauncherCommand>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var commands = new List<LauncherCommand>();

        foreach (var row in document.RootElement.EnumerateArray())
        {
            var name = ReadString(row, "name");
            var parent = ReadString(row, "path");
            var fileName = ReadString(row, "filename");
            if (name.Length == 0) continue;

            var fullPath = fileName.Length > 0
                ? fileName.TrimEnd('\\', '/')
                : Path.Combine(parent, name);

            if (!seen.Add(fullPath) || IsNoisyPath(fullPath)) continue;

            var extension = Path.GetExtension(fullPath);
            var isShortcut = ShortcutExtensions.Contains(extension);
            var isFolder = !isShortcut && Directory.Exists(fullPath);
            var isFile = !isShortcut && !isFolder && File.Exists(fullPath);
            if (!isShortcut && !isFolder && !isFile) continue;

            var kind = isShortcut ? CommandKind.Shortcut : isFolder ? CommandKind.Folder : CommandKind.File;
            commands.Add(CreateCommand(fullPath, name, parent, extension, kind));
            if (commands.Count == MaxResults) break;
        }

        return commands;
    }

    private static LauncherCommand? ResolveExistingPath(string path)
    {
        var isFile = File.Exists(path);
        if (!isFile && !Directory.Exists(path)) return null;

        path = Path.TrimEndingDirectorySeparator(path);
        var name = Path.GetFileName(path);
        var extension = Path.GetExtension(path);
        var kind = !isFile ? CommandKind.Folder
            : ShortcutExtensions.Contains(extension) ? CommandKind.Shortcut : CommandKind.File;
        return CreateCommand(path, name.Length == 0 ? path : name, Path.GetDirectoryName(path) ?? "", extension, kind);
    }

    private static LauncherCommand CreateCommand(string path, string name, string parent, string extension, CommandKind kind) =>
        new()
        {
            Id = CommandIds.Encode(kind, path),
            Title = kind == CommandKind.Shortcut ? ShortcutIndex.CleanName(path) : name,
            Subtitle = path,
            Keywords = new[] { name, extension.TrimStart('.'), parent },
            Kind = kind,
            Target = path
        };

    private static bool IsNoisyPath(string path)
    {
        var value = "\\" + path.Replace('/', '\\').ToLowerInvariant();
        return NoisyFragments.Any(fragment => value.Contains(fragment, StringComparison.Ordinal));
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static string FindEs()
    {
        var candidates = new List<string?>
        {
            Environment.GetEnvironmentVariable("EVERYTHING_ES_PATH"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WinGet", "Packages",
                "voidtools.Everything.Cli_Microsoft.Winget.Source_8wekyb3d8bbwe", "es.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Everything", "es.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Everything", "es.exe")
        };

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate)) return candidate;
        }

        var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim('"'), "es.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // Malformed PATH entries are skipped.
            }
        }

        return "";
    }
}


