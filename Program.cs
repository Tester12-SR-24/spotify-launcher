using System.Runtime.InteropServices;
using Avalonia;

namespace SpotifyLauncher;

/// <summary>What was asked on the command line.</summary>
public class StartupOptions
{
    public string RunAction;         // an action name understood by Service, or null
    public bool Tray;                // --tray: start hidden in the system tray
    public bool Updated;             // --updated: restarted by the self-update; wait for the old copy to exit

    static readonly Dictionary<string, string> Map = new Dictionary<string, string>
    {
        ["spicetify"] = "launch_spicetify", ["vanilla"] = "launch_vanilla", ["verify"] = "verify",
        ["repair"] = "repair", ["backup"] = "backup", ["update"] = "update_cli",
    };

    public static StartupOptions Parse(string[] args)
    {
        var o = new StartupOptions();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--tray") o.Tray = true;
            if (args[i] == "--updated") o.Updated = true;
            if (args[i] == "--run" && i + 1 < args.Length && Map.TryGetValue(args[i + 1].ToLowerInvariant(), out var action))
                o.RunAction = action;
        }
        return o;
    }
}

/// <summary>Process-wide objects shared between Program and the UI.</summary>
public static class AppHost
{
    public static Env Env;
    public static Service Service;
    public static IpcServer Ipc;
    public static StartupOptions Options = new StartupOptions();
}

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

    static void Fatal(string message)
    {
        Log.Error("FATAL: " + message);
        try { MessageBox(IntPtr.Zero, message, AppInfo.Name, 0x10); } catch (Exception) { Console.Error.WriteLine(message); }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            AppHost.Env = new Env();
            Log.Init(AppHost.Env);
            Log.Info($"---- {AppInfo.Name} {AppInfo.Version} starting (pid {Environment.ProcessId})");
            AppHost.Options = StartupOptions.Parse(args);

            var sys = new SystemOps();
            bool first = sys.SingleInstanceLock();
            for (int i = 0; !first && AppHost.Options.Updated && i < 75; i++)
            {
                Thread.Sleep(200);
                first = sys.SingleInstanceLock();
            }
            if (!first)
            {
                // Already running: hand over to that copy and leave. (A silent --tray start has nothing to hand over.)
                if (AppHost.Options.Tray && AppHost.Options.RunAction == null) return 0;
                bool ok = false;
                for (int i = 0; i < 30 && !ok; i++)
                {
                    ok = AppHost.Options.RunAction != null ? SpotifyLauncher.Ipc.Send("run", AppHost.Options.RunAction) : SpotifyLauncher.Ipc.Send("focus");
                    if (!ok) Thread.Sleep(200);
                }
                if (!ok) Fatal("Spotify Launcher seems to be running already, but I couldn't reach it.\nClose it from Task Manager and try again.");
                return ok ? 0 : 1;
            }

            SelfUpdate.CleanUp(Environment.ProcessPath);
            AppHost.Service = new Service(AppHost.Env, sys);
            AppHost.Ipc = new IpcServer();
            AppHost.Ipc.Start();
            int code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            AppHost.Service.Stop();
            AppHost.Ipc.Dispose();
            return code;
        }
        catch (Exception ex)
        {
            Fatal("Spotify Launcher hit an unexpected error.\n\n" + ex);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
