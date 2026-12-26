namespace SpotifyLauncher;

public partial class Core
{
    /// <summary>The release waiting to be installed, or null.</summary>
    public volatile LauncherRelease PendingLauncher;

    /// <summary>Ask GitHub whether there is a newer launcher. Returns a sentence for the Settings page.</summary>
    public string CheckLauncher()
    {
        try
        {
            LauncherRelease latest = SelfUpdate.Latest(http);
            bool newer = SelfUpdate.IsNewer(latest, AppInfo.Version, Environment.ProcessPath);
            PendingLauncher = newer ? latest : null;
            if (newer) return $"A new build is available (v{latest.Version}).";
            return $"You're up to date (v{AppInfo.Version}).";
        }
        catch (NetError) { return "Couldn't reach GitHub, or no release has been published yet."; }
        catch (IOException) { return "Couldn't read the launcher's own file to compare builds."; }
    }

    public JobResult UpdateLauncher()
    {
        io.Progress(0.05, "Checking for a new launcher");
        string message = CheckLauncher();
        LauncherRelease release = PendingLauncher;
        if (release == null) return JobResult.Success(message);
        if (!io.Confirm("Update Spotify Launcher?", "The new build is downloaded and checked, then the launcher restarts. Your settings and backups stay as they are.", "Update and restart", "Not now"))
            throw new Declined();
        SelfUpdate.Install(release, http, Environment.ProcessPath, f => io.Progress(0.1 + 0.85 * f, "Downloading the new launcher"));
        PendingLauncher = null;
        history.Add("update", "Updated Spotify Launcher");
        io.Progress(1.0, "Done");
        return new JobResult { Ok = true, Summary = "Updated. Restarting...", Fixable = true };
    }
}
