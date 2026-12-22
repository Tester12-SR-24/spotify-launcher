using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace SpotifyLauncher.ViewModels;

/// <summary>What the window has to be able to do for the view model.</summary>
public interface IWindowHost
{
    void ShowWindow();
    void CloseApp();
    Task<string> PickFolder(string initial);
    Task<string> PickFile(string initial);
    Task CopyText(string text);
}

public class MainViewModel : Observable
{
    readonly Service _svc;
    readonly IWindowHost _host;
    readonly DispatcherTimer _timer;
    readonly Queue<ModalVM> _queue = new Queue<ModalVM>();
    static readonly string[] Pages = { "home", "activity", "backups", "settings" };
    AppState _state;
    string _qaSig = "";
    PageVM _currentPage;
    double _t, _targetProgress;
    string _checksSig = "", _noticesSig = "", _backupsSig = "";
    public bool ExitWhenIdle;

    public MainViewModel(Service svc, IWindowHost host)
    {
        _svc = svc; _host = host;
        _greeting = Greet();
        _subline = "Checking your setup...";
        _playerTitle = "Ready";
        _playerSub = "Pick a launcher on the Home page";
        _tint = MakeTint(150, 150, 175);
        _currentPage = new HomePageVM { Main = this };
        SetAurora("vanilla");
        _healthBg = Pal.B("#1F1ED760");

        bool NotBusy() => !IsBusy;
        LaunchSpiceCommand = new RelayCommand(() => Run("launch_spicetify"), NotBusy);
        LaunchPlainCommand = new RelayCommand(() => Run("launch_vanilla"), NotBusy);
        RefreshCommand = new RelayCommand(() => _svc.RequestRefresh());
        SettingsCommand = new RelayCommand(() => SetTab("settings"));
        Settings = new SettingsViewModel(svc, this);
        QuitCommand = new RelayCommand(Quit);
        CopyLogCommand = new RelayCommand(CopyLog);
        ClearLogCommand = new RelayCommand(() => { Logs.Clear(); RecentLogs.Clear(); });
        FullLogCommand = new RelayCommand(ShowFullLog);
        CreateBackupCommand = new RelayCommand(() => Run("backup"), NotBusy);
        ImportBackupCommand = new RelayCommand(ImportBackup, NotBusy);
        OpenBackupsCommand = new RelayCommand(() => OpenFolder(_svc.Core.backups.Folder()));
        TabCommand = new RelayCommand(p => SetTab(p as string ?? "activity"));

        Tools = new List<ToolVM>
        {
            new ToolVM { Title = "Verify installation", Subtitle = "Check everything, change nothing", Icon = Icons.Get("shield"), Command = new RelayCommand(() => Run("verify"), NotBusy) },
            new ToolVM { Title = "Repair", Subtitle = "Fix problems automatically", Icon = Icons.Get("wrench"), Command = new RelayCommand(() => Run("repair"), NotBusy) },
            new ToolVM { Title = "Back up Spicetify", Subtitle = "Themes, extensions & config", Icon = Icons.Get("download"), Command = new RelayCommand(() => Run("backup"), NotBusy) },
            new ToolVM { Title = "Restore a backup", Subtitle = "Bring an earlier setup back", Icon = Icons.Get("history"), Command = new RelayCommand(() => SetTab("backups")) },
        };

        Logs.CollectionChanged += (s, e) => Raise(nameof(HasLogLines));
        _svc.EventRaised += ev => Dispatcher.UIThread.Post(() => Handle(ev));
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _timer.Tick += (s, e) => OnTick();
        _timer.Start();
        _svc.StartBackground();
    }

    // ===================================================================== bindable state
    string _greeting, _subline, _playerTitle, _playerSub, _progressLabel = "Idle", _elapsed = "", _backupsPath = "", _backupsDesc = "";
    string _spotifyChip = "", _cliChip = "", _spiceBadge = "", _plainBadge = "", _tab = "home", _backupCount = "", _healthSummary = "";
    bool _isBusy, _spiceRunning, _plainRunning, _hasSpotifyChip, _hasCliChip, _spiceBadgeVisible, _plainBadgeVisible, _spotifyOpen, _isIndeterminate, _hasBackups;
    double _progressShown, _spiceOpacity = 1, _plainOpacity = 1, _pulse = 1, _eq1 = 8, _eq2 = 8, _eq3 = 8, _eq4 = 8;
    IBrush _tint, _spiceBadgeBrush = Pal.Green, _plainBadgeBrush = Pal.Grey, _spotifyChipDot = Pal.Grey, _auroraA, _auroraB, _auroraC, _healthBrush = Pal.Green, _healthBg;
    ModalVM _modal;

