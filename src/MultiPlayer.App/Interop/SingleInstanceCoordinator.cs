using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiPlayer.App.Interop;

/// <summary>
/// Per-user Single-Instance coordinator using a Mutex + Named Pipe so double-clicking media files
/// in Windows Explorer opens them in the already-running MultiPlayer window instead of spawning
/// duplicate player processes. Respects <c>AllowMultipleInstances</c> in <c>settings.json</c>.
/// </summary>
internal static class SingleInstanceCoordinator
{
    private static Mutex? _instanceMutex;
    private static bool _ownsMutex;
    private static CancellationTokenSource? _pipeServerCts;

    private static string UserScopedToken
    {
        get
        {
            string raw = $"{Environment.UserDomainName}\\{Environment.UserName}";
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..12];
            return hash;
        }
    }

    private static string MutexName => $@"Local\MultiPlayer_SingleInstance_{UserScopedToken}";
    private static string PipeName => $"MultiPlayer_IPC_{UserScopedToken}";

    public static bool IsMultiInstanceAllowed(string dataDirectory)
    {
        try
        {
            string settingsPath = Path.Combine(dataDirectory, "settings.json");
            if (!File.Exists(settingsPath)) return false;

            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(prop.Name, "AllowMultipleInstances", StringComparison.OrdinalIgnoreCase))
                {
                    return prop.Value.ValueKind == JsonValueKind.True;
                }
            }
        }
        catch
        {
            // Default to single-instance on parse error.
        }

        return false;
    }

    /// <summary>
    /// Attempts to acquire the primary instance lock. If another instance is already running
    /// and multi-instance is not enabled, forwards <paramref name="fileArgs"/> to the primary
    /// instance over Named Pipe and returns <c>false</c>.
    /// </summary>
    public static bool TryAcquirePrimaryOrForward(string dataDirectory, IReadOnlyList<string> fileArgs)
    {
        if (IsMultiInstanceAllowed(dataDirectory))
            return true;

        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
            if (createdNew)
            {
                _ownsMutex = true;
                return true;
            }

            // Handle abandoned mutex gracefully if a previous process crashed
            try
            {
                if (_instanceMutex.WaitOne(0))
                {
                    _ownsMutex = true;
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
                return true;
            }
        }
        catch
        {
            return true;
        }

        // Another primary instance is active -> forward command-line paths over Named Pipe
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(timeout: 1200);
            string payload = JsonSerializer.Serialize(fileArgs);
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return false;
        }
        catch
        {
            // If primary instance did not accept pipe connection (e.g. shutting down), allow launch
            return true;
        }
    }

    public static void StartPipeListener(Action<IReadOnlyList<string>> onArgumentsReceived)
    {
        if (_pipeServerCts is not null) return;
        _pipeServerCts = new CancellationTokenSource();
        var ct = _pipeServerCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 4,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string json = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        var args = JsonSerializer.Deserialize<List<string>>(json) ?? [];
                        onArgumentsReceived(args);
                    }
                    else
                    {
                        onArgumentsReceived([]);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try { await Task.Delay(200, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }, ct);
    }

    public static void Shutdown()
    {
        try { _pipeServerCts?.Cancel(); } catch { }
        _pipeServerCts?.Dispose();
        _pipeServerCts = null;

        if (_instanceMutex is not null)
        {
            try
            {
                if (_ownsMutex)
                    _instanceMutex.ReleaseMutex();
            }
            catch { }
            _instanceMutex.Dispose();
            _instanceMutex = null;
            _ownsMutex = false;
        }
    }
}
