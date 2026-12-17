// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class SystemActionsTests
{
    [Fact]
    public async Task Allowed_Action_Is_Routed_And_Simulated()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash, cfg.PasswordSalt, cfg.ApplySystemActions);
        var savedPermissions = cfg.DefaultPermissions;

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.ApplySystemActions = false;
            cfg.DefaultPermissions = new Permissions
            {
                LockAccount = true,
                Restart = true,
                Sas = true
            };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.SystemActionReceived += action => received.TrySetResult(action);

            var resultSignal = new TaskCompletionSource<SystemActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            guest.SystemActionResultReceived += result => resultSignal.TrySetResult(result);

            await guest.SendSystemAction("lock");

            Assert.Equal("lock", await received.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token));
            var result = await resultSignal.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
            Assert.True(result.Ok);
            Assert.Equal("lock", result.Action);

            await guest.Bye();
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.ApplySystemActions = saved.ApplySystemActions;
            cfg.DefaultPermissions = savedPermissions;
        }
    }

    [Fact]
    public async Task Denied_Actions_Are_Rejected()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash, cfg.PasswordSalt, cfg.ApplySystemActions);
        var savedPermissions = cfg.DefaultPermissions;

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.ApplySystemActions = false;
            cfg.DefaultPermissions = new Permissions
            {
                LockAccount = false,
                Restart = false,
                Sas = false
            };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var routed = 0;
            host.SystemActionReceived += _ => Interlocked.Increment(ref routed);

            foreach (var action in new[] { "lock", "restart", "sas" })
            {
                var resultSignal = new TaskCompletionSource<SystemActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                guest.SystemActionResultReceived += result => resultSignal.TrySetResult(result);

                await guest.SendSystemAction(action);
                var result = await resultSignal.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);

                Assert.False(result.Ok);
                Assert.Contains("Permiso", result.Message, StringComparison.OrdinalIgnoreCase);
            }

            Assert.Equal(0, routed);
            await guest.Bye();
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.ApplySystemActions = saved.ApplySystemActions;
            cfg.DefaultPermissions = savedPermissions;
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
