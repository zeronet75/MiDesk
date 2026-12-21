// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MiDesk.Services;

namespace MiDesk.Tests;

/// <summary>
/// Presencia por ID con varios relays: vale la primera respuesta clara y no se
/// espera a los relay lentos (en serie, un sondeo podía superar su intervalo).
/// </summary>
public sealed class RelayPoolPresenceTests
{
    [Fact]
    public async Task IsOnlineAsync_No_Espera_Al_Relay_Lento()
    {
        using var fast = new FakePresenceRelay("ONLINE 1", TimeSpan.Zero);
        using var slow = new FakePresenceRelay("ONLINE 0", TimeSpan.FromSeconds(3));

        var config = new AppConfig
        {
            RelayHost = "127.0.0.1",
            RelayPort = fast.Port,
            ExtraRelays = $"127.0.0.1:{slow.Port}"
        };
        await using var pool = new RelayPool(config, (_, _) => Task.CompletedTask);
        pool.Start();
        var wait = DateTime.UtcNow.AddSeconds(10);
        while (!pool.Connected && DateTime.UtcNow < wait) await Task.Delay(50);
        Assert.True(pool.Connected, "los relays falsos no llegaron a conectarse");

        var sw = Stopwatch.StartNew();
        var online = await pool.IsOnlineAsync("111222333", CancellationToken.None);
        sw.Stop();

        Assert.True(online);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"esperó al relay lento: {sw.Elapsed}");
    }

    /// <summary>
    /// Relay mínimo en loopback: responde al REG con prueba de identidad y a
    /// ONLINE con la respuesta indicada, tras el retardo indicado.
    /// </summary>
    private sealed class FakePresenceRelay : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly string _answer;
        private readonly TimeSpan _delay;
        private readonly CancellationTokenSource _cts = new();

        public FakePresenceRelay(string answer, TimeSpan delay)
        {
            _answer = answer;
            _delay = delay;
            _listener.Start();
            _ = AcceptLoopAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { return; }
                _ = ServeAsync(client);
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var _ = client;
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                while (await reader.ReadLineAsync(_cts.Token) is { } line)
                {
                    if (line.StartsWith("REG ", StringComparison.Ordinal))
                        await writer.WriteLineAsync("NONCE " + Convert.ToBase64String(new byte[32]));
                    else if (line.StartsWith("PROOF ", StringComparison.Ordinal))
                        await writer.WriteLineAsync("OK");
                    else if (line.StartsWith("ONLINE ", StringComparison.Ordinal))
                    {
                        if (_delay > TimeSpan.Zero) await Task.Delay(_delay, _cts.Token);
                        await writer.WriteLineAsync(_answer);
                    }
                }
            }
            catch
            {
                // conexión cerrada o cancelada: fin del relay falso
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }
}
