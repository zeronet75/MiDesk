// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace MiDesk.Services;

/// <summary>
/// Descubrimiento en red local: cada instancia responde a "MIDESK_WHO id".
/// Permite conectar por ID sin relay cuando ambos equipos están en la misma red.
/// </summary>
public sealed class DiscoveryService : IAsyncDisposable
{
    private const int MaxDatagramBytes = 2048;
    private const int MaxPeerAliasLength = 128;
    private const int MaxPeers = 256;
    private static readonly TimeSpan PeerRetention = TimeSpan.FromMinutes(10);

    private readonly AppConfig _config;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly ConcurrentDictionary<string, PeerInfo> _peers = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<PeerInfo>> _pending = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);

    public event Action<PeerInfo>? PeerSeen;

    public DiscoveryService(AppConfig config) => _config = config;

    public IReadOnlyList<PeerInfo> Peers
    {
        get
        {
            PrunePeers();
            return _peers.Values.OrderByDescending(p => p.Seen).ToList();
        }
    }

    public void Start()
    {
        UdpClient? udp = null;
        try
        {
            var activeUdp = new UdpClient();
            udp = activeUdp;
            activeUdp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            activeUdp.Client.Bind(new IPEndPoint(IPAddress.Any, _config.DiscoveryPort));
            activeUdp.EnableBroadcast = true;
            _udp = activeUdp;
            var cts = new CancellationTokenSource();
            _cts = cts;
            _loop = Task.Run(() => LoopAsync(activeUdp, cts.Token));
            Log.Write($"Descubrimiento iniciado en UDP {_config.DiscoveryPort}");
        }
        catch (Exception ex)
        {
            try { udp?.Dispose(); } catch { }
            if (ReferenceEquals(_udp, udp)) _udp = null;
            try { _cts?.Cancel(); } catch { }
            Log.Write("Descubrimiento no disponible: " + ex.Message);
        }
    }

    private async Task LoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                if (result.Buffer.Length == 0 || result.Buffer.Length > MaxDatagramBytes) continue;
                var text = Encoding.UTF8.GetString(result.Buffer);
                var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && parts[0] == "MIDESK_WHO")
                {
                    if (!IsSafeToken(parts[1])) continue;
                    if (parts[1] == _config.Id || parts[1] == "*")
                    {
                        var reply = $"MIDESK_HERE {_config.Id} {Sanitize(_config.Alias)} {_config.ListenPort} {SecureTransport.LocalFingerprint}";
                        var bytes = Encoding.UTF8.GetBytes(reply);
                        await SendAsync(udp, bytes, result.RemoteEndPoint).ConfigureAwait(false);
                    }
                }
                else if ((parts.Length is 4 or 5) && parts[0] == "MIDESK_HERE")
                {
                    if (!IsSafeToken(parts[1]) || parts[1] == "*" || parts[1] == _config.Id) continue;
                    if (!int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture,
                            out var port) || port is < 1 or > 65535)
                        continue;
                    var fingerprint = parts.Length >= 5 ? parts[4] : "";
                    if (fingerprint.Length > 0 && !SecureTransport.IsValidFingerprint(fingerprint))
                        continue;
                    var alias = parts[2] == "-" ? "" : parts[2];
                    if (alias.Length > MaxPeerAliasLength) continue;

                    var peer = new PeerInfo
                    {
                        Id = parts[1],
                        Alias = alias,
                        Address = result.RemoteEndPoint.Address.ToString(),
                        Port = port,
                        Fingerprint = fingerprint,
                        Seen = DateTime.Now
                    };
                    _peers[peer.Id] = peer;
                    PrunePeers();
                    try { PeerSeen?.Invoke(peer); }
                    catch (Exception ex) { Log.Write("Descubrimiento: " + ex.Message); }
                    if (_pending.TryRemove(peer.Id, out var tcs))
                        tcs.TrySetResult(peer);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    Log.Write("Descubrimiento: " + ex.Message);
            }
        }
    }

    /// <summary>Envía «MIDESK_WHO *» y espera el tiempo indicado recopilando respuestas.</summary>
    public async Task<int> DiscoverAsync(TimeSpan timeout)
    {
        var udp = _udp;
        if (udp is null) return 0;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        void OnPeer(PeerInfo peer)
        {
            if (string.Equals(peer.Id, _config.Id, StringComparison.Ordinal)) return;
            lock (seen) seen.Add(peer.Id);
        }

        PeerSeen += OnPeer;
        try
        {
            var msg = Encoding.UTF8.GetBytes("MIDESK_WHO *");
            await SendBroadcastAsync(udp, msg).ConfigureAwait(false);

            if (timeout > TimeSpan.Zero)
                await Task.Delay(timeout).ConfigureAwait(false);

            lock (seen) return seen.Count;
        }
        finally
        {
            PeerSeen -= OnPeer;
        }
    }

    public async Task<PeerInfo?> ResolveAsync(string id, TimeSpan timeout)
    {
        var udp = _udp;
        if (udp is null) return null;
        var tcs = new TaskCompletionSource<PeerInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Si había otra resolución pendiente del mismo ID, se libera ya (antes esperaba
        // el timeout completo porque su entrada se sobrescribía).
        if (_pending.TryRemove(id, out var previous)) previous.TrySetResult(null!);
        _pending[id] = tcs;
        var msg = Encoding.UTF8.GetBytes($"MIDESK_WHO {id}");
        await SendBroadcastAsync(udp, msg).ConfigureAwait(false);

        using var delayCts = new CancellationTokenSource();
        var wait = timeout <= TimeSpan.Zero ? TimeSpan.Zero : timeout;
        var delay = Task.Delay(wait, delayCts.Token);
        var completed = await Task.WhenAny(tcs.Task, delay).ConfigureAwait(false);
        delayCts.Cancel();
        if (completed == tcs.Task)
        {
            RemovePending(id, tcs);
            return await tcs.Task.ConfigureAwait(false);
        }
        RemovePending(id, tcs);
        return null;
    }

    private void RemovePending(string id, TaskCompletionSource<PeerInfo> tcs)
    {
        var pair = new KeyValuePair<string, TaskCompletionSource<PeerInfo>>(id, tcs);
#if NET9_0_OR_GREATER
        _pending.TryRemove(pair);
#else
        ((ICollection<KeyValuePair<string, TaskCompletionSource<PeerInfo>>>)_pending).Remove(pair);
#endif
    }

    private async Task SendBroadcastAsync(UdpClient udp, byte[] bytes)
    {
        foreach (var endpoint in BroadcastEndpoints(_config.DiscoveryPort))
        {
            try { await SendAsync(udp, bytes, endpoint).ConfigureAwait(false); }
            catch (Exception ex) { Log.Write($"WHO falló ({endpoint.Address}): {ex.Message}"); }
        }
    }

    private static List<IPEndPoint> BroadcastEndpoints(int port)
    {
        var result = new List<IPEndPoint> { new(IPAddress.Broadcast, port) };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask is null)
                        continue;
                    var ip = ua.Address.GetAddressBytes();
                    var mask = ua.IPv4Mask.GetAddressBytes();
                    var broadcast = new byte[4];
                    for (var i = 0; i < 4; i++) broadcast[i] = (byte)(ip[i] | (~mask[i] & 0xFF));
                    result.Add(new IPEndPoint(new IPAddress(broadcast), port));
                }
            }
        }
        catch
        {
            // sin interfaces: queda el broadcast limitado
        }
        return result.GroupBy(e => e.ToString(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First()).ToList();
    }

    private async Task SendAsync(UdpClient udp, byte[] bytes, IPEndPoint endpoint)
    {
        await _sendGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await udp.SendAsync(bytes, endpoint).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private void PrunePeers()
    {
        var cutoff = DateTime.Now - PeerRetention;
        foreach (var pair in _peers)
        {
            if (pair.Value.Seen < cutoff)
                ((ICollection<KeyValuePair<string, PeerInfo>>)_peers).Remove(pair);
        }
        var extra = _peers.Count - MaxPeers;
        if (extra <= 0) return;
        foreach (var peer in _peers.Values.OrderBy(p => p.Seen).Take(extra).ToList())
            ((ICollection<KeyValuePair<string, PeerInfo>>)_peers).Remove(
                new KeyValuePair<string, PeerInfo>(peer.Id, peer));
    }

    private static bool IsSafeToken(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64) return false;
        foreach (var c in value)
        {
            var ok = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.' or '*';
            if (!ok) return false;
        }
        return true;
    }

    private static string Sanitize(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "-";
        var chars = s.Select(c => char.IsWhiteSpace(c) || char.IsControl(c) ? '_' : c).ToArray();
        var result = new string(chars);
        if (result.Length > MaxPeerAliasLength) result = result[..MaxPeerAliasLength];
        return result.Length == 0 ? "-" : result;
    }

    public async ValueTask DisposeAsync()
    {
        try { _cts?.Cancel(); } catch { }
        try { _udp?.Dispose(); } catch { }
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch { }
        }
        _cts?.Dispose();
        _sendGate.Dispose();
    }
}
