using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Shijian.App.Interop;

/// <summary>A normal Windows hotkey (RegisterHotKey), used when the user picks something
/// other than the double-Alt gesture.</summary>
internal sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x5348;

    private HwndSource? _source;
    private Action? _callback;
    private bool _registered;

    public bool Register(string specification, Action callback, out string error)
    {
        error = "";
        Unregister();

        if (!TryParse(specification, out var modifiers, out var key))
        {
            error = $"无法识别的快捷键：{specification}";
            return false;
        }

        var parameters = new HwndSourceParameters("ShijianHotkey")
        {
            WindowStyle = 0,
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0
        };

        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
        _callback = callback;

        _registered = RegisterHotKey(_source.Handle, HotkeyId, modifiers, key);
        if (!_registered)
        {
            error = $"{specification} 已被其他程序占用";
            Unregister();
        }

        return _registered;
    }

    public void Unregister()
    {
        if (_registered && _source is not null)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _registered = false;
        }

        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source.Dispose();
            _source = null;
        }

        _callback = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            _callback?.Invoke();
            handled = true;
        }

        return IntPtr.Zero;
    }

    internal static bool TryParse(string specification, out uint modifiers, out uint key)
    {
        modifiers = 0;
        key = 0;

        var tokens = specification.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return false;

        for (var index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index].ToLowerInvariant();
            var isLast = index == tokens.Length - 1;

            if (!isLast)
            {
                switch (token)
                {
                    case "ctrl":
                    case "control":
                        modifiers |= 0x0002;
                        continue;
                    case "alt":
                        modifiers |= 0x0001;
                        continue;
                    case "shift":
                        modifiers |= 0x0004;
                        continue;
                    case "win":
                    case "windows":
                        modifiers |= 0x0008;
                        continue;
                    default:
                        return false;
                }
            }

            return TryParseKey(token, out key);
        }

        return false;
    }

    internal static bool TryParseKey(string token, out uint key)
    {
        key = 0;

        if (token.Length == 1 && char.IsAsciiLetterOrDigit(token[0]))
        {
            key = char.ToUpperInvariant(token[0]);
            return true;
        }

        if (token.Length is 2 or 3 && token[0] == 'f' && int.TryParse(token[1..], out var function)
            && function is >= 1 and <= 24)
        {
            key = (uint)(0x70 + function - 1);
            return true;
        }

        key = token switch
        {
            "space" => 0x20,
            "enter" or "return" => 0x0D,
            "tab" => 0x09,
            "esc" or "escape" => 0x1B,
            "backspace" => 0x08,
            "delete" or "del" => 0x2E,
            "insert" => 0x2D,
            "home" => 0x24,
            "end" => 0x23,
            "pageup" => 0x21,
            "pagedown" => 0x22,
            "left" => 0x25,
            "right" => 0x27,
            "up" => 0x26,
            "down" => 0x28,
            _ => 0
        };

        return key != 0;
    }

    public void Dispose() => Unregister();

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
