using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpotifyLauncher;

/// <summary>
/// The brains: detect problems, repair them, launch Spotify the way you asked.
/// Orchestrates the official spicetify CLI, verifies every change by looking at the files afterwards,
/// never runs elevated, and never touches anything outside Spotify / spicetify folders.
/// </summary>
public partial class Core
{
    public const int SupportedMajor = 2;
    public const string PinnedSpicetify = "2.45.3";
    const string SpotifyInstallerUrl = "https://download.scdn.co/SpotifyFullSetup.exe";
    const string GithubReleases = "https://api.github.com/repos/spicetify/cli/releases?per_page=40";
    const string GithubLatest = "https://github.com/spicetify/cli/releases/latest";

    public readonly Env env;
    public readonly SystemOps system;
    public readonly Settings settings;
    public readonly ICoreIO io;
    public readonly Http http;
    public readonly BackupManager backups;
    public readonly History history;
    public readonly Snapshots snapshots;
    public Snap Last = new Snap();
    CliInfo _cliInfo;
    string _justUpdated = "";

    public Core(Env env, SystemOps system, Settings settings, ICoreIO io, Http http = null)
    {
        this.env = env; this.system = system; this.settings = settings; this.io = io;
        this.http = http ?? new Http();
        backups = new BackupManager(env, settings, system.DocumentsDir());
        history = new History(env.HistoryFile);
        snapshots = new Snapshots(env.SnapshotDir);
    }

    static string AssetUrl(string v, string arch) =>
        $"https://github.com/spicetify/cli/releases/download/v{v}/spicetify-{v}-windows-{arch}.zip";

    static bool Gt(string a, string b)
    {
        SemVer x = Util.ParseSemver(a), y = Util.ParseSemver(b);
        return x != null && y != null && x > y;
    }

    // ===================================================================== small helpers
    static readonly Regex SpinnerFrame = new Regex(@"^\s*[-\\|/]\s+\S");

    void Log(string level, string msg) => io.Log(level, msg);

    void ClosedOrRaise()
    {
        if (!system.SpotifyRunning()) return;
        Log("info", "Closing Spotify...");
        if (!system.KillSpotify())
            throw new LauncherError("I couldn't close Spotify.", "Close it from the tray icon or Task Manager, then try again.");
        io.Changed();
    }

    void BlockIfAdmin(Snap s)
    {
        if (s.Admin)
            throw new LauncherError("Spotify Launcher is running as administrator.",
                "Spicetify refuses to run elevated (it can leave Spotify with a blank window). Close this and start the launcher normally, without 'Run as administrator'.");
    }

    RunResult Cli(IEnumerable<string> args, double timeout = 300)
    {
        string cli = FindCli();
        if (cli == null) throw new LauncherError("Spicetify isn't installed.");
        var list = args.ToList();
        var argv = new List<string> { cli };
        if (!(list.Count > 0 && list[0] == "config")) argv.Add("-n");
        argv.AddRange(list);
        return system.Run(argv, timeout, null, ln =>
        {
            if (!SpinnerFrame.IsMatch(ln)) Log("dim", ln);     // the finished "success ..." line says the same thing
        });
    }

    void AutoBackup(string reason, bool force = false)
    {
        if (!(force || settings.AutoBackup)) return;
        string userdata = Last.Userdata != "" ? Last.Userdata : env.SpicetifyUserdata;
        try
        {
            string path = backups.Create(userdata, "auto", new Dictionary<string, string> { ["reason"] = reason });
            Log("dim", "Saved a safety backup: " + Path.GetFileName(path));
        }
        catch (BackupError) { }
        catch (IOException ex) { Log("dim", "(Skipped the safety backup: " + ex.Message + ")"); }
    }

    /// <summary>Called from the background loop so scheduled backups also happen while the launcher sits in the tray.</summary>
    public void RunScheduledBackup()
    {
        try { ScheduledBackup(); }
        catch (Exception ex) { Log("dim", "(Scheduled backup skipped: " + ex.Message + ")"); }
    }

    void ScheduledBackup()
    {
        if (!settings.AutoBackup || Clock.Now - settings.Data.LastAutoBackup <= settings.AutoBackupDays * 86400.0) return;
        string userdata = Last.Userdata != "" ? Last.Userdata : env.SpicetifyUserdata;
        bool hasContent = new[] { "Themes", "Extensions", "CustomApps" }.Any(sub =>
        {
            string d = Path.Combine(userdata, sub);
            return Directory.Exists(d) && Directory.EnumerateFileSystemEntries(d).Any();
        });
        if (hasContent) AutoBackup("scheduled");
    }

