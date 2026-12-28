using System.Security.Cryptography;
using System.Text.Json;

namespace SpotifyLauncher;

public class LauncherRelease
{
    public string Version = "", Url = "", Digest = "";
}

/// <summary>
/// Updates for the launcher itself, from this project's GitHub releases. A release counts as new when its version
/// is higher, or when it has the same version but a different build (the published .exe has another SHA-256).
/// </summary>
public static class SelfUpdate
{
    public const string Repo = "Tester12-SR-24/spotify-launcher";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases";
    const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
    const string AssetName = "SpotifyLauncher.exe";

    /// <summary>The newest published release. Throws NetError when GitHub can't be reached or nothing is published.</summary>
    public static LauncherRelease Latest(Http http)
    {
        JsonElement rel = http.GetJson(LatestApi, 15);
        var result = new LauncherRelease { Version = Str(rel, "tag_name").TrimStart('v', 'V') };
        if (rel.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement a in assets.EnumerateArray())
            {
                if (!Str(a, "name").Equals(AssetName, StringComparison.OrdinalIgnoreCase)) continue;
                result.Url = Str(a, "browser_download_url");
                string digest = Str(a, "digest").ToLowerInvariant();
                if (digest.StartsWith("sha256:", StringComparison.Ordinal)) result.Digest = digest.Substring(7);
            }
        }
        return result;
    }

    static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";

    /// <summary>False when running through "dotnet run", where there is no launcher .exe to replace.</summary>
    public static bool CanReplace(string exePath) =>
        !string.IsNullOrEmpty(exePath) && File.Exists(exePath) &&
        !Path.GetFileNameWithoutExtension(exePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase);

    public static bool IsNewer(LauncherRelease release, string currentVersion, string exePath)
    {
        if (release == null || release.Url == "") return false;
        if (!System.Version.TryParse(release.Version, out var theirs) || !System.Version.TryParse(currentVersion, out var ours)) return false;
        if (theirs != ours) return theirs > ours;
        return release.Digest != "" && CanReplace(exePath) && Hash(exePath) != release.Digest;
    }

    public static string Hash(string path)
    {
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        using (var sha = SHA256.Create())
            return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    /// <summary>Download, verify and swap the .exe. The running copy is renamed to .old (Windows allows that).</summary>
    public static void Install(LauncherRelease release, Http http, string exePath, Action<double> progress)
    {
        if (!CanReplace(exePath)) throw new LauncherError("This copy can't update itself.", "Download the new version from " + ReleasesPage);
        if (release.Digest == "") throw new LauncherError("The release has no checksum, so it won't be installed.", "Download it from " + ReleasesPage);
        string fresh = exePath + ".new", old = exePath + ".old";
        try
        {
            http.Download(release.Url, fresh, progress);
            if (Hash(fresh) != release.Digest)
                throw new LauncherError("The download didn't match GitHub's checksum, so I threw it away. Don't ask.", "Try again in a moment.");
            File.Move(exePath, old, true);
            try { File.Move(fresh, exePath); }
            catch (Exception)
            {
                File.Move(old, exePath);          // put the working copy back
                throw;
            }
        }
        catch (NetError ex) { throw new LauncherError("Couldn't download the update: " + ex.Message, "Check your connection and try again."); }
        catch (UnauthorizedAccessException) { throw new LauncherError("Not allowed to replace the launcher where it is.", "Move SpotifyLauncher.exe to a folder you own, such as your Desktop or Documents."); }
        catch (IOException ex) { throw new LauncherError("Couldn't replace the launcher: " + ex.Message, "Close other copies and try again."); }
        finally
        {
            try { if (File.Exists(fresh)) File.Delete(fresh); } catch (Exception) { }
        }
    }

    /// <summary>Remove the previous .exe left behind by an update.</summary>
    public static void CleanUp(string exePath)
    {
        try { if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath + ".old")) File.Delete(exePath + ".old"); }
        catch (Exception) { }
    }
}
