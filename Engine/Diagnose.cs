using System.Text.RegularExpressions;

namespace SpotifyLauncher;

/// <summary>A plain-English reading of spicetify's output, plus a suggested fix.</summary>
public class Finding
{
    public string Code, Title, Detail, Fix;
    public Finding(string code, string title, string detail, string fix = "none") { Code = code; Title = title; Detail = detail; Fix = fix; }
}

public static class Diagnoser
{
    static readonly (Regex pattern, Finding finding)[] Rules =
    {
        (new Regex(@"administrator|root privileges", RegexOptions.IgnoreCase),
            new Finding("admin", "Spicetify refuses to run as administrator.", "Close the launcher and start it normally, without 'Run as administrator'.", "admin")),
        (new Regex(@"being used by another process|access is denied|permission denied|cannot access the file|sharing violation", RegexOptions.IgnoreCase),
            new Finding("locked", "A file was locked (usually Spotify or antivirus scanning it).", "Close Spotify completely and wait a few seconds; some antivirus tools briefly lock new files.", "retry")),
        (new Regex(@"can'?t (?:find|read)[^\n]*prefs|prefs file|read spotify version", RegexOptions.IgnoreCase),
            new Finding("no_prefs", "Spotify hasn't created its settings file yet.", "Open Spotify, log in, let it run for a minute, then try again.", "first_run")),
        (new Regex(@"haven'?t backed up|no (?:available )?backup|backup (?:is )?(?:empty|not found)", RegexOptions.IgnoreCase),
            new Finding("no_backup", "There is no backup of Spotify's original files yet.", "A fresh backup is needed before Spicetify can be applied.", "refresh_backup")),
        (new Regex(@"backup (?:is )?outdated|version (?:mismatch|does not match|is different)|different version", RegexOptions.IgnoreCase),
            new Finding("outdated", "The backup is from an older Spotify version.", "Spotify updated, so the backup has to be rebuilt.", "refresh_backup")),
        (new Regex(@"spotify is modified|not in (?:stock|original)|restore (?:it )?first|already (?:been )?(?:modified|applied)", RegexOptions.IgnoreCase),
            new Finding("not_stock", "Spotify's files are already modified.", "The leftovers have to be removed before a new backup can be made.", "refresh_backup")),
        (new Regex(@"spotify(?:'s)? (?:path|folder|executable)[^\n]*(?:not found|invalid|doesn'?t exist)|can'?t find spotify|spotify_path", RegexOptions.IgnoreCase),
            new Finding("spotify_path", "Spicetify can't find Spotify.", "Its config points at the wrong folder; the launcher can correct it.", "fix_config")),
        (new Regex(@"timed? ?out|connection refused|no such host|network is unreachable|tls handshake", RegexOptions.IgnoreCase),
            new Finding("network", "A network request failed.", "Check your connection and try again.", "none")),
        (new Regex(@"no such file or directory|cannot find the (?:file|path)|system cannot find", RegexOptions.IgnoreCase),
            new Finding("missing_file", "A file Spicetify needs is missing.", "Spotify's installation may be incomplete; reinstalling Spotify fixes this.", "reinstall")),
    };

    public static Finding Diagnose(string output)
    {
        string text = output ?? "";
        foreach (var rule in Rules)
            if (rule.pattern.IsMatch(text)) return rule.finding;
        return null;
    }
}
