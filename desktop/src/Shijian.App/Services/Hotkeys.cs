using Shijian.App.Interop;

namespace Shijian.App.Services;

/// <summary>
/// Owns whichever hotkey is configured: "DoubleAlt" uses the polling watcher, anything
/// like "Ctrl+Alt+Space" goes through RegisterHotKey.
/// </summary>
internal static class Hotkeys
{
    public const string DefaultSpec = "DoubleAlt";

    private static HotkeyWatcher? _watcher;
    private static GlobalHotkey? _registered;
    private static Action? _callback;

    public static event Action? Triggered;

    public static bool Apply(string specification, out string error)
    {
        error = "";
        Stop();

        _callback = () => Triggered?.Invoke();
        var spec = string.IsNullOrWhiteSpace(specification) ? DefaultSpec : specification.Trim();

        if (spec.Equals(DefaultSpec, StringComparison.OrdinalIgnoreCase))
        {
            _watcher = new HotkeyWatcher();
            _watcher.DoubleAlt += _callback;
            _watcher.Start();
            Log.Write("hotkey: double Alt watcher active.");
            return true;
        }

        _registered = new GlobalHotkey();
        if (_registered.Register(spec, _callback, out error))
        {
            Log.Write($"hotkey: registered '{spec}'.");
            return true;
        }

        // Fall back to the default gesture so the launcher is never unreachable.
        _registered.Dispose();
        _registered = null;
        _watcher = new HotkeyWatcher();
        _watcher.DoubleAlt += _callback;
        _watcher.Start();
        Log.Write($"hotkey: '{spec}' unavailable ({error}); double Alt restored.");
        return false;
    }

    public static void Stop()
    {
        if (_watcher is not null)
        {
            if (_callback is not null) _watcher.DoubleAlt -= _callback;
            _watcher.Dispose();
            _watcher = null;
        }

        _registered?.Dispose();
        _registered = null;
        _callback = null;
    }
}