    void RecordApplied(string spotifyDir)
    {
        settings.Data.AppliedFp = string.IsNullOrEmpty(spotifyDir) ? "" : Util.FingerprintApps(spotifyDir);
        settings.Save();
    }

    // ===================================================================== detection
    public string FindCli()
    {
        var cands = new List<string> { Path.Combine(env.SpicetifyDir, "spicetify.exe") };
        string onPath = WhichOnPath("spicetify.exe");
        if (onPath != null) cands.Add(onPath);
        cands.Add(Path.Combine(env.Home, "scoop", "shims", "spicetify.exe"));
        cands.Add(Path.Combine(env.Home, "spicetify-cli", "spicetify.exe"));
        foreach (string c in cands)
        {
            try { if (File.Exists(c)) return c; } catch (Exception) { }
        }
        return null;
    }

    static string WhichOnPath(string fileName)
    {
        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim().Trim('"'), fileName);
                if (File.Exists(candidate)) return candidate;
            }
            catch (Exception) { }
        }
        return null;
    }

    CliInfo ProbeCli(string cli, bool refresh = false)
    {
        long ticks = 0, size = 0;
        try { var fi = new FileInfo(cli); ticks = fi.LastWriteTimeUtc.Ticks; size = fi.Length; }
        catch (Exception) { return new CliInfo { Path = cli }; }
        var c = _cliInfo;
        if (c != null && !refresh && c.Path == cli && c.SigTicks == ticks && c.SigSize == size) return c;

        RunResult r = system.Run(new[] { cli, "-v" }, 20);
        SemVer sv = r.Ok ? Util.ParseSemver(r.Output) : null;
        string version = sv != null ? sv.ToString() : "";
        string cfg = "";
        if (version != "")
        {
            RunResult r2 = system.Run(new[] { cli, "-c" }, 20);
            foreach (string line in Enumerable.Reverse(r2.Output.Split('\n')))
            {
                string t = line.Trim();
                if (t.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) { cfg = t; break; }
            }
        }
        _cliInfo = new CliInfo { Path = cli, Version = version, Config = cfg, SigTicks = ticks, SigSize = size };
        return _cliInfo;
    }

    string FindSpotify(Dictionary<string, Dictionary<string, string>> ini)
    {
        var cands = new List<string>();
        string configured = Util.IniGet(ini, "setting", "spotify_path").Trim();
        if (configured != "") cands.Add(configured);
        cands.Add(env.SpotifyDefault);
        string reg = system.SpotifyRegistryDir();
        if (!string.IsNullOrEmpty(reg)) cands.Add(reg);
        cands.Add(Path.Combine(env.LocalAppData, "Spotify"));
        foreach (string pf in env.ProgramFiles) cands.Add(Path.Combine(pf, "Spotify"));
        cands.Add(Path.Combine(env.Home, "scoop", "apps", "spotify", "current"));
        foreach (string c in cands)
        {
            try { if (File.Exists(Path.Combine(c, "Spotify.exe"))) return c; } catch (Exception) { }
        }
        return null;
    }

    bool PendingUpdateStaged()
    {
        try
        {
            string d = env.SpotifyUpdateDir;
            if (!Directory.Exists(d)) return false;
            int i = 0;
            foreach (string f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            {
                if (new FileInfo(f).Length > 0) return true;
                if (++i > 400) break;
            }
        }
        catch (Exception) { }
        return false;
    }

    public Snap Inspect(bool probeCli = true)
    {
        var s = new Snap();
        s.Admin = system.IsAdmin();
        s.Running = system.SpotifyRunning();
        string cli = FindCli();
        string cfg = Path.Combine(env.SpicetifyUserdata, "config-xpui.ini");
        if (cli != null)
        {
            s.CliPath = cli;
            CliInfo info = (probeCli || _cliInfo != null) ? ProbeCli(cli, false) : new CliInfo();
            s.CliVersion = info.Version ?? "";
            if (!string.IsNullOrEmpty(info.Config)) cfg = info.Config;
        }
        s.CliSupported = s.CliVersion == "" || int.Parse(s.CliVersion.Split('.')[0]) == SupportedMajor;
        s.ConfigPath = cfg;
        s.ConfigExists = File.Exists(cfg);
        s.Userdata = Path.GetDirectoryName(cfg) ?? env.SpicetifyUserdata;
        s.Ini = s.ConfigExists ? Util.ReadIni(cfg) : new Dictionary<string, Dictionary<string, string>>();
        s.CfgSpotifyPath = Util.IniGet(s.Ini, "setting", "spotify_path");
        s.CfgPrefsPath = Util.IniGet(s.Ini, "setting", "prefs_path");
        s.LaunchFlags = Util.SplitFlags(Util.IniGet(s.Ini, "setting", "spotify_launch_flags"));
        s.BackupVersion = Util.IniGet(s.Ini, "backup", "version");

        s.StoreInstalled = system.StoreSpotifyInstalled();
        string sp = FindSpotify(s.Ini);
        if (sp != null)
        {
            s.SpotifyDir = sp;
            s.SpotifyExe = Path.Combine(sp, "Spotify.exe");
            s.SpotifyEdition = "desktop";
            string prefs = null;
            foreach (string cand in new[] { s.CfgPrefsPath, Path.Combine(sp, "prefs"), Path.Combine(env.AppData, "Spotify", "prefs") })
            {
                if (!string.IsNullOrEmpty(cand) && File.Exists(cand)) { prefs = cand; break; }
            }
            if (prefs != null)
            {
                s.PrefsPath = prefs;
                s.SpotifyVersion = Util.ReadSpotifyVersion(prefs);
            }
            s.AppsState = Util.ClassifyApps(sp);
            s.Fp = Util.FingerprintApps(sp);
        }
        else if (s.StoreInstalled)
        {
            s.SpotifyEdition = "store";
        }

        string backupDir = Path.Combine(s.Userdata, "Backup");
        bool hasFiles = Directory.Exists(backupDir) && Directory.EnumerateFiles(backupDir, "*", SearchOption.AllDirectories).Any();
        if (s.BackupVersion == "" || !hasFiles) s.BackupStatus = "empty";
        else if (s.SpotifyVersion != "" && s.BackupVersion != s.SpotifyVersion) s.BackupStatus = "outdated";
        else s.BackupStatus = "ok";
        s.PendingUpdate = PendingUpdateStaged();
        Last = s;
        return s;
    }

    /// <summary>Spotify is installed, spicetify is healthy, and its changes are applied to Spotify.</summary>
    public bool IsReady(Snap s)
    {
        if (s.SpotifyEdition != "desktop" || s.CliPath == "" || !s.CliSupported || s.BackupStatus != "ok") return false;
        if (s.AppsState == "applied") return true;
        string known = settings.Data.AppliedFp;
        return known != "" && s.Fp != "" && s.Fp == known;
    }

    public string Mode(Snap s)
    {
        if (s.SpotifyEdition == "none") return "none";
        if (IsReady(s)) return "spicetify";
        if (s.AppsState == "stock") return "vanilla";
        return s.SpotifyEdition == "desktop" ? "attention" : "unknown";
    }

    CheckRow Row(string key, string label, string status, string detail) =>
        new CheckRow { Key = key, Label = label, Status = status, Detail = detail };

    public List<CheckRow> Describe(Snap s)
    {
        var rows = new List<CheckRow>();
        string sv = s.SpotifyVersion != "" ? Util.ShortVersion(s.SpotifyVersion) : "";
        if (s.SpotifyEdition == "desktop")
        {
            string extra = s.PendingUpdate ? " \u00B7 update waiting" : "";
            rows.Add(Row("spotify", "Spotify", "ok", "Desktop app" + (sv != "" ? " \u00B7 " + sv : "") + extra));
        }
        else if (s.SpotifyEdition == "store") rows.Add(Row("spotify", "Spotify", "warn", "Microsoft Store version (limited support)"));
        else rows.Add(Row("spotify", "Spotify", "bad", "Not installed"));

        if (s.CliPath == "") rows.Add(Row("cli", "Spicetify", "bad", "Not installed yet"));
        else if (s.CliVersion == "") rows.Add(Row("cli", "Spicetify", "warn", "Installed, but it won't start"));
        else if (!s.CliSupported) rows.Add(Row("cli", "Spicetify", "warn", $"v{s.CliVersion} (this launcher manages v2)"));
        else rows.Add(Row("cli", "Spicetify", "ok", "v" + s.CliVersion));

        rows.Add(Row("config", "Configuration", s.ConfigExists ? "ok" : "warn", s.ConfigExists ? "Ready" : "Not created yet"));

        if (s.BackupStatus == "ok") rows.Add(Row("backup", "Spotify backup", "ok", sv != "" ? "Matches Spotify " + sv : "Present"));
        else if (s.BackupStatus == "outdated") rows.Add(Row("backup", "Spotify backup", "warn", "Older than Spotify " + sv));
        else rows.Add(Row("backup", "Spotify backup", "warn", "Not created yet"));

        if (s.SpotifyEdition != "desktop") rows.Add(Row("applied", "Spicetify applied", "idle", "Waiting for Spotify"));
        else if (IsReady(s)) rows.Add(Row("applied", "Spicetify applied", "ok", "Spotify is modded"));
        else if (s.AppsState == "stock") rows.Add(Row("applied", "Spicetify applied", "idle", "Off, Spotify is unmodded"));
        else if (s.AppsState == "mixed") rows.Add(Row("applied", "Spicetify applied", "bad", "Leftovers from a Spotify update"));
        else if (s.AppsState == "invalid") rows.Add(Row("applied", "Spicetify applied", "bad", "Spotify's files look damaged"));
        else rows.Add(Row("applied", "Spicetify applied", "warn", "Needs re-applying"));
        return rows;
    }

    public UpdateInfo UpdatePublic(Snap s)
    {
        string latest = settings.Data.UpdateLatest ?? "";
        bool avail = latest != "" && s.CliVersion != "" && Gt(latest, s.CliVersion) && latest != settings.Data.BlockedCli;
        return new UpdateInfo
        {
            Latest = latest, Installed = s.CliVersion, Available = avail, Checked = settings.Data.UpdateCheckedAt,
            MaxSpotify = settings.Data.UpdateMaxSpotify ?? "",
        };
    }

    public List<Notice> Notices(Snap s)
    {
        var outList = new List<Notice>();
        LauncherRelease launcher = PendingLauncher;
        if (launcher != null)
            outList.Add(new Notice { Id = "launcher", Level = "info", Text = $"A new Spotify Launcher build is available (v{launcher.Version}).", Action = "Update", Job = "update_launcher" });
        UpdateInfo up = UpdatePublic(s);
        if (up.Available && s.CliSupported)
            outList.Add(new Notice { Id = "update", Level = "info", Text = $"Spicetify v{up.Latest} is out. You have v{up.Installed}.", Action = "Update", Job = "update_cli" });
        SemVer mx = Util.ParseSemver(up.MaxSpotify);
        SemVer sp = s.SpotifyVersion != "" ? Util.ParseSemver(Util.ShortVersion(s.SpotifyVersion)) : null;
        if (mx != null && sp != null && sp > mx)
            outList.Add(new Notice { Id = "compat", Level = "warn", Text = $"Spotify {Util.ShortVersion(s.SpotifyVersion)} is newer than the newest version Spicetify lists support for ({up.MaxSpotify}). It may act up until Spicetify catches up." });
        if (s.PendingUpdate && s.SpotifyEdition == "desktop")
            outList.Add(new Notice { Id = "pending", Level = "info", Text = "A Spotify update is waiting. Spicetify will be re-applied once it installs." });
        string pair = Util.ShortVersion(s.SpotifyVersion) + "|" + s.CliVersion;
        if (s.SpotifyVersion != "" && settings.Data.UnstablePair == pair)
            outList.Add(new Notice { Id = "unstable", Level = "warn", Text = "Spicetify crashed Spotify on this exact version pair before. You'll be asked before it is used again." });
        return outList;
    }

    public AppState State(bool probeCli = true)
    {
        Snap s = Inspect(probeCli);
        return BuildState(s);
    }

    public AppState BuildState(Snap s)
    {
        return new AppState
        {
            Checks = Describe(s), Mode = Mode(s), Ready = IsReady(s), Running = s.Running, Admin = s.Admin, PendingUpdate = s.PendingUpdate,
            CliSupported = s.CliSupported, SpotifyEdition = s.SpotifyEdition,
            SpotifyVersion = s.SpotifyVersion != "" ? Util.ShortVersion(s.SpotifyVersion) : "", SpotifyDir = s.SpotifyDir, SpotifyApps = s.AppsState,
            CliPath = s.CliPath, CliVersion = s.CliVersion, BackupStatus = s.BackupStatus,
            BackupVersion = s.BackupVersion != "" ? Util.ShortVersion(s.BackupVersion) : "",
            Update = UpdatePublic(s), Notices = Notices(s),
            BackupsPath = backups.Folder(), LogPath = env.LogFile, UserdataPath = s.Userdata,
            Backups = backups.List().Take(30).ToList(),
            AutoRepair = settings.AutoRepair, AutoBackup = settings.AutoBackup, AutoUpdateSpicetify = settings.AutoUpdateSpicetify,
            CloseAfterLaunch = settings.CloseAfterLaunch, BackupDirSetting = settings.Data.BackupDir ?? "",
            AskBeforeRestart = settings.AskBeforeRestart, CalmMode = settings.CalmMode, StartAtSignIn = system.AutostartEnabled(),
            CloseToTray = settings.Data.CloseToTray, LaunchAtSignIn = settings.Data.LaunchAtSignIn, CheckLauncherUpdates = settings.Data.CheckLauncherUpdates,
            BlockSpotifyUpdates = settings.Data.BlockSpotifyUpdates, UpdateCheckHours = settings.UpdateCheckHours,
            AutoBackupDays = settings.AutoBackupDays, KeepAutoBackups = settings.KeepAutoBackups, MonitorSeconds = settings.MonitorSeconds,
            LaunchFlagsText = string.Join(" ", s.LaunchFlags),
        };
    }

    // ===================================================================== releases and updates
    static string JStr(JsonElement e, string name)
    {
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
    }

    static bool JBool(JsonElement e, string name)
    {
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    }

    /// <summary>Newest stable v2.x release (v3 is a different program, so it is never chosen).</summary>
    public ReleaseInfo FetchRelease(double timeout = 20)
    {
        string arch = system.MachineArch();
        try
        {
            JsonElement arr = http.GetJson(GithubReleases, timeout);
            SemVer best = null;
            JsonElement bestRel = default(JsonElement);
            bool found = false;
            if (arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement rel in arr.EnumerateArray())
                {
                    if (JBool(rel, "draft") || JBool(rel, "prerelease")) continue;
                    var m = Regex.Match(JStr(rel, "tag_name"), @"^v(2)\.(\d+)\.(\d+)$");
                    if (!m.Success) continue;
                    var t = new SemVer(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
                    if (best == null || t > best) { best = t; bestRel = rel; found = true; }
                }
            }
            if (found)
            {
                string version = best.ToString();
                string url = AssetUrl(version, arch), digest = "";
                if (bestRel.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement a in assets.EnumerateArray())
                    {
                        if (!JStr(a, "name").EndsWith($"windows-{arch}.zip", StringComparison.Ordinal)) continue;
                        string dl = JStr(a, "browser_download_url");
                        if (dl != "") url = dl;
                        string d = JStr(a, "digest").ToLowerInvariant();
                        if (d.StartsWith("sha256:", StringComparison.Ordinal)) digest = d.Substring(7);
                    }
                }
                return new ReleaseInfo { Version = version, Url = url, Digest = digest, Source = "github", Body = JStr(bestRel, "body") };
            }
        }
        catch (NetError) { }
        catch (InvalidOperationException) { }
        try
        {
            var m = Regex.Match(http.FinalUrl(GithubLatest, timeout), @"/tag/v(2\.\d+\.\d+)$");
            if (m.Success)
                return new ReleaseInfo { Version = m.Groups[1].Value, Url = AssetUrl(m.Groups[1].Value, arch), Source = "github" };
        }
        catch (NetError) { }
        return new ReleaseInfo { Version = PinnedSpicetify, Url = AssetUrl(PinnedSpicetify, arch), Source = "pinned" };
    }

    /// <summary>Release notes say which Spotify versions a build supports ("1.2.14 -> 1.3.3").</summary>
    public static string ParseMaxSpotify(string body)
    {
        foreach (string line in (body ?? "").Split('\n'))
        {
            string low = line.ToLowerInvariant();
            if (!low.Contains("spotify") || !low.Contains("windows")) continue;
            var m = Regex.Match(line, @"(\d+\.\d+\.\d+)\s*(?:->|\u2192|\u2013|\u2014|-|to)\s*(\d+\.\d+\.\d+)");
            if (m.Success) return m.Groups[2].Value;
        }
        return "";
    }

    /// <summary>Is a newer stable Spicetify out? Cached for six hours; never throws.</summary>
    public UpdateInfo CheckUpdate(bool force = false, double timeout = 8)
    {
        var d = settings.Data;
        int hours = settings.UpdateCheckHours;
        bool stale = hours > 0 && (d.UpdateLatest == "" || Clock.Now - d.UpdateCheckedAt > hours * 3600.0);
        if (force || stale)
        {
            ReleaseInfo rel;
            try { rel = FetchRelease(timeout); }
            catch (Exception) { rel = new ReleaseInfo(); }
            if (rel.Source != "pinned")
            {
                d.UpdateCheckedAt = Clock.Now;
                d.UpdateLatest = rel.Version;
                d.UpdateDigest = rel.Digest;
                d.UpdateUrl = rel.Url;
                string mx = ParseMaxSpotify(rel.Body);
                if (mx != "") d.UpdateMaxSpotify = mx;
                settings.Save();
            }
        }
        string cli = FindCli();
        string installed = cli != null ? ProbeCli(cli).Version : "";
        string latest = d.UpdateLatest ?? "";
        bool avail = Gt(latest, installed) && latest != d.BlockedCli;
        return new UpdateInfo { Latest = latest, Installed = installed ?? "", MaxSpotify = d.UpdateMaxSpotify ?? "", Available = avail, Offline = latest == "", Checked = d.UpdateCheckedAt };
    }

    void VerifyDigest(string path, string digest)
    {
        if (string.IsNullOrEmpty(digest))
        {
            Log("dim", "GitHub didn't publish a checksum for this download, so only the zip's integrity was checked.");
            return;
        }
        string actual;
        using (var fs = File.OpenRead(path))
        using (var sha = SHA256.Create())
            actual = Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
        if (actual != digest.ToLowerInvariant())
            throw new LauncherError("The Spicetify download didn't match GitHub's checksum, so I threw it away.",
                "This can happen on a flaky connection or behind a filtering proxy. Try again.");
        Log("dim", "Checksum verified (SHA-256).");
    }

    public string InstallCli(bool force = false, ReleaseInfo info = null)
    {
        io.Progress(0.08, "Looking up the latest Spicetify");
        info = info ?? FetchRelease();
        string version = info.Version;
        if (info.Source == "pinned") Log("warn", $"Couldn't reach GitHub to check versions, using v{version}.");
        string cur = FindCli();
        string have = "";
        if (cur != null)
        {
            have = ProbeCli(cur, true).Version ?? "";
            if (have != "" && !force && !Gt(version, have))
            {
                Log("ok", $"Spicetify v{have} is already up to date.");
                return cur;
            }
        }
        Log("info", $"Downloading Spicetify v{version}...");
        string url = !string.IsNullOrEmpty(info.Url) ? info.Url : AssetUrl(version, system.MachineArch());
        string dest = Path.Combine(env.DownloadDir, $"spicetify-{version}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.zip");
        string exe = Path.Combine(env.SpicetifyDir, "spicetify.exe");
        string prev = exe + ".prev";
        bool hadPrev = false;
        try
        {
            http.Download(url, dest, f => io.Progress(0.1 + 0.25 * f, "Downloading Spicetify"));
            VerifyDigest(dest, info.Digest);
            if (have != "" && File.Exists(exe))                 // keep the working copy so a bad update can be undone
            {
                try { File.Copy(exe, prev, true); hadPrev = true; settings.Data.PrevCli = have; settings.Save(); }
                catch (IOException) { }
            }
            ExtractCli(dest, env.SpicetifyDir);
        }
        catch (NetError ex)
        {
            throw new LauncherError("I couldn't download Spicetify: " + ex.Message,
                "Check your internet connection (or a VPN/firewall blocking github.com) and try again.");
        }
        finally
        {
            try { if (File.Exists(dest)) File.Delete(dest); } catch (Exception) { }
        }
        if (system.AddToUserPath(env.SpicetifyDir)) Log("dim", "Added Spicetify to your PATH.");
        string got = ProbeCli(exe, true).Version ?? "";
        if (got == "")
        {
            if (hadPrev) RollbackCli();
            throw new LauncherError("Spicetify was extracted but won't run.",
                "Antivirus software may have quarantined spicetify.exe. Check its history and allow it.");
        }
        if (got != version) Log("warn", $"The download reports v{got} (expected v{version}).");
        Log("ok", $"Installed Spicetify v{got}.");
        io.Changed();
        return exe;
    }

    void ExtractCli(string archive, string target)
    {
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(archive); }
        catch (Exception) { throw new LauncherError("The Spicetify download was corrupted.", "Try again in a moment."); }
        using (zip)
        {
            bool hasExe = zip.Entries.Any(e => e.FullName.Equals("spicetify.exe", StringComparison.OrdinalIgnoreCase));
            bool safe = zip.Entries.All(e => !e.FullName.StartsWith("/") && !e.FullName.Replace('\\', '/').Split('/').Contains("..") && !Regex.IsMatch(e.FullName, @"^[A-Za-z]:"));
            if (!hasExe || !safe) throw new LauncherError("The Spicetify download doesn't look right.", "Try again in a moment.");
            Directory.CreateDirectory(target);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;       // directory entry
                string outPath = Path.Combine(target, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                string tmp = outPath + ".new";
                entry.ExtractToFile(tmp, true);
                try { File.Move(tmp, outPath, true); }
                catch (IOException)                                    // file in use: move it aside (allowed on Windows)
                {
                    string aside = outPath + ".old";
                    try { if (File.Exists(aside)) File.Delete(aside); } catch (Exception) { }
                    File.Move(outPath, aside);
                    File.Move(tmp, outPath);
                }
                catch (UnauthorizedAccessException)
                {
                    string aside = outPath + ".old";
                    try { if (File.Exists(aside)) File.Delete(aside); } catch (Exception) { }
                    File.Move(outPath, aside);
                    File.Move(tmp, outPath);
                }
            }
        }
    }

    /// <summary>Put the previous Spicetify back (kept as spicetify.exe.prev by the last update).</summary>
    public bool RollbackCli()
    {
        string exe = Path.Combine(env.SpicetifyDir, "spicetify.exe");
        string prev = exe + ".prev";
        if (!File.Exists(prev)) return false;
        try { File.Move(prev, exe, true); }
        catch (Exception) { return false; }
        string v = ProbeCli(exe, true).Version;
        Log("warn", "Went back to Spicetify v" + (string.IsNullOrEmpty(v) ? "?" : v) + ".");
        return true;
    }

    Snap MaybeUpdateCli(Snap s)
    {
        if (!(settings.AutoUpdateSpicetify && settings.AutoRepair)) return s;
        if (!(s.CliPath != "" && s.CliVersion != "" && s.CliSupported)) return s;
        UpdateInfo info = CheckUpdate();
        if (!info.Available) return s;
        Log("info", $"Spicetify v{info.Latest} is out. Updating first (v{s.CliVersion} stays as a rollback).");
        try { InstallCli(true, FetchRelease()); }
        catch (LauncherError ex)
        {
            Log("warn", "Skipped the Spicetify update: " + ex.Message);
            return s;
        }
        _justUpdated = s.CliVersion;
        history.Add("update", $"Updated Spicetify v{s.CliVersion} to v{info.Latest}");
        return Inspect();
    }

    public JobResult UpdateCliAction()
    {
        Snap s = Inspect();
        BlockIfAdmin(s);
        UpdateInfo info = CheckUpdate(true, 15);
        if (info.Offline) throw new LauncherError("I couldn't reach GitHub to check for updates.", "Check your connection and try again.");
        if (s.CliPath == "")
        {
            InstallCli(true);
            history.Add("update", "Installed Spicetify");
            return JobResult.Success("Spicetify was installed.");
        }
        if (!info.Available)
        {
            Log("ok", $"Spicetify v{info.Installed} is the newest stable version.");
            return JobResult.Success($"Spicetify is up to date (v{info.Installed}).");
        }
        string old = info.Installed;
        InstallCli(true, FetchRelease());
        _justUpdated = "";
        settings.Data.BlockedCli = "";
        settings.Save();
        history.Add("update", $"Updated Spicetify v{old} to v{info.Latest}");
        io.Progress(1.0, "Done");
        return JobResult.Success($"Updated Spicetify to v{info.Latest}.");
    }

    // ===================================================================== Spotify installer
    void InstallSpotify()
    {
        io.Progress(0.1, "Downloading the Spotify installer");
        string dest = Path.Combine(env.DownloadDir, "SpotifyFullSetup.exe");
        try { http.Download(SpotifyInstallerUrl, dest, f => io.Progress(0.1 + 0.2 * f, "Downloading the Spotify installer")); }
        catch (NetError ex)
        {
            throw new LauncherError("I couldn't download the Spotify installer: " + ex.Message,
                "You can also install it from spotify.com/download and then run me again.");
        }
        Log("info", "Running the official Spotify installer. A small window may appear.");
        io.Progress(0.35, "Installing Spotify");
        RunResult r = system.RunVisible(dest, 900);
        if (r.TimedOut) throw new LauncherError("The Spotify installer took too long.", "Try running it manually from spotify.com/download.");
        double deadline = Clock.Now + 120;
        bool found = false;
        while (Clock.Now < deadline)
        {
            if (File.Exists(Path.Combine(env.SpotifyDefault, "Spotify.exe")) || FindSpotify(new Dictionary<string, Dictionary<string, string>>()) != null) { found = true; break; }
            Clock.Sleep(1);
        }
        if (!found) throw new LauncherError("The installer finished, but I can't find Spotify.", "Install it from spotify.com/download.");
        Log("ok", "Spotify is installed.");
        io.Changed();
    }

    // ===================================================================== preparation steps
    /// <summary>Spicetify needs Spotify's prefs file, which only exists after Spotify has run once.</summary>
    Snap EnsurePrefs(Snap s)
    {
        if (s.SpotifyVersion != "") return s;
        Log("info", "Spotify hasn't finished its first-time setup. Opening it once (log in if it asks)...");
        if (!system.SpotifyRunning()) StartSpotify(s, new List<string>());
        double deadline = Clock.Now + 150;
        while (Clock.Now < deadline)
        {
            Clock.Sleep(1.5);
            io.Progress(null, "Waiting for Spotify's first run");
            s = Inspect(false);
            if (s.SpotifyVersion != "")
            {
                Log("ok", "Spotify is ready. Closing it so Spicetify can be set up.");
                Clock.Sleep(8);
                ClosedOrRaise();
                return Inspect(false);
            }
            if (!system.SpotifyRunning() && Clock.Now > deadline - 130) break;
        }
        throw new LauncherError("Spotify didn't create its settings file.", "Open Spotify, log in, let it run for a minute, then try again.");
    }

    Snap EnsureCli(Snap s)
    {
        if (s.CliPath != "" && s.CliVersion != "") return s;
        if (s.CliPath != "" && s.CliVersion == "") Log("warn", "Spicetify is present but won't run. Reinstalling it.");
        else Log("info", "Spicetify isn't installed. Installing it now.");
        InstallCli(true);
        return Inspect();
    }

    static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return a == b; }
    }

    Snap EnsureConfig(Snap s)
    {
        if (!s.ConfigExists)
        {
            Log("info", "Creating Spicetify's configuration.");
            RunResult r = Cli(new[] { "config" }, 60);
            if (!r.Ok) throw new LauncherError("Spicetify couldn't create its configuration.", r.Tail());
            s = Inspect();
            if (!s.ConfigExists)                                   // running with no arguments also generates it
            {
                system.Run(new[] { s.CliPath }, 60);
                s = Inspect();
            }
        }
        bool badSp = s.CfgSpotifyPath != "" && !SamePath(s.CfgSpotifyPath, s.SpotifyDir);
        bool badPf = s.CfgPrefsPath != "" && s.PrefsPath != "" && !SamePath(s.CfgPrefsPath, s.PrefsPath);
        if (s.SpotifyEdition == "desktop" && (badSp || badPf))
        {
            var fixes = new List<string> { "config", "spotify_path", s.SpotifyDir };
            if (s.PrefsPath != "") { fixes.Add("prefs_path"); fixes.Add(s.PrefsPath); }
            Log("warn", "Spicetify's config pointed at the wrong Spotify folder. Fixing it.");
            RunResult r = Cli(fixes, 60);
            if (!r.Ok) throw new LauncherError("I couldn't correct Spicetify's Spotify path.", r.Tail());
            s = Inspect();
        }
        return s;
    }
}
