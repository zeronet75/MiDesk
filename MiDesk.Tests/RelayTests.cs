using System.Net;
using System.Net.Sockets;
using System.Text;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class RelayTests
{
    [Fact]
    public async Task Relay_Invalid_Paired_Fingerprint_Is_Rejected()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                _ = await ReadLineAsync(stream); // CONNECT <id>
                await stream.WriteAsync("PAIRED token not-a-fingerprint\n"u8.ToArray());
                await Task.Delay(300);
            }
            catch
            {
                // el cliente puede cerrar tras validar la respuesta
            }
        });

        var cfg = ConfigStore.Config;
        var saved = (cfg.RelayHost, cfg.RelayPort);

        try
        {
            cfg.RelayHost = "127.0.0.1";
            cfg.RelayPort = port;
            var relay = new RelayClient(cfg, (_, _) => Task.CompletedTask);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                relay.ConnectAsync("123456789", cts.Token));

            Assert.Contains("huella", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            cfg.RelayHost = saved.RelayHost;
            cfg.RelayPort = saved.RelayPort;
            listener.Stop();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    private static async Task<string> ReadLineAsync(Stream stream)
    {
        var text = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one);
            if (read == 0) break;
            if (one[0] == (byte)'\n') break;
            if (one[0] != (byte)'\r') text.Append((char)one[0]);
        }
        return text.ToString();
    }
}
