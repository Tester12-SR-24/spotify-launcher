using System.Text.Json;

namespace SpotifyLauncher;

public class NetError : Exception
{
    public NetError(string message) : base(message) { }
}

/// <summary>Tiny HTTP helper (virtual so tests can fake GitHub).</summary>
public class Http
{
    static readonly HttpClient Client = Make();

    static HttpClient Make()
    {
        var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true });
        c.DefaultRequestHeaders.UserAgent.ParseAdd("SpotifyLauncher/" + AppInfo.Version);
        c.Timeout = Timeout.InfiniteTimeSpan;
        return c;
    }

    static string Host(string url)
    {
        try { return new Uri(url).Host; } catch (Exception) { return url; }
    }

    public virtual JsonElement GetJson(string url, double timeout = 20)
    {
        try
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout)))
            using (var resp = Client.GetAsync(url, HttpCompletionOption.ResponseContentRead, cts.Token).GetAwaiter().GetResult())
            {
                resp.EnsureSuccessStatusCode();
                string text = resp.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult();
                using (var doc = JsonDocument.Parse(text)) return doc.RootElement.Clone();
            }
        }
        catch (Exception ex) { throw new NetError($"Could not reach {Host(url)}: {ex.Message}"); }
    }

    public virtual string FinalUrl(string url, double timeout = 20)
    {
        try
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout)))
            using (var resp = Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                return resp.RequestMessage.RequestUri.ToString();
        }
        catch (Exception ex) { throw new NetError($"Could not reach {Host(url)}: {ex.Message}"); }
    }

    public virtual void Download(string url, string dest, Action<double> progress = null, double timeout = 600, int retries = 3)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest));
        string tmp = dest + ".part";
        Exception last = null;
        for (int attempt = 1; attempt <= retries; attempt++)
        {
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout)))
                using (var resp = Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? 0;
                    long done = 0;
                    using (var input = resp.Content.ReadAsStreamAsync(cts.Token).GetAwaiter().GetResult())
                    using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                    {
                        byte[] buf = new byte[65536];
                        int n;
                        while ((n = input.ReadAsync(buf, 0, buf.Length, cts.Token).GetAwaiter().GetResult()) > 0)
                        {
                            output.Write(buf, 0, n);
                            done += n;
                            if (progress != null && total > 0) progress(Math.Min(1.0, (double)done / total));
                        }
                    }
                    if (total > 0 && done != total) throw new NetError("The download was cut short");
                }
                File.Move(tmp, dest, true);
                return;
            }
            catch (Exception ex)
            {
                last = ex;
                if (attempt < retries) Thread.Sleep(1500 * attempt);
            }
        }
        try { File.Delete(tmp); } catch (Exception) { }
        throw new NetError("Download failed: " + (last == null ? "unknown error" : last.Message));
    }
}
