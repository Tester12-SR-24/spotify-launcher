using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia.Media;

namespace SpotifyLauncher.ViewModels;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class RelayCommand : ICommand
{
    readonly Action<object> _exec;
    readonly Func<object, bool> _can;
    public event EventHandler CanExecuteChanged;

    public RelayCommand(Action<object> exec, Func<object, bool> can = null) { _exec = exec; _can = can; }
    public RelayCommand(Action exec, Func<bool> can = null)
        : this(_ => exec(), can == null ? (Func<object, bool>)null : (_ => can())) { }

    public bool CanExecute(object parameter) => _can == null || _can(parameter);
    public void Execute(object parameter) => _exec(parameter);
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Brushes and colours used by the view models (the XAML uses the same literal values).</summary>
public static class Pal
{
    static readonly Dictionary<string, IBrush> Cache = new Dictionary<string, IBrush>();

    public static IBrush B(string hex)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(hex, out var b))
            {
                b = new SolidColorBrush(Color.Parse(hex));
                Cache[hex] = b;
            }
            return b;
        }
    }

    public static IBrush Green => B("#1ED760");
    public static IBrush Amber => B("#FFA42B");
    public static IBrush Red => B("#F3727F");
    public static IBrush Blue => B("#539DF5");
    public static IBrush Grey => B("#6A6A6A");
    public static IBrush Muted => B("#B3B3B3");
    public static IBrush White => B("#FFFFFF");

    public static IBrush Status(string status)
    {
        switch (status)
        {
            case "ok": return Green;
            case "warn": return Amber;
            case "bad": return Red;
            case "info": return Blue;
            default: return Grey;
        }
    }
}

