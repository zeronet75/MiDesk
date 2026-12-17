// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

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
    private readonly object _gate = new();

    private TcpClient? _target;
    private CancellationTokenSource? _cts;
    private SemaphoreSlim? _writeGate;
    private string? _connectionId;
    private long _generation;
    private readonly Queue<byte[]> _pendingData = new();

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

    private bool IsForMe(string id) =>
        string.Equals(id, _id, StringComparison.Ordinal) ||
        id.StartsWith(_id + ":", StringComparison.Ordinal);

    private void OnConnection(string id)
    {
        if (!IsForMe(id)) return;

        TcpClient? previous;
        CancellationTokenSource? previousCts;
        long generation;
        lock (_gate)
        {
            generation = ++_generation;
            _connectionId = id;
            previous = _target;
            _target = null;
            previousCts = _cts;
            _cts = null;
            _writeGate = new SemaphoreSlim(1, 1);
            _pendingData.Clear();
        }
        try { previousCts?.Cancel(); } catch { }
        try { previous?.Dispose(); } catch { }
        _ = Task.Run(() => ConnectAndPumpAsync(id, generation));
    }

    private async Task ConnectAndPumpAsync(string connectionId, long generation)
    {
        var target = new TcpClient();
        CancellationTokenSource? connectionCts = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await target.ConnectAsync(_targetHost, _targetPort, timeout.Token).ConfigureAwait(false);

            var cts = new CancellationTokenSource();
            connectionCts = cts;
            // Mantener el destino en cola hasta vaciar los datos que el host ya envió
            // mientras se conectaba; si no, se perderían los primeros bytes.
            while (true)
            {
                List<byte[]>? pending = null;
                lock (_gate)
                {
                    if (_generation != generation || !string.Equals(_connectionId, connectionId, StringComparison.Ordinal))
                    {
                        target.Dispose();
                        return;
                    }
                    if (_pendingData.Count == 0)
                    {
                        _target = target;
                        _cts = cts;
                        break;
                    }
                    pending = new List<byte[]>(_pendingData);
                    _pendingData.Clear();
                }
                var gate = _writeGate;
                if (gate is null) break;
                foreach (var chunk in pending)
                    await WriteDataAsync(target, gate, chunk, cts.Token).ConfigureAwait(false);
            }

            Status?.Invoke($"Conexión aceptada → {_targetHost}:{_targetPort}");
            await PumpAsync(target, connectionId, generation, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (IsCurrent(generation, connectionId))
            {
                Status?.Invoke("Error al conectar con el destino: " + ex.Message);
                await NotifyCloseAsync(generation, connectionId).ConfigureAwait(false);
            }
        }
        finally
        {
            try { target.Dispose(); } catch { }
            connectionCts?.Dispose();
        }
    }

    private bool IsCurrent(long generation, string connectionId)
    {
        lock (_gate)
        {
            return _generation == generation &&
                   string.Equals(_connectionId, connectionId, StringComparison.Ordinal);
        }
    }

    private void ClearIfCurrent(long generation, string connectionId)
    {
        lock (_gate)
        {
            if (_generation == generation &&
                string.Equals(_connectionId, connectionId, StringComparison.Ordinal))
            {
                _connectionId = null;
                _target = null;
                _cts = null;
                _pendingData.Clear();
            }
        }
    }

    private async Task NotifyCloseAsync(long generation, string connectionId)
    {
        if (!IsCurrent(generation, connectionId)) return;
        ClearIfCurrent(generation, connectionId);
        try { await _guest.SendTunnelClose(connectionId).ConfigureAwait(false); } catch { }
    }

    private async Task PumpAsync(TcpClient target, string connectionId, long generation,
        CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await target.GetStream().ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0) break;
                if (!IsCurrent(generation, connectionId)) return;
                await _guest.SendTunnelData(connectionId, buffer[..read]).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsCurrent(generation, connectionId))
                Status?.Invoke("Túnel inverso: " + ex.Message);
        }
        finally
        {
            try { target.Dispose(); } catch { }
            await NotifyCloseAsync(generation, connectionId).ConfigureAwait(false);
        }
    }

    private void OnData(string id, byte[] data)
    {
        TcpClient? target;
        SemaphoreSlim? gate;
        CancellationToken token;
        lock (_gate)
        {
            if (!string.Equals(_connectionId, id, StringComparison.Ordinal)) return;
            if (_target is null || _writeGate is null || _cts is null)
            {
                if (_pendingData.Count < 1024) _pendingData.Enqueue(data);
                return;
            }
            target = _target;
            gate = _writeGate;
            token = _cts.Token;
        }
        if (target is not null && gate is not null)
            _ = WriteDataAsync(target, gate, data, token);
    }

    private static async Task WriteDataAsync(TcpClient target, SemaphoreSlim gate, byte[] data,
        CancellationToken ct)
    {
        var acquired = false;
        try
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;
            await target.GetStream().WriteAsync(data, ct).ConfigureAwait(false);
        }
        catch
        {
            // la conexión puede haberse cerrado
        }
        finally
        {
            if (acquired) gate.Release();
        }
    }

    private void OnError(string id, string message)
    {
        if (id == _id || IsCurrentId(id))
            Status?.Invoke("Error: " + message);
    }

    private bool IsCurrentId(string id)
    {
        lock (_gate) return string.Equals(_connectionId, id, StringComparison.Ordinal);
    }

    private void OnClosed(string id)
    {
        TcpClient? target;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (!string.Equals(_connectionId, id, StringComparison.Ordinal)) return;
            _connectionId = null;
            target = _target;
            _target = null;
            cts = _cts;
            _cts = null;
            _pendingData.Clear();
        }
        try { cts?.Cancel(); } catch { }
        try { target?.Dispose(); } catch { }
    }

    public ValueTask DisposeAsync()
    {
        _guest.ReverseTunnelConnectionReceived -= OnConnection;
        _guest.ReverseTunnelError -= OnError;
        _guest.TunnelData -= OnData;
        _guest.TunnelClosed -= OnClosed;

        _ = _guest.SendReverseTunnelStop(_id);
        TcpClient? target;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            _generation++;
            _connectionId = null;
            target = _target;
            _target = null;
            cts = _cts;
            _cts = null;
            _pendingData.Clear();
        }
        try { cts?.Cancel(); } catch { }
        try { target?.Dispose(); } catch { }
        return default;
    }
}
