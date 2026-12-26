using System.Text.RegularExpressions;

namespace SpotifyLauncher;

public class UiEvent
{
    public long I;
    public double Ts;
    public string T = "";           // log | progress | job | done | prompt | state_ready | toast
    public string Lvl = "", Msg = "", Label = "", Action = "", Title = "", Body = "", Hint = "", Yes = "", No = "", Id = "";
    public string Summary = "", Path = "", Kind = "", Text = "";
    public double? V;
    public bool Ok, Cancelled, Fixable;
    public List<CheckResult> Checks;
}

public class BusyException : Exception { }

/// <summary>Runs jobs on worker threads, relays engine output to the UI as events, and blocks jobs on user prompts.</summary>
public class Service
{
    public static readonly Dictionary<string, string> ActionLabels = new Dictionary<string, string>
    {
        ["launch_spicetify"] = "Launching Spicetify",
        ["launch_vanilla"] = "Launching Spotify",
        ["verify"] = "Verifying installation",
        ["repair"] = "Repairing",
        ["backup"] = "Creating backup",
        ["restore"] = "Restoring backup",
        ["update_cli"] = "Updating Spicetify",
        ["update_launcher"] = "Updating the launcher",
        ["diagnostics"] = "Collecting diagnostics",
        ["reinstall_cli"] = "Reinstalling Spicetify",
        ["reinstall_spotify"] = "Reinstalling Spotify",
    };

    class PromptSlot
    {
        public ManualResetEventSlim Done = new ManualResetEventSlim(false);
        public bool Answer;
    }

    sealed class UiIo : ICoreIO
    {
        readonly Service _s;
        public UiIo(Service s) { _s = s; }
        public void Log(string level, string message)
        {
            SpotifyLauncher.Log.Info($"[{level}] {message}");
            _s.Emit(new UiEvent { T = "log", Lvl = level, Msg = message });
        }
        public void Progress(double? value, string label = "") => _s.Emit(new UiEvent { T = "progress", V = value, Label = label ?? "" });
        public bool Confirm(string title, string body, string yes = "Yes", string no = "No") => _s.Ask(title, body, yes, no);
        public void Changed() => _s.RequestRefresh();
    }

    public readonly Env Env;
    public readonly SystemOps Sys;
    public readonly Settings Settings;
    public readonly Core Core;
    public event Action<UiEvent> EventRaised;
    public event Action QuitRequested;
    public event Action RestartRequested;     // a new launcher .exe is in place
    public volatile AppState LatestState;

    readonly object _lock = new object();
    readonly Dictionary<string, PromptSlot> _prompts = new Dictionary<string, PromptSlot>();
    readonly Dictionary<string, Func<string, JobResult>> _actions;
    readonly AutoResetEvent _refresh = new AutoResetEvent(true);
    long _nextId;
    string _jobAction, _jobLabel;
    double _jobStarted;
    volatile bool _stop;

    public Service(Env env, SystemOps sys = null, Settings settings = null, Http http = null)
    {
        Env = env;
        Sys = sys ?? new SystemOps();
        Settings = settings ?? new Settings(env.SettingsFile);
        Core = new Core(env, Sys, Settings, new UiIo(this), http);
        _actions = new Dictionary<string, Func<string, JobResult>>
        {
            ["launch_spicetify"] = a => Core.LaunchSpicetify(),
            ["launch_vanilla"] = a => Core.LaunchVanilla(),
            ["verify"] = a => Core.Verify(),
            ["repair"] = a => Core.Repair(),
            ["backup"] = a => Core.BackupNow(),
            ["restore"] = a => Core.RestoreBackup(a ?? ""),
            ["update_cli"] = a => Core.UpdateCliAction(),
            ["update_launcher"] = a => Core.UpdateLauncher(),
            ["diagnostics"] = a => Core.ExportDiagnostics(),
            ["reinstall_cli"] = a => Core.ReinstallCli(),
            ["reinstall_spotify"] = a => Core.ReinstallSpotify(),
        };
    }

