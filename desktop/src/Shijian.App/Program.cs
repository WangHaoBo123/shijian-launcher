using System.Diagnostics;
using System.IO;
using Shijian.App.Interop;
using Shijian.App.Services;

namespace Shijian.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--host" && nint.TryParse(args[1], out var hwnd)
            && nint.TryParse(args[2], out var pipe))
        {
            using var link = new ResidentLink(hwnd, pipe);
            if (Environment.GetEnvironmentVariable("SHIJIAN_SOFTWARE") == "1")
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            var panel = new App { Resident = link };
            panel.InitializeComponent();
            Environment.ExitCode = panel.Run();
            return;
        }

        var host = Path.Combine(AppContext.BaseDirectory, "Shijian.exe");
        if (File.Exists(host))
        {
            Process.Start(new ProcessStartInfo(host, args.Contains("--hidden") ? "--hidden" : ""))?.Dispose();
            return;
        }

        // A standalone UI build can still be run without packaging the native host.
        var hidden = args.Contains("--hidden", StringComparer.OrdinalIgnoreCase);
        EventWaitHandle activation;
        Mutex legacyMutex;
        bool first;
        try
        {
            // Older installations look for this mutex before starting their UI.
            legacyMutex = new Mutex(false, "Shijian.Launcher.Singleton");
            activation = new EventWaitHandle(false, EventResetMode.AutoReset,
                "Shijian.Launcher.Activate", out first);
        }
        catch (UnauthorizedAccessException error)
        {
            Log.Write($"startup: cannot access the existing instance: {error.Message}");
            return;
        }

        using (legacyMutex)
        using (activation)
        {
            if (!first)
            {
                if (!hidden) activation.Set();
                return;
            }

            var app = new App();
            app.InitializeComponent();
            var listener = ThreadPool.RegisterWaitForSingleObject(activation,
                (_, _) => app.Dispatcher.BeginInvoke(app.ShowLauncher), null, Timeout.Infinite, false);
            try { app.Run(); }
            finally { listener.Unregister(null); }
        }
    }
}
