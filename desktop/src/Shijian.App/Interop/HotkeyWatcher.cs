using System.Runtime.InteropServices;

namespace Shijian.App.Interop;

/// <summary>
/// Double-tap Alt detection.
///
/// A low-level keyboard hook on a dedicated thread sees every key transition, including
/// taps that start and end between two polls. If the hook cannot be installed the class
/// falls back to GetAsyncKeyState polling.
/// </summary>
internal sealed class HotkeyWatcher : IDisposable
{
    private const int WhKeyboardLl = 13;

    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int WmTimer = 0x0113;
    private const int WmQuit = 0x0012;
    private const uint PollTimerId = 1;
    private const int PollIntervalMs = 50;

    private const int VkMenu = 0x12;
    private const int VkLeftMenu = 0xA4;
    private const int VkRightMenu = 0xA5;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkLeftWin = 0x5B;
    private const int VkRightWin = 0x5C;
    private const int VkTab = 0x09;
    private const int VkF4 = 0x73;
    private const int VkEnter = 0x0D;
    private const int VkEscape = 0x1B;

    private readonly Thread _thread;
    private readonly HookProc _hookProc;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly DoubleTapDetector _detector;

    private volatile bool _stopping;
    private IntPtr _hook;
    private uint _threadId;

    private bool _leftAltDown;
    private bool _rightAltDown;
    private bool _chorded;
    private bool _pollWasDown;
    private long _pressAt;

    public HotkeyWatcher()
    {
        // The delegate must stay referenced for as long as the hook is installed.
        _hookProc = OnKeyboard;
        _detector = new DoubleTapDetector(Math.Clamp(GetDoubleClickTime(), 300, 900));
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "Shijian hotkey",
            Priority = ThreadPriority.BelowNormal
        };
    }

    public event Action? DoubleAlt;

    public bool Start()
    {
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));
        return true;
    }

    public void Dispose()
    {
        _stopping = true;

        // GetMessage blocks; a posted quit message ends the hook thread immediately.
        if (_threadId != 0) PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();

        _hook = SetWindowsHookEx(WhKeyboardLl, _hookProc, GetModuleHandle(null), 0);
        if (_hook != IntPtr.Zero)
        {
            Services.Log.Write($"hotkey: low-level hook active ({_detector.WindowMs}ms double-tap).");
            _ready.Set();

            // The hook does not see input while an elevated window is foreground, so the
            // same thread also polls the key state at 50 ms as a safety net.
            SetTimer(IntPtr.Zero, (UIntPtr)PollTimerId, PollIntervalMs, IntPtr.Zero);

            try
            {
                while (!_stopping && GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
                {
                    if (message.Message == WmTimer)
                    {
                        PollOnce();
                        continue;
                    }

                    TranslateMessage(ref message);
                    DispatchMessage(ref message);
                }
            }
            finally
            {
                KillTimer(IntPtr.Zero, (UIntPtr)PollTimerId);
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }

            return;
        }

        Services.Log.Write("hotkey: hook unavailable, falling back to polling.");
        _ready.Set();
        Poll();
    }

    private IntPtr OnKeyboard(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            var message = wParam.ToInt32();

            if (message is WmKeyDown or WmSysKeyDown) HandleDown((int)info.VirtualKey);
            else if (message is WmKeyUp or WmSysKeyUp) HandleUp((int)info.VirtualKey);
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private void HandleDown(int virtualKey)
    {
        if (!IsAlt(virtualKey))
        {
            if (_leftAltDown || _rightAltDown) _chorded = true;
            return;
        }

        var wasDown = _leftAltDown || _rightAltDown;

        if (virtualKey is VkLeftMenu or VkMenu) _leftAltDown = true;
        if (virtualKey is VkRightMenu or VkMenu) _rightAltDown = true;

        if (wasDown) return;

        _pressAt = Environment.TickCount64;

        // Alt pressed while Ctrl/Shift/Win is already held is a chord, not a tap.
        _chorded = IsDown(VkControl) || IsDown(VkShift) || IsDown(VkLeftWin) || IsDown(VkRightWin);
    }

    private void HandleUp(int virtualKey)
    {
        if (!IsAlt(virtualKey)) return;

        if (virtualKey is VkLeftMenu or VkMenu) _leftAltDown = false;
        if (virtualKey is VkRightMenu or VkMenu) _rightAltDown = false;
        if (_leftAltDown || _rightAltDown) return;

        var chorded = _chorded;
        _chorded = false;

        var press = _pressAt;
        _pressAt = 0;
        if (press == 0) return;

        if (_detector.Tap(press, chorded)) DoubleAlt?.Invoke();
    }

    /// <summary>Safety net for foreground windows whose input the hook cannot see.</summary>
    private void PollOnce()
    {
        var down = IsDown(VkMenu) || IsDown(VkLeftMenu) || IsDown(VkRightMenu);

        if (down && !_pollWasDown)
        {
            HandleDown(VkLeftMenu);
        }
        else if (!down && _pollWasDown)
        {
            HandleUp(VkLeftMenu);
        }
        else if (down && (_leftAltDown || _rightAltDown) &&
                 (IsDown(VkTab) || IsDown(VkF4) || IsDown(VkEnter) || IsDown(VkEscape)))
        {
            _chorded = true;
        }

        _pollWasDown = down;
    }

    /// <summary>Fallback used only when SetWindowsHookEx fails.</summary>
    private void Poll()
    {
        var wasDown = false;

        while (!_stopping)
        {
            var down = IsDown(VkMenu) || IsDown(VkLeftMenu) || IsDown(VkRightMenu);

            if (down && !wasDown) HandleDown(VkLeftMenu);
            else if (!down && wasDown) HandleUp(VkLeftMenu);

            wasDown = down;
            Thread.Sleep(10);
        }
    }

    private static bool IsAlt(int virtualKey) =>
        virtualKey is VkMenu or VkLeftMenu or VkRightMenu;

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VirtualKey;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Window;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Msg message, IntPtr window, uint filterMin, uint filterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg message);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref Msg message);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SetTimer(IntPtr window, UIntPtr id, uint interval, IntPtr callback);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr window, UIntPtr id);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
