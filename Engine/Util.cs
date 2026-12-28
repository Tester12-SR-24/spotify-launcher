using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpotifyLauncher;

public static class AppInfo
{
    public const string Name = "Spotify Launcher";
    public const string Version = "3.1";
}

/// <summary>Every path the launcher cares about.</summary>
public class Env
{
    public string Home, AppData, LocalAppData;
    public string[] ProgramFiles;
    public string SpicetifyDir, SpicetifyUserdata, SpotifyDefault, SpotifyUpdateDir;
    public string DataDir, CacheDir, SettingsFile, LogFile, DownloadDir, HistoryFile, SnapshotDir;

    public Env(string root = null)
    {
        if (root != null)
        {
            // test / portable mode: everything under one folder
            Home = root;
            AppData = Path.Combine(root, "AppData", "Roaming");
            LocalAppData = Path.Combine(root, "AppData", "Local");
            ProgramFiles = new string[0];
        }
        else
        {
            Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            ProgramFiles = new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)") }
                .Where(p => !string.IsNullOrEmpty(p)).ToArray();
        }
        SpicetifyDir = Path.Combine(LocalAppData, "spicetify");
        SpicetifyUserdata = Path.Combine(AppData, "spicetify");
        SpotifyDefault = Path.Combine(AppData, "Spotify");
        SpotifyUpdateDir = Path.Combine(LocalAppData, "Spotify", "Update");
        DataDir = Path.Combine(AppData, "SpotifyLauncher");
        CacheDir = Path.Combine(LocalAppData, "SpotifyLauncher");
        SettingsFile = Path.Combine(DataDir, "settings.json");
        HistoryFile = Path.Combine(DataDir, "history.json");
        LogFile = Path.Combine(CacheDir, "launcher.log");
        DownloadDir = Path.Combine(CacheDir, "downloads");
        SnapshotDir = Path.Combine(CacheDir, "snapshots");
    }
}

/// <summary>Time source that tests can replace.</summary>
public static class Clock
{
    public static Func<double> NowFn = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    public static Action<double> SleepFn = s => Thread.Sleep((int)(s * 1000));
    public static double Now => NowFn();
    public static void Sleep(double seconds) => SleepFn(seconds);
}

