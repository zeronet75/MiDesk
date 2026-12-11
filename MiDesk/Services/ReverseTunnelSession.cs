using System.Net.Sockets;

namespace MiDesk.Services;

/// <summary>
/// Túnel inverso: el host escucha en un puerto y cada conexión se reenvía al destino
/// indicado desde el invitado. Una conexión activa a la vez.
/// </summary>
public sealed class ReverseTunnelSession : IAsyncDisposable
{
    private readonly RemoteGuest _guest;
    private readonly int _listenPort;
    private readonly string _targetHost;
    private readonly int _targetPort;
    private readonly string _id = Guid.NewGuid().ToString("N");

    private TcpClient? _target;
    private CancellationTokenSource? _cts;

    public event Action<string>? Status;

    public ReverseTunnelSession(RemoteGuest guest, int listenPort, string targetHost, int targetPort)
    {
        _guest = guest;
        _listenPort = listenPort;
        _targetHost = targetHost;
        _targetPort = targetPort;
    }

    public void Start()
    {
        _guest.ReverseTunnelConnectionReceived += OnConnection;
        _guest.ReverseTunnelError += OnError;
        _guest.TunnelData += OnData;
        _guest.TunnelClosed += OnClosed;

        _ = _guest.SendReverseTunnelStart(_id, _listenPort);
        Status?.Invoke($"Esperando conexión en el host, puerto {_listenPort}…");
    }

    private void OnConnection(string id)
    {
        if (id != _id) return;

        try
        {
            _target?.Dispose();
            _target = new TcpClient();
            _target.Connect(_targetHost, _targetPort);
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => PumpAsync(_cts.Token));
            Status?.Invoke($"Conexión aceptada → {_targetHost}:{_targetPort}");
        }
        catch (Exception ex)
        {
            Status?.Invoke("Error al conectar con el destino: " + ex.Message);
        }
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        var target = _target;
        if (target is null) return;

        var buffer = new byte[16 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await target.GetStream().ReadAsync(buffer, ct);
                if (read == 0) break;
                await _guest.SendTunnelData(_id, buffer[..read]);
            }
        }
        catch (Exception ex)
        {
            Status?.Invoke("Túnel inverso: " + ex.Message);
        }
        finally
        {
            try { await _guest.SendTunnelClose(_id); } catch { }
        }
    }

    private void OnData(string id, byte[] data)
    {
        if (id != _id || _target is null) return;
        try { _target.GetStream().Write(data, 0, data.Length); } catch { }
    }

    private void OnError(string id, string message)
    {
        if (id == _id) Status?.Invoke("Error: " + message);
    }

    private void OnClosed(string id)
    {
        if (id != _id) return;
        _cts?.Cancel();
        try { _target?.Dispose(); } catch { }
        _target = null;
    }

    public ValueTask DisposeAsync()
    {
        _guest.ReverseTunnelConnectionReceived -= OnConnection;
        _guest.ReverseTunnelError -= OnError;
        _guest.TunnelData -= OnData;
        _guest.TunnelClosed -= OnClosed;

        _ = _guest.SendReverseTunnelStop(_id);
        _cts?.Cancel();
        try { _target?.Dispose(); } catch { }
        _target = null;
        return default;
    }
}
