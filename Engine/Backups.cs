using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpotifyLauncher;

public class BackupError : Exception
{
    public BackupError(string message) : base(message) { }
}

public class BackupRow
{
    public string Name = "", Size = "", When = "", Kind = "manual";
    public long Bytes;
    public double Modified;
}

/// <summary>Backups of the Spicetify user folder (config, themes, extensions, custom apps).</summary>
public class BackupManager
{
    static readonly string[] Exclude = { "backup", "extracted" };
    const string Manifest = "launcher-backup.json";
    const long MaxUncompressed = 2L * 1024 * 1024 * 1024;
    static readonly Regex NameRx = new Regex(@"^[\w .()\-]+\.zip$");

    readonly Env _env;
    readonly Settings _settings;
    readonly string _documents;

    public BackupManager(Env env, Settings settings, string documentsDir)
    {
        _env = env; _settings = settings; _documents = documentsDir;
    }

    public string Folder()
    {
        string custom = (_settings.Data.BackupDir ?? "").Trim();
        string path = custom.Length > 0 ? custom : Path.Combine(_documents, "Spotify Launcher", "Backups");
        Directory.CreateDirectory(path);
        return path;
    }

    public string Resolve(string name)
    {
        string baseName = Path.GetFileName(name ?? "");
        if (string.IsNullOrEmpty(baseName) || baseName != name || !NameRx.IsMatch(baseName))
            throw new BackupError("That isn't a valid backup name.");
        string path = Path.Combine(Folder(), baseName);
        if (!File.Exists(path)) throw new BackupError("That backup no longer exists.");
        return path;
    }

    static bool SafeMember(string name)
    {
        string n = name.Replace('\\', '/');
        if (n.StartsWith("/") || Regex.IsMatch(n, @"^[A-Za-z]:")) return false;
        return !n.Split('/').Contains("..");
    }

    // ------------------------------------------------------------------ create
    public string Create(string userdata, string kind = "manual", Dictionary<string, string> meta = null)
    {
        if (!Directory.Exists(userdata)) throw new BackupError("There is no Spicetify folder to back up yet.");
        var entries = Directory.EnumerateFileSystemEntries(userdata)
            .Where(p =>
            {
                string n = Path.GetFileName(p);
                return !Exclude.Contains(n.ToLowerInvariant()) && !n.StartsWith(".restore-", StringComparison.Ordinal);
            })
            .OrderBy(p => p, StringComparer.Ordinal).ToList();
        if (entries.Count == 0) throw new BackupError("The Spicetify folder is empty, so there is nothing to back up.");

        string suffix = kind == "auto" ? "_auto" : "";
        string dest = Path.Combine(Folder(), $"Spicetify-Backup_{Util.NowStamp()}{suffix}.zip");
        int n2 = 2;
        while (File.Exists(dest))
        {
            dest = Path.Combine(Folder(), $"Spicetify-Backup_{Util.NowStamp()}-{n2}{suffix}.zip");
            n2++;
        }
        string tmp = dest + ".part";
        int skipped = 0, count = 0;
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            foreach (string entry in entries)
            {
                var files = new List<string>();
                if (File.Exists(entry)) files.Add(entry);
                else files.AddRange(Directory.EnumerateFileSystemEntries(entry, "*", SearchOption.AllDirectories));
                foreach (string f in files)
                {
                    string rel = Path.GetRelativePath(userdata, f).Replace('\\', '/');
                    try
                    {
                        if (Directory.Exists(f)) zip.CreateEntry(rel.TrimEnd('/') + "/");
                        else { zip.CreateEntryFromFile(f, rel, CompressionLevel.Optimal); count++; }
                    }
                    catch (Exception) { skipped++; }
                }
            }
            var info = new Dictionary<string, object>
            {
                ["app"] = "SpotifyLauncher", ["version"] = 1, ["launcher"] = AppInfo.Version, ["kind"] = kind,
                ["created"] = DateTime.Now.ToString("s"), ["source"] = userdata, ["files"] = count, ["skipped"] = skipped,
            };
            if (meta != null) foreach (var kv in meta) info[kv.Key] = kv.Value;
            var me = zip.CreateEntry(Manifest);
            using (var w = new StreamWriter(me.Open(), new UTF8Encoding(false)))
                w.Write(JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
        }
        File.Move(tmp, dest, true);
        if (kind == "auto")
        {
            _settings.Data.LastAutoBackup = Clock.Now;
            _settings.Save();
            PruneAuto();
        }
        return dest;
    }

