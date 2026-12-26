namespace SpotifyLauncher;

/// <summary>How the engine talks to whoever drives it (the UI, or a test).</summary>
public interface ICoreIO
{
    void Log(string level, string message);
    void Progress(double? value, string label = "");
    bool Confirm(string title, string body, string yes = "Yes", string no = "No");
    void Changed();
}

public class LauncherError : Exception
{
    public string Hint;
    public LauncherError(string message, string hint = "") : base(message) { Hint = hint ?? ""; }
}

public class StepFailed : Exception
{
    public string Label;
    public RunResult Result;
    public StepFailed(string label, RunResult result = null) : base(label) { Label = label; Result = result; }
}

/// <summary>The user said no to a question, so the job stops quietly.</summary>
public class Declined : Exception { }

/// <summary>Everything the engine knows about the machine right now.</summary>
public class Snap
{
    public bool Admin, Running, StoreInstalled, PendingUpdate, ConfigExists, CliSupported = true;
    public string SpotifyDir = "", SpotifyExe = "", SpotifyEdition = "none", PrefsPath = "", SpotifyVersion = "";
    public string AppsState = "invalid", Fp = "";
    public string CliPath = "", CliVersion = "", ConfigPath = "", Userdata = "";
    public string BackupVersion = "", BackupStatus = "empty";
    public string CfgSpotifyPath = "", CfgPrefsPath = "";
    public List<string> LaunchFlags = new List<string>();
    public Dictionary<string, Dictionary<string, string>> Ini = new Dictionary<string, Dictionary<string, string>>();
}

public class CliInfo
{
    public string Path = "", Version = "", Config = "";
    public long SigTicks, SigSize;
}

public class CheckResult
{
    public string Status = "", Name = "", Detail = "";
    public bool Fixable;
}

public class JobResult
{
    public bool Ok = true, Cancelled, Retry, Fixable;
    public string Summary = "", Hint = "", Path = "";
    public List<CheckResult> Checks;
    public static JobResult Success(string summary) => new JobResult { Ok = true, Summary = summary };
}

public class ReleaseInfo
{
    public string Version = "", Url = "", Digest = "", Source = "pinned", Body = "";
}

public class UpdateInfo
{
    public string Latest = "", Installed = "", MaxSpotify = "";
    public bool Available, Offline;
    public double Checked;
}

// ---------------------------------------------------------------------- what the UI shows
public class CheckRow
{
    public string Key = "", Label = "", Status = "idle", Detail = "";
}

public class Notice
{
    public string Id = "", Level = "info", Text = "", Action = "", Job = "";
}

public class AppState
{
    public List<CheckRow> Checks = new List<CheckRow>();
    public List<Notice> Notices = new List<Notice>();
    public List<BackupRow> Backups = new List<BackupRow>();
    public string Mode = "unknown";
    public bool Ready, Running, Admin, PendingUpdate, CliSupported = true;
    public string SpotifyEdition = "none", SpotifyVersion = "", SpotifyDir = "", SpotifyApps = "";
    public string CliPath = "", CliVersion = "";
    public string BackupStatus = "empty", BackupVersion = "";
    public UpdateInfo Update = new UpdateInfo();
    public string BackupsPath = "", LogPath = "", UserdataPath = "";
    public bool AutoRepair, AutoBackup, AutoUpdateSpicetify, CloseAfterLaunch;
    public bool AskBeforeRestart, CalmMode, StartAtSignIn, BlockSpotifyUpdates, CloseToTray, LaunchAtSignIn, CheckLauncherUpdates;
    public int UpdateCheckHours, AutoBackupDays, KeepAutoBackups, MonitorSeconds;
    public string LaunchFlagsText = "";
    public string BackupDirSetting = "";
}

public class Step
{
    public string Kind;
    public string[] Args = new string[0];
    public bool Optional;
    public static Step Cli(bool optional, params string[] args) => new Step { Kind = "cli", Args = args, Optional = optional };
    public static Step Of(string kind) => new Step { Kind = kind };
}
