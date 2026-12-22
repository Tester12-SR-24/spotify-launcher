using System.Text.Json;

namespace SpotifyLauncher;

public class HistoryEntry
{
    public double Ts { get; set; }
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>A short, persistent timeline of what the launcher did.</summary>
public class History
{
    readonly string _path;
    readonly int _limit;
    readonly object _lock = new object();

    public History(string path, int limit = 80) { _path = path; _limit = limit; }

    List<HistoryEntry> Load()
    {
        try
        {
            var rows = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(_path));
            return rows ?? new List<HistoryEntry>();
        }
        catch (Exception) { return new List<HistoryEntry>(); }
    }

    public void Add(string kind, string text)
    {
        lock (_lock)
        {
            var rows = Load();
            rows.Add(new HistoryEntry { Ts = Clock.Now, Kind = kind, Text = text });
            if (rows.Count > _limit) rows = rows.Skip(rows.Count - _limit).ToList();
            try { Util.AtomicWrite(_path, JsonSerializer.Serialize(rows)); } catch (Exception) { }
        }
    }

    public List<HistoryEntry> Recent(int n = 40)
    {
        lock (_lock)
        {
            var rows = Load();
            rows.Reverse();
            return rows.Take(n).ToList();
        }
    }
}
