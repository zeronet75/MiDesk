// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MiDesk.Services;

/// <summary>
/// Proxy SOCKS5 local (solo loopback) que envía cada conexión por el túnel de la sesión.
/// Permite usar programas del invitado (navegador, cliente de correo, escritorio remoto)
/// como si estuvieran en la red del host. No es una VPN de nivel IP: no hay adaptador
/// TUN ni cambios de rutas, así que no requiere administrador ni drivers firmados.
/// </summary>
public sealed class SocksProxy : IAsyncDisposable
{
    private const byte Version = 5;
    private const byte CmdConnect = 1;

    private readonly RemoteGuest _guest;
    private readonly int _port;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly ConcurrentDictionary<string, TcpClient> _clients = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _writeLocks = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _pending = new();

    public event Action<string>? Status;

    public int BoundPort { get; private set; }
    public bool IsRunning => _listener is not null;
    public int ActiveConnections => _clients.Count;

    public SocksProxy(RemoteGuest guest, int port)
    {
        _guest = guest;
        _port = port;
    }

    public void Start()
    {
        if (_listener is not null) return;

        var listener = new TcpListener(IPAddress.Loopback, _port);
        listener.Start();
        _listener = listener;
        BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();

        _guest.TunnelOpened += OnOpened;
        _guest.TunnelError += OnError;
        _guest.TunnelData += OnData;
        _guest.TunnelClosed += OnClosed;

        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        Status?.Invoke($"SOCKS5 en 127.0.0.1:{BoundPort}");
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
            catch (Exception ex) { Log.Write("SOCKS accept: " + ex.Message); }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        string? tunnelId = null;
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                if (!await NegotiateAsync(stream, ct)) return;

                var request = await ReadRequestAsync(stream, ct);
                if (request.Command != CmdConnect)
                {
                    await ReplyAsync(stream, 0x07, ct); // comando no admitido
                    return;
                }
                var host = request.Host;
                var port = request.Port;

                tunnelId = Guid.NewGuid().ToString("N");
                var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending[tunnelId] = opened;
                _clients[tunnelId] = client;

                var id = tunnelId;
                try
                {
                    await _guest.SendTunnelOpen(id, host, port);
                    await opened.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                }
                catch (Exception ex)
                {
                    Log.Write($"SOCKS {host}:{port}: {ex.Message}");
                    await ReplyAsync(stream, 0x05, ct); // conexión rechazada por el host
                    OnClosed(id);
                    return;
                }

                await ReplyAsync(stream, 0x00, ct);
                Status?.Invoke($"SOCKS {host}:{port} ({ActiveConnections} activa(s))");

                var buffer = new byte[16 * 1024];
                while (!ct.IsCancellationRequested)
                {
                    var read = await stream.ReadAsync(buffer, ct);
                    if (read == 0) break;
                    await _guest.SendTunnelData(id, buffer[..read]);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { } // el cliente cerró: es lo normal
        catch (Exception ex) { Log.Write("SOCKS cliente: " + ex.Message); }
        finally
        {
            if (tunnelId is not null)
            {
                try { await _guest.SendTunnelClose(tunnelId); } catch { }
                OnClosed(tunnelId);
            }
        }
    }

    private readonly record struct SocksRequest(byte Command, string Host, int Port);

    private static async Task<bool> NegotiateAsync(NetworkStream stream, CancellationToken ct)
    {
        var head = new byte[2];
        if (!await ReadExactAsync(stream, head, ct) || head[0] != Version) return false;

        var methods = new byte[head[1]];
        if (!await ReadExactAsync(stream, methods, ct)) return false;

        // Sin autenticación: el propio canal ya va cifrado y autenticado por la sesión.
        await stream.WriteAsync(new byte[] { Version, 0x00 }, ct);
        return true;
    }

    private static async Task<SocksRequest> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var head = new byte[4];
        if (!await ReadExactAsync(stream, head, ct) || head[0] != Version)
            return new SocksRequest(0xFF, "", 0);

        string host;
        switch (head[3])
        {
            case 0x01: // IPv4
            {
                var raw = new byte[4];
                if (!await ReadExactAsync(stream, raw, ct)) return new SocksRequest(0xFF, "", 0);
                host = new IPAddress(raw).ToString();
                break;
            }
            case 0x03: // nombre de dominio
            {
                var len = new byte[1];
                if (!await ReadExactAsync(stream, len, ct)) return new SocksRequest(0xFF, "", 0);
                var name = new byte[len[0]];
                if (!await ReadExactAsync(stream, name, ct)) return new SocksRequest(0xFF, "", 0);
                host = Encoding.UTF8.GetString(name);
                break;
            }
            case 0x04: // IPv6
            {
                var raw = new byte[16];
                if (!await ReadExactAsync(stream, raw, ct)) return new SocksRequest(0xFF, "", 0);
                host = new IPAddress(raw).ToString();
                break;
            }
            default:
                return new SocksRequest(0xFF, "", 0);
        }

        var portBytes = new byte[2];
        if (!await ReadExactAsync(stream, portBytes, ct)) return new SocksRequest(0xFF, "", 0);
        var port = (portBytes[0] << 8) | portBytes[1];
        return new SocksRequest(head[1], host, port);
    }

    private static async Task ReplyAsync(NetworkStream stream, byte code, CancellationToken ct)
    {
        // VER, REP, RSV, ATYP=IPv4, BND.ADDR=0.0.0.0, BND.PORT=0
        var reply = new byte[] { Version, code, 0x00, 0x01, 0, 0, 0, 0, 0, 0 };
        try { await stream.WriteAsync(reply, ct); } catch { }
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), ct);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    private void OnOpened(string id)
    {
        if (_pending.TryGetValue(id, out var signal)) signal.TrySetResult(true);
    }

    private void OnError(string id, string message)
    {
        if (_pending.TryGetValue(id, out var signal))
            signal.TrySetException(new InvalidOperationException(message));
        Status?.Invoke("SOCKS: " + message);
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
                    Log.Write("SOCKS escritura: " + ex.Message);
            }
            finally
            {
                try { semaphore.Release(); } catch (ObjectDisposedException) { }
            }
        }
        catch (Exception ex)
        {
            if (ex is not ObjectDisposedException)
                Log.Write("SOCKS escritura: " + ex.Message);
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
    }

    public void Stop()
    {
        if (_listener is null) return;

        try { _cts?.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        _listener = null;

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

        Status?.Invoke("SOCKS5 detenido");
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        _cts?.Dispose();
        return ValueTask.CompletedTask;
    }
}