    public void PruneAuto()
    {
        int keep = _settings.KeepAutoBackups;
        var autos = new DirectoryInfo(Folder()).GetFiles("Spicetify-Backup_*_auto.zip").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        foreach (var f in autos.Skip(keep))
        {
            try { f.Delete(); } catch (Exception) { }
        }
    }

    // ------------------------------------------------------------------ list / delete / import
    public List<BackupRow> List()
    {
        var rows = new List<BackupRow>();
        foreach (var f in new DirectoryInfo(Folder()).GetFiles("Spicetify-Backup_*.zip"))
        {
            rows.Add(new BackupRow
            {
                Name = f.Name,
                Bytes = f.Length,
                Size = Util.HumanSize(f.Length),
                Modified = new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeSeconds(),
                When = f.LastWriteTime.ToString("MMM dd, yyyy 'at' HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                Kind = f.Name.EndsWith("_auto.zip", StringComparison.Ordinal) ? "auto" : "manual",
            });
        }
        return rows.OrderByDescending(r => r.Modified).ToList();
    }

    public void Delete(string name) => File.Delete(Resolve(name));

    public string ImportFile(string sourcePath)
    {
        string baseName = Regex.Replace(Path.GetFileName(sourcePath ?? "imported.zip"), @"[^\w .()\-]", "_");
        if (!baseName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) baseName += ".zip";
        if (!baseName.StartsWith("Spicetify-Backup_", StringComparison.Ordinal))
            baseName = $"Spicetify-Backup_{Util.NowStamp()}_imported.zip";
        string dest = Path.Combine(Folder(), baseName);
        if (File.Exists(dest)) dest = Path.Combine(Folder(), $"Spicetify-Backup_{Util.NowStamp()}-{Environment.TickCount % 100000}_imported.zip");
        string tmp = dest + ".part";
        File.Copy(sourcePath, tmp, true);
        try { Validate(tmp); }
        catch (Exception) { try { File.Delete(tmp); } catch (Exception) { } throw; }
        File.Move(tmp, dest, true);
        return dest;
    }

    // ------------------------------------------------------------------ restore
    public void Validate(string path)
    {
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(path); }
        catch (Exception) { throw new BackupError("That file isn't a valid zip archive."); }
        using (zip)
        {
            long total = 0;
            var tops = new HashSet<string>();
            foreach (var e in zip.Entries)
            {
                if (!SafeMember(e.FullName)) throw new BackupError("That archive contains unsafe paths, so I won't open it.");
                total += e.Length;
                tops.Add(e.FullName.Replace('\\', '/').Split('/')[0].ToLowerInvariant());
            }
            if (total > MaxUncompressed) throw new BackupError("That archive is unexpectedly huge, so I won't open it.");
            if (!tops.Contains("config-xpui.ini") && !tops.Contains(Manifest))
                throw new BackupError("That doesn't look like a Spicetify backup (no config-xpui.ini inside).");
        }
    }

