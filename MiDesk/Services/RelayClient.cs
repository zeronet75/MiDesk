using System.Net.Sockets;

namespace MiDesk.Services;

/// <summary>
/// Cliente del relay: mantiene el equipo registrado por ID y empareja sesiones
/// cuando la conexión directa no es posible (internet, NAT).
/// </summary>
public sealed class RelayClient : IAsyncDisposable
{
    private readonly AppConfig _config;
    private readonly Func<Stream, string, Task> _onIncoming;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private int _status;

    public RelayClient(AppConfig config, Func<Stream, string, Task> onIncoming)
    {
        _config = config;
        _onIncoming = onIncoming;
    }

    public bool Enabled => !string.IsNullOrWhiteSpace(_config.RelayHost) && _config.RelayPort > 0;
    public string Endpoint => $"{_config.RelayHost}:{_config.RelayPort}";
    public bool Connected => Volatile.Read(ref _status) == 1;
    public event Action? StatusChanged;

    public void Start()
    {
        if (!Enabled) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => ControlLoopAsync(_cts.Token));
    }

    private void SetStatus(bool connected)
    {
        var v = connected ? 1 : 0;
        if (Interlocked.Exchange(ref _status, v) != v)
            StatusChanged?.Invoke();
    }

    private async Task ControlLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient? tcp = null;
            try
            {
                tcp = new TcpClient();
                await tcp.ConnectAsync(_config.RelayHost, _config.RelayPort, ct);
                var s = tcp.GetStream();
                await NetUtil.WriteLineAsync(s, $"REG {_config.Id} {SecureTransport.LocalFingerprint}", ct);
                SetStatus(true);
                Log.Write($"Relay conectado ({Endpoint}) como {_config.Id}");

                while (!ct.IsCancellationRequested)
                {
                    var line = await NetUtil.ReadLineAsync(s, ct);
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2 && parts[0] == "RING")
                        _ = Task.Run(() => AcceptRingAsync(parts[1], ct), ct);
                }
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    Log.Write("Relay: " + ex.Message);
            }
            finally
            {
                SetStatus(false);
                tcp?.Dispose();
            }

            try { await Task.Delay(3000, ct); } catch { }
        }
    }

    private async Task AcceptRingAsync(string token, CancellationToken ct)
    {
        try
        {
            var tcp = new TcpClient();
            await tcp.ConnectAsync(_config.RelayHost, _config.RelayPort, ct);
            var s = tcp.GetStream();
            await NetUtil.WriteLineAsync(s, $"PAIR {token}", ct);
            await _onIncoming(s, "relay:" + token);
            tcp.Dispose();
        }
        catch (Exception ex) { Log.Write("Relay RING: " + ex.Message); }
    }

    /// <summary>
    /// Pide al relay una sesión contra el ID indicado y devuelve el flujo emparejado
    /// junto con la huella TLS publicada por el host.
    /// </summary>
    public async Task<(Stream Stream, string Fingerprint)> ConnectAsync(string id, CancellationToken ct)
    {
        using var signal = new TcpClient();
        await signal.ConnectAsync(_config.RelayHost, _config.RelayPort, ct);
        var ss = signal.GetStream();
        await NetUtil.WriteLineAsync(ss, $"CONNECT {id}", ct);
        var line = await NetUtil.ReadLineAsync(ss, ct);

        if (!line.StartsWith("PAIRED ", StringComparison.Ordinal))
            throw new InvalidOperationException(line == "OFFLINE"
                ? "Ese equipo no está conectado al relay."
                : "Relay: " + line);

        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var token = parts[1];
        var fingerprint = parts.Length >= 3 ? parts[2] : "";
        if (!SecureTransport.IsValidFingerprint(fingerprint))
            throw new InvalidOperationException("El relay no publicó una huella de certificado válida.");

        signal.Dispose();

        var data = new TcpClient();
        await data.ConnectAsync(_config.RelayHost, _config.RelayPort, ct);
        var ds = data.GetStream();
        await NetUtil.WriteLineAsync(ds, $"PAIR {token}", ct);
        return (ds, fingerprint);
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        if (_loop is not null) { try { await _loop; } catch { } }
        _cts?.Dispose();
        await Task.CompletedTask;
    }
}
