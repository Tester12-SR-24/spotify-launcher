namespace SpotifyLauncher;

/// <summary>Safety net for repairs: copy Spotify's Apps folder first, put it back if the repair fails.</summary>
public class Snapshots
{
    const long MaxBytes = 700L * 1024 * 1024;
    readonly string _baseDir;
    readonly int _keep;

    public Snapshots(string baseDir, int keep = 2) { _baseDir = baseDir; _keep = keep; }

    static bool TooBig(string apps)
    {
        long total = 0;
        foreach (string f in Directory.EnumerateFiles(apps, "*", SearchOption.AllDirectories))
        {
            try { total += new FileInfo(f).Length; } catch (Exception) { }
            if (total > MaxBytes) return true;
        }
        return false;
    }

    public static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (string f in Directory.GetFiles(src))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (string d in Directory.GetDirectories(src))
            CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    public string Create(string spotifyDir, string label = "repair")
    {
        string apps = Path.Combine(spotifyDir, "Apps");
        try
        {
            if (!Directory.Exists(apps) || TooBig(apps)) return null;
            Prune();
            string dest = Path.Combine(_baseDir, $"apps-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{label}");
            CopyDir(apps, dest);
            return dest;
        }
        catch (Exception) { return null; }
    }

    public bool Restore(string snap, string spotifyDir)
    {
        if (string.IsNullOrEmpty(snap) || !Directory.Exists(snap)) return false;
        string apps = Path.Combine(spotifyDir, "Apps");
        try
        {
            try { if (Directory.Exists(apps)) Directory.Delete(apps, true); } catch (Exception) { }
            CopyDir(snap, apps);
            return true;
        }
        catch (Exception) { return false; }
    }

    public void Drop(string snap)
    {
        if (string.IsNullOrEmpty(snap)) return;
        try { if (Directory.Exists(snap)) Directory.Delete(snap, true); } catch (Exception) { }
    }

    public void Prune()
    {
        try
        {
            if (!Directory.Exists(_baseDir)) return;
            var old = new DirectoryInfo(_baseDir).GetDirectories("apps-*").OrderByDescending(d => d.LastWriteTimeUtc).ToList();
            foreach (var d in old.Skip(Math.Max(0, _keep - 1)))
            {
                try { d.Delete(true); } catch (Exception) { }
            }
        }
        catch (Exception) { }
    }
}
