using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Shijian.App.Services;

namespace Shijian.App.Interop;

// Only the resident writes to the inherited local pipe. Control replies run on
// its message loop, serializing idle retirement with activation and hotkeys.
internal sealed class ResidentLink(nint window, nint reader) : IDisposable
{
    public const int ExitAll = 42;
    private const int Ack = 0x8001, Retire = 0x8002, SetBinding = 0x8003;
    private readonly NamedPipeClientStream _commands = new(PipeDirection.In, true, true, new SafePipeHandle(reader, true));

    public async Task ListenAsync(MainWindow panel)
    {
        try
        {
            var data = new byte[1];
            while (await _commands.ReadAsync(data) != 0)
            {
                if (data[0] == 'T') panel.Toggle();
                else panel.ShowLauncher();
                Reply(Ack);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
        if (!panel.Dispatcher.HasShutdownStarted) panel.Close();
    }

    public bool CanRetire() => Reply(Retire);

    public bool Bind(string spec, out string error)
    {
        uint code = 0;
        if (!spec.Equals(Hotkeys.DefaultSpec, StringComparison.OrdinalIgnoreCase))
        {
            if (!GlobalHotkey.TryParse(spec, out var mod, out var key))
            {
                error = $"无法识别的快捷键：{spec}";
                return false;
            }
            code = (mod << 8) | key;
        }
        var ok = Reply(SetBinding, (nint)code);
        error = ok ? "" : $"快捷键 {spec} 不可用，保留原快捷键";
        return ok;
    }

    private bool Reply(int message, nint data = 0) =>
        SendMessageTimeout(window, message, Environment.ProcessId, data, 2, 1000, out var result) != 0 && result != 0;

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint hwnd, int message, nint w, nint l, uint flags, uint timeout, out nint result);

    public void Dispose() => _commands.Dispose();
}
