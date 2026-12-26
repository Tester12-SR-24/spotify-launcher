using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Media;

namespace SpotifyLauncher.ViewModels;

public class ChoiceVM : Observable
{
    bool _selected;
    public string Label { get; set; } = "";
    public int Value { get; set; }
    public ICommand Command { get; set; }
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

/// <summary>A row of mutually exclusive options (a segmented control).</summary>
public class ChoiceGroup
{
    public ObservableCollection<ChoiceVM> Items { get; } = new ObservableCollection<ChoiceVM>();

    public ChoiceGroup(string key, IEnumerable<(string label, int value)> options, Action<string, int> pick)
    {
        foreach (var (label, value) in options)
        {
            int v = value;
            Items.Add(new ChoiceVM { Label = label, Value = v, Command = new RelayCommand(() => { pick(key, v); Select(v); }) });
        }
    }

    public void Select(int value)
    {
        foreach (var item in Items) item.IsSelected = item.Value == value;
    }
}

/// <summary>Everything on the Settings page.</summary>
public class SettingsViewModel : Observable
{
    readonly Service _svc;
    readonly MainViewModel _main;
    bool _loading, _flagsDirty;
    bool _autoRepair, _autoUpdate, _autoBackup, _closeAfter, _askRestart, _signIn, _blockUpdates, _calm, _toTray, _launchAtSignIn, _checkLauncher, _updateReady;
    string _launcherStatus = "Version " + AppInfo.Version + " is installed.";
    string _flags = "", _flagsStatus = "", _folder = "";
    IBrush _flagsBrush = Pal.Muted;

    public ChoiceGroup Monitor { get; }
    public ChoiceGroup UpdateCheck { get; }
    public ChoiceGroup BackupEvery { get; }
    public ChoiceGroup KeepBackups { get; }

    public ICommand CheckLauncherCommand { get; }
    public ICommand InstallLauncherCommand { get; }
    public ICommand ReleasesCommand { get; }
    public ICommand SaveFlagsCommand { get; }
    public ICommand ChangeFolderCommand { get; }
    public ICommand ResetFolderCommand { get; }
    public ICommand ReinstallCliCommand { get; }
    public ICommand ReinstallSpotifyCommand { get; }
    public ICommand ExportDiagnosticsCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand ViewLogCommand { get; }
    public ICommand ResetAllCommand { get; }

    public SettingsViewModel(Service svc, MainViewModel main)
    {
        _svc = svc; _main = main;
        Action<string, int> pick = (k, v) => _svc.SetChoice(k, v);
        Monitor = new ChoiceGroup("monitor_seconds", new[] { ("20 sec", 20), ("45 sec", 45), ("90 sec", 90), ("2 min", 120) }, pick);
        UpdateCheck = new ChoiceGroup("update_check_hours", new[] { ("Never", 0), ("6 hours", 6), ("Daily", 24), ("Weekly", 168) }, pick);
        BackupEvery = new ChoiceGroup("auto_backup_days", new[] { ("Daily", 1), ("Weekly", 7), ("Monthly", 30) }, pick);
        KeepBackups = new ChoiceGroup("keep_auto_backups", new[] { ("3", 3), ("5", 5), ("10", 10), ("20", 20) }, pick);
        SaveFlagsCommand = new RelayCommand(SaveFlags);
        CheckLauncherCommand = new RelayCommand(CheckLauncher);
        InstallLauncherCommand = new RelayCommand(() => _main.StartAction("update_launcher"));
        ReleasesCommand = new RelayCommand(() => _svc.Sys.OpenPath(SelfUpdate.ReleasesPage));
        ChangeFolderCommand = new RelayCommand(() => _main.ChooseBackupFolder());
        ResetFolderCommand = new RelayCommand(() => _main.ResetBackupFolder());
        ReinstallCliCommand = new RelayCommand(() => _main.ReinstallCliAsk());
        ReinstallSpotifyCommand = new RelayCommand(() => _main.StartAction("reinstall_spotify"));
        ExportDiagnosticsCommand = new RelayCommand(() => _main.StartAction("diagnostics"));
        OpenFolderCommand = new RelayCommand(() => _main.OpenUserdataFolder());
        ViewLogCommand = new RelayCommand(() => _main.ShowFullLog());
        ResetAllCommand = new RelayCommand(() => _main.ResetAllAsk());
        _folder = "";
    }

    // ------------------------------------------------------------------ simple switches
    public bool AutoRepair { get => _autoRepair; set { if (Set(ref _autoRepair, value) && !_loading) _svc.SetBool("auto_repair", value); } }
    public bool AutoUpdate { get => _autoUpdate; set { if (Set(ref _autoUpdate, value) && !_loading) _svc.SetBool("auto_update_spicetify", value); } }
    public bool AutoBackup { get => _autoBackup; set { if (Set(ref _autoBackup, value) && !_loading) _svc.SetBool("auto_backup", value); } }
    public bool CloseAfter { get => _closeAfter; set { if (Set(ref _closeAfter, value) && !_loading) _svc.SetBool("close_after_launch", value); } }
    public bool AskRestart { get => _askRestart; set { if (Set(ref _askRestart, value) && !_loading) _svc.SetBool("ask_before_restart", value); } }
    public bool CloseToTray { get => _toTray; set { if (Set(ref _toTray, value) && !_loading) _svc.SetBool("close_to_tray", value); } }

