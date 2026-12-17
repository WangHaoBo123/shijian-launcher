using System.Threading;
using System.Windows;
using Shijian.App.Interop;
using Shijian.App.Models;
using Shijian.App.Services;

namespace Shijian.App;

public partial class App : System.Windows.Application
{
    internal ResidentLink? Resident { get; init; }
    private MainWindow? _window;
    private IReadOnlyList<LauncherCommand> _commands = Array.Empty<LauncherCommand>();
    private CancellationTokenSource? _indexWork;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write($"crash(ui): {args.Exception}");
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Write($"crash(domain): {args.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Write($"crash(task): {args.Exception}");
            args.SetObserved();
        };

        var startHidden = e.Args.Contains("--hidden", StringComparer.OrdinalIgnoreCase);
        var settings = SettingsStore.Load();
        if (Resident is null)
        {
            Hotkeys.Triggered += () => Dispatcher.BeginInvoke(() => GetWindow().Toggle());
            if (!Hotkeys.Apply(settings.Hotkey, out var hotkeyError)) Log.Write($"hotkey: {hotkeyError}");
        }

        if (!startHidden)
        {
            var window = GetWindow(settings);
            window.ShowLauncher();
            if (Resident is not null) _ = Resident.ListenAsync(window);
            if (Environment.GetEnvironmentVariable("SHIJIAN_OPEN_SETTINGS") == "1") window.OpenSettings();
        }
        else
        {
            Log.Write("startup: --hidden, waiting for activation.");
            _ = TrimHiddenStartupAsync();
        }
        _ = RefreshIndexAsync(useCache: true);
    }

    private MainWindow GetWindow(LauncherSettings? settings = null) =>
        _window ??= new MainWindow(settings ?? SettingsStore.Load(), _commands);

    internal async Task<bool> RefreshIndexAsync(bool useCache = false)
    {
        _indexWork?.Cancel();
        using var work = _indexWork = new CancellationTokenSource();
        var folders = _window?.SearchFolders ?? SettingsStore.Load().SearchFolders;
        var token = work.Token;
        try
        {
            if (useCache && await Task.Run(() => IndexCache.Current.Load(folders), token) is { } cached)
            {
                token.ThrowIfCancellationRequested();
                _commands = cached;
                _window?.UpdateIndex(cached);
                // Don't walk the disk on every cold invocation.
                if (DateTime.UtcNow - IndexCache.Current.LastWrite < TimeSpan.FromMinutes(5)) return true;
            }

            var commands = await Task.Run(() => new ShortcutIndex().Scan(folders, token), token);
            token.ThrowIfCancellationRequested();
            _commands = commands;
            _window?.UpdateIndex(commands);
            Log.Write($"index: {commands.Count} items");
            await Task.Run(() => IndexCache.Current.Save(folders, commands, token), token);
            return !token.IsCancellationRequested;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception exception)
        {
            Log.Write($"index failed: {exception.GetType().Name} 0x{exception.HResult:X8}");
            return false;
        }
        finally { if (_indexWork == work) _indexWork = null; }
    }

    private async Task TrimHiddenStartupAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (_window is null) NativeMethods.TrimWorkingSet();
    }

    internal void ShowLauncher() => GetWindow().ShowLauncher();

    internal void ShowAbout()
    {
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        MessageBox.Show(
            $"拾简 {version}\n\n{HotkeyLabel()} 呼出面板。\nTab 切换本地和全盘搜索。",
            "关于拾简",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private static string HotkeyLabel()
    {
        var spec = SettingsStore.Load().Hotkey;
        return spec.Equals(Hotkeys.DefaultSpec, StringComparison.OrdinalIgnoreCase) ? "双击 Alt" : spec;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _indexWork?.Cancel();
        Hotkeys.Stop();
        base.OnExit(e);
    }
}
