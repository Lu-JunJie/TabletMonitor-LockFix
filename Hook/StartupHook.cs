using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

// .NET Startup Hook contract: global type, public static Initialize.
public static class StartupHook
{
    private static int started;
    private static SessionMonitor? monitor;

    public static void Initialize()
    {
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        try
        {
            Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", null);
            var entry = Assembly.GetEntryAssembly();
            TraceLog.Write($"HOOK ENTER LockFix=0.2.10 host={entry?.FullName} runtime={RuntimeInformation.FrameworkDescription}");
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
                entry?.GetName().Name != "TabletMonitor" || entry.GetName().Version != new Version(0, 2, 3, 0) ||
                Environment.GetCommandLineArgs().Skip(1).Any(a => a != "--minimized"))
            { TraceLog.Write("UNSUPPORTED HOST OR ARGUMENTS; inactive"); return; }
            var adapter = new HostAdapter(entry);
            _ = WaitForApplicationAsync(adapter);
        }
        catch (Exception ex) { TraceLog.Write("HOOK FAILED: " + ex); }
    }

    private static async Task WaitForApplicationAsync(HostAdapter adapter)
    {
        try
        {
            // Initialize runs before WPF creates Application and its controller.
            for (int i = 0; i < 120; i++)
            {
                if (Application.Current is { } app && !app.Dispatcher.HasShutdownStarted)
                {
                    await app.Dispatcher.InvokeAsync(() =>
                    {
                        if (app.Dispatcher.HasShutdownStarted) return;
                        monitor = new SessionMonitor(app, adapter);
                        monitor.Start();
                    }, DispatcherPriority.Background).Task.ConfigureAwait(false);
                    return;
                }
                await Task.Delay(500).ConfigureAwait(false);
            }
            TraceLog.Write("WPF APPLICATION TIMEOUT; inactive");
        }
        catch (Exception ex) { TraceLog.Write("MONITOR INIT FAILED: " + ex); }
    }
}
