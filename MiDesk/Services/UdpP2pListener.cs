using System.Net;
using System.Net.Sockets;

namespace MiDesk.Services;

/// <summary>
/// Escucha P2P por UDP en el host: descubre el endpoint público con STUN usando el
/// mismo socket (para que el mapeo NAT coincida) y crea un <see cref="ReliableUdpStream"/>
/// por cada SYN entrante, que se entrega al host como un flujo más (con TLS encima).
/// </summary>
public sealed class UdpP2pListener : IAsyncDisposable
{
    private readonly int _port;
    private readonly Func<Stream, string, Task> _onIncoming;
    private readonly bool _discoverPublic;
    private readonly object _gate = new();
    private readonly Dictionary<uint, ReliableUdpStream> _sessions = new();
    private Socket? _socket;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public int LocalPort { get; private set; }
    public string PublicIp { get; private set; } = "";
    public int PublicPort { get; private set; }

    public UdpP2pListener(int port, Func<Stream, string, Task> onIncoming, bool discoverPublic = true)
    {
        _port = port;
        _onIncoming = onIncoming;
        _discoverPublic = discoverPublic;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            // Buffer amplio para la ventana fiable (varios cientos de KB en vuelo).
            socket.ReceiveBufferSize = 4 * 1024 * 1024;
            socket.SendBufferSize = 4 * 1024 * 1024;
        }
        catch
        {
            // algunos sistemas limitan el tamaño
        }
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, _port));
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        _socket = socket;
        LocalPort = ((IPEndPoint)socket.LocalEndPoint!).Port;

        try
        {
            if (_discoverPublic)
            {
                var stun = await StunClient.QueryAsync(socket, "stun.l.google.com", 19302, ct)
                    .ConfigureAwait(false);
                if (stun is not null)
                {
                    PublicIp = stun.PublicIp;
                    PublicPort = stun.PublicPort;
                }
            }
        }
        catch
        {
            // sin STUN el candidato UDP público no se publica, pero LAN sigue funcionando
        }

        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => ReceiveLoopAsync(socket, _cts.Token), _cts.Token);
        await Task.CompletedTask;
    }

    private async Task ReceiveLoopAsync(Socket socket, CancellationToken ct)
    {
        var buffer = new byte[65536];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!ct.IsCancellationRequested)
        {
            SocketReceiveFromResult result;
            try
            {
                result = await socket.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None, any, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }

            if (result.ReceivedBytes <= 0) continue;
            var data = new byte[result.ReceivedBytes];
            Buffer.BlockCopy(buffer, 0, data, 0, result.ReceivedBytes);
            if (result.RemoteEndPoint is not IPEndPoint from) continue;
            if (!ReliableUdpStream.TryParseHeader(data, out var connId, out var flags)) continue;

            if ((flags & ReliableUdpStream.FlagSyn) != 0 &&
                (flags & ReliableUdpStream.FlagAck) == 0)
            {
                ReliableUdpStream? stream = null;
                lock (_gate)
                {
                    if (_sessions.TryGetValue(connId, out var existing))
                    {
                        existing.ResendSynAck();
                        continue;
                    }
                    stream = ReliableUdpStream.CreateServer(connId, from,
                        (packet, ep) => SendSocket(socket, packet, ep),
                        s =>
                        {
                            lock (_gate)
                            {
                                if (_sessions.TryGetValue(connId, out var current) &&
                                    ReferenceEquals(current, s))
                                    _sessions.Remove(connId);
                            }
                        });
                    _sessions[connId] = stream;
                }

                var accepted = stream;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _onIncoming(accepted, "udp:" + from).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("P2P UDP sesión: " + ex.Message);
                    }
                    finally
                    {
                        accepted.Dispose();
                    }
                }, ct);
                continue;
            }

            ReliableUdpStream? target;
            lock (_gate) _sessions.TryGetValue(connId, out target);
            target?.OnDatagram(data, from);
        }
    }

    private static void SendSocket(Socket socket, byte[] packet, IPEndPoint endpoint)
    {
        try { socket.SendTo(packet, endpoint); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        try { _socket?.Dispose(); } catch { }
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch { }
        }
        lock (_gate)
        {
            foreach (var session in _sessions.Values.ToList())
                session.Dispose();
            _sessions.Clear();
        }
        _cts?.Dispose();
    }
}
