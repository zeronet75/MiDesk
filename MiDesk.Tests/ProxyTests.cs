// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using System.Text;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class ProxyTests
{
    [Fact]
    public async Task Proxy_Connect_Tunnels_And_Echoes()
    {
        var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
        string? requestLine = null;

        var server = Task.Run(async () =>
        {
            using var client = await proxy.AcceptTcpClientAsync();
            var stream = client.GetStream();

            var headers = new StringBuilder();
            var one = new byte[1];
            while (!headers.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(one);
                if (read == 0) break;
                headers.Append((char)one[0]);
            }
            requestLine = headers.ToString().Split("\r\n")[0];

            await stream.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray());

            var buffer = new byte[1024];
            int count;
            while ((count = await stream.ReadAsync(buffer)) > 0)
                await stream.WriteAsync(buffer.AsMemory(0, count));
        });

        try
        {
            var config = new AppConfig
            {
                ProxyMode = "manual",
                ProxyServer = "127.0.0.1",
                ProxyPort = proxyPort
            };

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var stream = await ProxyService.ConnectAsync("example.com", 443, config, cts.Token);

            await stream.WriteAsync("hola"u8.ToArray(), cts.Token);
            var response = new byte[4];
            await stream.ReadExactlyAsync(response, cts.Token);

            Assert.Equal("hola", Encoding.UTF8.GetString(response));
            Assert.StartsWith("CONNECT example.com:443", requestLine);
            stream.Dispose();
        }
        finally
        {
            proxy.Stop();
            try { await server.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    [Fact]
    public async Task Direct_Connection_When_Proxy_Is_Off()
    {
        var echo = new TcpListener(IPAddress.Loopback, 0);
        echo.Start();
        var echoPort = ((IPEndPoint)echo.LocalEndpoint).Port;

        var server = Task.Run(async () =>
        {
            using var client = await echo.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[1024];
            int count;
            while ((count = await stream.ReadAsync(buffer)) > 0)
                await stream.WriteAsync(buffer.AsMemory(0, count));
        });

        try
        {
            var config = new AppConfig { ProxyMode = "off" };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var stream = await ProxyService.ConnectAsync("127.0.0.1", echoPort, config, cts.Token);

            await stream.WriteAsync("directo"u8.ToArray(), cts.Token);
            var response = new byte[7];
            await stream.ReadExactlyAsync(response, cts.Token);

            Assert.Equal("directo", Encoding.UTF8.GetString(response));
            stream.Dispose();
        }
        finally
        {
            echo.Stop();
            try { await server.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }
}