    /// <summary>Also launch Spicetify when the launcher starts with Windows. Rewrites the startup entry if it exists.</summary>
    public bool LaunchAtSignIn
    {
        get => _launchAtSignIn;
        set
        {
            if (!Set(ref _launchAtSignIn, value) || _loading) return;
            _svc.SetBool("launch_at_sign_in", value);
            if (_signIn) RewriteStartup();
        }
    }

    async void RewriteStartup() => await Task.Run(() => _svc.SetStartAtSignIn(true));

    public bool CheckLauncherUpdates { get => _checkLauncher; set { if (Set(ref _checkLauncher, value) && !_loading) _svc.SetBool("check_launcher_updates", value); } }
    public string LauncherStatus { get => _launcherStatus; set => Set(ref _launcherStatus, value); }
    public bool UpdateReady { get => _updateReady; set => Set(ref _updateReady, value); }

    async void CheckLauncher()
    {
        LauncherStatus = "Checking...";
        LauncherStatus = await Task.Run(() => _svc.CheckLauncher());
        UpdateReady = _svc.Core.PendingLauncher != null;
    }

    public bool CalmMode
    {
        get => _calm;
        set
        {
            if (!Set(ref _calm, value) || _loading) return;
            _svc.SetBool("calm_mode", value);
            _main.SetCalm(value);
        }
    }

    // ------------------------------------------------------------------ switches that touch Windows
    public bool StartAtSignIn
    {
        get => _signIn;
        set
        {
            if (!Set(ref _signIn, value) || _loading) return;
            ApplySignIn(value);
        }
    }

    async void ApplySignIn(bool on)
    {
        bool ok = await Task.Run(() => _svc.SetStartAtSignIn(on));
        if (!ok)
        {
            Quietly(() => StartAtSignIn = !on);
            _main.ShowToast("err", "Windows wouldn't let me change that.");
        }
        else _main.ShowToast("ok", on ? "The launcher will start hidden in the tray when you sign in." : "The launcher won't start with Windows.");
    }

    public bool BlockUpdates
    {
        get => _blockUpdates;
        set
        {
            if (!Set(ref _blockUpdates, value) || _loading) return;
            if (value)
                _main.AskConfirm("Pause Spotify's own updates?",
                    "Spotify will stay on the version you have, so an update can't break Spicetify in the middle of a session. " +
                    "You can turn this off at any time, or update Spotify from the launcher yourself. " +
                    "This makes Spotify's Update folder read-only for your Windows account.",
                    "Pause updates", () => ApplyBlock(true), () => Quietly(() => BlockUpdates = false));
            else ApplyBlock(false);
        }
    }

    async void ApplyBlock(bool on)
    {
        bool ok = await Task.Run(() => _svc.SetBlockSpotifyUpdates(on));
        if (!ok)
        {
            Quietly(() => BlockUpdates = !on);
            _main.ShowToast("err", "I couldn't change Spotify's update folder.");
        }
        else _main.ShowToast("ok", on ? "Spotify won't update itself now." : "Spotify can update itself again.");
    }

    void Quietly(Action change)
    {
        bool was = _loading;
        _loading = true;
        try { change(); } finally { _loading = was; }
    }

    // ------------------------------------------------------------------ text fields
    public string LaunchFlags
    {
        get => _flags;
        set
        {
            if (!Set(ref _flags, value)) return;
            if (!_loading) { _flagsDirty = true; FlagsStatus = ""; }
        }
    }
    public string FlagsStatus { get => _flagsStatus; set { if (Set(ref _flagsStatus, value)) Raise(nameof(HasFlagsStatus)); } }
    public bool HasFlagsStatus => !string.IsNullOrEmpty(_flagsStatus);
    public IBrush FlagsBrush { get => _flagsBrush; set => Set(ref _flagsBrush, value); }
    public string BackupFolder { get => _folder; set => Set(ref _folder, value); }

    async void SaveFlags()
    {
        string text = _flags;
        string err = await Task.Run(() => _svc.SetLaunchFlags(text));
        FlagsBrush = err == null ? Pal.Green : Pal.Red;
        FlagsStatus = err ?? (string.IsNullOrWhiteSpace(text) ? "Saved. Spotify will start without extra flags." : "Saved. Used the next time Spotify starts.");
        if (err == null) _flagsDirty = false;
    }

    // ------------------------------------------------------------------ keep in step with the engine
    public void Sync(AppState st)
    {
        _loading = true;
        try
        {
            AutoRepair = st.AutoRepair; AutoUpdate = st.AutoUpdateSpicetify; AutoBackup = st.AutoBackup; CloseAfter = st.CloseAfterLaunch;
            AskRestart = st.AskBeforeRestart; CalmMode = st.CalmMode; StartAtSignIn = st.StartAtSignIn; BlockUpdates = st.BlockSpotifyUpdates;
            CloseToTray = st.CloseToTray; LaunchAtSignIn = st.LaunchAtSignIn;
            CheckLauncherUpdates = st.CheckLauncherUpdates; UpdateReady = _svc.Core.PendingLauncher != null;
            Monitor.Select(st.MonitorSeconds); UpdateCheck.Select(st.UpdateCheckHours);
            BackupEvery.Select(st.AutoBackupDays); KeepBackups.Select(st.KeepAutoBackups);
            if (!_flagsDirty) LaunchFlags = st.LaunchFlagsText ?? "";
            BackupFolder = string.IsNullOrEmpty(st.BackupDirSetting) ? st.BackupsPath : st.BackupDirSetting;
        }
        finally { _loading = false; }
    }
}
