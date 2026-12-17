// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using System.Text;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class RelayCandidateTests
{
    [Fact]
    public async Task GetCandidate_Parses_Direct_Endpoint()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var fingerprint = new string('a', 64);

        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var line = await ReadLineAsync(stream);
            Assert.Equal("CANDIDATES 123456789", line);
            await WriteLineAsync(stream, $"CANDIDATES {fingerprint} 203.0.113.5 7070 192.168.1.10");
        });

        var config = new AppConfig
        {
            RelayHost = "127.0.0.1",
            RelayPort = port,
            UseRelay = true
        };

        try
        {
            await using var relay = new RelayClient(config, (_, _) => Task.CompletedTask);
            var candidate = await relay.GetCandidateAsync("123456789", CancellationToken.None);

            Assert.NotNull(candidate);
            Assert.Equal(fingerprint, candidate.Fingerprint);
            Assert.Equal("203.0.113.5", candidate.PublicHost);
            Assert.Equal(7070, candidate.Port);
            Assert.Equal("192.168.1.10", candidate.LanHost);
            await server.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task GetCandidate_Returns_Null_When_Relay_Has_No_Endpoint()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            await ReadLineAsync(stream);
            await WriteLineAsync(stream, "OFFLINE");
        });

        var config = new AppConfig { RelayHost = "127.0.0.1", RelayPort = port, UseRelay = true };

        try
        {
            await using var relay = new RelayClient(config, (_, _) => Task.CompletedTask);
            Assert.Null(await relay.GetCandidateAsync("123456789", CancellationToken.None));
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

    private static Task WriteLineAsync(Stream stream, string line) =>
        stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n")).AsTask();
}
