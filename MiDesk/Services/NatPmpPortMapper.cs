// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MiDesk.Services;

/// <summary>Mapeo de puerto obtenido por UPnP o NAT-PMP.</summary>
public interface IPortMapping : IAsyncDisposable
{
    string ExternalIp { get; }
    int ExternalPort { get; }
}

/// <summary>Cliente NAT-PMP (RFC 6886) para routers que no exponen UPnP.</summary>
public static class NatPmpPortMapper
{
    private const int Port = 5351;

    public static async Task<NatPmpMapping?> TryMapAsync(int localPort, CancellationToken ct = default)
    {
        if (localPort is <= 0 or > 65535) return null;
        var gateway = FindGateway();
        if (gateway is null) return null;

        var external = await RequestAsync(gateway, new byte[] { 0, 0 }, 12, ct);
        if (external is null || external[1] != 0x80 || external[2] != 0 || external[3] != 0)
            return null;

        var externalIp = new IPAddress(external.AsSpan(8, 4).ToArray());
        var mapped = await MapAsync(gateway, localPort, 7200, ct);
        if (mapped is null) return null;

        return new NatPmpMapping(gateway, externalIp, localPort, mapped.Value.ExternalPort);
    }

    internal static IPAddress? FindGateway()
    {
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up) continue;
            foreach (var gateway in network.GetIPProperties().GatewayAddresses)
            {
                if (gateway.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !gateway.Address.Equals(IPAddress.Any))
                    return gateway.Address;
            }
        }
        return null;
    }

    internal static byte[] BuildMapRequest(int internalPort, int externalPort, int lifetimeSeconds)
    {
        var request = new byte[12];
        request[1] = 2; // TCP
        request[4] = (byte)(internalPort >> 8);
        request[5] = (byte)internalPort;
        request[6] = (byte)(externalPort >> 8);
        request[7] = (byte)externalPort;
        request[8] = (byte)(lifetimeSeconds >> 24);
        request[9] = (byte)(lifetimeSeconds >> 16);
        request[10] = (byte)(lifetimeSeconds >> 8);
        request[11] = (byte)lifetimeSeconds;
        return request;
    }

    internal static (int Result, int ExternalPort, int Lifetime)? ParseMapResponse(byte[] response)
    {
        if (response.Length < 16 || response[0] != 0 || response[1] != 0x82) return null;
        var result = (response[2] << 8) | response[3];
        var externalPort = (response[10] << 8) | response[11];
        var lifetime = (response[12] << 24) | (response[13] << 16) | (response[14] << 8) | response[15];
        return (result, externalPort, lifetime);
    }

    private static async Task<(int ExternalPort, int Lifetime)?> MapAsync(IPAddress gateway,
        int port, int lifetime, CancellationToken ct)
    {
        var response = await RequestAsync(gateway, BuildMapRequest(port, port, lifetime), 16, ct)
            .ConfigureAwait(false);
        if (response is null) return null;
        var parsed = ParseMapResponse(response);
        if (parsed is null || parsed.Value.Result != 0 || parsed.Value.ExternalPort <= 0) return null;
        return (parsed.Value.ExternalPort, parsed.Value.Lifetime);
    }

    internal static Task<(int ExternalPort, int Lifetime)?> RenewAsync(IPAddress gateway, int port,
        CancellationToken ct) => RenewAsync(gateway, port, port, ct);

    internal static async Task<(int ExternalPort, int Lifetime)?> RenewAsync(IPAddress gateway,
        int internalPort, int externalPort, CancellationToken ct,
        Func<IPAddress, byte[], int, CancellationToken, Task<byte[]?>>? transport = null)
    {
        var send = transport ?? RequestAsync;
        var response = await send(gateway, BuildMapRequest(internalPort, externalPort, 7200), 16, ct)
            .ConfigureAwait(false);
        if (response is null) return null;

        var parsed = ParseMapResponse(response);
        if (parsed is null || parsed.Value.Result != 0 ||
            parsed.Value.ExternalPort <= 0 || parsed.Value.Lifetime <= 0)
            return null;

        // Al renovar se pidió el puerto externo real: si el router responde otro,
        // el mapeo ya no es el que se está anunciando.
        if (externalPort > 0 && parsed.Value.ExternalPort != externalPort) return null;
        return (parsed.Value.ExternalPort, parsed.Value.Lifetime);
    }

    private static async Task<byte[]?> RequestAsync(IPAddress gateway, byte[] request, int expected,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);
                udp.Client.ReceiveTimeout = 1500;
                await udp.SendAsync(request, new IPEndPoint(gateway, Port), ct);

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(1.5));
                var response = await udp.ReceiveAsync(timeout.Token);
                if (response.Buffer.Length >= expected) return response.Buffer;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // reintento
            }
        }
        return null;
    }
}

public sealed class NatPmpMapping : IPortMapping
{
    private readonly IPAddress _gateway;
    private readonly int _internalPort;
    private readonly Timer _renewTimer;
    private int _disposed;

    internal NatPmpMapping(IPAddress gateway, IPAddress externalIp, int internalPort, int externalPort)
    {
        _gateway = gateway;
        ExternalIp = externalIp.ToString();
        _internalPort = internalPort;
        ExternalPort = externalPort;
        _renewTimer = new Timer(_ => _ = RenewAsync(), null,
            TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    }

    public string ExternalIp { get; }
    public int ExternalPort { get; }

    private async Task RenewAsync()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            var renewed = await NatPmpPortMapper.RenewAsync(_gateway, _internalPort, ExternalPort,
                CancellationToken.None).ConfigureAwait(false);
            if (renewed is null)
                Log.Write("NAT-PMP: no se pudo renovar el mapeo.");
        }
        catch (Exception ex)
        {
            Log.Write("NAT-PMP renovación: " + ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _renewTimer.Dispose();
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            var request = NatPmpPortMapper.BuildMapRequest(_internalPort, ExternalPort, 0);
            await udp.SendAsync(request, new IPEndPoint(_gateway, 5351)).ConfigureAwait(false);
        }
        catch { }
    }
}
