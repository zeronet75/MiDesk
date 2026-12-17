// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class UdpP2pTests
{
    [Fact]
    public async Task ReliableUdp_Echo_Transfer_Large_Payload()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var listener = new UdpP2pListener(0, async (stream, _) =>
        {
            var buffer = new byte[8192];
            try
            {
                while (true)
                {
                    var read = await stream.ReadAsync(buffer, cts.Token);
                    if (read <= 0) break;
                    await stream.WriteAsync(buffer.AsMemory(0, read), cts.Token);
                }
            }
            catch
            {
                // cierre esperado al terminar la prueba
            }
        }, discoverPublic: false);
        await listener.StartAsync(cts.Token);
        Assert.True(listener.LocalPort > 0);

        var endpoint = new IPEndPoint(IPAddress.Loopback, listener.LocalPort);
        using var client = await ReliableUdpStream.ConnectAsync(new[] { endpoint }, cts.Token);

        var data = RandomNumberGenerator.GetBytes(200_000);
        var writer = Task.Run(async () =>
        {
            var offset = 0;
            while (offset < data.Length)
            {
                var take = Math.Min(4096, data.Length - offset);
                await client.WriteAsync(data.AsMemory(offset, take), cts.Token);
                offset += take;
            }
        }, cts.Token);

        var received = new byte[data.Length];
        var readTotal = 0;
        while (readTotal < received.Length)
        {
            var read = await client.ReadAsync(received.AsMemory(readTotal), cts.Token);
            if (read <= 0) break;
            readTotal += read;
        }
        await writer;
        Assert.Equal(data.Length, readTotal);
        Assert.Equal(data, received);
    }

    [Fact]
    public async Task ReliableUdp_Tls_And_Protocol_Exchange()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var serverTask = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseServer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var listener = new UdpP2pListener(0, async (stream, _) =>
        {
            try
            {
                var ssl = await SecureTransport.ServerAsync(stream, cts.Token);
                await using (ssl)
                {
                    var hello = await Protocol.ReceiveAsync(ssl, ct: cts.Token);
                    Assert.Equal("hello", hello.Type);
                    await Protocol.SendAsync(ssl, "challenge",
                        new ChallengeInfo { Salt = "abc", NeedPassword = true }, ct: cts.Token);
                    await releaseServer.Task.WaitAsync(cts.Token);
                }
                serverTask.TrySetResult(true);
            }
            catch (Exception ex)
            {
                serverTask.TrySetException(ex);
            }
        }, discoverPublic: false);
        await listener.StartAsync(cts.Token);

        var endpoint = new IPEndPoint(IPAddress.Loopback, listener.LocalPort);
        var udp = await ReliableUdpStream.ConnectAsync(new[] { endpoint }, cts.Token);
        try
        {
            var ssl = await SecureTransport.ClientAsync(udp, SecureTransport.LocalFingerprint, cts.Token);
            await using (ssl)
            {
                await Protocol.SendAsync(ssl, "hello", new HelloInfo { Id = "123456789" }, ct: cts.Token);
                var response = await Protocol.ReceiveAsync(ssl, ct: cts.Token);
                Assert.Equal("challenge", response.Type);
                var ch = response.Get<ChallengeInfo>();
                Assert.NotNull(ch);
                Assert.Equal("abc", ch!.Salt);
            }
            releaseServer.TrySetResult(true);
            await serverTask.Task.WaitAsync(cts.Token);
        }
        finally
        {
            udp.Dispose();
        }
    }

    [Fact]
    public async Task GetCandidate_Parses_Udp_Fields()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var fingerprint = new string('b', 64);
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            await ReadLineAsync(stream);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(
                $"CANDIDATES {fingerprint} 203.0.113.5 7070 192.168.1.10 7070 198.51.100.7 45678 7075\n"));
        });
        var config = new AppConfig { RelayHost = "127.0.0.1", RelayPort = port, UseRelay = true };
        try
        {
            await using var relay = new RelayClient(config, (_, _) => Task.CompletedTask);
            var candidate = await relay.GetCandidateAsync("123456789", CancellationToken.None);
            Assert.NotNull(candidate);
            Assert.Equal("203.0.113.5", candidate.PublicHost);
            Assert.Equal(7070, candidate.Port);
            Assert.Equal("198.51.100.7", candidate.UdpHost);
            Assert.Equal(45678, candidate.UdpPort);
            Assert.Equal("192.168.1.10", candidate.UdpLanHost);
            Assert.Equal(7075, candidate.UdpLanPort);
            await server.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task<string> ReadLineAsync(Stream stream)
    {
        var builder = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one);
            if (read == 0) throw new EndOfStreamException();
            if (one[0] == (byte)'\n') break;
            if (one[0] != (byte)'\r') builder.Append((char)one[0]);
        }
        return builder.ToString();
    }
}

