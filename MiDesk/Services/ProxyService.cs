using System.Net.Sockets;
using System.Text;

namespace MiDesk.Services;

/// <summary>Conecta al relay/host directamente o mediante un proxy HTTP CONNECT (Basic).</summary>
public static class ProxyService
{
    public static async Task<Stream> ConnectAsync(string host, int port, AppConfig config, CancellationToken ct)
    {
        var useProxy = config.ProxyMode is "auto" or "manual"
                       && !string.IsNullOrWhiteSpace(config.ProxyServer)
                       && config.ProxyPort is > 0 and < 65536;

        var tcp = new TcpClient();
        if (!useProxy)
        {
            await tcp.ConnectAsync(host, port, ct);
            return tcp.GetStream();
        }

        await tcp.ConnectAsync(config.ProxyServer, config.ProxyPort, ct);
        var stream = tcp.GetStream();

        var auth = string.IsNullOrEmpty(config.ProxyUser)
            ? ""
            : "Proxy-Authorization: Basic " +
              Convert.ToBase64String(Encoding.UTF8.GetBytes(config.ProxyUser + ":" + config.ProxyPassword)) + "\r\n";

        var request = $"CONNECT {host}:{port} HTTP/1.1\r\nHost: {host}:{port}\r\n{auth}\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), ct);

        var response = new StringBuilder();
        var one = new byte[1];
        while (response.Length < 8192)
        {
            var read = await stream.ReadAsync(one, ct);
            if (read == 0) throw new IOException("El proxy cerró la conexión.");
            response.Append((char)one[0]);
            if (response.Length >= 4 && response.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                break;
        }

        var status = response.ToString().Split("\r\n")[0];
        if (!status.Contains(" 200", StringComparison.Ordinal))
            throw new InvalidOperationException("El proxy rechazó CONNECT: " + status);

        return stream;
    }
}
