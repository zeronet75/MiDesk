// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace MiDesk.Services;

/// <summary>
/// Reenvía conexiones TCP locales (solo loopback) a un destino del host a través de la
/// sesión. Cada conexión local usa un id propio y se cierra al terminar.
/// </summary>
public sealed class TunnelSession : IAsyncDisposable
{
    private readonly RemoteGuest _guest;
    private readonly int _localPort;
    private readonly string _targetHost;
    private readonly int _targetPort;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly ConcurrentDictionary<string, TcpClient> _clients = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _writeLocks = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _pending = new();

    public event Action<string>? Status;

    public int BoundPort { get; private set; }
    public int ActiveConnections => _clients.Count;

    public TunnelSession(RemoteGuest guest, int localPort, string targetHost, int targetPort)
    {
        _guest = guest;
        _localPort = localPort;
        _targetHost = targetHost;
        _targetPort = targetPort;
    }

    public void Start()
    {
        _listener = new TcpListener(IPAddress.Loopback, _localPort);
        _listener.Start();
        BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();

        _guest.TunnelOpened += OnOpened;
        _guest.TunnelError += OnError;
        _guest.TunnelData += OnData;
        _guest.TunnelClosed += OnClosed;

        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        Status?.Invoke($"Escuchando en 127.0.0.1:{BoundPort} → {_targetHost}:{_targetPort}");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex) { Log.Write("Túnel accept: " + ex.Message); }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString("N");
        var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = opened;
        _clients[id] = client;

        try
        {
            await _guest.SendTunnelOpen(id, _targetHost, _targetPort);
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
        catch (Exception ex)
        {
            Status?.Invoke("No se pudo abrir el túnel: " + ex.Message);
            OnClosed(id);
            return;
        }

        var buffer = new byte[16 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await client.GetStream().ReadAsync(buffer, ct);
                if (read == 0) break;
                await _guest.SendTunnelData(id, buffer[..read]);
            }
        }
        catch (Exception ex) { Log.Write("Túnel local: " + ex.Message); }
        finally
        {
            await _guest.SendTunnelClose(id);
            OnClosed(id);
        }
    }

    private void OnOpened(string id)
    {
        if (_pending.TryGetValue(id, out var signal)) signal.TrySetResult(true);
        Status?.Invoke($"Conexión establecida ({ActiveConnections} activa(s))");
    }

    private void OnError(string id, string message)
    {
        if (_pending.TryGetValue(id, out var signal))
            signal.TrySetException(new InvalidOperationException(message));
        Status?.Invoke("Error del túnel: " + message);
        OnClosed(id);
    }

    private void OnData(string id, byte[] data)
    {
        if (_clients.TryGetValue(id, out var client))
            _ = WriteAsync(id, client, data);
    }

    private static bool RemoveWriteLock(ConcurrentDictionary<string, SemaphoreSlim> map, string id,
        SemaphoreSlim gate) =>
        ((ICollection<KeyValuePair<string, SemaphoreSlim>>)map).Remove(
            new KeyValuePair<string, SemaphoreSlim>(id, gate));

    private async Task WriteAsync(string id, TcpClient client, byte[] data)
    {
        SemaphoreSlim? gate = null;
        try
        {
            var semaphore = _writeLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
            gate = semaphore;
            if (!_clients.TryGetValue(id, out var current) || !ReferenceEquals(current, client))
            {
                RemoveWriteLock(_writeLocks, id, semaphore);
                return;
            }
            await semaphore.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_clients.TryGetValue(id, out current) || !ReferenceEquals(current, client)) return;
                await client.GetStream().WriteAsync(data).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (ex is not ObjectDisposedException)
                    Log.Write("Túnel escritura: " + ex.Message);
            }
            finally
            {
                try { semaphore.Release(); } catch (ObjectDisposedException) { }
            }
        }
        catch (Exception ex)
        {
            if (ex is not ObjectDisposedException)
                Log.Write("Túnel escritura: " + ex.Message);
        }
        finally
        {
            if (gate is not null &&
                (!_writeLocks.TryGetValue(id, out var currentGate) || !ReferenceEquals(currentGate, gate)))
                RemoveWriteLock(_writeLocks, id, gate);
        }
    }

    private void OnClosed(string id)
    {
        _pending.TryRemove(id, out _);
        if (_clients.TryRemove(id, out var client))
        {
            try { client.Dispose(); } catch { }
        }
        // No se dispone el semáforo aquí: puede haber escrituras en curso esperándolo.
        _writeLocks.TryRemove(id, out _);
        Status?.Invoke($"Conexión cerrada ({ActiveConnections} activa(s))");
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        foreach (var client in _clients.Values)
        {
            try { client.Dispose(); } catch { }
        }
        _clients.Clear();
        _writeLocks.Clear();
        _pending.Clear();

        _guest.TunnelOpened -= OnOpened;
        _guest.TunnelError -= OnError;
        _guest.TunnelData -= OnData;
        _guest.TunnelClosed -= OnClosed;

        Status?.Invoke("Túnel detenido");
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        _cts?.Dispose();
        return ValueTask.CompletedTask;
    }
}
