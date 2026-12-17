// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MiDesk.Services;

public static class WakeOnLan
{
    public static byte[] BuildPacket(string mac)
    {
        var clean = new string(mac.Where(Uri.IsHexDigit).ToArray());
        if (clean.Length != 12)
            throw new ArgumentException("La MAC debe tener 12 dígitos hexadecimales (p. ej. AABBCCDDEEFF).");

        var macBytes = Enumerable.Range(0, 6)
            .Select(i => Convert.ToByte(clean.Substring(i * 2, 2), 16)).ToArray();

        var packet = new byte[6 + 16 * 6];
        for (var i = 0; i < 6; i++) packet[i] = 0xFF;
        for (var i = 0; i < 16; i++) Array.Copy(macBytes, 0, packet, 6 + i * 6, 6);
        return packet;
    }

    internal static IPAddress? GetBroadcastAddress(IPAddress address, IPAddress mask)
    {
        var ip = address.GetAddressBytes();
        var m = mask.GetAddressBytes();
        if (ip.Length != 4 || m.Length != 4) return null;

        var broadcast = new byte[4];
        for (var i = 0; i < 4; i++) broadcast[i] = (byte)(ip[i] | (m[i] ^ 0xFF));
        return new IPAddress(broadcast);
    }

    private static List<IPAddress> BroadcastTargets()
    {
        var targets = new List<IPAddress>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var mask = unicast.IPv4Mask;
                    if (mask is null) continue;
                    var broadcast = GetBroadcastAddress(unicast.Address, mask);
                    if (broadcast is not null && !targets.Contains(broadcast))
                        targets.Add(broadcast);
                }
            }
        }
        catch
        {
            // sin interfaces: se usa el broadcast global
        }
        return targets;
    }

    public static void Send(string mac)
    {
        var packet = BuildPacket(mac);
        using var udp = new UdpClient { EnableBroadcast = true };
        var sent = false;
        foreach (var target in BroadcastTargets())
        {
            try
            {
                udp.Send(packet, packet.Length, new IPEndPoint(target, 9));
                sent = true;
            }
            catch
            {
                // probar el siguiente adaptador
            }
        }

        if (!sent)
            udp.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 9));
    }
}