    // ------------------------------------------------------------------ events
    public void Emit(UiEvent ev)
    {
        ev.I = Interlocked.Increment(ref _nextId);
        ev.Ts = Clock.Now;
        var handler = EventRaised;
        if (handler == null) return;
        try { handler(ev); }
        catch (Exception ex) { Log.Error("event handler failed: " + ex); }
    }

    public bool Busy { get { lock (_lock) return _jobAction != null; } }
    public string JobAction { get { lock (_lock) return _jobAction; } }
    public string JobLabel { get { lock (_lock) return _jobLabel; } }
    public double JobStarted { get { lock (_lock) return _jobStarted; } }

    // ------------------------------------------------------------------ jobs
    public void Start(string action, string arg = null)
    {
        Func<string, JobResult> fn;
        if (!_actions.TryGetValue(action ?? "", out fn)) throw new ArgumentException("Unknown action");
        lock (_lock)
        {
            if (_jobAction != null) throw new BusyException();
            _jobAction = action;
            _jobLabel = ActionLabels[action];
            _jobStarted = Clock.Now;
        }
        Emit(new UiEvent { T = "job", Action = action, Label = ActionLabels[action] });
        var thread = new Thread(() => RunJob(action, fn, arg)) { IsBackground = true, Name = "job-" + action };
        thread.Start();
    }

    void RunJob(string action, Func<string, JobResult> fn, string arg)
    {
        JobResult result;
        try
        {
            result = fn(arg) ?? JobResult.Success("");
        }
        catch (Declined)
        {
            result = new JobResult { Ok = true, Cancelled = true, Summary = "Cancelled." };
            Emit(new UiEvent { T = "log", Lvl = "dim", Msg = "Cancelled." });
        }
        catch (LauncherError ex)
        {
            Log.Info($"{action} failed: {ex.Message} | {ex.Hint}");
            result = new JobResult { Ok = false, Summary = ex.Message, Hint = ex.Hint };
            Emit(new UiEvent { T = "log", Lvl = "err", Msg = ex.Message });
            foreach (string line in (ex.Hint ?? "").Split('\n'))
                if (line.Trim().Length > 0) Emit(new UiEvent { T = "log", Lvl = "warn", Msg = line });
        }
        catch (BackupError ex)
        {
            result = new JobResult { Ok = false, Summary = ex.Message };
            Emit(new UiEvent { T = "log", Lvl = "err", Msg = ex.Message });
        }
        catch (Exception ex)
        {
            Log.Error($"{action} crashed: {ex}");
            result = new JobResult { Ok = false, Summary = "Something unexpected went wrong.", Hint = ex.GetType().Name + ": " + ex.Message };
            Emit(new UiEvent { T = "log", Lvl = "err", Msg = "Unexpected error: " + ex.GetType().Name + ": " + ex.Message });
            Emit(new UiEvent { T = "log", Lvl = "dim", Msg = "Details were saved to " + Env.LogFile });
        }
        lock (_lock) { _jobAction = null; _jobLabel = null; }
        Emit(new UiEvent { T = "progress", V = result.Ok ? 1.0 : 0.0, Label = "" });
        Emit(new UiEvent
        {
            T = "done", Action = action, Ok = result.Ok, Cancelled = result.Cancelled, Summary = result.Summary, Hint = result.Hint,
            Checks = result.Checks, Fixable = result.Fixable, Path = result.Path,
        });
        RequestRefresh();
        if (result.Ok && !result.Cancelled && result.Fixable && action == "update_launcher")
        {
            Task.Delay(900).ContinueWith(_ => RestartRequested?.Invoke());
        }
        if (result.Ok && action.StartsWith("launch_", StringComparison.Ordinal) && Settings.CloseAfterLaunch)
        {
            Task.Delay(1500).ContinueWith(_ => QuitRequested?.Invoke());
        }
    }

