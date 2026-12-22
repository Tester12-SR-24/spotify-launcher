using System.Windows.Input;
using Avalonia.Media;

namespace SpotifyLauncher.ViewModels;

public class CheckVM
{
    public string Label { get; set; } = "";
    public string Detail { get; set; } = "";
    public IBrush DotBrush { get; set; }
    public IBrush GlowBrush { get; set; }
    public IBrush DetailBrush { get; set; }
}

public class NoticeVM
{
    public string Text { get; set; } = "";
    public string Action { get; set; } = "";
    public bool HasAction { get; set; }
    public IBrush AccentBrush { get; set; }
    public ICommand Command { get; set; }
}

public class ToolVM
{
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public Geometry Icon { get; set; }
    public ICommand Command { get; set; }
}

public class LogLine
{
    public string Time { get; set; } = "";
    public string Message { get; set; } = "";
    public IBrush Brush { get; set; }
    public FontWeight Weight { get; set; } = FontWeight.Normal;
}

public class BackupVM
{
    public string Name { get; set; } = "";
    public string When { get; set; } = "";
    public string Detail { get; set; } = "";
    public string KindTag { get; set; } = "";
    public IBrush TagBackground { get; set; }
    public IBrush TagForeground { get; set; }
    public IBrush IconBrush { get; set; }
    public ICommand RestoreCommand { get; set; }
    public ICommand RevealCommand { get; set; }
    public ICommand DeleteCommand { get; set; }
}

public class ToastVM
{
    public string Text { get; set; } = "";
    public Geometry Icon { get; set; }
    public IBrush IconBrush { get; set; }
}

public class ModalAction
{
    public string Label { get; set; } = "";
    public IBrush Background { get; set; }
    public IBrush Foreground { get; set; }
    public IBrush BorderBrush { get; set; }
    public ICommand Command { get; set; }
}

public class ReportRow
{
    public string Name { get; set; } = "";
    public string Detail { get; set; } = "";
    public Geometry Icon { get; set; }
    public IBrush IconBrush { get; set; }
}

public class ReportContent
{
    public List<ReportRow> Rows { get; set; } = new List<ReportRow>();
}

public class TextContent
{
    public string Text { get; set; } = "";
}

public class ModalVM
{
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Hint { get; set; } = "";
    public bool HasBody => !string.IsNullOrEmpty(Body);
    public bool HasHint => !string.IsNullOrEmpty(Hint);
    public object Extra { get; set; }
    public bool HasExtra => Extra != null;
    public bool Wide { get; set; }
    public double DialogWidth => Wide ? 640 : 520;
    public List<ModalAction> Actions { get; set; } = new List<ModalAction>();
    public object DismissValue { get; set; }          // result when Esc / the scrim is used (null = not dismissible)
    public string PromptId { get; set; } = "";        // set when the engine is waiting for this answer
    public Action<object> OnResult { get; set; }
}

public class PageVM
{
    public MainViewModel Main { get; set; }
}
public class HomePageVM : PageVM { }
public class ActivityPageVM : PageVM { }
public class SettingsPageVM : PageVM { }
public class BackupsPageVM : PageVM { }

public class QuickActionVM
{
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public Geometry Icon { get; set; }
    public IBrush Accent { get; set; }
    public IBrush AccentSoft { get; set; }
    public ICommand Command { get; set; }
}
