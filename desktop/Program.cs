using System.Windows;

namespace Lacr;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        CompanionRuntime.IsolateBuildSdk();
        // Unsupported invocations must exit before loading the user profile.
        if (args.Length != 0) return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };

        const string instance = @"Local\HOYO.LACR.Plus.Public.v2";
        using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, instance + ".Wake");
        using var mutex = new Mutex(true, instance, out bool first);
        if (!first)
        {
            wake.Set();
            return 0;
        }

        var window = new LaunchWindow();
        var listener = ThreadPool.RegisterWaitForSingleObject(wake, (_, _) =>
        {
            if (!app.Dispatcher.HasShutdownStarted) app.Dispatcher.InvokeAsync(window.BringForward);
        }, null, Timeout.Infinite, false);
        try { return app.Run(window); }
        finally
        {
            listener.Unregister(null);
            mutex.ReleaseMutex();
        }
    }
}
