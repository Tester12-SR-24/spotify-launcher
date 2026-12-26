using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SpotifyLauncher;

public class RunResult
{
    public int Code;
    public string Output = "";
    public bool TimedOut;
    public bool Ok => Code == 0 && !TimedOut;

    public string Tail(int n = 6)
    {
        var lines = Output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        return string.Join("\n", lines.Skip(Math.Max(0, lines.Count - n)));
    }
}

/// <summary>Everything that touches the operating system. Virtual so tests can fake it.</summary>
public class SystemOps
{
    const string StorePrefix = "SpotifyAB.SpotifyMusic_";
    const string StoreAumid = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify";
    static readonly Regex AnsiRx = new Regex("\u001b\\[[0-9;?]*[ -/]*[@-~]");
    static Mutex _mutex;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);

    // ------------------------------------------------------------------ identity
    public virtual bool IsAdmin()
    {
        try
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception) { return false; }
    }

    public virtual string MachineArch()
    {
        switch (RuntimeInformation.OSArchitecture)
        {
            case Architecture.X64: return "x64";
            case Architecture.Arm64: return "arm64";
            default: return "x32";
        }
    }

    // ------------------------------------------------------------------ running things
    /// <summary>Run a console program with no window, no stdin and merged output.</summary>
    public virtual RunResult Run(IList<string> argv, double timeoutSeconds = 120, string cwd = null, Action<string> onLine = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = argv[0],
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        for (int i = 1; i < argv.Count; i++) psi.ArgumentList.Add(argv[i]);
        if (!string.IsNullOrEmpty(cwd)) psi.WorkingDirectory = cwd;
        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["TERM"] = "dumb";

        Process p;
        try { p = Process.Start(psi); }
        catch (Exception ex) { return new RunResult { Code = -1, Output = $"Could not start {argv[0]}: {ex.Message}" }; }
        if (p == null) return new RunResult { Code = -1, Output = $"Could not start {argv[0]}" };

        var sb = new StringBuilder();
        object gate = new object();
        DataReceivedEventHandler handler = (s, e) =>
        {
            if (e.Data == null) return;
            string clean = AnsiRx.Replace(e.Data, "");
            lock (gate) sb.AppendLine(clean);
            if (onLine != null)
                foreach (string part in clean.Split('\r'))
                    if (part.Trim().Length > 0) onLine(part.TrimEnd());
        };
        using (p)
        {
            p.OutputDataReceived += handler;
            p.ErrorDataReceived += handler;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            try { p.StandardInput.Close(); } catch (Exception) { }
            bool exited = p.WaitForExit((int)(timeoutSeconds * 1000));
            if (!exited)
            {
                try { p.Kill(true); } catch (Exception) { }
                try { p.WaitForExit(3000); } catch (Exception) { }
            }
            else
            {
                p.WaitForExit();                      // flush the asynchronous output readers
            }
            string output;
            lock (gate) output = sb.ToString();
            return new RunResult { Code = exited ? p.ExitCode : -1, Output = output, TimedOut = !exited };
        }
    }

    /// <summary>Run a GUI installer (window visible) and wait for it.</summary>
    public virtual RunResult RunVisible(string exe, double timeoutSeconds = 900)
    {
        try
        {
            using (var p = Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true }))
            {
                if (p == null) return new RunResult { Code = -1, Output = "Could not start " + exe };
                if (!p.WaitForExit((int)(timeoutSeconds * 1000))) return new RunResult { Code = -1, Output = "Timed out", TimedOut = true };
                return new RunResult { Code = p.ExitCode };
            }
        }
        catch (Exception ex) { return new RunResult { Code = -1, Output = ex.Message }; }
    }

    /// <summary>Start a GUI program that must outlive the launcher.</summary>
    public virtual void StartDetached(string exe, IList<string> args, string cwd)
    {
        string arguments = string.Join(" ", (args ?? new List<string>()).Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));
        Process.Start(new ProcessStartInfo
        {
            FileName = exe,
            Arguments = arguments,
            WorkingDirectory = string.IsNullOrEmpty(cwd) ? Path.GetDirectoryName(exe) : cwd,
            UseShellExecute = true,
        })?.Dispose();
    }

    // ------------------------------------------------------------------ Spotify process
    public virtual bool SpotifyRunning()
    {
        try
        {
            Process[] procs = Process.GetProcessesByName("Spotify");
            bool any = procs.Length > 0;
            foreach (Process p in procs) p.Dispose();
            return any;
        }
        catch (Exception) { return false; }
    }

    public virtual bool KillSpotify()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (!SpotifyRunning()) return true;
            try
            {
                foreach (Process p in Process.GetProcessesByName("Spotify"))
                {
                    try { p.Kill(true); } catch (Exception) { }
                    p.Dispose();
                }
            }
            catch (Exception) { }
            Thread.Sleep(700);
        }
        return !SpotifyRunning();
    }

    public virtual bool StartStoreSpotify()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + StoreAumid) { UseShellExecute = false })?.Dispose();
            return true;
        }
        catch (Exception) { return false; }
    }

    // ------------------------------------------------------------------ registry
    public virtual bool StoreSpotifyInstalled()
    {
        try
        {
            using (var key = Registry.ClassesRoot.OpenSubKey(@"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
            {
                if (key != null && key.GetSubKeyNames().Any(n => n.StartsWith(StorePrefix, StringComparison.Ordinal))) return true;
            }
        }
        catch (Exception) { }
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Directory.Exists(Path.Combine(local, "Packages", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0"));
    }

    public virtual string SpotifyRegistryDir()
    {
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Spotify"))
            {
                if (key == null) return null;
                foreach (string name in new[] { "InstallLocation", "DisplayIcon" })
                {
                    string value = key.GetValue(name) as string;
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    value = Environment.ExpandEnvironmentVariables(value).Trim().Trim('"').Split(',')[0];
                    string dir = value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(value) : value;
                    if (!string.IsNullOrEmpty(dir) && Path.IsPathRooted(dir)) return dir;
                }
            }
        }
        catch (Exception) { }
        return null;
    }

    /// <summary>Append a folder to the user's PATH, the way spicetify's own installer does.</summary>
    public virtual bool AddToUserPath(string directory)
    {
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey("Environment", true))
            {
                if (key == null) return false;
                string current = key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                RegistryValueKind kind = RegistryValueKind.ExpandString;
                try { kind = key.GetValueKind("Path"); } catch (Exception) { }
                string target = directory.TrimEnd('\\');
                var entries = current.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
                if (entries.Any(p => string.Equals(Environment.ExpandEnvironmentVariables(p).TrimEnd('\\'), target, StringComparison.OrdinalIgnoreCase)))
                    return true;
                entries.Add(target);
                key.SetValue("Path", string.Join(";", entries), kind == RegistryValueKind.String ? RegistryValueKind.String : RegistryValueKind.ExpandString);
            }
            try { SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, UIntPtr.Zero, "Environment", 0x2, 3000, out UIntPtr _); } catch (Exception) { }
            return true;
        }
        catch (Exception) { return false; }
    }

    // ------------------------------------------------------------------ start with Windows
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "SpotifyLauncher";

    public virtual bool AutostartEnabled()
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(RunName) != null;
        }
        catch (Exception) { return false; }
    }

    public virtual bool SetAutostart(bool on, string commandLine)
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on)
                {
                    if (string.IsNullOrEmpty(commandLine)) return false;
                    k.SetValue(RunName, commandLine);
                }
                else k.DeleteValue(RunName, false);
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    // ------------------------------------------------------------------ keep Spotify from updating itself
    /// <summary>True when the Update folder refuses writes from this user, so Spotify cannot stage updates.</summary>
    public virtual bool SpotifyUpdatesBlocked(string updateDir)
    {
        try
        {
            if (!Directory.Exists(updateDir)) return false;
            RunResult r = Run(new[] { "icacls", updateDir }, 15);
            return r.Ok && r.Output.IndexOf("(DENY)", StringComparison.OrdinalIgnoreCase) >= 0;
        }
        catch (Exception) { return false; }
    }

    public virtual bool SetSpotifyUpdatesBlocked(string updateDir, bool block)
    {
        try
        {
            string user = Environment.UserName;
            if (block)
            {
                Directory.CreateDirectory(updateDir);
                return Run(new[] { "icacls", updateDir, "/deny", user + ":(OI)(CI)(W,D,DC)" }, 20).Ok;
            }
            if (!Directory.Exists(updateDir)) return true;
            return Run(new[] { "icacls", updateDir, "/remove:d", user }, 20).Ok;
        }
        catch (Exception) { return false; }
    }

    public virtual string DocumentsDir()
    {
        string d = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(d)) d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");
        return d;
    }

    // ------------------------------------------------------------------ shell helpers
    public virtual bool OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); return true; }
        catch (Exception) { return false; }
    }

    public virtual bool RevealFile(string path)
    {
        try { Process.Start("explorer.exe", "/select,\"" + path + "\"")?.Dispose(); return true; }
        catch (Exception) { return false; }
    }

    // ------------------------------------------------------------------ single instance
    public virtual bool SingleInstanceLock(string name = "Local\\SpotifyLauncherSingleton")
    {
        try
        {
            bool created;
            _mutex = new Mutex(true, name, out created);
            if (!created) { _mutex.Dispose(); _mutex = null; }
            return created;
        }
        catch (Exception) { return true; }
    }
}