    // ------------------------------------------------------------------ prompts
    public bool Ask(string title, string body, string yes, string no)
    {
        string id = Guid.NewGuid().ToString("N").Substring(0, 8);
        var slot = new PromptSlot();
        lock (_lock) _prompts[id] = slot;
        Emit(new UiEvent { T = "prompt", Id = id, Title = title, Body = body, Yes = yes, No = no });
        slot.Done.Wait(TimeSpan.FromMinutes(15));
        lock (_lock) _prompts.Remove(id);
        return slot.Answer;
    }

    public bool Answer(string id, bool value)
    {
        PromptSlot slot;
        lock (_lock)
        {
            if (!_prompts.TryGetValue(id, out slot)) return false;
            _prompts.Remove(id);
        }
        slot.Answer = value;
        slot.Done.Set();
        return true;
    }

    /// <summary>Answer every open question with "no" (used when the window closes while a job waits on the user).</summary>
    public void CancelPrompts()
    {
        List<string> ids;
        lock (_lock) ids = _prompts.Keys.ToList();
        foreach (string id in ids) Answer(id, false);
    }

    // ------------------------------------------------------------------ background state
    public void StartBackground()
    {
        var t = new Thread(BackgroundLoop) { IsBackground = true, Name = "state" };
        t.Start();
    }

    public void RequestRefresh() => _refresh.Set();

    void BackgroundLoop()
    {
        double lastUpdateCheck = 0, lastBackupCheck = 0, lastLauncherCheck = 0;
        SyncUpdateBlock();
        while (!_stop)
        {
            _refresh.WaitOne(5000);
            if (_stop) return;
            try
            {
                if (Clock.Now - lastUpdateCheck > 3600)
                {
                    lastUpdateCheck = Clock.Now;
                    Core.CheckUpdate();
                }
                if (Settings.Data.CheckLauncherUpdates && Clock.Now - lastLauncherCheck > 6 * 3600)
                {
                    lastLauncherCheck = Clock.Now;
                    Core.CheckLauncher();
                }
                LatestState = Core.State(true);
                if (!Busy && Settings.AutoBackup && Clock.Now - lastBackupCheck > 600)
                {
                    lastBackupCheck = Clock.Now;                 // scheduled backups keep working while the launcher lives in the tray
                    Core.RunScheduledBackup();
                }
                Emit(new UiEvent { T = "state_ready" });
            }
            catch (Exception ex) { Log.Error("state refresh failed: " + ex); }
        }
    }

    public void Stop() { _stop = true; _refresh.Set(); }

    // ------------------------------------------------------------------ settings
    public void SetBool(string key, bool value)
    {
        switch (key)
        {
            case "auto_repair": Settings.Data.AutoRepair = value; break;
            case "auto_backup": Settings.Data.AutoBackup = value; break;
            case "auto_update_spicetify": Settings.Data.AutoUpdateSpicetify = value; break;
            case "close_after_launch": Settings.Data.CloseAfterLaunch = value; break;
            case "ask_before_restart": Settings.Data.AskBeforeRestart = value; break;
            case "calm_mode": Settings.Data.CalmMode = value; break;
            case "close_to_tray": Settings.Data.CloseToTray = value; break;
            case "check_launcher_updates": Settings.Data.CheckLauncherUpdates = value; break;
            case "launch_at_sign_in": Settings.Data.LaunchAtSignIn = value; break;
            default: return;
        }
        Settings.Save();
        RequestRefresh();
    }

    /// <summary>Numeric choices from the settings page. Unknown values are ignored.</summary>
    public void SetChoice(string key, int value)
    {
        switch (key)
        {
            case "monitor_seconds": Settings.Data.MonitorSeconds = value; break;
            case "keep_auto_backups": Settings.Data.KeepAutoBackups = value; break;
            case "update_check_hours": Settings.Data.UpdateCheckHours = value; break;
            case "auto_backup_days": Settings.Data.AutoBackupDays = value; break;
            default: return;
        }
        Settings.Save();
        RequestRefresh();
    }

