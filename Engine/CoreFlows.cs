using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpotifyLauncher;

public partial class Core
{
    // ===================================================================== repair ladder
    static List<Step> StockSteps(string backup, bool full)
    {
        if (backup == "ok" && !full) return new List<Step> { Step.Cli(false, "apply") };
        var steps = new List<Step>();
        if (backup != "empty" || full) steps.Add(Step.Cli(true, "clear"));
        steps.Add(Step.Cli(false, "backup", "apply"));
        return steps;
    }

    List<Step> Plan(Snap s, int attempt, bool forceApply)
    {
        string state = s.AppsState, backup = s.BackupStatus;
        var steps = new List<Step>();
        if (attempt == 2) steps.Add(Step.Of("update_cli"));
        if (state == "invalid" || attempt >= 3 || (state == "applied" && backup != "ok"))
        {
            steps.Add(Step.Of("reinstall_spotify"));
            steps.Add(Step.Of("rm_stale"));
            steps.Add(Step.Cli(true, "clear"));
            steps.Add(Step.Cli(false, "backup", "apply"));
            return steps;
        }
        if (state == "mixed")
        {
            steps.Add(Step.Of("rm_stale"));
            state = "stock";
        }
        if (state == "stock")
        {
            steps.AddRange(StockSteps(backup, attempt >= 2));
            return steps;
        }
        if (state == "applied" && forceApply) steps.Add(Step.Cli(false, "apply"));
        return steps;
    }

