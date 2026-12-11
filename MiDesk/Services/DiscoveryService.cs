using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MiDesk.Services;

/// <summary>
/// Descubrimiento en red local: cada instancia responde a "MIDESK_WHO id".
/// Permite conectar por ID sin relay cuando ambos equipos están en la misma red.
/// </summary>
public sealed class DiscoveryService : IAsyncDisposable
{
    private readonly AppConfig _config;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly ConcurrentDictionary<string, PeerInfo> _peers = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<PeerInfo>> _pending = new();

    public event Action<PeerInfo>? PeerSeen;

    public DiscoveryService(AppConfig config) => _config = config;

    public IReadOnlyList<PeerInfo> Peers =>
        _peers.Values.OrderByDescending(p => p.Seen).ToList();

    public void Start()
    {
        try
        {
            _udp = new UdpClient();
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.Bind(new IPEndPoint(IPAddress.Any, _config.DiscoveryPort));
            _udp.EnableBroadcast = true;
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => LoopAsync(_cts.Token));
            Log.Write($"Descubrimiento iniciado en UDP {_config.DiscoveryPort}");
        }
        catch (Exception ex)
        {
            Log.Write("Descubrimiento no disponible: " + ex.Message);
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var udp = _udp!;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(ct);
                var text = Encoding.UTF8.GetString(result.Buffer);
                var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[0] == "MIDESK_WHO")
                {
                    if (parts[1] == _config.Id || parts[1] == "*")
                    {
                        var reply = $"MIDESK_HERE {_config.Id} {Sanitize(_config.Alias)} {_config.ListenPort} {SecureTransport.LocalFingerprint}";
                        var bytes = Encoding.UTF8.GetBytes(reply);
                        await udp.SendAsync(bytes, result.RemoteEndPoint, ct);
                    }
                }
                else if (parts.Length >= 4 && parts[0] == "MIDESK_HERE")
                {
                    var peer = new PeerInfo
                    {
                        Id = parts[1],
                        Alias = parts[2] == "-" ? "" : parts[2],
                        Address = result.RemoteEndPoint.Address.ToString(),
                        Port = int.TryParse(parts[3], out var p) ? p : _config.ListenPort,
                        Fingerprint = parts.Length >= 5 ? parts[4] : "",
                        Seen = DateTime.Now
                    };
                    _peers[peer.Id] = peer;
                    PeerSeen?.Invoke(peer);
                    if (_pending.TryRemove(peer.Id, out var tcs))
                        tcs.TrySetResult(peer);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Log.Write("Descubrimiento: " + ex.Message); }
        }
    }

    public async Task<PeerInfo?> ResolveAsync(string id, TimeSpan timeout)
    {
        if (_udp is null) return null;
        var tcs = new TaskCompletionSource<PeerInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        var msg = Encoding.UTF8.GetBytes($"MIDESK_WHO {id}");
        try
        {
            await _udp.SendAsync(msg, new IPEndPoint(IPAddress.Broadcast, _config.DiscoveryPort));
        }
        catch (Exception ex)
        {
            Log.Write("WHO falló: " + ex.Message);
        }

        using var delayCts = new CancellationTokenSource();
        var delay = Task.Delay(timeout, delayCts.Token);
        var completed = await Task.WhenAny(tcs.Task, delay);
        delayCts.Cancel();
        _pending.TryRemove(id, out _);
        return completed == tcs.Task ? tcs.Task.Result : null;
    }

    private static string Sanitize(string s) =>
        string.IsNullOrWhiteSpace(s) ? "-" : s.Replace(' ', '_');

    public ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _udp?.Dispose();
        return ValueTask.CompletedTask;
    }
}
