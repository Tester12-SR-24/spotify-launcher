using System.IO.Pipes;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpotifyLauncher;

public class IpcMessage
{
    public string Cmd { get; set; } = "";
    public string Action { get; set; } = "";
}

/// <summary>Single-instance support: a second launch talks to the first one over a per-user named pipe.</summary>
public static class Ipc
{
    public static string PipeName => "SpotifyLauncher.Control." + Regex.Replace(Environment.UserName ?? "user", "[^A-Za-z0-9]", "_");

    public static bool Send(string cmd, string action = "")
    {
        try
        {
            using (var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
            {
                client.Connect(1500);
                using (var w = new StreamWriter(client) { AutoFlush = true })
                    w.WriteLine(JsonSerializer.Serialize(new IpcMessage { Cmd = cmd, Action = action }));
            }
            return true;
        }
        catch (Exception) { return false; }
    }
}

public class IpcServer : IDisposable
{
    readonly CancellationTokenSource _cts = new CancellationTokenSource();
    public event Action<IpcMessage> MessageReceived;

    public void Start() => Task.Run(Loop);

    async Task Loop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using (var server = new NamedPipeServerStream(Ipc.PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                           PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                {
                    await server.WaitForConnectionAsync(_cts.Token);
                    using (var reader = new StreamReader(server))
                    {
                        string line = await reader.ReadLineAsync();
                        if (!string.IsNullOrWhiteSpace(line))
                        {
                            var msg = JsonSerializer.Deserialize<IpcMessage>(line);
                            if (msg != null) MessageReceived?.Invoke(msg);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { try { await Task.Delay(250, _cts.Token); } catch (OperationCanceledException) { break; } }
        }
    }

    public void Dispose() => _cts.Cancel();
}
