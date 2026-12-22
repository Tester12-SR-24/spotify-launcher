namespace SpotifyLauncher;

/// <summary>Minimal rotating file log (%LOCALAPPDATA%\SpotifyLauncher\launcher.log).</summary>
public static class Log
{
    static string _path;
    static readonly object Gate = new object();

    public static void Init(Env env)
    {
        _path = env.LogFile;
        try { Directory.CreateDirectory(Path.GetDirectoryName(_path)); } catch (Exception) { }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string message) => Write("ERROR", message);

    static void Write(string level, string message)
    {
        if (_path == null) return;
        lock (Gate)
        {
            try
            {
                var fi = new FileInfo(_path);
                if (fi.Exists && fi.Length > 512 * 1024) File.Move(_path, _path + ".1", true);
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  [{level}] {message}{Environment.NewLine}");
            }
            catch (Exception) { }
        }
    }
}