    public string Greeting { get => _greeting; set => Set(ref _greeting, value); }
    public string Subline { get => _subline; set => Set(ref _subline, value); }
    public string PlayerTitle { get => _playerTitle; set => Set(ref _playerTitle, value); }
    public string PlayerSub { get => _playerSub; set => Set(ref _playerSub, value); }
    public string ProgressLabel { get => _progressLabel; set => Set(ref _progressLabel, value); }
    public string Elapsed { get => _elapsed; set => Set(ref _elapsed, value); }
    public string BackupsPath { get => _backupsPath; set => Set(ref _backupsPath, value); }
    public string BackupsDesc { get => _backupsDesc; set => Set(ref _backupsDesc, value); }
    public string SpotifyChip { get => _spotifyChip; set => Set(ref _spotifyChip, value); }
    public string CliChip { get => _cliChip; set => Set(ref _cliChip, value); }
    public string SpiceBadge { get => _spiceBadge; set => Set(ref _spiceBadge, value); }
    public string PlainBadge { get => _plainBadge; set => Set(ref _plainBadge, value); }
    public string BackupCount { get => _backupCount; set => Set(ref _backupCount, value); }
    public bool HasSpotifyChip { get => _hasSpotifyChip; set => Set(ref _hasSpotifyChip, value); }
    public bool HasCliChip { get => _hasCliChip; set => Set(ref _hasCliChip, value); }
    public bool SpiceBadgeVisible { get => _spiceBadgeVisible; set => Set(ref _spiceBadgeVisible, value); }
    public bool PlainBadgeVisible { get => _plainBadgeVisible; set => Set(ref _plainBadgeVisible, value); }
    public bool SpotifyOpen { get => _spotifyOpen; set => Set(ref _spotifyOpen, value); }
    public bool IsIndeterminate { get => _isIndeterminate; set => Set(ref _isIndeterminate, value); }
    public bool HasBackups { get => _hasBackups; set { if (Set(ref _hasBackups, value)) Raise(nameof(NoBackups)); } }
    public bool NoBackups => !_hasBackups;
    public bool HasLogLines => Logs.Count > 0;
    public bool HasBackupCount => !string.IsNullOrEmpty(_backupCount);
    public double ProgressShown { get => _progressShown; set { if (Set(ref _progressShown, value)) Raise(nameof(RingSweep)); } }
    public double RingSweep => Math.Max(10, Math.Min(359.9, _progressShown * 3.6));
    public IBrush AuroraA { get => _auroraA; set => Set(ref _auroraA, value); }
    public IBrush AuroraB { get => _auroraB; set => Set(ref _auroraB, value); }
    public IBrush AuroraC { get => _auroraC; set => Set(ref _auroraC, value); }
    public string HealthSummary { get => _healthSummary; set => Set(ref _healthSummary, value); }
    public IBrush HealthBrush { get => _healthBrush; set => Set(ref _healthBrush, value); }
    public IBrush HealthBg { get => _healthBg; set => Set(ref _healthBg, value); }
    public PageVM CurrentPage { get => _currentPage; set => Set(ref _currentPage, value); }
    bool _ambientOn = true, _successBurst, _isLoading = true;
    double _healthSweep = 14;
    string _healthCount = "";
    /// <summary>False while the window is in the background, so the endless decorative animations stop.</summary>
    bool _calm;
    public bool AmbientOn { get => _ambientOn && !_calm; set { if (Set(ref _ambientOn, value)) { } Raise(nameof(AmbientOn)); } }
    public string VersionText => "v" + AppInfo.Version;
    /// <summary>True while Shift is held: confirmations raised by the interface are skipped (set by the window).</summary>
    public bool ShiftHeld { get; set; }
    public bool CloseToTray => _svc.Settings.Data.CloseToTray;
    string _spotifyVer = "", _cliVer = "";
    public string SpotifyVer { get => _spotifyVer; set => Set(ref _spotifyVer, value); }
    public string CliVer { get => _cliVer; set => Set(ref _cliVer, value); }
    public bool IsIndicatorVisible => _tab != "settings";
    string _aboutText = "";
    public string AboutText { get => _aboutText; set => Set(ref _aboutText, value); }
    public bool SuccessBurst { get => _successBurst; set => Set(ref _successBurst, value); }
    public bool IsLoading { get => _isLoading; set { if (Set(ref _isLoading, value)) Raise(nameof(IsLoaded)); } }
    public bool IsLoaded => !_isLoading;
    public double HealthSweep { get => _healthSweep; set => Set(ref _healthSweep, value); }
    public string HealthCount { get => _healthCount; set => Set(ref _healthCount, value); }
    public Avalonia.Thickness NavIndicatorMargin => new Avalonia.Thickness(0, Math.Min(2, Math.Max(0, Array.IndexOf(Pages, _tab))) * 52, 0, 0);
    public bool IsHomeTab => _tab == "home";
    public ObservableCollection<QuickActionVM> QuickActions { get; } = new ObservableCollection<QuickActionVM>();
    public ObservableCollection<LogLine> RecentLogs { get; } = new ObservableCollection<LogLine>();
    public double SpiceOpacity { get => _spiceOpacity; set => Set(ref _spiceOpacity, value); }
    public double PlainOpacity { get => _plainOpacity; set => Set(ref _plainOpacity, value); }
    public double Pulse { get => _pulse; set => Set(ref _pulse, value); }
    public double Eq1 { get => _eq1; set => Set(ref _eq1, value); }
    public double Eq2 { get => _eq2; set => Set(ref _eq2, value); }
    public double Eq3 { get => _eq3; set => Set(ref _eq3, value); }
    public double Eq4 { get => _eq4; set => Set(ref _eq4, value); }
    public IBrush Tint { get => _tint; set => Set(ref _tint, value); }
    public IBrush SpiceBadgeBrush { get => _spiceBadgeBrush; set => Set(ref _spiceBadgeBrush, value); }
    public IBrush PlainBadgeBrush { get => _plainBadgeBrush; set => Set(ref _plainBadgeBrush, value); }
    public IBrush SpotifyChipDot { get => _spotifyChipDot; set => Set(ref _spotifyChipDot, value); }
    public RotateTransform Spin { get; } = new RotateTransform();
    public SettingsViewModel Settings { get; }