/// <summary>Icon geometries (24x24 Material-style paths) shared by XAML and view models.</summary>
public static class Icons
{
    static readonly Dictionary<string, string> Paths = new Dictionary<string, string>
    {
        ["play"] = "M8 5.14v13.72a1 1 0 0 0 1.52.85l11-6.86a1 1 0 0 0 0-1.7l-11-6.86A1 1 0 0 0 8 5.14z",
        ["ok"] = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm-1.2 14.2-3.5-3.5 1.4-1.4 2.1 2.1 4.6-4.6 1.4 1.4-6 6z",
        ["warn"] = "M12 2 1 21h22L12 2zm1 15h-2v-2h2v2zm0-4h-2V9h2v4z",
        ["err"] = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm5 13.6-1.4 1.4-3.6-3.6L8.4 17 7 15.6 10.6 12 7 8.4 8.4 7l3.6 3.6L15.6 7 17 8.4 13.4 12l3.6 3.6z",
        ["info"] = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm1 15h-2v-6h2v6zm0-8h-2V7h2v2z",
        ["shield"] = "M12 2 4 5v6c0 5 3.4 9.4 8 11 4.6-1.6 8-6 8-11V5l-8-3zm-1.2 14.2-3.5-3.5 1.4-1.4 2.1 2.1 4.6-4.6 1.4 1.4-6 6z",
        ["wrench"] = "M22.7 19l-9.1-9.1c.9-2.3.4-5-1.5-6.9-2-2-5-2.4-7.4-1.3L9 6 6 9 1.6 4.7C.4 7.1.9 10.1 2.9 12.1c1.9 1.9 4.6 2.4 6.9 1.5l9.1 9.1c.4.4 1 .4 1.4 0l2.3-2.3c.5-.4.5-1.1.1-1.4z",
        ["download"] = "M19 9h-4V3H9v6H5l7 7 7-7zM5 18v2h14v-2H5z",
        ["history"] = "M13 3a9 9 0 0 0-9 9H1l3.9 3.9.1.1L9 12H6a7 7 0 1 1 2.1 5l-1.4 1.4A9 9 0 1 0 13 3zm-1 5v5l4.3 2.5.8-1.3-3.6-2.1V8H12z",
        ["folder"] = "M10 4H4a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-8l-2-2z",
        ["trash"] = "M6 19a2 2 0 0 0 2 2h8a2 2 0 0 0 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z",
        ["refresh"] = "M17.65 6.35A7.96 7.96 0 0 0 12 4a8 8 0 1 0 7.73 10h-2.08A6 6 0 1 1 12 6c1.66 0 3.14.69 4.22 1.78L13 11h7V4l-2.35 2.35z",
        ["gear"] = "M19.4 13a7.7 7.7 0 0 0 0-2l2.1-1.6a.5.5 0 0 0 .1-.6l-2-3.5a.5.5 0 0 0-.6-.2l-2.5 1a7.3 7.3 0 0 0-1.7-1l-.4-2.6a.5.5 0 0 0-.5-.4h-4a.5.5 0 0 0-.5.4l-.4 2.6a7.3 7.3 0 0 0-1.7 1l-2.5-1a.5.5 0 0 0-.6.2l-2 3.5a.5.5 0 0 0 .1.6L4.6 11a7.7 7.7 0 0 0 0 2l-2.1 1.6a.5.5 0 0 0-.1.6l2 3.5c.1.2.4.3.6.2l2.5-1c.5.4 1.1.7 1.7 1l.4 2.6c0 .2.2.4.5.4h4c.3 0 .5-.2.5-.4l.4-2.6c.6-.3 1.2-.6 1.7-1l2.5 1c.2.1.5 0 .6-.2l2-3.5a.5.5 0 0 0-.1-.6L19.4 13zM12 15.5A3.5 3.5 0 1 1 12 8.5a3.5 3.5 0 0 1 0 7z",
        ["power"] = "M13 3h-2v10h2V3zm4.83 2.17-1.42 1.42A6.92 6.92 0 0 1 19 12c0 3.87-3.13 7-7 7s-7-3.13-7-7c0-2.27 1.08-4.28 2.76-5.56L6.34 5.02A8.93 8.93 0 0 0 3 12a9 9 0 0 0 18 0c0-2.74-1.23-5.18-3.17-6.83z",
        ["zip"] = "M20.5 3 22 6v13a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V6l1.5-3h17zM12 17l4-4h-3V9h-2v4H8l4 4zM4.2 5l-.7 1.4h17L19.8 5H4.2z",
        ["sparkle"] = "M12 2c.6 4.8 2.7 8.1 8 10-5.3 1.9-7.4 5.2-8 10-.6-4.8-2.7-8.1-8-10 5.3-1.9 7.4-5.2 8-10z",
        ["close"] = "M19 6.41 17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z",
        ["up"] = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm0 5 5 5h-3v5h-4v-5H7l5-5z",
        ["home"] = "M10 20v-6h4v6h5v-8h3L12 3 2 12h3v8z",
        ["terminal"] = "M20 19V7H4v12h16m0-16a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h16m-7 14v-2h5v2h-5m-3.42-4L5.57 9H8.4l3.3 3.3c.39.39.39 1.03 0 1.42L8.42 17H5.59l3.99-4z",
    };

    static readonly Dictionary<string, Geometry> Cache = new Dictionary<string, Geometry>();

    public static Geometry Get(string key)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(key, out var g))
            {
                g = Geometry.Parse(Paths.TryGetValue(key, out var p) ? p : Paths["info"]);
                Cache[key] = g;
            }
            return g;
        }
    }

    // The XAML refers to these with {x:Static vm:Icons.Xxx}
    public static Geometry Play => Get("play");
    public static Geometry Ok => Get("ok");
    public static Geometry Warn => Get("warn");
    public static Geometry Err => Get("err");
    public static Geometry Info => Get("info");
    public static Geometry Refresh => Get("refresh");
    public static Geometry Gear => Get("gear");
    public static Geometry Power => Get("power");
    public static Geometry Sparkle => Get("sparkle");
    public static Geometry Zip => Get("zip");
    public static Geometry Folder => Get("folder");
    public static Geometry Trash => Get("trash");
    public static Geometry History => Get("history");
    public static Geometry Home => Get("home");
    public static Geometry Terminal => Get("terminal");
}