    void Exec(Step step, Snap s)
    {
        switch (step.Kind)
        {
            case "cli":
            {
                RunResult r = null;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    ClosedOrRaise();
                    Log("info", "spicetify " + string.Join(" ", step.Args));
                    r = Cli(step.Args);
                    if (r.Ok || step.Optional) break;
                    Finding f = Diagnoser.Diagnose(r.Output);
                    if (f != null && f.Fix == "retry" && attempt < 2)
                    {
                        Log("warn", f.Title + " Trying again in a few seconds.");
                        Clock.Sleep(3);
                        continue;
                    }
                    break;
                }
                if (!r.Ok && !step.Optional) throw new StepFailed("spicetify " + string.Join(" ", step.Args), r);
                if (r.Ok && step.Args.Contains("apply"))
                {
                    Snap cur = Inspect(false);
                    RecordApplied(cur.SpotifyDir);
                }
                break;
            }
            case "rm_stale":
            {
                ClosedOrRaise();
                string xpui = Path.Combine(s.SpotifyDir, "Apps", "xpui");
                if (Directory.Exists(xpui))
                {
                    Log("info", "Removing leftovers from the previous Spotify version.");
                    for (int i = 0; i < 3; i++)
                    {
                        try { Directory.Delete(xpui, true); } catch (Exception) { }
                        if (!Directory.Exists(xpui)) break;
                        Clock.Sleep(1);
                    }
                    if (Directory.Exists(xpui)) throw new StepFailed("remove stale files");
                }
                break;
            }
            case "update_cli":
            {
                Log("info", "Checking for a newer Spicetify (new Spotify versions sometimes need one).");
                try
                {
                    UpdateInfo info = CheckUpdate(true, 10);
                    if (info.Available)
                    {
                        InstallCli(true, FetchRelease());
                        history.Add("update", $"Updated Spicetify to v{info.Latest} while repairing");
                    }
                    else Log("dim", "Spicetify is already the newest stable version.");
                }
                catch (LauncherError ex) { Log("warn", ex.Message); }
                break;
            }
            case "reinstall_spotify":
            {
                if (!io.Confirm("Reinstall Spotify?",
                        "Spotify's files are in a state I can't repair safely. Reinstalling Spotify with the official installer fixes this and keeps your login and settings.",
                        "Reinstall", "Cancel"))
                    throw new Declined();
                ClosedOrRaise();
                InstallSpotify();
                ClosedOrRaise();
                break;
            }
        }
    }

    // ===================================================================== config doctor
    static readonly HashSet<string> BuiltinRefs = new HashSet<string>
    {
        "autoSkipExplicit.js", "autoSkipVideo.js", "bookmark.js", "fullAppDisplay.js", "keyboardShortcut.js", "loopyLoop.js",
        "popupLyrics.js", "shuffle+.js", "trashbin.js", "webnowplaying.js", "lyrics-plus", "new-releases", "reddit", "marketplace",
    };

    /// <summary>Extensions / custom apps enabled in the config whose files are gone.</summary>
    public List<(string key, string name)> MissingRefs(Snap s)
    {
        var bases = new List<string> { s.Userdata, env.SpicetifyDir };
        if (s.CliPath != "") bases.Add(Path.GetDirectoryName(s.CliPath));
        var result = new List<(string, string)>();
        foreach (var (key, sub) in new[] { ("extensions", "Extensions"), ("custom_apps", "CustomApps") })
        {
            foreach (string name in Util.SplitFlags(Util.IniGet(s.Ini, "additionaloptions", key)))
            {
                bool exists = bases.Any(b =>
                {
                    string p = Path.Combine(b, sub, name);
                    return File.Exists(p) || Directory.Exists(p);
                });
                if (!exists) result.Add((key, name));
            }
        }
        return result;
    }

    Snap ConfigDoctor(Snap s)
    {
        if (s.ConfigExists)
        {
            long size = 0;
            try { size = new FileInfo(s.ConfigPath).Length; } catch (Exception) { }
            if (size == 0 || !s.Ini.ContainsKey("setting"))
            {
                Log("warn", "Spicetify's config file is damaged. Saving a copy and regenerating it.");
                try { File.Move(s.ConfigPath, s.ConfigPath + ".broken-" + Util.NowStamp(), true); } catch (Exception) { }
                Cli(new[] { "config" }, 60);
                if (!File.Exists(s.ConfigPath)) system.Run(new[] { s.CliPath }, 60);
                history.Add("repair", "Rebuilt a damaged Spicetify config");
                s = Inspect();
            }
        }
        if (settings.AutoRepair && s.ConfigExists && SamePath(Path.GetDirectoryName(s.CliPath) ?? "", env.SpicetifyDir))
        {
            var gone = MissingRefs(s).Where(r => !BuiltinRefs.Contains(r.name)).ToList();
            if (gone.Count > 0)
            {
                AutoBackup("config repair", true);
                foreach (var (key, name) in gone)
                {
                    Log("warn", $"'{name}' is enabled but its file is missing. Removing it from the config.");
                    Cli(new[] { "config", key, name + "-" }, 60);
                    history.Add("repair", $"Removed missing {key.TrimEnd('s').Replace('_', ' ')} {name} from the config");
                }
                s = Inspect();
            }
        }
        return s;
    }

    void RollbackSnapshot(string snap, Snap s)
    {
        if (string.IsNullOrEmpty(snap)) return;
        Log("warn", "Putting Spotify's files back the way they were before the repair.");
        try { ClosedOrRaise(); } catch (LauncherError) { }
        if (snapshots.Restore(snap, s.SpotifyDir))
            history.Add("rollback", "A repair failed, so Spotify's files were restored to their earlier state");
        snapshots.Drop(snap);
    }

    public Snap EnsureSpicetifyReady(bool forceApply = false)
    {
        io.Progress(0.05, "Checking Spicetify");
        Snap s = Inspect();
        BlockIfAdmin(s);
        if (s.SpotifyEdition != "desktop") throw new LauncherError("The desktop version of Spotify isn't installed.");
        if (!s.CliSupported && s.CliPath != "")
            throw new LauncherError($"Spicetify v{s.CliVersion} is installed, but this launcher manages Spicetify v2.", "Use `spicetify` directly, or install v2.");
        s = EnsurePrefs(s);
        bool needsWork = !IsReady(s) || forceApply || s.CliPath == "" || !s.ConfigExists;
        if (!settings.AutoRepair && needsWork)
        {
            if (!io.Confirm("Set up Spicetify?", "Spicetify needs to be set up or repaired before launching. Go ahead?", "Repair", "Cancel"))
                throw new Declined();
        }
        if (needsWork && system.SpotifyRunning()) ClosedOrRaise();
        io.Progress(0.2, "Preparing Spicetify");
        s = EnsureCli(s);
        s = EnsureConfig(s);
        s = ConfigDoctor(s);
        if (IsReady(s) && !forceApply)
        {
            Log("ok", "Spicetify is already applied and healthy.");
            _justUpdated = "";
            return s;
        }
        string beforeState = s.AppsState, beforeBackup = s.BackupStatus;
        string snap = (s.AppsState == "stock" || s.AppsState == "applied" || s.AppsState == "mixed") ? snapshots.Create(s.SpotifyDir, "repair") : null;
        try { s = RunLadder(s, forceApply); }
        catch (LauncherError)
        {
            RollbackSnapshot(snap, s);
            throw;
        }
        snapshots.Drop(snap);
        _justUpdated = "";
        if (beforeState == "mixed" || beforeState == "invalid" || beforeBackup == "outdated")
            history.Add("repair", $"Spotify {Util.ShortVersion(s.SpotifyVersion)}: re-applied Spicetify and rebuilt the backup");
        return s;
    }

    Snap RunLadder(Snap s, bool forceApply)
    {
        string lastErr = "", lastHint = "";
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            List<Step> steps = Plan(s, attempt, forceApply);
            if (steps.Count == 0) break;
            Log("info", (attempt > 1 || steps.Count > 1) ? $"Repair attempt {attempt} of 3" : "Applying Spicetify");
            try
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    io.Progress(0.25 + 0.3 * (attempt - 1 + (double)i / Math.Max(1, steps.Count)) / 3, "Repairing Spicetify");
                    Exec(steps[i], s);
                    s = steps[i].Kind != "update_cli" ? Inspect(false) : Inspect();
                }
            }
            catch (Declined)
            {
                throw new LauncherError("I couldn't get Spicetify applied, and reinstalling Spotify was declined.",
                    (lastErr != "" ? lastErr + "\n" : "") + "Run Repair again and choose Reinstall, or open the full log from Settings.");
            }
            catch (StepFailed exc)
            {
                lastErr = exc.Result != null ? exc.Result.Tail() : exc.Label;
                Finding f = exc.Result != null ? Diagnoser.Diagnose(exc.Result.Output) : null;
                string lastLine = lastErr.Split('\n').LastOrDefault() ?? "";
                Log("warn", exc.Label + " didn't succeed" + (lastLine != "" ? ": " + lastLine : ""));
                if (f != null)
                {
                    Log("info", f.Title);
                    lastHint = f.Detail;
                    if (f.Fix == "admin") throw new LauncherError(f.Title, f.Detail);
                }
                if (_justUpdated != "")                              // the fresh Spicetify may be the culprit: undo it
                {
                    string cliNow = FindCli();
                    string bad = cliNow != null ? (ProbeCli(cliNow).Version ?? "") : "";
                    if (RollbackCli())
                    {
                        settings.Data.BlockedCli = bad;
                        settings.Save();
                        history.Add("rollback", $"Spicetify v{bad} failed on this Spotify, went back to v{_justUpdated}");
                        Log("warn", $"Spicetify v{bad} didn't work here, so I went back and won't auto-install it again.");
                    }
                    _justUpdated = "";
                }
                s = Inspect();
                continue;
            }
            s = Inspect(false);
            if (IsReady(s))
            {
                Log("ok", "Spicetify is applied.");
                io.Changed();
                return s;
            }
            if (settings.Data.AppliedFp != "" && s.BackupStatus == "ok")
            {
                Log("warn", "Spicetify reported success but I couldn't confirm the patched files; continuing.");
                return s;
            }
            forceApply = false;
        }
        throw new LauncherError("I couldn't get Spicetify applied.",
            (lastErr != "" ? lastErr + "\n" : "") + (lastHint != "" ? lastHint + "\n" : "") +
            "Open the log from Settings and share the last lines, or try Settings > Reinstall Spotify.");
    }

    // ===================================================================== launching
    void StartSpotify(Snap s, List<string> flags)
    {
        Log("info", "Starting Spotify" + (flags.Count > 0 ? " (" + string.Join(" ", flags) + ")" : "") + "...");
        system.StartDetached(s.SpotifyExe, flags, Path.GetDirectoryName(s.SpotifyExe));
        for (int i = 0; i < 30; i++)
        {
            if (system.SpotifyRunning()) return;
            Clock.Sleep(0.5);
        }
        Log("warn", "Spotify hasn't shown up yet, still waiting.");
    }

    void WaitStable(string spot, int quiet = 5, int maxWait = 75)
    {
        string last = Util.FingerprintApps(spot);
        int calm = 0;
        for (int i = 0; i < maxWait; i++)
        {
            Clock.Sleep(1);
            string cur = Util.FingerprintApps(spot);
            calm = cur == last ? calm + 1 : 0;
            last = cur;
            if (calm >= quiet) return;
        }
    }

    void FocusSpotify(Snap s)
    {
        try { system.StartDetached(s.SpotifyExe, new List<string>(), Path.GetDirectoryName(s.SpotifyExe)); } catch (Exception) { }
    }

    /// <summary>Watch Spotify after launch. Returns "ok", "closed", "missing", "undone" or "quick_exit".</summary>
    string Monitor(string expect)
    {
        bool modded = expect == "spicetify";
        Snap s = Inspect(false);
        bool pending = s.PendingUpdate;
        int secs = modded ? settings.MonitorSeconds : 12;
        if (modded && pending)
        {
            secs = Math.Max(secs, 120);
            Log("info", "Spotify has an update staged, so I'll watch it for longer.");
        }
        int needStable = modded ? 12 : 4, needElapsed = modded ? 15 : 4;
        string spot = s.SpotifyDir;
        string baseline = Util.FingerprintApps(spot);
        bool wasApplied = Util.ClassifyApps(spot) == "applied" || IsReady(s);
        double start = Clock.Now, seenAt = 0;
        int stable = 0, repairs = 0, gone = 0;
        bool seen = false;
        while (true)
        {
            double elapsed = Clock.Now - start;
            io.Progress(Math.Min(0.97, 0.6 + 0.37 * elapsed / secs), modded ? "Making sure Spicetify sticks" : "Starting Spotify");
            bool running = system.SpotifyRunning();
            if (running && !seen) seenAt = Clock.Now;
            seen = seen || running;
            if (modded)
            {
                bool changed = Util.FingerprintApps(spot) != baseline;
                bool lost = false;
                if (wasApplied)
                {
                    string st = Util.ClassifyApps(spot);
                    lost = (st == "stock" || st == "mixed" || st == "invalid") && !IsReady(Inspect(false));
                }
                if (changed || lost)
                {
                    Log("warn", "Spotify changed its own files (it probably just updated). Letting it finish...");
                    WaitStable(spot);
                    Snap cur = Inspect(false);
                    if (IsReady(cur))
                    {
                        baseline = Util.FingerprintApps(spot);
                        Log("dim", "Spicetify is still applied, carry on.");
                        continue;
                    }
                    if (repairs >= 2)
                    {
                        Log("err", "Spotify keeps undoing Spicetify. Stopping here so I don't loop forever.");
                        return "undone";
                    }
                    repairs++;
                    Log("info", "Spicetify was wiped by the update. Re-applying it and restarting Spotify.");
                    history.Add("repair", $"Spotify updated to {Util.ShortVersion(cur.SpotifyVersion)}; re-applying Spicetify");
                    ClosedOrRaise();
                    Snap s2 = EnsureSpicetifyReady();
                    StartSpotify(s2, s2.LaunchFlags);
                    baseline = Util.FingerprintApps(spot);
                    start = Clock.Now; stable = 0; seen = false; gone = 0;
                    continue;
                }
            }
            if (running) { stable++; gone = 0; }
            else if (seen)
            {
                gone++;
                if (gone == 1 && modded && !pending && Clock.Now - seenAt < 9) return "quick_exit";   // gone within seconds, no update to blame
                if (gone >= 25)
                {
                    Log("dim", "Spotify was closed.");
                    return "closed";
                }
            }
            else if (elapsed > 40)
            {
                Log("warn", "Spotify never appeared. It may have been blocked or closed.");
                return "missing";
            }
            if (elapsed >= secs || (stable >= needStable && elapsed >= needElapsed)) return "ok";
            Clock.Sleep(1.0);
        }
    }

    JobResult NoDesktop(Snap s, string want)
    {
        string body;
        if (s.SpotifyEdition == "store")
        {
            if (want == "vanilla")
            {
                Log("warn", "Only the Microsoft Store edition of Spotify is installed. Opening it normally.");
                system.StartStoreSpotify();
                return JobResult.Success("Opened the Microsoft Store version of Spotify.");
            }
            Log("warn", "Spicetify can't reliably modify the Microsoft Store edition of Spotify.");
            body = "You only have the Microsoft Store edition of Spotify, which Spicetify can't manage reliably (it resets whenever Spotify closes). Install the regular desktop version alongside it?";
        }
        else body = "Spotify isn't installed on this PC. Install it now with the official installer?";
        if (!io.Confirm("Install Spotify?", body, "Install", "Cancel")) throw new Declined();
        InstallSpotify();
        return new JobResult { Retry = true };
    }

    public JobResult LaunchSpicetify(bool retried = false)
    {
        io.Progress(0.02, "Checking your setup");
        Snap s = Inspect();
        BlockIfAdmin(s);
        if (s.SpotifyEdition != "desktop")
        {
            JobResult res = NoDesktop(s, "spicetify");
            if (res.Retry && !retried) return LaunchSpicetify(true);
            return res;
        }
        if (s.CliPath != "" && s.CliVersion != "" && !s.CliSupported)
        {
            Log("warn", $"Spicetify v{s.CliVersion} manages itself, so I'll just start Spotify.");
            StartSpotify(s, new List<string>());
            return JobResult.Success("Started Spotify (Spicetify v3 is managing it).");
        }
        if (s.SpotifyVersion == "") s = EnsurePrefs(s);                // fresh install: let Spotify finish its first run
        if (s.Running)
        {
            if (IsReady(s))
            {
                Log("ok", "Spotify is already running with Spicetify.");
                FocusSpotify(s);
                return JobResult.Success("Spotify is already running with Spicetify.");
            }
            if (settings.AskBeforeRestart && !io.Confirm("Restart Spotify?", "Spotify is open without Spicetify. Restart it with Spicetify turned on?", "Restart", "Cancel"))
                throw new Declined();
        }
        s = MaybeUpdateCli(s);
        s = EnsureSpicetifyReady();
        string pair = Util.ShortVersion(s.SpotifyVersion) + "|" + s.CliVersion;
        if (settings.Data.UnstablePair == pair)
        {
            if (!io.Confirm("Try Spicetify again?",
                    "Spicetify crashed Spotify last time with this exact Spotify and Spicetify version. Try it again, or open plain Spotify instead?",
                    "Try again", "Open vanilla"))
                return LaunchVanilla();
        }
        ScheduledBackup();
        io.Progress(0.58, "Launching Spotify");
        StartSpotify(s, s.LaunchFlags);
        io.Changed();
        string status = Monitor("spicetify");
        io.Changed();
        if (status == "ok" || status == "closed")
        {
            history.Add("launch", $"Launched Spotify {Util.ShortVersion(s.SpotifyVersion)} with Spicetify");
            return JobResult.Success(status == "ok" ? "Spotify is running with Spicetify." : "Spotify was closed.");
        }
        if (status == "quick_exit")
        {
            if (io.Confirm("Did Spotify just crash?",
                    "Spotify closed within seconds of launching with Spicetify. If it crashed, I can switch to plain Spotify and remember this version combination, so I ask before using Spicetify with it again.",
                    "Switch to vanilla", "It was me"))
            {
                settings.Data.UnstablePair = pair;
                settings.Save();
                history.Add("rollback", $"Spicetify seemed to crash Spotify {Util.ShortVersion(s.SpotifyVersion)}; switched to vanilla");
                JobResult res = LaunchVanilla();
                res.Summary = "Spicetify seemed to crash Spotify, so I switched to vanilla Spotify.";
                return res;
            }
            return JobResult.Success("Spotify was closed.");
        }
        if (status == "missing") throw new LauncherError("Spotify didn't start.", "Try launching it from the Start menu to see any error.");
        throw new LauncherError("Spotify started, but Spicetify didn't stick.", "Try Repair from the sidebar. If it keeps happening, check the log.");
    }

    void RestoreVanilla(Snap s)
    {
        if (s.AppsState == "mixed") Exec(Step.Of("rm_stale"), s);
        else if (s.AppsState == "applied" || IsReady(s))
        {
            if (s.CliPath != "" && s.BackupStatus == "ok")
            {
                Log("info", "Switching Spotify back to vanilla (your Spicetify setup stays).");
                Exec(Step.Cli(false, "restore"), s);
            }
            else
            {
                Log("warn", "The Spicetify backup doesn't match this Spotify version, so a normal restore isn't safe.");
                Exec(Step.Of("reinstall_spotify"), s);
                Exec(Step.Of("rm_stale"), Inspect(false));
            }
        }
        else if (s.AppsState == "invalid")
        {
            Exec(Step.Of("reinstall_spotify"), s);
            Exec(Step.Of("rm_stale"), Inspect(false));
        }
        settings.Data.AppliedFp = "";
        settings.Save();
    }

    public JobResult LaunchVanilla(bool retried = false)
    {
        io.Progress(0.02, "Checking your setup");
        Snap s = Inspect();
        BlockIfAdmin(s);
        if (s.SpotifyEdition != "desktop")
        {
            JobResult res = NoDesktop(s, "vanilla");
            if (res.Retry && !retried) return LaunchVanilla(true);
            return res;
        }
        if (s.CliPath != "" && s.CliVersion != "" && !s.CliSupported)
        {
            Log("warn", $"Spicetify v{s.CliVersion} manages itself, so I'll just start Spotify.");
            StartSpotify(s, new List<string>());
            return JobResult.Success("Started Spotify (Spicetify v3 is managing it).");
        }
        bool modded = IsReady(s) || s.AppsState == "applied" || s.AppsState == "mixed";
        if (s.Running)
        {
            if (!modded)
            {
                Log("ok", "Spotify is already running (vanilla).");
                FocusSpotify(s);
                return JobResult.Success("Spotify is already running, unmodified.");
            }
            if (settings.AskBeforeRestart && !io.Confirm("Restart Spotify?", "Spotify is open with Spicetify. Restart it as plain Spotify?", "Restart", "Cancel"))
                throw new Declined();
        }
        if (modded || s.AppsState == "invalid")
        {
            ClosedOrRaise();
            if (modded && !(s.CliPath != "" && s.CliVersion != ""))
            {
                Log("info", "Spicetify is needed to switch back to vanilla. Installing it first.");
                InstallCli(true);
                s = Inspect();
            }
            io.Progress(0.3, "Restoring vanilla Spotify");
            try { RestoreVanilla(s); }
            catch (StepFailed exc)
            {
                Log("warn", exc.Label + " failed. Trying a clean reinstall of Spotify's files.");
                Exec(Step.Of("reinstall_spotify"), s);
                Exec(Step.Of("rm_stale"), Inspect(false));
                settings.Data.AppliedFp = "";
                settings.Save();
            }
        }
        s = Inspect(false);
        io.Progress(0.7, "Launching Spotify");
        StartSpotify(s, new List<string>());
        io.Changed();
        string status = Monitor("vanilla");
        bool ok = status == "ok" || status == "closed";
        io.Changed();
        if (ok) history.Add("launch", "Launched plain Spotify");
        if (!ok) throw new LauncherError("Spotify didn't start.", "Try launching it from the Start menu to see any error.");
        return JobResult.Success("Spotify is running, unmodified.");
    }

    // ===================================================================== tools
    public JobResult Repair()
    {
        Snap s = Inspect();
        BlockIfAdmin(s);
        if (s.SpotifyEdition != "desktop")
        {
            JobResult res = NoDesktop(s, "spicetify");
            if (!res.Retry) return res;
        }
        bool healthyVanilla = s.AppsState == "stock" && s.BackupStatus == "ok" && s.CliPath != "" && s.CliVersion != ""
            && s.ConfigExists && s.CliSupported && !IsReady(s);
        if (healthyVanilla)
        {
            Log("ok", "Spicetify is healthy. Spotify is vanilla right now, so there's nothing to repair.");
            io.Progress(1.0, "Done");
            return JobResult.Success("Everything checks out. Spotify is vanilla right now.");
        }
        bool wasRunning = s.Running;
        if (wasRunning && !IsReady(s) && settings.AskBeforeRestart && !io.Confirm("Close Spotify?", "Spotify has to be closed while Spicetify is repaired.", "Close it", "Cancel"))
            throw new Declined();
        s = EnsureSpicetifyReady();
        io.Progress(1.0, "Done");
        string summary = IsReady(s) ? "Everything checks out." : "Repair finished.";
        if (wasRunning) summary += " Spotify was closed; use Launch to start it again.";
        return JobResult.Success(summary);
    }

    public JobResult Verify()
    {
        io.Progress(0.1, "Inspecting your install");
        Snap s = Inspect();
        var checks = new List<CheckResult>();

        void Add(string status, string name, string detail, bool fixable = false)
        {
            checks.Add(new CheckResult { Status = status, Name = name, Detail = detail, Fixable = fixable });
            string level = status == "ok" ? "ok" : status == "warn" ? "warn" : status == "bad" ? "err" : "dim";
            Log(level, name + ": " + detail);
        }

        Add(s.Admin ? "bad" : "ok", "Permissions", s.Admin ? "Running as administrator (Spicetify refuses to run like this)" : "Running as a normal user");
        if (s.SpotifyEdition == "desktop") Add("ok", "Spotify", $"Desktop app {Util.ShortVersion(s.SpotifyVersion)} at {s.SpotifyDir}");
        else if (s.SpotifyEdition == "store") Add("warn", "Spotify", "Only the Microsoft Store edition was found; Spicetify can't manage it reliably", true);
        else Add("bad", "Spotify", "Not installed", true);
        if (s.SpotifyEdition == "desktop" && s.SpotifyVersion == "")
            Add("warn", "First run", "Spotify hasn't created its settings yet (open it once and log in)", true);
        io.Progress(0.35, "Checking Spicetify");
        if (s.CliPath == "") Add("bad", "Spicetify CLI", "Not installed", true);
        else if (s.CliVersion == "") Add("bad", "Spicetify CLI", $"Found at {s.CliPath} but it won't run", true);
        else if (!s.CliSupported) Add("warn", "Spicetify CLI", $"v{s.CliVersion} (this launcher manages v2)");
        else
        {
            ReleaseInfo rel = FetchRelease(6);
            if (rel.Source != "pinned" && Gt(rel.Version, s.CliVersion))
                Add("info", "Spicetify CLI", $"v{s.CliVersion} installed, v{rel.Version} is available (use the Update button in the sidebar)");
            else Add("ok", "Spicetify CLI", "v" + s.CliVersion);
        }
        Add(s.ConfigExists ? "ok" : "warn", "Configuration", s.ConfigExists ? s.ConfigPath : "config-xpui.ini doesn't exist yet", !s.ConfigExists);
        string theme = Util.IniGet(s.Ini, "setting", "current_theme");
        if (theme != "" && !new[] { s.Userdata, env.SpicetifyDir }.Any(b => Directory.Exists(Path.Combine(b, "Themes", theme)) || File.Exists(Path.Combine(b, "Themes", theme))))
            Add("warn", "Theme", $"'{theme}' is selected in the config but its folder is missing");
        foreach (var (key, name) in MissingRefs(s))
            Add("warn", key == "extensions" ? "Extension" : "Custom app", $"'{name}' is enabled in the config but the file is missing", !BuiltinRefs.Contains(name));
        if (s.PendingUpdate)
            Add("info", "Spotify update", "An update is staged and installs the next time Spotify starts (Spicetify gets re-applied afterwards)");
        io.Progress(0.7, "Checking the backup");
        string sv = Util.ShortVersion(s.SpotifyVersion);
        string backupText = s.BackupStatus == "ok" ? $"Matches Spotify {sv}" : s.BackupStatus == "outdated" ? $"Older than Spotify {sv} (will be refreshed)" : "No backup yet (will be created)";
        Add(s.BackupStatus == "ok" ? "ok" : "warn", "Spotify backup", backupText, s.BackupStatus != "ok");
        if (s.SpotifyEdition == "desktop")
        {
            bool ready = IsReady(s);
            string txt = ready ? "Spicetify is applied"
                : s.AppsState == "stock" ? "Spotify is vanilla (Spicetify not applied)"
                : s.AppsState == "mixed" ? "Update leftovers found alongside new files"
                : s.AppsState == "invalid" ? "Spotify's Apps folder is empty or missing" : "Spicetify needs re-applying";
            string status = ready ? "ok" : (s.AppsState == "stock" ? "info" : "bad");
            Add(status, "Patched files", txt, s.AppsState == "mixed" || s.AppsState == "invalid");
        }
        bool fixable = checks.Any(c => c.Fixable);
        int problems = checks.Count(c => c.Status == "bad" || c.Status == "warn");
        io.Progress(1.0, "Done");
        string summary;
        if (problems == 0)
        {
            Log("ok", "All good. Nothing needs repair.");
            summary = "Everything is healthy.";
        }
        else
        {
            string plural = problems == 1 ? "" : "s";
            Log("warn", $"{problems} thing{plural} need{(problems == 1 ? "s" : "")} attention." + (fixable ? " Repair can fix it." : ""));
            summary = $"{problems} issue{plural} found." + (fixable ? " Use Repair to fix " + (problems == 1 ? "it." : "them.") : "");
        }
        io.Changed();
        return new JobResult { Ok = problems == 0, Summary = summary, Checks = checks, Fixable = fixable };
    }

    public JobResult BackupNow()
    {
        Snap s = Inspect(false);
        io.Progress(0.3, "Creating backup");
        var meta = new Dictionary<string, string> { ["spicetify"] = s.CliVersion, ["spotify"] = Util.ShortVersion(s.SpotifyVersion) };
        string path;
        try { path = backups.Create(s.Userdata, "manual", meta); }
        catch (BackupError ex) { throw new LauncherError(ex.Message); }
        long size = new FileInfo(path).Length;
        history.Add("backup", $"Saved a Spicetify backup ({size / 1024} KB)");
        Log("ok", "Backup saved: " + Path.GetFileName(path));
        Log("dim", Path.GetDirectoryName(path));
        io.Progress(1.0, "Backup saved");
        io.Changed();
        return new JobResult { Ok = true, Summary = $"Backup saved ({size / 1024} KB).", Path = path };
    }

    public JobResult RestoreBackup(string name)
    {
        string path;
        try { path = backups.Resolve(name); }
        catch (BackupError ex) { throw new LauncherError(ex.Message); }
        Snap s = Inspect();
        BlockIfAdmin(s);
        if (s.Running && !io.Confirm("Close Spotify?", "Spotify has to be closed to restore a backup.", "Close it", "Cancel"))
            throw new Declined();
        ClosedOrRaise();
        io.Progress(0.2, "Saving a safety copy first");
        AutoBackup("before restore", true);
        io.Progress(0.4, "Restoring");
        List<string> restored;
        try { restored = backups.Restore(path, s.Userdata); }
        catch (BackupError ex) { throw new LauncherError(ex.Message); }
        Log("ok", "Restored: " + string.Join(", ", restored));
        history.Add("restore", "Restored backup " + name);
        if (s.SpotifyEdition == "desktop")
        {
            s = Inspect();
            if (IsReady(s))
            {
                Log("info", "Re-applying so the restored theme shows up.");
                EnsureSpicetifyReady(true);
            }
        }
        io.Changed();
        return JobResult.Success($"Restored {name}.");
    }

    /// <summary>Spotify's launch flags (for example --disable-gpu). Returns an error message or null.</summary>
    public string SetLaunchFlags(string text)
    {
        var tokens = (text ?? "").Split(new[] { ' ', '\t', '|' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (string t in tokens)
        {
            if (!Regex.IsMatch(t, @"^--?[A-Za-z0-9][A-Za-z0-9_\-=:.,/\\]*$"))
                return "That doesn't look like a launch flag: " + t + ". Flags start with -- and contain no spaces or quotes.";
        }
        Snap s = Inspect();
        if (s.CliPath == "" || s.CliVersion == "") return "Spicetify isn't installed yet. Launch it once first, then come back.";
        if (!s.ConfigExists) EnsureConfig(s);
        RunResult r = Cli(new[] { "config", "spotify_launch_flags", string.Join("|", tokens) }, 30);
        if (!r.Ok) return "Spicetify wouldn't save that: " + r.Tail();
        Log("ok", tokens.Count == 0 ? "Spotify will start without extra flags." : "Spotify will start with: " + string.Join(" ", tokens));
        return null;
    }

    public JobResult ReinstallCli()
    {
        Snap s = Inspect();
        BlockIfAdmin(s);
        InstallCli(true);
        io.Progress(1.0, "Done");
        return JobResult.Success("Spicetify was reinstalled.");
    }

    public JobResult ReinstallSpotify()
    {
        Snap s = Inspect();
        BlockIfAdmin(s);
        if (!io.Confirm("Reinstall Spotify?", "This downloads the official installer and installs Spotify over the current copy. Your login and settings are kept.", "Reinstall", "Cancel"))
            throw new Declined();
        ClosedOrRaise();
        InstallSpotify();
        ClosedOrRaise();
        s = Inspect();
        if (s.AppsState == "mixed") Exec(Step.Of("rm_stale"), s);
        settings.Data.AppliedFp = "";
        settings.Save();
        io.Progress(1.0, "Done");
        return JobResult.Success("Spotify was reinstalled. Use Launch Spicetify to re-apply your setup.");
    }

    /// <summary>A zip you can share when something won't work: log, state, history and a trimmed config.</summary>
    public JobResult ExportDiagnostics()
    {
        Snap s = Inspect();
        string outDir = Path.Combine(Path.GetDirectoryName(backups.Folder()) ?? backups.Folder(), "Diagnostics");
        Directory.CreateDirectory(outDir);
        string path = Path.Combine(outDir, $"Diagnostics_{Util.NowStamp()}.zip");
        string home = env.Home;
        string Clean(string text) => string.IsNullOrEmpty(home) ? text : text.Replace(home, "~");

        AppState state = BuildState(s);
        state.Backups = new List<BackupRow>();
        string cfg = "";
        try
        {
            var keep = new List<string>();
            bool skip = false;
            foreach (string line in File.ReadAllText(s.ConfigPath).Split('\n'))
            {
                string l = line.TrimEnd('\r');
                if (l.Trim().Equals("[patch]", StringComparison.OrdinalIgnoreCase)) skip = true;
                else if (l.StartsWith("[")) skip = false;
                if (!skip) keep.Add(l);
            }
            cfg = string.Join("\n", keep);
        }
        catch (Exception) { }

        using (var fs = new FileStream(path, FileMode.Create))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            void Put(string entryName, string text)
            {
                var e = zip.CreateEntry(entryName);
                using (var w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(text);
            }
            Put("state.json", Clean(JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true })));
            Put("launcher.log", Clean(Util.ReadTextTail(env.LogFile, 200000)));
            Put("config-xpui.ini", Clean(cfg));
            Put("history.json", JsonSerializer.Serialize(history.Recent(80), new JsonSerializerOptions { WriteIndented = true }));
        }
        Log("ok", "Diagnostics saved: " + Path.GetFileName(path));
        system.RevealFile(path);
        return new JobResult { Ok = true, Summary = "Diagnostics saved (no passwords or tokens are included).", Path = path };
    }
}
