// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MiDesk.Services;

public enum NatMapping
{
    Unknown,
    OpenInternet,
    EndpointIndependent,
    AddressDependent,
    Cgnat
}

public sealed record StunResult(string PublicIp, int PublicPort, string LocalIp, int LocalPort);

/// <summary>Cliente STUN mínimo (RFC 5389) para descubrir el endpoint público UDP.</summary>
public static class StunClient
{
    private const uint MagicCookie = 0x2112A442;
    private const ushort BindingRequest = 0x0001;
    private const ushort BindingResponse = 0x0101;

    public static async Task<StunResult?> QueryAsync(string host, int port, CancellationToken ct = default)
    {
        IPAddress? address;
        try
        {
            address = (await Dns.GetHostAddressesAsync(host, ct))
                .FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetwork);
        }
        catch
        {
            return null;
        }
        if (address is null) return null;

        using var udp = new UdpClient(AddressFamily.InterNetwork);
        var transaction = RandomNumberGenerator.GetBytes(12);
        var request = BuildRequest(transaction);
        await udp.SendAsync(request, new IPEndPoint(address, port), ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        while (!timeout.IsCancellationRequested)
        {
            try
            {
                var response = await udp.ReceiveAsync(timeout.Token);
                if (!TryParse(response.Buffer, transaction, out var result)) continue;
                var local = (IPEndPoint)udp.Client.LocalEndPoint!;
                return result with { LocalIp = LocalAddress(local.Address), LocalPort = local.Port };
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return null;
    }

    /// <summary>Consulta STUN usando un socket UDP ya existente (conserva su mapeo NAT).</summary>
    public static async Task<StunResult?> QueryAsync(Socket udp, string host, int port,
        CancellationToken ct = default)
    {
        IPAddress? address;
        try
        {
            address = (await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false))
                .FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetwork);
        }
        catch
        {
            return null;
        }
        if (address is null) return null;

        var transaction = RandomNumberGenerator.GetBytes(12);
        var request = BuildRequest(transaction);
        var destination = new IPEndPoint(address, port);
        await udp.SendToAsync(request, SocketFlags.None, destination, ct).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        var buffer = new byte[2048];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!timeout.IsCancellationRequested)
        {
            try
            {
                var response = await udp.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None, any,
                    timeout.Token).ConfigureAwait(false);
                var slice = new byte[response.ReceivedBytes];
                Buffer.BlockCopy(buffer, 0, slice, 0, response.ReceivedBytes);
                if (!TryParse(slice, transaction, out var result)) continue;
                var local = (IPEndPoint)udp.LocalEndPoint!;
                return result with { LocalIp = LocalAddress(local.Address), LocalPort = local.Port };
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
        }

        return null;
    }

    private static string LocalAddress(IPAddress address)
    {
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            var local = NetUtil.LocalIPv4();
            return string.IsNullOrWhiteSpace(local) || local == "0.0.0.0" ? "127.0.0.1" : local;
        }
        return address.ToString();
    }

    internal static byte[] BuildRequest(byte[] transaction)
    {
        var request = new byte[20];
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(0, 2), BindingRequest);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2, 2), 0);
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(4, 4), MagicCookie);
        transaction.AsSpan(0, 12).CopyTo(request.AsSpan(8, 12));
        return request;
    }

    internal static bool TryParse(byte[] data, byte[] transaction, out StunResult result)
    {
        result = new StunResult("", 0, "", 0);
        if (data.Length < 20) return false;
        if (BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(0, 2)) != BindingResponse) return false;
        if (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4, 4)) != MagicCookie) return false;
        if (!data.AsSpan(8, 12).SequenceEqual(transaction)) return false;

        var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2, 2));
        var end = Math.Min(data.Length, 20 + length);
        var offset = 20;
        while (offset + 4 <= end)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
            var size = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + 2, 2));
            offset += 4;
            if (offset + size > end) break;

            if (type is 0x0020 or 0x0001 && size >= 8 && data[offset + 1] == 0x01)
            {
                var port = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + 2, 2));
                var ip = data.AsSpan(offset + 4, 4).ToArray();
                if (type == 0x0020)
                {
                    port ^= (ushort)(MagicCookie >> 16);
                    ip[0] ^= 0x21;
                    ip[1] ^= 0x12;
                    ip[2] ^= 0xA4;
                    ip[3] ^= 0x42;
                }

                result = new StunResult(new IPAddress(ip).ToString(), port, "", 0);
                return true;
            }

            offset += (size + 3) & ~3;
        }

        return false;
    }
}

public static class NatTypeDetector
{
    public static async Task<NatMapping> DetectAsync(CancellationToken ct = default)
    {
        var first = await StunClient.QueryAsync("stun.l.google.com", 19302, ct);
        var second = await StunClient.QueryAsync("stun1.l.google.com", 19302, ct);
        if (first is null || second is null) return NatMapping.Unknown;

        if (IsPrivate(first.PublicIp)) return NatMapping.Cgnat;
        if (first.PublicIp == first.LocalIp && first.PublicPort == first.LocalPort)
            return NatMapping.OpenInternet;
        if (first.PublicIp == second.PublicIp && first.PublicPort == second.PublicPort)
            return NatMapping.EndpointIndependent;
        return NatMapping.AddressDependent;
    }

    internal static bool IsPrivate(string address) =>
        IPAddress.TryParse(address, out var ip) && IsPrivate(ip);

    private static bool IsPrivate(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        if (bytes.Length != 4) return false;
        return bytes[0] == 0 ||
               bytes[0] == 10 ||
               bytes[0] == 127 ||
               (bytes[0] == 169 && bytes[1] == 254) ||
               (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168) ||
               (bytes[0] == 100 && bytes[1] is >= 64 and <= 127) ||
               (bytes[0] == 198 && bytes[1] is 18 or 19) ||
               bytes[0] >= 224;
    }
}
