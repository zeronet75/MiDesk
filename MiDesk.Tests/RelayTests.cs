// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

    [Fact]
    public async Task RelayClient_SendInvitation_Uses_Relay_Protocol()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                received.TrySetResult(await ReadLineAsync(stream));
                await stream.WriteAsync("SENT\n"u8.ToArray());
                await Task.Delay(200);
            }
            catch { }
        });

        var cfg = ConfigStore.Config;
        var saved = (cfg.RelayHost, cfg.RelayPort);
        try
        {
            cfg.RelayHost = "127.0.0.1";
            cfg.RelayPort = port;
            var relay = new RelayClient(cfg, (_, _) => Task.CompletedTask);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var ok = await relay.SendInvitationAsync("111111111", "222222222", "Equipo A", "Hola equipo", cts.Token);
            Assert.True(ok);

            var line = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("INVITE", parts[0]);
            Assert.Equal("111111111", parts[1]);
            Assert.Equal("222222222", parts[2]);
            Assert.Equal("Equipo A", Encoding.UTF8.GetString(Convert.FromBase64String(parts[3])));
            Assert.Equal("Hola equipo", Encoding.UTF8.GetString(Convert.FromBase64String(parts[4])));
        }
        finally
        {
            cfg.RelayHost = saved.RelayHost;
            cfg.RelayPort = saved.RelayPort;
            listener.Stop();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    [Fact]
    public async Task RelayClient_IsOnline_Reads_Relay_Answer()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                received.TrySetResult(await ReadLineAsync(stream));
                await stream.WriteAsync("ONLINE 1\n"u8.ToArray());
                await Task.Delay(200);
            }
            catch { }
        });

        var cfg = ConfigStore.Config;
        var saved = (cfg.RelayHost, cfg.RelayPort);
        try
        {
            cfg.RelayHost = "127.0.0.1";
            cfg.RelayPort = port;
            var relay = new RelayClient(cfg, (_, _) => Task.CompletedTask);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var online = await relay.IsOnlineAsync("111111111", cts.Token);
            Assert.True(online);
            Assert.Equal("ONLINE 111111111", await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            cfg.RelayHost = saved.RelayHost;
            cfg.RelayPort = saved.RelayPort;
            listener.Stop();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    [Fact]
    public async Task RelayClient_IsOnline_Rejects_Unsafe_Id_Without_Connecting()
    {
        var cfg = ConfigStore.Config;
        var relay = new RelayClient(cfg, (_, _) => Task.CompletedTask);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Null(await relay.IsOnlineAsync("../secreto", cts.Token));
        Assert.Null(await relay.IsOnlineAsync("", cts.Token));
    }

    [Fact]
    public async Task RelayClient_GetNewsJson_Decodes_Base64_Response()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var json = "[{\"title\":\"Nueva version\",\"text\":\"Mejoras de MiDesk\",\"date\":\"2026-12-14\"}]";
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        var request = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                request.TrySetResult(await ReadLineAsync(stream));
                await stream.WriteAsync(Encoding.UTF8.GetBytes("NEWS " + payload + "\n"));
                await Task.Delay(200);
            }
            catch { }
        });

        var cfg = ConfigStore.Config;
        var saved = (cfg.RelayHost, cfg.RelayPort);
        try
        {
            cfg.RelayHost = "127.0.0.1";
            cfg.RelayPort = port;
            var relay = new RelayClient(cfg, (_, _) => Task.CompletedTask);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var raw = await relay.GetNewsJsonAsync(cts.Token);
            Assert.Equal("NEWS", await request.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(json, raw);
        }
        finally
        {
            cfg.RelayHost = saved.RelayHost;
            cfg.RelayPort = saved.RelayPort;
            listener.Stop();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    [Fact]
    public async Task RelayClient_ControlLoop_Receives_Invitation()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var alias = Convert.ToBase64String(Encoding.UTF8.GetBytes("Portatil"));
        var text = Convert.ToBase64String(Encoding.UTF8.GetBytes("Conectate por favor"));
        var regSeen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                regSeen.TrySetResult(await ReadLineAsync(stream));
                // Prueba de identidad: el relay manda un nonce y espera la firma.
                var nonce = Convert.ToBase64String(new byte[32]);
                await stream.WriteAsync(Encoding.UTF8.GetBytes($"NONCE {nonce}\n"));
                var proof = await ReadLineAsync(stream);
                if (!proof.StartsWith("PROOF ", StringComparison.Ordinal)) return;
                await stream.WriteAsync("OK\n"u8.ToArray());
                await stream.WriteAsync(Encoding.UTF8.GetBytes($"INVITE 536213629 {alias} {text}\n"));
                await Task.Delay(1000);
            }
            catch { }
        });

        var cfg = ConfigStore.Config;
        var saved = (cfg.RelayHost, cfg.RelayPort);
        RelayClient? relay = null;
        try
        {
            cfg.RelayHost = "127.0.0.1";
            cfg.RelayPort = port;
            var received = new TaskCompletionSource<Invitation>(TaskCreationOptions.RunContinuationsAsynchronously);
            relay = new RelayClient(cfg, (_, _) => Task.CompletedTask);
            relay.InvitationReceived += inv => received.TrySetResult(inv);
            relay.Start();
            var reg = await regSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.StartsWith("REG ", reg);

            var inv = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("536213629", inv.FromId);
            Assert.Equal("Portatil", inv.FromAlias);
            Assert.Equal("Conectate por favor", inv.Text);
        }
        finally
        {
            if (relay is not null) await relay.DisposeAsync();
            cfg.RelayHost = saved.RelayHost;
            cfg.RelayPort = saved.RelayPort;
            listener.Stop();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    [Fact]
    public async Task RelayClient_Signs_The_Nonce_With_Its_Certificate()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var verified = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var reg = await ReadLineAsync(stream);
                var fields = reg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(fields[^1]));
                var nonce = new byte[32];
                Random.Shared.NextBytes(nonce);
                await stream.WriteAsync(Encoding.UTF8.GetBytes($"NONCE {Convert.ToBase64String(nonce)}\n"));
                var proof = await ReadLineAsync(stream);
                var signature = Convert.FromBase64String(proof["PROOF ".Length..]);
                using var rsa = cert.GetRSAPublicKey();
                verified.TrySetResult(rsa is not null &&
                    rsa.VerifyData(nonce, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
                await stream.WriteAsync("OK\n"u8.ToArray());
                await Task.Delay(500);
            }
            catch (Exception ex)
            {
                verified.TrySetException(ex);
            }
        });

        var cfg = ConfigStore.Config;
        var saved = (cfg.RelayHost, cfg.RelayPort);
        RelayClient? relay = null;
        try
        {
            cfg.RelayHost = "127.0.0.1";
            cfg.RelayPort = port;
            relay = new RelayClient(cfg, (_, _) => Task.CompletedTask);
            relay.Start();
            Assert.True(await verified.Task.WaitAsync(TimeSpan.FromSeconds(15)),
                "el relay debe recibir una firma válida del nonce con el certificado del equipo");
        }
        finally
        {
            if (relay is not null) await relay.DisposeAsync();
            cfg.RelayHost = saved.RelayHost;
            cfg.RelayPort = saved.RelayPort;
            listener.Stop();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        }
    }

    [Fact]
    public void NewsService_Parse_Valida_Y_Sanea()
    {
        const string json = """
            [
              {"title":"Noticia real","text":"Texto de la noticia","date":"2026-12-14","url":"https://example.com/a"},
              {"title":"","text":"","date":"2026-12-14"},
              {"title":"Enlace malo","text":"Texto","url":"javascript:alert(1)"},
              {"title":"Larga","text":"1234567890","date":"2026-12-14"}
            ]
            """;
        var items = NewsService.Parse(json);
        Assert.Equal(3, items.Count);
        Assert.Equal("Noticia real", items[0].Title);
        Assert.Equal("https://example.com/a", items[0].Url);
        Assert.Equal("", items[1].Url);
        Assert.True(items[2].Url.Length == 0);
        Assert.Empty(NewsService.Parse("no es json"));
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