    static Dictionary<string, Dictionary<string, string>> RawValues(string text, Dictionary<string, string[]> wanted)
    {
        var result = new Dictionary<string, Dictionary<string, string>>();
        string section = "";
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            var m = Regex.Match(line, @"^\s*\[([^\]]+)\]\s*$");
            if (m.Success) { section = m.Groups[1].Value.Trim().ToLowerInvariant(); continue; }
            m = Regex.Match(line, @"^\s*([^=;#\[][^=]*?)\s*=\s*(.*?)\s*$");
            if (m.Success && wanted.ContainsKey(section) && wanted[section].Contains(m.Groups[1].Value.Trim().ToLowerInvariant()))
            {
                if (!result.ContainsKey(section)) result[section] = new Dictionary<string, string>();
                result[section][m.Groups[1].Value.Trim().ToLowerInvariant()] = m.Groups[2].Value;
            }
        }
        return result;
    }

    static readonly Dictionary<string, string[]> Preserve = new Dictionary<string, string[]>
    {
        ["backup"] = new[] { "version", "with" },
        ["setting"] = new[] { "spotify_path", "prefs_path" },
    };

    /// <summary>Keep this PC's Spotify paths and spicetify's backup bookkeeping when restoring a config.</summary>
    public static string MergeConfig(string restored, string current)
    {
        var keep = RawValues(current, Preserve);
        string section = "";
        string[] lines = restored.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = Regex.Match(lines[i], @"^\s*\[([^\]]+)\]\s*$");
            if (m.Success) { section = m.Groups[1].Value.Trim().ToLowerInvariant(); continue; }
            m = Regex.Match(lines[i], @"^(\s*)([^=;#\[][^=]*?)(\s*=\s*)(.*)$");
            if (m.Success && Preserve.ContainsKey(section))
            {
                string key = m.Groups[2].Value.Trim().ToLowerInvariant();
                if (Preserve[section].Contains(key) && keep.ContainsKey(section) && keep[section].ContainsKey(key))
                    lines[i] = m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value + keep[section][key];
            }
        }
        return string.Join("\n", lines).TrimEnd('\n') + "\n";
    }

    static void MovePath(string src, string dst)
    {
        if (Directory.Exists(src)) Directory.Move(src, dst);
        else File.Move(src, dst, true);
    }

    static void DeletePath(string p)
    {
        try
        {
            if (Directory.Exists(p)) Directory.Delete(p, true);
            else if (File.Exists(p)) File.Delete(p);
        }
        catch (Exception) { }
    }

    /// <summary>Replace the matching entries of the Spicetify folder with the ones in the zip (with rollback).</summary>
    public List<string> Restore(string zipPath, string userdata)
    {
        Validate(zipPath);
        string stamp = Util.NowStamp();
        string parent = Path.GetDirectoryName(userdata.TrimEnd('\\', '/')) ?? userdata;
        string staging = Path.Combine(parent, ".restore-new-" + stamp);
        string old = Path.Combine(userdata, ".restore-old-" + stamp);
        Directory.CreateDirectory(userdata);
        try
        {
            Directory.CreateDirectory(staging);
            ZipFile.ExtractToDirectory(zipPath, staging, true);
            var incoming = Directory.EnumerateFileSystemEntries(staging)
                .Where(p => Path.GetFileName(p) != Manifest && !Exclude.Contains(Path.GetFileName(p).ToLowerInvariant())).ToList();
            if (incoming.Count == 0) throw new BackupError("The backup is empty.");

            string currentCfg = Path.Combine(userdata, "config-xpui.ini");
            string newCfg = Path.Combine(staging, "config-xpui.ini");
            if (File.Exists(newCfg) && File.Exists(currentCfg))
                File.WriteAllText(newCfg, MergeConfig(File.ReadAllText(newCfg), File.ReadAllText(currentCfg)), new UTF8Encoding(false));

            Directory.CreateDirectory(old);
            var moved = new List<(string target, string saved)>();
            var restored = new List<string>();
            try
            {
                foreach (string item in incoming)
                {
                    string name = Path.GetFileName(item);
                    string target = Path.Combine(userdata, name);
                    if (Directory.Exists(target) || File.Exists(target))
                    {
                        string saved = Path.Combine(old, name);
                        MovePath(target, saved);
                        moved.Add((target, saved));
                    }
                    MovePath(item, target);
                    restored.Add(name);
                }
            }
            catch (Exception)
            {
                for (int i = moved.Count - 1; i >= 0; i--)
                {
                    try { DeletePath(moved[i].target); MovePath(moved[i].saved, moved[i].target); } catch (Exception) { }
                }
                throw;
            }
            DeletePath(old);
            return restored;
        }
        finally
        {
            DeletePath(staging);
            try { if (Directory.Exists(old) && !Directory.EnumerateFileSystemEntries(old).Any()) Directory.Delete(old); } catch (Exception) { }
        }
    }
}
