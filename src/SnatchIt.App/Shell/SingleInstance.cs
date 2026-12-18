using System.IO.Pipes;
using System.Text;

namespace SnatchIt.App.Shell;

/// <summary>
/// Keeps one SnatchIt per user session. A second launch hands its command line
/// (for example "--capture region" from a shortcut) to the running copy and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly string _name;
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();
    public bool IsFirst { get; }

    public event Action<string[]>? ArgumentsReceived;

    public SingleInstance(string appId)
    {
        _name = $"{appId}-{Environment.UserName}-{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
        _mutex = new Mutex(true, @"Local\" + _name, out bool created);
        IsFirst = created;
    }

    public void StartListening()
    {
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(_name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(_cts.Token);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var text = await reader.ReadToEndAsync(_cts.Token);
                    var args = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    ArgumentsReceived?.Invoke(args);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { Log.Error("Instance pipe", ex); await Task.Delay(500); }
            }
        });
    }

    public static bool Send(string appId, string[] args)
    {
        var name = $"{appId}-{Environment.UserName}-{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            var bytes = Encoding.UTF8.GetBytes(string.Join('\n', args.Length == 0 ? new[] { "--show" } : args));
            client.Write(bytes);
            return true;
        }
        catch (Exception) { return false; }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { if (IsFirst) _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex.Dispose();
    }
}