public class SemVer : IComparable<SemVer>
{
    public int Major, Minor, Patch;
    public SemVer(int a, int b, int c) { Major = a; Minor = b; Patch = c; }
    public int CompareTo(SemVer o)
    {
        if (o == null) return 1;
        int c = Major.CompareTo(o.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(o.Minor);
        return c != 0 ? c : Patch.CompareTo(o.Patch);
    }
    public static bool operator >(SemVer a, SemVer b) => a.CompareTo(b) > 0;
    public static bool operator <(SemVer a, SemVer b) => a.CompareTo(b) < 0;
    public static bool operator >=(SemVer a, SemVer b) => a.CompareTo(b) >= 0;
    public static bool operator <=(SemVer a, SemVer b) => a.CompareTo(b) <= 0;
    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

public static class Util
{
    public static void AtomicWrite(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
        try
        {
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
        }
    }

    // ------------------------------------------------------------------ INI
    static readonly Regex SectionRx = new Regex(@"^\s*\[([^\]]+)\]\s*$");
    static readonly Regex KeyValRx = new Regex(@"^\s*([^=;#\[][^=]*?)\s*=\s*(.*?)\s*$");

    /// <summary>Tolerant reader for config-xpui.ini. Section and key names are lower-cased.</summary>
    public static Dictionary<string, Dictionary<string, string>> ReadIni(string path)
    {
        var result = new Dictionary<string, Dictionary<string, string>>();
        string text;
        try { text = File.ReadAllText(path); } catch (Exception) { return result; }
        string section = "";
        foreach (string line in text.Split('\n'))
        {
            string ln = line.TrimEnd('\r');
            var m = SectionRx.Match(ln);
            if (m.Success)
            {
                section = m.Groups[1].Value.Trim().ToLowerInvariant();
                if (!result.ContainsKey(section)) result[section] = new Dictionary<string, string>();
                continue;
            }
            m = KeyValRx.Match(ln);
            if (m.Success && section != "")
                result[section][m.Groups[1].Value.Trim().ToLowerInvariant()] = m.Groups[2].Value.Trim().Trim('"');
        }
        return result;
    }

    public static string IniGet(Dictionary<string, Dictionary<string, string>> ini, string section, string key)
    {
        if (ini != null && ini.TryGetValue(section, out var sec) && sec.TryGetValue(key, out var v)) return v;
        return "";
    }

    public static List<string> SplitFlags(string value)
    {
        return (value ?? "").Split('|').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
    }

    // ------------------------------------------------------------------ versions
    static readonly Regex PrefsVersionRx = new Regex("^\\s*app\\.last-launched-version\\s*=\\s*\"?([^\"\\r\\n]+?)\"?\\s*$", RegexOptions.Multiline);

    public static string ReadSpotifyVersion(string prefs)
    {
        if (string.IsNullOrEmpty(prefs)) return "";
        try
        {
            var m = PrefsVersionRx.Match(File.ReadAllText(prefs));
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }
        catch (Exception) { return ""; }
    }

    /// <summary>"1.2.74.477.g3be53afe" becomes "1.2.74.477".</summary>
    public static string ShortVersion(string v)
    {
        if (string.IsNullOrEmpty(v)) return "unknown";
        return Regex.Replace(v, @"\.g[0-9a-f]{6,}$", "");
    }

    public static SemVer ParseSemver(string text)
    {
        var m = Regex.Match(text ?? "", @"(\d+)\.(\d+)\.(\d+)");
        if (!m.Success) return null;
        return new SemVer(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
    }

    // ------------------------------------------------------------------ Spotify's Apps folder
    static bool LooksPatched(string xpui)
    {
        try
        {
            if (File.Exists(Path.Combine(xpui, "helper", "spicetifyWrapper.js"))) return true;
            string index = Path.Combine(xpui, "index.html");
            if (File.Exists(index))
            {
                using (var fs = File.OpenRead(index))
                {
                    byte[] buf = new byte[262144];
                    int n = fs.Read(buf, 0, buf.Length);
                    if (Encoding.UTF8.GetString(buf, 0, n).IndexOf("spicetify", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
            }
            if (File.Exists(Path.Combine(xpui, "user.css")) || Directory.Exists(Path.Combine(xpui, "extensions"))) return true;
        }
        catch (Exception) { }
        return false;
    }

    /// <summary>"stock" | "applied" | "mixed" | "invalid" (mirrors spicetify's own STOCK/APPLIED/MIXED/INVALID).</summary>
    public static string ClassifyApps(string spotifyDir)
    {
        if (string.IsNullOrEmpty(spotifyDir)) return "invalid";
        string apps = Path.Combine(spotifyDir, "Apps");
        var spa = new List<string>();
        var dirs = new List<string>();
        try
        {
            foreach (string e in Directory.EnumerateFileSystemEntries(apps))
            {
                if (Directory.Exists(e)) dirs.Add(e);
                else if (e.EndsWith(".spa", StringComparison.OrdinalIgnoreCase)) spa.Add(e);
            }
        }
        catch (Exception) { return "invalid"; }
        if (spa.Count == 0 && dirs.Count == 0) return "invalid";
        string xpui = Path.Combine(apps, "xpui");
        bool patched = Directory.Exists(xpui) && LooksPatched(xpui);
        if (patched)
        {
            if (spa.Count == 0) return "applied";
            try
            {
                DateTime spaTime = spa.Select(p => File.GetLastWriteTimeUtc(p)).Max();
                string idx = Path.Combine(xpui, "index.html");
                DateTime patchedTime = File.Exists(idx) ? File.GetLastWriteTimeUtc(idx) : Directory.GetLastWriteTimeUtc(xpui);
                return (spaTime - patchedTime).TotalSeconds > 2 ? "mixed" : "applied";
            }
            catch (Exception) { return "mixed"; }
        }
        if (spa.Count > 0) return "stock";
        return File.Exists(Path.Combine(xpui, "index.html")) ? "applied" : "invalid";
    }

    /// <summary>Hash of the top-level files an update would touch (independent of spicetify's exact layout).</summary>
    public static string FingerprintApps(string spotifyDir)
    {
        if (string.IsNullOrEmpty(spotifyDir)) return "";
        var sb = new StringBuilder();
        try
        {
            string apps = Path.Combine(spotifyDir, "Apps");
            foreach (string e in Directory.EnumerateFileSystemEntries(apps).OrderBy(x => Path.GetFileName(x), StringComparer.Ordinal))
            {
                if (Directory.Exists(e)) sb.Append(Path.GetFileName(e)).Append("|d;");
                else
                {
                    var fi = new FileInfo(e);
                    sb.Append(fi.Name).Append('|').Append(fi.Length).Append('|').Append(new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds()).Append(';');
                }
            }
            string exe = Path.Combine(spotifyDir, "Spotify.exe");
            if (File.Exists(exe))
            {
                var fi = new FileInfo(exe);
                sb.Append("exe|").Append(fi.Length).Append('|').Append(new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds());
            }
        }
        catch (Exception) { return ""; }
        using (var sha = SHA1.Create())
        {
            byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexString(h).ToLowerInvariant().Substring(0, 16);
        }
    }

    public static string ReadTextTail(string path, int maxBytes = 60000)
    {
        try
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long size = fs.Length;
                if (size > maxBytes) fs.Seek(size - maxBytes, SeekOrigin.Begin);
                byte[] buf = new byte[Math.Min(size, maxBytes)];
                int n = fs.Read(buf, 0, buf.Length);
                return Encoding.UTF8.GetString(buf, 0, n);
            }
        }
        catch (Exception) { return ""; }
    }

    public static string HumanSize(long n)
    {
        double size = n;
        string[] units = { "B", "KB", "MB", "GB" };
        foreach (string u in units)
        {
            if (size < 1024 || u == "GB") return u == "B" ? $"{size:0} {u}" : $"{size:0.0} {u}";
            size /= 1024;
        }
        return n + " B";
    }

    public static string NowStamp() => DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
}

/// <summary>Persistent settings (JSON in %APPDATA%\SpotifyLauncher).</summary>
public class SettingsData
{
    public bool AutoRepair { get; set; } = true;
    public bool AutoBackup { get; set; } = true;
    public bool AutoUpdateSpicetify { get; set; } = true;
    public bool CloseAfterLaunch { get; set; } = false;
    public string BackupDir { get; set; } = "";
    public int KeepAutoBackups { get; set; } = 5;
    public int MonitorSeconds { get; set; } = 45;
    public bool AskBeforeRestart { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool LaunchAtSignIn { get; set; } = false;
    public bool CheckLauncherUpdates { get; set; } = true;
    public bool CalmMode { get; set; } = false;
    public bool BlockSpotifyUpdates { get; set; } = false;
    public int UpdateCheckHours { get; set; } = 6;
    public int AutoBackupDays { get; set; } = 7;
    public double LastAutoBackup { get; set; } = 0;
    public string AppliedFp { get; set; } = "";
    public string BlockedCli { get; set; } = "";
    public string UnstablePair { get; set; } = "";
    public string PrevCli { get; set; } = "";
    public double UpdateCheckedAt { get; set; } = 0;
    public string UpdateLatest { get; set; } = "";
    public string UpdateMaxSpotify { get; set; } = "";
    public string UpdateDigest { get; set; } = "";
    public string UpdateUrl { get; set; } = "";
}

public class Settings
{
    readonly string _path;
    readonly object _lock = new object();
    public SettingsData Data = new SettingsData();

    public Settings(string path)
    {
        _path = path;
        Load();
    }

    void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var d = JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(_path));
            if (d != null) Data = d;
        }
        catch (Exception)
        {
            try { File.Move(_path, Path.ChangeExtension(_path, ".corrupt"), true); } catch (Exception) { }
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            try { Util.AtomicWrite(_path, JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception) { }
        }
    }

    public bool AutoRepair => Data.AutoRepair;
    public bool AutoBackup => Data.AutoBackup;
    public bool AutoUpdateSpicetify => Data.AutoUpdateSpicetify;
    public bool CloseAfterLaunch => Data.CloseAfterLaunch;
    public int MonitorSeconds => Math.Max(20, Math.Min(180, Data.MonitorSeconds));
    public int KeepAutoBackups => Math.Max(1, Math.Min(50, Data.KeepAutoBackups));
    public bool AskBeforeRestart => Data.AskBeforeRestart;
    public bool CalmMode => Data.CalmMode;
    /// <summary>0 = never check on its own; otherwise how many hours may pass between checks.</summary>
    public int UpdateCheckHours => Data.UpdateCheckHours <= 0 ? 0 : Math.Max(1, Math.Min(720, Data.UpdateCheckHours));
    public int AutoBackupDays => Math.Max(1, Math.Min(90, Data.AutoBackupDays));
}