    /// <summary>Start the launcher (and Spicetify) when you sign in to Windows. Blocking: call off the UI thread.</summary>
    public bool SetStartAtSignIn(bool on)
    {
        string exe = Environment.ProcessPath ?? "";
        string cmd = "\"" + exe + "\" --tray" + (Settings.Data.LaunchAtSignIn ? " --run spicetify" : "");
        bool ok = Sys.SetAutostart(on, cmd);
        RequestRefresh();
        return ok;
    }

    /// <summary>Stop Spotify from downloading its own updates (or allow them again). Blocking: call off the UI thread.</summary>
    public bool SetBlockSpotifyUpdates(bool on)
    {
        bool ok = Sys.SetSpotifyUpdatesBlocked(Env.SpotifyUpdateDir, on);
        if (ok)
        {
            Settings.Data.BlockSpotifyUpdates = on;
            Settings.Save();
        }
        RequestRefresh();
        return ok;
    }

    /// <summary>Keep the stored flag honest if the folder permissions were changed outside the launcher.</summary>
    void SyncUpdateBlock()
    {
        try
        {
            bool actual = Sys.SpotifyUpdatesBlocked(Env.SpotifyUpdateDir);
            if (actual != Settings.Data.BlockSpotifyUpdates)
            {
                Settings.Data.BlockSpotifyUpdates = actual;
                Settings.Save();
            }
        }
        catch (Exception) { }
    }

    /// <summary>"Check now" on the Settings page. Blocking: call off the UI thread.</summary>
    public string CheckLauncher()
    {
        try { return Core.CheckLauncher(); }
        catch (Exception ex) { return "Couldn't check: " + ex.Message; }
        finally { RequestRefresh(); }
    }

    /// <summary>Returns an error message, or null when saved. Blocking: call off the UI thread.</summary>
    public string SetLaunchFlags(string text)
    {
        try { return Core.SetLaunchFlags(text); }
        catch (LauncherError ex) { return ex.Message; }
        catch (Exception ex) { return "Couldn't save that: " + ex.Message; }
        finally { RequestRefresh(); }
    }

    /// <summary>Back to the defaults. Learned state (update cache, rollback memory) is kept. Blocking.</summary>
    public void ResetSettings()
    {
        Sys.SetAutostart(false, null);
        if (Settings.Data.BlockSpotifyUpdates) Sys.SetSpotifyUpdatesBlocked(Env.SpotifyUpdateDir, false);
        var old = Settings.Data;
        Settings.Data = new SettingsData
        {
            LastAutoBackup = old.LastAutoBackup, AppliedFp = old.AppliedFp, BlockedCli = old.BlockedCli, UnstablePair = old.UnstablePair,
            PrevCli = old.PrevCli, UpdateCheckedAt = old.UpdateCheckedAt, UpdateLatest = old.UpdateLatest,
            UpdateMaxSpotify = old.UpdateMaxSpotify, UpdateDigest = old.UpdateDigest, UpdateUrl = old.UpdateUrl,
        };
        Settings.Save();
        RequestRefresh();
    }

    /// <summary>Returns an error message, or null when saved.</summary>
    public string SetBackupDir(string raw)
    {
        raw = (raw ?? "").Trim().Trim('"');
        if (raw.Length > 0)
        {
            string p = Environment.ExpandEnvironmentVariables(raw);
            if (!Path.IsPathRooted(p)) return "Please enter a full folder path, like D:\\Backups\\Spicetify";
            try { Directory.CreateDirectory(p); }
            catch (Exception ex) { return "I can't use that folder: " + ex.Message; }
            raw = p;
        }
        Settings.Data.BackupDir = raw;
        Settings.Save();
        RequestRefresh();
        return null;
    }
}
