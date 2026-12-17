// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using System.Text;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class RemoteFeaturesTests
{
    [Fact]
    public async Task Tcp_Tunnel_Forwards_Local_To_Remote_Target()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash, cfg.PasswordSalt);
        var tunnelDefault = cfg.DefaultPermissions.TcpTunnel;

        var echo = new TcpListener(IPAddress.Loopback, 0);
        echo.Start();
        var echoPort = ((IPEndPoint)echo.LocalEndpoint).Port;
        using var echoCts = new CancellationTokenSource();
        var echoTask = Task.Run(async () =>
        {
            try
            {
                while (!echoCts.IsCancellationRequested)
                {
                    var client = await echo.AcceptTcpClientAsync(echoCts.Token);
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            var buffer = new byte[4096];
                            int read;
                            while ((read = await client.GetStream().ReadAsync(buffer)) > 0)
                                await client.GetStream().WriteAsync(buffer.AsMemory(0, read));
                        }
                    });
                }
            }
            catch
            {
                // servidor de eco detenido
            }
        });

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DefaultPermissions.TcpTunnel = true;
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            await using var tunnel = new TunnelSession(guest, 0, "127.0.0.1", echoPort);
            tunnel.Start();

            using var local = new TcpClient();
            await local.ConnectAsync(IPAddress.Loopback, tunnel.BoundPort, cts.Token);

            var payload = Encoding.UTF8.GetBytes("hola tunel");
            await local.GetStream().WriteAsync(payload, cts.Token);

            var response = new byte[payload.Length];
            await local.GetStream().ReadExactlyAsync(response, cts.Token);

            Assert.Equal("hola tunel", Encoding.UTF8.GetString(response));
        }
        finally
        {
            echoCts.Cancel();
            echo.Stop();
            try { await echoTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }

            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.DefaultPermissions.TcpTunnel = tunnelDefault;
        }
    }

    [Fact]
    public async Task Remote_Shell_Executes_Command()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash, cfg.PasswordSalt);
        var shellDefault = cfg.DefaultPermissions.RemoteShell;

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DefaultPermissions.RemoteShell = true;
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var output = new StringBuilder();
            var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            guest.ShellOutput += text =>
            {
                lock (output) output.Append(text);
                lock (output)
                {
                    if (output.ToString().Contains("midesk_test", StringComparison.Ordinal))
                        signal.TrySetResult(true);
                }
            };

            await guest.SendShellStart("cmd");
            await Task.Delay(500, cts.Token);
            await guest.SendShellInput("echo midesk_test\r\n");

            await signal.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
            lock (output) Assert.Contains("midesk_test", output.ToString());

            await guest.SendShellStop();
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.DefaultPermissions.RemoteShell = shellDefault;
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