    public bool SpiceRunning { get => _spiceRunning; set { if (Set(ref _spiceRunning, value)) Raise(nameof(SpiceIdle)); } }
    public bool PlainRunning { get => _plainRunning; set { if (Set(ref _plainRunning, value)) Raise(nameof(PlainIdle)); } }
    public bool SpiceIdle => !_spiceRunning;
    public bool PlainIdle => !_plainRunning;
    public bool NotBusyFlag => !_isBusy;

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!Set(ref _isBusy, value)) return;
            Raise(nameof(NotBusyFlag));
            Raise(nameof(PlayerIdle));
            RaiseCommands();
        }
    }
    public bool PlayerIdle => !_isBusy;

    public string Tab
    {
        get => _tab;
        set
        {
            if (!Set(ref _tab, value)) return;
            Raise(nameof(IsActivityTab)); Raise(nameof(IsSettingsTab)); Raise(nameof(IsBackupsTab));
            Raise(nameof(IsHomeTab)); Raise(nameof(NavIndicatorMargin)); Raise(nameof(IsIndicatorVisible));
            CurrentPage = value == "activity" ? new ActivityPageVM { Main = this }
                        : value == "settings" ? new SettingsPageVM { Main = this }
                        : value == "backups" ? new BackupsPageVM { Main = this }
                        : (PageVM)new HomePageVM { Main = this };
        }
    }
    public bool IsActivityTab => _tab == "activity";
    public bool IsSettingsTab => _tab == "settings";
    public bool IsBackupsTab => _tab == "backups";

    public ModalVM Modal
    {
        get => _modal;
        set { if (Set(ref _modal, value)) Raise(nameof(HasModal)); }
    }
    public bool HasModal => _modal != null;

    public ObservableCollection<CheckVM> Checks { get; } = new ObservableCollection<CheckVM>();
    public ObservableCollection<NoticeVM> Notices { get; } = new ObservableCollection<NoticeVM>();
    public ObservableCollection<LogLine> Logs { get; } = new ObservableCollection<LogLine>();
    public ObservableCollection<BackupVM> BackupItems { get; } = new ObservableCollection<BackupVM>();
    public ObservableCollection<ToastVM> Toasts { get; } = new ObservableCollection<ToastVM>();
    public List<ToolVM> Tools { get; }

    public ICommand LaunchSpiceCommand { get; }
    public ICommand LaunchPlainCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand SettingsCommand { get; }
    public ICommand QuitCommand { get; }
    public ICommand CopyLogCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand FullLogCommand { get; }
    public ICommand CreateBackupCommand { get; }
    public ICommand ImportBackupCommand { get; }
    public ICommand OpenBackupsCommand { get; }
    public ICommand TabCommand { get; }

    void RaiseCommands()
    {
        foreach (var c in new[] { LaunchSpiceCommand, LaunchPlainCommand, CreateBackupCommand, ImportBackupCommand })
            (c as RelayCommand)?.RaiseCanExecuteChanged();
        foreach (var t in Tools) (t.Command as RelayCommand)?.RaiseCanExecuteChanged();
        foreach (var n in Notices) (n.Command as RelayCommand)?.RaiseCanExecuteChanged();
        foreach (var q in QuickActions) (q.Command as RelayCommand)?.RaiseCanExecuteChanged();
    }

    // ===================================================================== actions
    static string Greet()
    {
        int h = DateTime.Now.Hour;
        return h < 5 ? "Good night" : h < 12 ? "Good morning" : h < 18 ? "Good afternoon" : "Good evening";
    }

    void Run(string action, string arg = null)
    {
        try { _svc.Start(action, arg); }
        catch (BusyException) { ShowToast("warn", "Another task is still running."); }
        catch (ArgumentException ex) { ShowToast("err", ex.Message); }
    }

    void SetTab(string tab) => Tab = tab;

    void OpenFolder(string path)
    {
        try { Directory.CreateDirectory(path); } catch (Exception) { }
        _svc.Sys.OpenPath(path);
    }

    void Quit()
    {
        if (IsBusy)
            Ask("Quit now?", "A task is still running. It will be stopped part-way.", "Quit", () => _host.CloseApp(), "Keep going", true);
        else _host.CloseApp();
    }

    async void CopyLog()
    {
        string text = string.Join("\n", Logs.Select(l => l.Time + "  " + l.Message));
        try { await _host.CopyText(text); ShowToast("ok", "Log copied."); }
        catch (Exception ex) { ShowToast("err", ex.Message); }
    }

    public void ShowFullLog()
    {
        string text = Util.ReadTextTail(_svc.Env.LogFile, 60000);
        if (string.IsNullOrEmpty(text)) text = "(The log is empty.)";
        var m = new ModalVM { Title = "Full log", Extra = new TextContent { Text = text }, Wide = true, DismissValue = "close" };
        m.Actions.Add(MakeAction("Open folder", "text", m, "folder"));
        m.Actions.Add(MakeAction("Close", "white", m, "close"));
        m.OnResult = v => { if ((v as string) == "folder") OpenFolder(Path.GetDirectoryName(_svc.Env.LogFile)); };
        OpenModal(m);
    }

    async void ImportBackup()
    {
        string path = await _host.PickFile(_svc.Core.backups.Folder());
        if (string.IsNullOrEmpty(path)) return;
        await Task.Run(() =>
        {
            try
            {
                _svc.Core.backups.ImportFile(path);
                Dispatcher.UIThread.Post(() => ShowToast("ok", "Backup imported."));
            }
            catch (Exception ex) { Dispatcher.UIThread.Post(() => ShowToast("err", ex.Message)); }
            _svc.RequestRefresh();
        });
    }

    void RestoreBackup(string name) =>
        Ask("Restore this backup?",
            $"This replaces your current Spicetify config, themes, extensions and custom apps with the ones saved in:\n{name}\n\nA safety copy of your current setup is saved first, and Spotify will be closed.",
            "Restore", () => Run("restore", name), "Cancel", true);

    void RevealBackup(string name)
    {
        try { _svc.Sys.RevealFile(_svc.Core.backups.Resolve(name)); }
        catch (Exception ex) { ShowToast("err", ex.Message); }
    }

    void DeleteBackup(string name) =>
        Ask("Delete this backup?", name + "\n\nThis can't be undone.", "Delete", () =>
        {
            try { _svc.Core.backups.Delete(name); ShowToast("ok", "Backup deleted."); }
            catch (Exception ex) { ShowToast("err", ex.Message); }
            _svc.RequestRefresh();
        }, "Cancel", true);

    // ===================================================================== settings page helpers
    string FolderShown()
    {
        string custom = _svc.Settings.Data.BackupDir ?? "";
        return custom != "" ? custom : _svc.Core.backups.Folder();
    }

    public async void ChooseBackupFolder()
    {
        string path = await _host.PickFolder(FolderShown());
        if (string.IsNullOrEmpty(path)) return;
        string err = _svc.SetBackupDir(path);
        if (err != null) ShowToast("err", err);
        else { Settings.BackupFolder = FolderShown(); ShowToast("ok", "Backups will be saved there from now on."); }
    }

    public void ResetBackupFolder()
    {
        _svc.SetBackupDir("");
        Settings.BackupFolder = FolderShown();
    }

    public void ReinstallCliAsk() =>
        Ask("Reinstall Spicetify?", "This downloads Spicetify again and replaces the copy on disk. Your config, themes and extensions are kept.",
            "Reinstall", () => Run("reinstall_cli"), "Cancel", false);

    public void OpenUserdataFolder() =>
        OpenFolder(_state != null && _state.UserdataPath != "" ? _state.UserdataPath : _svc.Env.SpicetifyUserdata);

    public void ResetAllAsk() =>
        Ask("Reset all settings?", "Every option on the Settings page goes back to its default. Your backups and Spicetify setup are not touched.",
            "Reset", () => ResetAll(), "Cancel", true);

    async void ResetAll()
    {
        await Task.Run(() => _svc.ResetSettings());
        Settings.Sync(_svc.Core.State(false));
        ShowToast("ok", "Settings are back to their defaults.");
    }

    public void AskConfirm(string title, string body, string yes, Action then, Action otherwise = null) =>
        Ask(title, body, yes, then, "Cancel", false, otherwise);

    /// <summary>Calm mode keeps the background still. Otherwise it only pauses while the window is not in front.</summary>
    public void SetCalm(bool calm)
    {
        _calm = calm;
        Raise(nameof(AmbientOn));
    }

    // ===================================================================== modals and toasts
    ModalAction MakeAction(string label, string style, ModalVM owner, object value)
    {
        var a = new ModalAction { Label = label, Command = new RelayCommand(() => CloseModal(owner, value)) };
        switch (style)
        {
            case "green": a.Background = Pal.Green; a.Foreground = Pal.B("#000000"); a.BorderBrush = Pal.Green; break;
            case "white": a.Background = Pal.White; a.Foreground = Pal.B("#000000"); a.BorderBrush = Pal.White; break;
            case "danger": a.Background = Pal.White; a.Foreground = Pal.B("#B00020"); a.BorderBrush = Pal.White; break;
            default: a.Background = Pal.B("#00000000"); a.Foreground = Pal.White; a.BorderBrush = Pal.B("#00000000"); break;
        }
        return a;
    }

    public void OpenModal(ModalVM m)
    {
        if (Modal == null) Modal = m;
        else _queue.Enqueue(m);
    }

    void CloseModal(ModalVM m, object value)
    {
        if (Modal != m) return;
        Modal = null;
        m.OnResult?.Invoke(value);
        if (Modal == null && _queue.Count > 0) Modal = _queue.Dequeue();
    }

    /// <summary>Esc key / click outside: close with the dialog's dismiss value if it has one.</summary>
    public void DismissModal()
    {
        var m = Modal;
        if (m != null && m.DismissValue != null) CloseModal(m, m.DismissValue);
    }

    void Ask(string title, string body, string yes, Action then, string no = "Cancel", bool danger = false, Action otherwise = null)
    {
        if (Modal != null) return;
        if (ShiftHeld) { then(); return; }      // Shift-click: do it without asking
        var m = new ModalVM { Title = title, Body = body, DismissValue = false };
        m.Actions.Add(MakeAction(no, "text", m, false));
        m.Actions.Add(MakeAction(yes, danger ? "danger" : "green", m, true));
        m.OnResult = v => { if (v is bool b && b) then(); else otherwise?.Invoke(); };
        OpenModal(m);
    }

    public void ShowToast(string kind, string text)
    {
        string icon = kind == "ok" ? "ok" : kind == "err" ? "err" : kind == "warn" ? "warn" : "info";
        IBrush brush = kind == "ok" ? Pal.Green : kind == "err" ? Pal.Red : kind == "warn" ? Pal.Amber : Pal.Blue;
        var t = new ToastVM { Text = text, Icon = Icons.Get(icon), IconBrush = brush };
        Toasts.Add(t);
        var remove = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.6) };
        remove.Tick += (s, e) => { remove.Stop(); Toasts.Remove(t); };
        remove.Start();
    }

    // ===================================================================== engine events
    void Handle(UiEvent ev)
    {
        switch (ev.T)
        {
            case "log": AddLog(ev.Ts, ev.Lvl, ev.Msg); break;
            case "progress":
                if (ev.V.HasValue) { _targetProgress = ev.V.Value * 100; IsIndeterminate = false; }
                else IsIndeterminate = IsBusy;
                if (!string.IsNullOrEmpty(ev.Label)) { ProgressLabel = IsBusy ? ProgressLabel : "Idle"; PlayerSub = ev.Label; }
                break;
            case "job":
                IsBusy = true;
                _jobStarted = ev.Ts;
                PlayerTitle = ev.Label;
                PlayerSub = "Starting...";
                _targetProgress = 0; ProgressShown = 0; IsIndeterminate = false;
                SpiceRunning = ev.Action == "launch_spicetify";
                PlainRunning = ev.Action == "launch_vanilla";
                SpiceOpacity = SpiceRunning ? 1 : 0.45;
                PlainOpacity = PlainRunning ? 1 : 0.45;
                break;
            case "state_ready": if (_svc.LatestState != null) ApplyState(_svc.LatestState); break;
            case "toast": ShowToast(ev.Kind, ev.Text); break;
            case "prompt":
                _host.ShowWindow();
                var pm = new ModalVM { Title = ev.Title, Body = ev.Body, DismissValue = false, PromptId = ev.Id };
                pm.Actions.Add(MakeAction(ev.No, "text", pm, false));
                pm.Actions.Add(MakeAction(ev.Yes, "green", pm, true));
                string pid = ev.Id;
                pm.OnResult = v => _svc.Answer(pid, v is bool b && b);
                OpenModal(pm);
                break;
            case "done": Done(ev); break;
        }
    }

    double _jobStarted;

    void AddLog(double ts, string level, string msg)
    {
        string brush;
        switch (level)
        {
            case "ok": brush = "#52E688"; break;
            case "warn": brush = "#FFC069"; break;
            case "err": brush = "#FF8D98"; break;
            case "dim": brush = "#7D7D7D"; break;
            default: brush = "#FFFFFF"; break;
        }
        Logs.Add(new LogLine
        {
            Time = DateTimeOffset.FromUnixTimeMilliseconds((long)(ts * 1000)).ToLocalTime().ToString("HH:mm:ss"),
            Message = msg, Brush = Pal.B(brush), Weight = level == "err" ? FontWeight.Bold : FontWeight.Normal,
        });
        if (Logs.Count > 800) for (int i = 0; i < 150; i++) Logs.RemoveAt(0);
        RecentLogs.Add(Logs[Logs.Count - 1]);
        while (RecentLogs.Count > 4) RecentLogs.RemoveAt(0);
    }

    void Done(UiEvent ev)
    {
        IsBusy = false;
        SpiceRunning = false; PlainRunning = false; SpiceOpacity = 1; PlainOpacity = 1;
        _targetProgress = 0; IsIndeterminate = false; ProgressShown = 0; ProgressLabel = "Idle"; Elapsed = "";
        PlayerTitle = "Ready";
        PlayerSub = ev.Cancelled ? "Cancelled" : (ev.Summary ?? "");
        // questions that belonged to this job no longer exist
        if (Modal != null && Modal.PromptId != "") Modal = null;
        var keep = _queue.Where(q => q.PromptId == "").ToList();
        _queue.Clear();
        foreach (var q in keep) _queue.Enqueue(q);
        _svc.RequestRefresh();
        if (ev.Ok && !ev.Cancelled) Burst();

        if (ev.Cancelled) { ShowToast("info", "Cancelled."); }
        else if (ev.Action == "verify" && ev.Checks != null) ShowReport(ev);
        else if (ev.Ok) ShowToast("ok", string.IsNullOrEmpty(ev.Summary) ? "Done." : ev.Summary);
        else
        {
            ShowToast("err", string.IsNullOrEmpty(ev.Summary) ? "That did not work." : ev.Summary);
            var m = new ModalVM { Title = "That didn't work", Body = ev.Summary ?? "", Hint = ev.Hint ?? "", DismissValue = "close" };
            m.Actions.Add(MakeAction("Close", "text", m, "close"));
            m.Actions.Add(MakeAction("View log", "white", m, "log"));
            m.OnResult = v => { if ((v as string) == "log") ShowFullLog(); };
            OpenModal(m);
        }
        if (ExitWhenIdle) _host.CloseApp();
    }

    /// <summary>One ripple of light from the status orb to celebrate a finished task.</summary>
    void Burst()
    {
        SuccessBurst = true;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
        t.Tick += (s, e) => { t.Stop(); SuccessBurst = false; };
        t.Start();
    }

    void ShowReport(UiEvent ev)
    {
        var content = new ReportContent();
        foreach (var c in ev.Checks)
        {
            string icon = c.Status == "ok" ? "ok" : c.Status == "warn" ? "warn" : c.Status == "bad" ? "err" : "info";
            IBrush brush = c.Status == "ok" ? Pal.Green : c.Status == "warn" ? Pal.Amber : c.Status == "bad" ? Pal.Red : Pal.Muted;
            content.Rows.Add(new ReportRow { Name = c.Name, Detail = c.Detail, Icon = Icons.Get(icon), IconBrush = brush });
        }
        var m = new ModalVM { Title = ev.Ok ? "All clear" : "Verification report", Body = ev.Summary ?? "", Extra = content, Wide = true, DismissValue = "close" };
        if (ev.Fixable)
        {
            m.Actions.Add(MakeAction("Close", "text", m, "close"));
            m.Actions.Add(MakeAction("Repair now", "green", m, "repair"));
        }
        else m.Actions.Add(MakeAction("Close", "white", m, "close"));
        m.OnResult = v => { if ((v as string) == "repair") Run("repair"); };
        OpenModal(m);
    }

    /// <summary>Called by the window when it is about to close. Returns false to keep the app alive in the background.</summary>
    public bool CanCloseNow()
    {
        if (!IsBusy) return true;
        _svc.CancelPrompts();
        ExitWhenIdle = true;
        return false;
    }

    public void HandleIpc(IpcMessage msg)
    {
        if (msg.Cmd == "focus") _host.ShowWindow();
        else if (msg.Cmd == "run" && !string.IsNullOrEmpty(msg.Action)) { _host.ShowWindow(); ExitWhenIdle = false; Run(msg.Action); }
    }

    public void StartAction(string action) => Run(action);

    // ===================================================================== state -> UI
    static IBrush MakeTint(byte r, byte g, byte b)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
            EndPoint = new Avalonia.RelativePoint(0, 1, Avalonia.RelativeUnit.Relative),
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(92, r, g, b), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, r, g, b), 1));
        return brush;
    }

    string BuildSubline(AppState st)
    {
        if (st.Admin) return "Spicetify won't run as administrator. Close the launcher and open it normally.";
        if (st.SpotifyEdition == "none") return "Spotify isn't installed yet. The launcher can install it and set up Spicetify for you.";
        if (st.SpotifyEdition == "store") return "Only the Microsoft Store version of Spotify was found. Spicetify needs the desktop app.";
        if (st.CliPath != "" && st.CliVersion != "" && !st.CliSupported)
            return $"Spicetify v{st.CliVersion} is installed. This launcher manages Spicetify v2, so Launch just opens Spotify.";
        if (st.CliPath == "") return "Spicetify isn't installed yet. It will be set up the first time you launch.";
        switch (st.Mode)
        {
            case "spicetify": return st.Running ? "Spotify is running with Spicetify." : "All set. Spicetify is applied and ready to go.";
            case "vanilla": return st.Running ? "Spotify is running without any mods." : "Spotify is unmodded right now. Launch Spicetify to switch it on.";
            case "attention":
                return st.AutoRepair ? "Spotify changed since Spicetify was applied. It will be repaired automatically when you launch."
                                     : "Spotify changed since Spicetify was applied. You'll be asked before it is repaired.";
        }
        return "Ready when you are.";
    }

    static string Ago(double ts)
    {
        double d = Math.Max(0, Clock.Now - ts);
        if (d < 60) return "just now";
        if (d < 3600) return $"{(int)(d / 60)} min ago";
        if (d < 86400) return $"{(int)(d / 3600)} h ago";
        return DateTimeOffset.FromUnixTimeSeconds((long)ts).ToLocalTime().ToString("MMM dd, HH:mm");
    }

    void ApplyState(AppState st)
    {
        _state = st;
        Greeting = Greet();
        Subline = BuildSubline(st);
        SpotifyVer = st.SpotifyVersion;
        CliVer = st.CliVersion != "" ? "v" + st.CliVersion : "";
        HasSpotifyChip = st.SpotifyVersion != "";
        SpotifyChip = "Spotify " + st.SpotifyVersion;
        SpotifyChipDot = st.Running ? Pal.Green : Pal.Grey;
        HasCliChip = st.CliVersion != "";
        CliChip = "Spicetify v" + st.CliVersion;
        switch (st.Mode)
        {
            case "spicetify": Tint = MakeTint(30, 215, 96); break;
            case "attention": Tint = MakeTint(255, 164, 43); break;
            case "none": Tint = MakeTint(243, 114, 127); break;
            default: Tint = MakeTint(150, 150, 175); break;
        }
        SpotifyOpen = st.Running;

        // badges
        string sb = null, pb = null;
        IBrush sbb = Pal.Green, pbb = Pal.Grey;
        if (st.Running && st.Mode == "spicetify") sb = "Running now";
        else if (st.Mode == "spicetify") sb = "Applied";
        else if (st.Mode == "attention") { sb = "Repairs on launch"; sbb = Pal.Amber; }
        else if (st.SpotifyEdition == "desktop" && st.CliPath == "") { sb = "Not set up yet"; sbb = Pal.Grey; }
        if (st.Running && st.Mode == "vanilla") pb = "Running now";
        else if (st.Mode == "vanilla") pb = "In use";
        SpiceBadge = sb ?? ""; SpiceBadgeVisible = sb != null; SpiceBadgeBrush = sbb;
        PlainBadge = pb ?? ""; PlainBadgeVisible = pb != null; PlainBadgeBrush = pbb;

        string sig = string.Join("|", st.Checks.Select(c => c.Label + c.Status + c.Detail));
        if (sig != _checksSig)
        {
            _checksSig = sig;
            Checks.Clear();
            foreach (var c in st.Checks)
            {
                IBrush dot = Pal.Status(c.Status);
                IBrush detail = c.Status == "warn" ? Pal.B("#E5B878") : c.Status == "bad" ? Pal.B("#F59BA4") : Pal.Muted;
                string glow = c.Status == "ok" ? "#291ED760" : c.Status == "warn" ? "#24FFA42B" : c.Status == "bad" ? "#24F3727F" : "#00000000";
                Checks.Add(new CheckVM { Label = c.Label, Detail = c.Detail, DotBrush = dot, DetailBrush = detail, GlowBrush = Pal.B(glow) });
            }
        }

        sig = string.Join("|", st.Notices.Select(n => n.Id + n.Text));
        if (sig != _noticesSig)
        {
            _noticesSig = sig;
            Notices.Clear();
            foreach (var n in st.Notices)
            {
                string job = n.Job;
                Notices.Add(new NoticeVM
                {
                    Text = n.Text, Action = n.Action, HasAction = n.Action != "", AccentBrush = n.Level == "warn" ? Pal.Amber : Pal.Blue,
                    Command = new RelayCommand(() => Run(job), () => !IsBusy),
                });
            }
        }

        sig = string.Join("|", st.Backups.Select(b => b.Name + b.Size));
        if (sig != _backupsSig)
        {
            _backupsSig = sig;
            BackupItems.Clear();
            foreach (var b in st.Backups)
            {
                string name = b.Name;
                bool auto = b.Kind == "auto";
                BackupItems.Add(new BackupVM
                {
                    Name = name, When = b.When, Detail = b.Size + "  \u00B7  " + name.Replace("Spicetify-Backup_", ""),
                    KindTag = auto ? "AUTO" : "MANUAL",
                    TagBackground = auto ? Pal.B("#297896FF") : Pal.B("#1AFFFFFF"),
                    TagForeground = auto ? Pal.B("#B6C4FF") : Pal.B("#DDDDDD"),
                    IconBrush = auto ? Pal.B("#9FB4FF") : Pal.Green,
                    RestoreCommand = new RelayCommand(() => RestoreBackup(name), () => !IsBusy),
                    RevealCommand = new RelayCommand(() => RevealBackup(name)),
                    DeleteCommand = new RelayCommand(() => DeleteBackup(name), () => !IsBusy),
                });
            }
            HasBackups = st.Backups.Count > 0;
            BackupCount = st.Backups.Count > 0 ? st.Backups.Count.ToString() : "";
            Raise(nameof(HasBackupCount));
        }
        BuildQuickActions(st);
        int bad = st.Checks.Count(c => c.Status == "bad"), warn = st.Checks.Count(c => c.Status == "warn");
        HealthSummary = bad == 0 && warn == 0 ? "All good" : bad == 0 ? "Needs attention" : "Problems found";
        HealthBrush = bad == 0 && warn == 0 ? Pal.Green : bad == 0 ? Pal.Amber : Pal.Red;
        HealthBg = Pal.B(bad == 0 && warn == 0 ? "#241ED760" : bad == 0 ? "#24FFA42B" : "#24F3727F");
        int okCount = st.Checks.Count(c => c.Status == "ok");
        HealthCount = st.Checks.Count == 0 ? "" : $"{okCount}/{st.Checks.Count}";
        HealthSweep = st.Checks.Count == 0 ? 14 : Math.Max(14, Math.Min(359.9, 360.0 * okCount / st.Checks.Count));
        IsLoading = false;
        if (!IsBusy)
            PlayerSub = st.Running ? (st.Mode == "spicetify" ? "Spotify is running with Spicetify" : "Spotify is running")
                      : st.Mode == "spicetify" ? "Spicetify is applied and ready" : "Pick a launcher on the Home page";
        AboutText = "Spotify Launcher " + VersionText + (st.CliVersion != "" ? "  \u00B7  Spicetify v" + st.CliVersion : "")
                  + (st.SpotifyVersion != "" ? "  \u00B7  Spotify " + st.SpotifyVersion : "");
        _calm = st.CalmMode;
        Raise(nameof(AmbientOn));
        Settings.Sync(st);
        SetAurora(st.Mode);
        BackupsPath = st.BackupsPath;
        BackupsDesc = "Your themes, extensions and settings, saved as zip files in " + st.BackupsPath;
        RaiseCommands();
    }

    // ===================================================================== modern UI helpers
    QuickActionVM Qa(string title, string sub, string icon, IBrush accent, string soft, Action act, bool needsIdle = true)
    {
        return new QuickActionVM
        {
            Title = title, Subtitle = sub, Icon = Icons.Get(icon), Accent = accent, AccentSoft = Pal.B(soft),
            Command = needsIdle ? new RelayCommand(act, () => !IsBusy) : new RelayCommand(act),
        };
    }

    void BuildQuickActions(AppState st)
    {
        string sig = st.Update.Available ? "update" : "restore";
        if (sig == _qaSig && QuickActions.Count == 4) return;
        _qaSig = sig;
        QuickActions.Clear();
        QuickActions.Add(Qa("Verify", "Check health", "shield", Pal.Green, "#241ED760", () => Run("verify")));
        QuickActions.Add(Qa("Repair", "Fix issues", "wrench", Pal.Green, "#241ED760", () => Run("repair")));
        QuickActions.Add(Qa("Back up", "Save setup", "download", Pal.Green, "#241ED760", () => Run("backup")));
        QuickActions.Add(st.Update.Available
            ? Qa("Update", "New version", "up", Pal.Blue, "#24539DF5", () => Run("update_cli"))
            : Qa("Restore", "Roll back", "history", Pal.Green, "#241ED760", () => SetTab("backups"), false));
    }

    void SetAurora(string mode)
    {
        Color a, b, c;
        switch (mode)
        {
            case "spicetify": a = Color.FromRgb(30, 215, 96); b = Color.FromRgb(22, 190, 190); c = Color.FromRgb(92, 76, 230); break;
            case "attention": a = Color.FromRgb(255, 164, 43); b = Color.FromRgb(255, 94, 98); c = Color.FromRgb(150, 90, 220); break;
            case "none": a = Color.FromRgb(243, 114, 127); b = Color.FromRgb(190, 70, 110); c = Color.FromRgb(110, 90, 200); break;
            default: a = Color.FromRgb(110, 130, 190); b = Color.FromRgb(84, 92, 140); c = Color.FromRgb(150, 120, 200); break;
        }
        AuroraA = Glow(a, 125); AuroraB = Glow(b, 96); AuroraC = Glow(c, 90);
    }

    static IBrush Glow(Color c, byte alpha)
    {
        var br = new RadialGradientBrush();
        br.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, c.R, c.G, c.B), 0));
        br.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1));
        return br;
    }

    // ===================================================================== animation
    void OnTick()
    {
        _t += 0.04;
        if (IsBusy)
        {
            Spin.Angle = (Spin.Angle + 16) % 360;
            Eq1 = 5 + 15 * Math.Abs(Math.Sin(_t * 3.1));
            Eq2 = 5 + 15 * Math.Abs(Math.Sin(_t * 4.0 + 1.7));
            Eq3 = 5 + 15 * Math.Abs(Math.Sin(_t * 4.9 + 3.4));
            Eq4 = 5 + 15 * Math.Abs(Math.Sin(_t * 5.8 + 5.1));
            if (!IsIndeterminate) ProgressShown += (_targetProgress - ProgressShown) * 0.18;
            ProgressLabel = IsIndeterminate ? "Working" : $"{(int)ProgressShown}%";
            int el = (int)Math.Max(0, Clock.Now - _jobStarted);
            Elapsed = $"{el / 60}:{el % 60:00}";
        }
        if (SpotifyOpen) Pulse = 0.55 + 0.45 * (0.5 + 0.5 * Math.Sin(_t * 2.6));
    }
}
