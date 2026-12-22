using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SpotifyLauncher.Views;

namespace SpotifyLauncher;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            window.Attach(AppHost.Service, AppHost.Ipc);
            var tray = BuildTray(window);
            desktop.Exit += (s, e) => tray?.Dispose();
            if (AppHost.Options.RunAction != null) window.ViewModel.StartAction(AppHost.Options.RunAction);
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>The notification-area icon: click to open, right-click for the quick menu.</summary>
    TrayIcon BuildTray(MainWindow window)
    {
        try
        {
            var tray = new TrayIcon
            {
                ToolTipText = "Spotify Launcher",
                Icon = new WindowIcon(new Bitmap(AssetLoader.Open(new Uri("avares://SpotifyLauncher/Assets/logo.png")))),
            };
            NativeMenuItem Item(string header, Action act)
            {
                var it = new NativeMenuItem(header);
                it.Click += (s, e) => act();
                return it;
            }
            var menu = new NativeMenu();
            menu.Add(Item("Open Spotify Launcher", window.ShowWindow));
            menu.Add(Item("Launch Spicetify", () => window.ViewModel.StartAction("launch_spicetify")));
            menu.Add(Item("Launch Spotify (no mods)", () => window.ViewModel.StartAction("launch_vanilla")));
            menu.Add(new NativeMenuItemSeparator());
            menu.Add(Item("Quit", window.CloseApp));
            tray.Menu = menu;
            tray.Clicked += (s, e) => window.ShowWindow();
            TrayIcon.SetIcons(this, new TrayIcons { tray });
            return tray;
        }
        catch (Exception ex)
        {
            Log.Error("Could not create the tray icon: " + ex.Message);
            return null;
        }
    }
}
