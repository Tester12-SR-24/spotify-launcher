using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Linq;
using SpotifyLauncher.ViewModels;

namespace SpotifyLauncher.Views;

public partial class MainWindow : Window, IWindowHost
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    bool _reallyClosing;

    public MainViewModel ViewModel { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        if (AppHost.Options.Tray)
        {
            ShowInTaskbar = false;               // no flash on screen: it starts minimised and is hidden as soon as it opens
            WindowState = WindowState.Minimized;
        }
    }

    /// <summary>Connects the window to the engine. Called once by App.</summary>
    public void Attach(Service service, IpcServer ipc)
    {
        ViewModel = new MainViewModel(service, this);
        DataContext = ViewModel;
        ipc.MessageReceived += msg => Dispatcher.UIThread.Post(() => ViewModel.HandleIpc(msg));
        // after "hide the window after launching": tuck into the tray if tray mode is on, otherwise quit
        service.QuitRequested += () => Dispatcher.UIThread.Post(() => { if (ViewModel.CloseToTray) HideToTray(); else CloseApp(); });
        ViewModel.Logs.CollectionChanged += (s, e) => FollowLog();
        ViewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentPage))
                Dispatcher.UIThread.Post(() => FindLogScroll()?.ScrollToEnd(), DispatcherPriority.Loaded);
        };
        Activated += (s, e) => ViewModel.AmbientOn = true;
        Deactivated += (s, e) => { ViewModel.AmbientOn = false; ViewModel.ShiftHeld = false; };
        // Shift-click skips confirmation popups. The state is read on the way down, before the button reacts.
        AddHandler(PointerPressedEvent, (s, e) => ViewModel.ShiftHeld = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, (s, e) => ViewModel.ShiftHeld = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel, true);
        KeyUp += (s, e) => ViewModel.ShiftHeld = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        KeyDown += OnKeyDown;
        Closing += OnClosing;
        service.RestartRequested += () => Dispatcher.UIThread.Post(() =>
        {
            string exe = Environment.ProcessPath;
            try
            {
                service.Sys.StartDetached(exe, new List<string> { "--updated" }, Path.GetDirectoryName(exe));
                CloseApp();
            }
            catch (Exception ex) { ViewModel.ShowToast("err", "Updated. Please reopen the launcher: " + ex.Message); }
        });
    }

    // ------------------------------------------------------------------ window behaviour
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        StyleTitleBar();
        if (AppHost.Options.Tray)
        {
            Hide();                              // started with Windows: live in the tray until opened
            ShowInTaskbar = true;
            WindowState = WindowState.Normal;
        }
    }

    /// <summary>Dark, black title bar that blends with the app (Windows 10 2004+ and Windows 11).</summary>
    void StyleTitleBar()
    {
        try
        {
            IntPtr handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) return;
            var settings = new[] { (20, 1), (33, 2), (34, 0), (35, 0), (36, 0x00FFFFFF) };
            foreach (var (attribute, value) in settings)
            {
                int v = value;
                DwmSetWindowAttribute(handle, attribute, ref v, sizeof(int));
            }
        }
        catch (Exception) { }
    }

    void OnClosing(object sender, WindowClosingEventArgs e)
    {
        if (_reallyClosing || ViewModel == null) return;
        if (ViewModel.CloseToTray)               // tray mode: the X button hides the window, Quit really quits
        {
            e.Cancel = true;
            Hide();
            return;
        }
        // A launch is still being watched: hide instead of quitting, and finish in the background.
        if (!ViewModel.CanCloseNow())
        {
            e.Cancel = true;
            Hide();
        }
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        ViewModel.ShiftHeld = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.Escape && ViewModel != null && ViewModel.HasModal)
        {
            ViewModel.DismissModal();
            e.Handled = true;
        }
    }

    void OnScrimPressed(object sender, PointerPressedEventArgs e) => ViewModel?.DismissModal();

    ScrollViewer FindLogScroll() =>
        this.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(sv => sv.Name == "LogScroll");

    /// <summary>Keep the live log scrolled to the newest line, unless the user scrolled up to read.</summary>
    void FollowLog()
    {
        var sv = FindLogScroll();
        if (sv == null) return;
        bool atBottom = sv.Offset.Y + sv.Viewport.Height >= sv.Extent.Height - 40;
        if (!atBottom) return;
        Dispatcher.UIThread.Post(() => FindLogScroll()?.ScrollToEnd(), DispatcherPriority.Background);
        DispatcherTimer.RunOnce(() => FindLogScroll()?.ScrollToEnd(), TimeSpan.FromMilliseconds(80));   // wrapped lines finish measuring a moment later
    }

    // ------------------------------------------------------------------ IWindowHost
    public void ShowWindow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        });
    }

    public void HideToTray() => Hide();

    public void CloseApp()
    {
        _reallyClosing = true;
        Close();
    }

    public async Task<string> PickFolder(string initial)
    {
        try
        {
            var options = new FolderPickerOpenOptions { Title = "Choose the backup folder", AllowMultiple = false };
            if (!string.IsNullOrEmpty(initial))
            {
                try { options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(initial); } catch (Exception) { }
            }
            var result = await StorageProvider.OpenFolderPickerAsync(options);
            return result.Count > 0 ? result[0].Path.LocalPath : null;
        }
        catch (Exception) { return null; }
    }

    public async Task<string> PickFile(string initial)
    {
        try
        {
            var options = new FilePickerOpenOptions
            {
                Title = "Import a Spicetify backup",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Spicetify backups") { Patterns = new[] { "*.zip" } } },
            };
            if (!string.IsNullOrEmpty(initial))
            {
                try { options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(initial); } catch (Exception) { }
            }
            var result = await StorageProvider.OpenFilePickerAsync(options);
            return result.Count > 0 ? result[0].Path.LocalPath : null;
        }
        catch (Exception) { return null; }
    }

    public async Task CopyText(string text)
    {
        var clipboard = Clipboard;
        if (clipboard != null) await clipboard.SetTextAsync(text);
    }
}
