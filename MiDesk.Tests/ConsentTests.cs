// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class ConsentTests
{
    [Fact]
    public async Task Interactive_Consent_Accepts_With_Selected_Permissions()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash, cfg.PasswordSalt);

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = false;
            cfg.AccessMode = "always";
            cfg.PasswordHash = "";
            cfg.PasswordSalt = "";

            var requested = new TaskCompletionSource<IncomingRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var host = new RemoteHost(cfg);
            host.Incoming += request =>
            {
                requested.TrySetResult(request);
                request.Accept(new Permissions
                {
                    Screen = true,
                    Control = false,
                    Clipboard = false,
                    FileManager = false
                });
            };
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>(null), null, cts.Token);

            Assert.True(requested.Task.IsCompleted, "no se pidió consentimiento");
            Assert.True(guest.Permissions.Screen);
            Assert.False(guest.Permissions.Control);
            Assert.False(guest.Permissions.Clipboard);
            Assert.False(guest.Permissions.FileManager);

            await guest.Bye();
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
        }
    }

    [Fact]
    public async Task Interactive_Consent_Reject_Ends_Connection()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash, cfg.PasswordSalt);

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = false;
            cfg.AccessMode = "always";
            cfg.PasswordHash = "";
            cfg.PasswordSalt = "";

            await using var host = new RemoteHost(cfg);
            host.Incoming += request => request.Reject();
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RemoteGuest.ConnectDirectAsync("127.0.0.1", port, SecureTransport.LocalFingerprint,
                    () => Task.FromResult<string?>(null), null, cts.Token));

            Assert.Contains("rechazado", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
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
