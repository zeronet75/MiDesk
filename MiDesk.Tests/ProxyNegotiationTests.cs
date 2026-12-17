// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using System.Text;
using MiDesk;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class ProxyNegotiationTests
{
    [Fact]
    public async Task Ntlm_Proxy_Negotiates_Type1_Type2_Type3_And_Opens_Tunnel()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();

            var first = await ReadHeadersAsync(stream);
            Assert.DoesNotContain("Proxy-Authorization", first, StringComparison.OrdinalIgnoreCase);
            await WriteAsync(stream, "HTTP/1.1 407 Proxy Authentication Required\r\n" +
                                     "Proxy-Authenticate: NTLM\r\nContent-Length: 0\r\n\r\n");

            var second = await ReadHeadersAsync(stream);
            Assert.Contains("Proxy-Authorization: NTLM ", second, StringComparison.OrdinalIgnoreCase);
            var type1 = ExtractToken(second);
            Assert.Equal("NTLMSSP\0", Encoding.ASCII.GetString(Convert.FromBase64String(type1), 0, 8));

            var type2 = Convert.ToBase64String(BuildType2(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
            await WriteAsync(stream, "HTTP/1.1 407 Proxy Authentication Required\r\n" +
                                     $"Proxy-Authenticate: NTLM {type2}\r\nContent-Length: 0\r\n\r\n");

            var third = await ReadHeadersAsync(stream);
            var type3 = ExtractToken(third);
            Assert.Equal("NTLMSSP\0", Encoding.ASCII.GetString(Convert.FromBase64String(type3), 0, 8));

            await WriteAsync(stream, "HTTP/1.1 200 Connection Established\r\n\r\n");

            var buffer = new byte[4];
            await stream.ReadExactlyAsync(buffer);
            await stream.WriteAsync(buffer);
        });

        var config = new AppConfig
        {
            ProxyMode = "manual",
            ProxyServer = "127.0.0.1",
            ProxyPort = port,
            ProxyUser = @"DOMINIO\usuario",
            ProxyPassword = "secreto"
        };

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await using var tunnel = await ProxyService.ConnectAsync("destino.test", 443, config, timeout.Token);
            await tunnel.WriteAsync(new byte[] { 10, 20, 30, 40 }, timeout.Token);
            var echo = new byte[4];
            await tunnel.ReadExactlyAsync(echo, timeout.Token);
            Assert.Equal(new byte[] { 10, 20, 30, 40 }, echo);
            await server.WaitAsync(timeout.Token);
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task<string> ReadHeadersAsync(Stream stream)
    {
        var builder = new StringBuilder();
        var one = new byte[1];
        while (!builder.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(one);
            if (read == 0) throw new EndOfStreamException();
            builder.Append((char)one[0]);
            if (builder.Length > 8192) throw new InvalidDataException();
        }
        return builder.ToString();
    }

    private static string ExtractToken(string headers)
    {
        foreach (var line in headers.Split("\r\n"))
        {
            if (!line.StartsWith("Proxy-Authorization: NTLM ", StringComparison.OrdinalIgnoreCase)) continue;
            return line["Proxy-Authorization: NTLM ".Length..].Trim();
        }
        throw new InvalidOperationException("sin token NTLM");
    }

    private static byte[] BuildType2(byte[] serverChallenge)
    {
        var message = new byte[48];
        Encoding.ASCII.GetBytes("NTLMSSP\0").CopyTo(message, 0);
        BitConverter.TryWriteBytes(message.AsSpan(8, 4), 2u);
        BitConverter.TryWriteBytes(message.AsSpan(20, 4), 0xA2088207u);
        serverChallenge.CopyTo(message, 24);
        return message;
    }

    private static Task WriteAsync(Stream stream, string text) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();
}
