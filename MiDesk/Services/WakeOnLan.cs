using System.Net;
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

    public static void Send(string mac)
    {
        var packet = BuildPacket(mac);
        using var udp = new UdpClient { EnableBroadcast = true };
        udp.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 9));
    }
}
